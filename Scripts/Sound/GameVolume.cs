using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
#pragma warning disable CA1416

namespace Xrcade.Sound;

public enum GameSoundMode
{
    Off = 0,
    Simple = 1,
    Room = 2,
}

/// <summary>
/// Changes only the volume of the sessions of the selected programs and their children, on every active
/// render endpoint. The work runs on its own MTA thread; callers only hand over the new level.
/// </summary>
public sealed class GameVolume : IDisposable
{
    private const float Epsilon = 0.0002f;
    private const float MinimumCapturedVolume = 0.001f;
    private const double GlideSeconds = 0.03;
    private const double WriteIntervalSeconds = 0.034;
    private const double PollSeconds = 0.5;

    private static readonly Guid ClsidMMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IidAudioSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private const uint ClsctxAll = 23;
    private const uint DeviceStateActive = 1;
    private const int ERender = 0;
    private const int NoSingleProcess = unchecked((int)0x08890008);

    public static GameVolume Active { get; private set; }

    private sealed class Target
    {
        public string Cabinet;
        public int ProcessId;
        public float RequestedFactor;
        public float GlideFrom;
        public long GlideStart;
        public long NextWrite;
        public long LastPass;
        public long LastWrite;
        public long LastChange;
        public int GlideStep;
        public bool GuestListening;
        public bool ReleaseRequested;
        public bool SeenProcess;
    }

    private sealed class SessionState
    {
        public string Key;
        public string EndpointId;
        public string SessionId;
        public string InstanceId;
        public string ImagePath;
        public string Cabinet;
        public int ProcessId;
        public int RootProcessId;
        public ISimpleAudioVolume Control;
        public float Own;
        public float LastApplied;
        public float Applied;
        public float Factor;
        public JournalRecord Record;
    }

    private sealed class JournalRecord
    {
        public string EndpointId { get; set; } = "";
        public string SessionId { get; set; } = "";
        public string InstanceId { get; set; } = "";
        public string ImagePath { get; set; } = "";
        public float Own { get; set; } = 1f;
        public float Applied { get; set; } = 1f;
        public float Factor { get; set; } = 1f;
    }

    private sealed class JournalFile
    {
        public int Version { get; set; } = 1;
        public List<JournalRecord> Sessions { get; set; } = new();
    }

    private sealed class Snapshot
    {
        public string EndpointId;
        public string SessionId;
        public string InstanceId;
        public string ImagePath;
        public int ProcessId;
        public ISimpleAudioVolume Control;
        public float Volume;
        public bool Muted;
        public string ExactKey => KeyOf(EndpointId, SessionId, InstanceId);
        public string StableKey => StableKeyOf(EndpointId, SessionId);
    }

    private readonly object _gate = new();
    private readonly string _journalPath;
    private readonly Action<string> _warning;
    private readonly AutoResetEvent _wake = new(false);
    private readonly List<JournalRecord> _journal = new();
    private readonly Dictionary<string, Target> _targets = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Target> _released = new();
    private readonly Dictionary<string, SessionState> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<int, float> _appliedByPid = new();
    private readonly Dictionary<string, bool> _listeningByCabinet = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<int, bool> _listeningByPid = new();
    private readonly HashSet<string> _roomServed = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<System.Threading.Tasks.TaskCompletionSource> _restoreWaiters = new();

    private Thread _thread;
    private bool _stopping;
    private bool _journalBroken;
    private bool _journalWarningShown;
    private bool _started;
    private bool _pollNow;
    private GameSoundMode _mode = GameSoundMode.Off;
    private GameSoundMode _desiredMode = GameSoundMode.Off;
    private bool _restoreAll;
    private bool _modeRestore;
    private long _writeCount;
    private long _lastPoll;
    private IMMDeviceEnumerator _enumerator;
    private volatile bool _interruptPoll;
    private bool _abortedPoll;

    public GameVolume(string journalPath, Action<string> warning = null)
    {
        _journalPath = journalPath ?? "";
        _warning = warning;
        LoadJournal();
        lock (_gate)
        {
            Active = this;
            _thread = new Thread(Run) { IsBackground = true, Name = "XRCade game volume" };
            _started = true;
            _thread.Start();
        }
    }

    public GameSoundMode Mode
    {
        get { lock (_gate) return _mode; }
    }

    public bool JournalBroken
    {
        get { lock (_gate) return _journalBroken; }
    }

    public long WriteCount => Interlocked.Read(ref _writeCount);

    /// <summary>Sets the requested factor for one cabinet. Returns immediately.</summary>
    public void SetTarget(string cabinet, int processId, float factor)
    {
        if (string.IsNullOrEmpty(cabinet) || processId <= 0)
            return;
        factor = Math.Clamp(float.IsFinite(factor) ? factor : 0f, 0f, 1f);
        lock (_gate)
        {
            if (_desiredMode is not (GameSoundMode.Simple or GameSoundMode.Room)
                || _roomServed.Contains(cabinet) || _stopping)
                return;
            long now = Stopwatch.GetTimestamp();
            if (!_targets.TryGetValue(cabinet, out var target) || target.ProcessId != processId)
            {
                if (target != null)
                {
                    target.ReleaseRequested = true;
                    _released.Add(target);
                }
                target = new Target
                {
                    Cabinet = cabinet,
                    ProcessId = processId,
                    RequestedFactor = factor,
                    GlideFrom = 1f,
                    GlideStart = now,
                    NextWrite = 0,
                    LastPass = 0,
                    LastWrite = 0,
                    LastChange = now,
                    GlideStep = 0,
                    GuestListening = IsListening(cabinet, processId),
                };
                _targets[cabinet] = target;
                _pollNow = true;
            }
            else
            {
                target.ReleaseRequested = false;
                if (Math.Abs(target.RequestedFactor - factor) > Epsilon)
                {
                    target.GlideFrom = FactorAt(target, now);
                    target.GlideStart = now;
                    target.LastChange = now;
                    target.GlideStep = 0;
                    target.RequestedFactor = factor;
                    _interruptPoll = true;
                    target.NextWrite = Math.Max(target.LastWrite + Ticks(WriteIntervalSeconds), now);
                }
            }
        }
        Wake();
    }

    /// <summary>Gives the cabinet's game its own Windows volume back. Returns immediately.</summary>
    public void Release(string cabinet)
    {
        if (string.IsNullOrEmpty(cabinet))
            return;
        lock (_gate)
        {
            if (_targets.TryGetValue(cabinet, out var target))
            {
                target.ReleaseRequested = true;
                _pollNow = true;
            }
        }
        Wake();
    }

    public void ReleaseAll() => RestoreAllAsync();

    /// <summary>Restores every changed session. The returned task completes on the worker thread.</summary>
    public System.Threading.Tasks.Task RestoreAllAsync()
    {
        var done = new System.Threading.Tasks.TaskCompletionSource(System.Threading.Tasks.TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _restoreAll = true;
            _restoreWaiters.Add(done);
        }
        Wake();
        return done.Task;
    }

    /// <summary>Changes the mode on the worker. Leaving Simple restores every volume first.</summary>
    public void SetMode(GameSoundMode mode)
    {
        lock (_gate)
        {
            if (_desiredMode == mode)
                return;
            GameSoundMode previous = _desiredMode;
            _desiredMode = mode;
            if (previous is GameSoundMode.Simple or GameSoundMode.Room)
                _modeRestore = true;
        }
        Wake();
    }

    /// <summary>
    /// Marks a cabinet as played by the Room engine. GameVolume then releases its fallback target and
    /// never changes the Windows volume of that cabinet; clearing the mark lets Room fall back to it.
    /// </summary>
    public void SetRoomServed(string cabinet, bool served)
    {
        if (string.IsNullOrEmpty(cabinet))
            return;
        lock (_gate)
        {
            if (served)
            {
                _roomServed.Add(cabinet);
                if (_targets.TryGetValue(cabinet, out var target))
                {
                    target.ReleaseRequested = true;
                    _pollNow = true;
                }
            }
            else
            {
                _roomServed.Remove(cabinet);
            }
        }
        Wake();
    }

    public void SetGuestListening(string cabinet, bool listening)
    {
        if (string.IsNullOrEmpty(cabinet))
            return;
        lock (_gate)
        {
            if (listening)
                _listeningByCabinet[cabinet] = true;
            else
                _listeningByCabinet.Remove(cabinet);
            if (_targets.TryGetValue(cabinet, out var target) && target.GuestListening != listening)
            {
                target.GuestListening = listening;
                target.NextWrite = Math.Max(Stopwatch.GetTimestamp(), target.LastPass + Ticks(WriteIntervalSeconds));
            }
        }
        Wake();
    }

    public void SetGuestListening(int processId, bool listening)
    {
        if (processId <= 0)
            return;
        lock (_gate)
        {
            if (listening)
                _listeningByPid[processId] = true;
            else
                _listeningByPid.Remove(processId);
            foreach (var target in _targets.Values)
                if (target.ProcessId == processId && target.GuestListening != listening)
                {
                    target.GuestListening = listening;
                    target.NextWrite = Math.Max(Stopwatch.GetTimestamp(), target.LastPass + Ticks(WriteIntervalSeconds));
                }
        }
        Wake();
    }

    private bool IsListening(string cabinet, int processId)
    {
        return _listeningByCabinet.ContainsKey(cabinet) || _listeningByPid.ContainsKey(processId);
    }

    private bool IsRoomServed(string cabinet)
    {
        lock (_gate)
            return _roomServed.Contains(cabinet);
    }

    /// <summary>The volume currently applied to the process's session, used to undo capture attenuation.</summary>
    public float AppliedVolumeOf(int processId)
    {
        lock (_gate)
            return _appliedByPid.TryGetValue(processId, out float volume) ? volume : 1f;
    }

    public float AppliedVolumeOf(string cabinet)
    {
        lock (_gate)
        {
            if (!_targets.TryGetValue(cabinet, out var target))
                return 1f;
            return _appliedByPid.TryGetValue(target.ProcessId, out float volume) ? volume : 1f;
        }
    }

    public float CurrentFactorOf(string cabinet)
    {
        lock (_gate)
            return _targets.TryGetValue(cabinet, out var target) ? FactorAt(target, Stopwatch.GetTimestamp()) : 0f;
    }

    private static float FactorAt(Target target, long now)
    {
        double progress = Math.Clamp((now - target.GlideStart) / (double)Ticks(GlideSeconds), 0.0, 1.0);
        return (float)(target.GlideFrom + (target.RequestedFactor - target.GlideFrom) * progress);
    }

    private void Wake()
    {
        try { _wake.Set(); }
        catch (ObjectDisposedException) { }
    }

    public void Dispose()
    {
        Thread thread;
        lock (_gate)
        {
            if (!_started)
                return;
            _started = false;
            _stopping = true;
            _restoreAll = true;
            thread = _thread;
        }
        Wake();
        if (thread != null && thread != Thread.CurrentThread)
            thread.Join(3000);
        lock (_gate)
        {
            if (ReferenceEquals(Active, this))
                Active = null;
        }
    }

    // ---- worker --------------------------------------------------------------

    private void Run()
    {
        int initialized = CoInitializeEx(IntPtr.Zero, 0);
        try
        {
            while (true)
            {
                bool stopping;
                bool restoreAll;
                bool modeRestore;
                bool poll;
                GameSoundMode desired;
                lock (_gate)
                {
                    stopping = _stopping;
                    restoreAll = _restoreAll;
                    _restoreAll = false;
                    modeRestore = _modeRestore;
                    _modeRestore = false;
                    desired = _desiredMode;
                    long now = Stopwatch.GetTimestamp();
                        bool writeDue = false;
                        foreach (var activeTarget in _targets.Values)
                        {
                            if (activeTarget.ReleaseRequested)
                                continue;
                            if (Math.Abs(FactorAt(activeTarget, now) - activeTarget.RequestedFactor) > Epsilon
                                || (activeTarget.GlideStep > 0 && now >= activeTarget.NextWrite))
                            {
                                writeDue = true;
                                break;
                            }
                        }
                        poll = !writeDue && (_pollNow || (now - _lastPoll) >= Ticks(PollSeconds));
                    if (poll)
                    {
                        _pollNow = false;
                        _lastPoll = now;
                    }
                }

                if (_journalBroken)
                {
                    lock (_gate)
                    {
                        _mode = _desiredMode;
                        CompleteRestores(restoreAll);
                        if (stopping)
                            break;
                    }
                    _wake.WaitOne(50);
                    continue;
                }

                if (stopping || restoreAll || modeRestore)
                    RestoreAllWorker(clearTargets: stopping || restoreAll || modeRestore);

                lock (_gate)
                {
                    if (desired != _mode)
                    {
                        _mode = desired;
                        if (_mode == GameSoundMode.Off)
                            _targets.Clear();
                    }
                    if (restoreAll)
                        CompleteRestores(true);
                }
                if (stopping)
                {
                    SaveJournal();
                    break;
                }

                if (poll)
                {
                    PollAndApply();
                }
                else
                {
                    TickGlide();
                }

                _wake.WaitOne(NextWaitMilliseconds());
            }
        }
        finally
        {
            if (_enumerator != null)
            {
                _enumerator = null;
            }
            if (initialized >= 0)
                CoUninitialize();
        }
    }

    private int NextWaitMilliseconds()
    {
        long now = Stopwatch.GetTimestamp();
        double milliseconds = 40;
        lock (_gate)
        {
            foreach (var target in _targets.Values)
            {
                if (target.ReleaseRequested)
                    continue;
                double wait = (target.NextWrite - now) * 1000.0 / Stopwatch.Frequency;
                if (wait < milliseconds)
                    milliseconds = wait;
            }
            if (_restoreAll || _modeRestore || _released.Count > 0)
                milliseconds = 1;
        }
        return (int)Math.Clamp(Math.Ceiling(milliseconds), 1, 40);
    }

    private void CompleteRestores(bool all)
    {
        if (!all)
            return;
        var waiters = _restoreWaiters.ToArray();
        _restoreWaiters.Clear();
        foreach (var done in waiters)
            done.TrySetResult();
    }

    private void RestoreAllWorker(bool clearTargets)
    {
        List<SessionState> sessions;
        lock (_gate)
        {
            sessions = _sessions.Values.ToList();
            if (clearTargets)
            {
                _targets.Clear();
                _released.Clear();
                _roomServed.Clear();
            }
        }
        foreach (var session in sessions)
            RestoreSession(session, takeUserChange: true);
        lock (_gate)
        {
            _sessions.Clear();
            _appliedByPid.Clear();
        }
        SaveJournal();
    }

    private void PollAndApply()
    {
        List<Target> targets;
        bool recovering;
        lock (_gate)
        {
            targets = _targets.Values.ToList();
            recovering = _journal.Any(r => !_sessions.Values.Any(s => ReferenceEquals(s.Record, r)));
        }
        if (targets.Count == 0 && !recovering)
            return;

        var processes = ReadProcessTree();
        _interruptPoll = false;
        _abortedPoll = false;
        var snapshots = EnumerateSessions(processes);
        if (_abortedPoll)
        {
            lock (_gate)
                _pollNow = true;
            return;
        }
        long now = Stopwatch.GetTimestamp();

        List<Target> released;
        List<Target> ending;
        lock (_gate)
        {
            released = _released.ToList();
            _released.Clear();
            ending = _targets.Values.Where(t => t.ReleaseRequested || (t.SeenProcess && !processes.Processes.Contains(t.ProcessId))).ToList();
            foreach (var target in ending)
                _targets.Remove(target.Cabinet);
        }
        foreach (var target in released.Concat(ending))
            RestoreTarget(target, processes, snapshots);

        // Keep every live session of an active target attached and notice a moved Windows slider.
        List<Target> active;
        lock (_gate)
        {
            active = _targets.Values.Where(t => !t.ReleaseRequested
                && _desiredMode is GameSoundMode.Simple or GameSoundMode.Room
                && !_roomServed.Contains(t.Cabinet)).ToList();
            foreach (var target in active)
                if (processes.Processes.Contains(target.ProcessId))
                    target.SeenProcess = true;
        }
        foreach (var target in active)
        {
            if (!processes.Processes.Contains(target.ProcessId))
                continue;
            foreach (var snapshot in snapshots)
            {
                if (snapshot.ProcessId != target.ProcessId && !IsDescendant(processes, snapshot.ProcessId, target.ProcessId))
                    continue;
                bool save = false;
                lock (_gate)
                {
                    if (!_sessions.TryGetValue(snapshot.ExactKey, out var state))
                    {
                        state = new SessionState
                        {
                            Key = snapshot.ExactKey,
                            EndpointId = snapshot.EndpointId,
                            SessionId = snapshot.SessionId,
                            InstanceId = snapshot.InstanceId,
                            ImagePath = snapshot.ImagePath,
                            Cabinet = target.Cabinet,
                            ProcessId = snapshot.ProcessId,
                            RootProcessId = target.ProcessId,
                            Control = snapshot.Control,
                        };
                        var old = FindJournalRecord(snapshot);
                        if (old != null)
                        {
                            state.Own = Math.Clamp(old.Own, 0f, 1f);
                            state.Record = old;
                        }
                        else
                        {
                            state.Own = snapshot.Volume;
                        }
                        state.LastApplied = snapshot.Volume;
                        state.Applied = snapshot.Volume;
                        state.Factor = FactorAt(target, now);
                        _sessions[state.Key] = state;
                        target.NextWrite = Math.Max(now, target.LastPass + Ticks(WriteIntervalSeconds));
                        PublishApplied(target, state);
                    }
                    else
                    {
                        state.Cabinet = target.Cabinet;
                        state.ProcessId = snapshot.ProcessId;
                        state.RootProcessId = target.ProcessId;
                        state.ImagePath = snapshot.ImagePath;
                        state.Control = snapshot.Control;
                        if (Math.Abs(snapshot.Volume - state.LastApplied) > Epsilon)
                        {
                            state.Own = Math.Clamp(snapshot.Volume, 0f, 1f);
                            state.LastApplied = snapshot.Volume;
                            state.Applied = snapshot.Volume;
                            if (state.Record != null && Math.Abs(state.Record.Own - state.Own) > Epsilon)
                            {
                                state.Record.Own = state.Own;
                                save = true;
                            }
                        }
                        else if (state.Record == null)
                        {
                            state.Applied = snapshot.Volume;
                        }
                    }
                }
                if (save)
                    SaveJournal();
            }
        }

        // A program that appears again gets a volume left behind by a crash or by an earlier exit.
        bool recoverySave = false;
        foreach (var snapshot in snapshots)
        {
            bool activeSession, belongsToActive;
            lock (_gate)
            {
                activeSession = _sessions.ContainsKey(snapshot.ExactKey);
                belongsToActive = active.Any(t => snapshot.ProcessId == t.ProcessId || IsDescendant(processes, snapshot.ProcessId, t.ProcessId));
            }
            if (activeSession || belongsToActive)
                continue;
            JournalRecord record;
            lock (_gate)
                record = FindJournalRecord(snapshot);
            if (record == null)
                continue;
            bool changed = Math.Abs(snapshot.Volume - record.Own) > Epsilon;
            if ((!changed || WriteVolume(snapshot.Control, record.Own)) && processes.Processes.Contains(snapshot.ProcessId))
            {
                lock (_gate)
                    _journal.Remove(record);
                recoverySave = true;
            }
        }
        if (recoverySave)
            SaveJournal();

        var live = new HashSet<string>(snapshots.Select(s => s.ExactKey), StringComparer.Ordinal);
        lock (_gate)
        {
            foreach (var gone in _sessions.Values.Where(s => !live.Contains(s.Key)).ToArray())
                _sessions.Remove(gone.Key);
        }
        TickGlide();
    }

    private void TickGlide()
    {
        long now = Stopwatch.GetTimestamp();
        List<Target> targets;
        lock (_gate)
            targets = _targets.Values.Where(t => !t.ReleaseRequested).ToList();
        foreach (var target in targets)
        {
            if (IsRoomServed(target.Cabinet))
                continue;
            float targetFactor;
            lock (_gate)
            {
                if (target.ReleaseRequested || now < target.NextWrite)
                    continue;
                targetFactor = FactorAt(target, now);
                if (target.GlideStep == 0 && Math.Abs(target.RequestedFactor - target.GlideFrom) > Epsilon)
                {
                    double progress = Math.Clamp((now - target.GlideStart) / (double)Ticks(GlideSeconds), 0.1, 0.5);
                    targetFactor = (float)(target.GlideFrom + (target.RequestedFactor - target.GlideFrom) * progress);
                }
            }
            List<SessionState> sessions;
            lock (_gate)
                sessions = _sessions.Values.Where(s => s.RootProcessId == target.ProcessId).ToList();
            if (sessions.Count == 0)
            {
                lock (_gate)
                {
                    target.LastPass = now;
                    target.NextWrite = now + Ticks(PollSeconds);
                }
                continue;
            }
            bool wrote = false;
            bool save = false;
            foreach (var session in sessions)
            {
                if (!ReadCurrent(session, out float current, out _))
                    continue;
                bool journalChanged = false;
                if (Math.Abs(current - session.LastApplied) > Epsilon)
                {
                    session.Own = Math.Clamp(current, 0f, 1f);
                    session.LastApplied = current;
                    session.Applied = current;
                    if (session.Record != null && Math.Abs(session.Record.Own - session.Own) > Epsilon)
                    {
                        session.Record.Own = session.Own;
                        journalChanged = true;
                    }
                }
                else if (session.Record == null)
                {
                    session.Applied = current;
                }
                session.Factor = targetFactor;
                float desired = Math.Clamp(session.Own * targetFactor, 0f, 1f);
                if (target.GuestListening)
                    desired = Math.Max(desired, MinimumCapturedVolume);
                if (Math.Abs(desired - current) <= Epsilon)
                {
                    if (journalChanged)
                        save = true;
                    session.Applied = current;
                    PublishApplied(target, session);
                    continue;
                }
                EnsureRecord(session, desired, ref journalChanged);
                if (journalChanged)
                {
                    SaveJournal();
                    save = false;
                }
                if (!WriteVolume(session.Control, desired, out float readBack))
                    continue;
                Interlocked.Increment(ref _writeCount);
                session.LastApplied = readBack;
                session.Applied = readBack;
                PublishApplied(target, session);
                wrote = true;
                lock (_gate)
                {
                    target.LastWrite = now;
                    target.GlideStep++;
                }
            }
            if (save)
                SaveJournal();
            lock (_gate)
            {
                target.LastPass = now;
                target.NextWrite = now + Ticks(wrote || targetFactor != target.RequestedFactor ? WriteIntervalSeconds : PollSeconds);
            }
        }
    }

    private void RestoreTarget(Target target, ProcessSnapshot processes, List<Snapshot> snapshots)
    {
        List<SessionState> states;
        lock (_gate)
            states = _sessions.Values.Where(s => s.RootProcessId == target.ProcessId).ToList();
        foreach (var state in states)
        {
            var snapshot = snapshots.FirstOrDefault(s => s.ExactKey == state.Key);
            if (snapshot != null && (snapshot.ProcessId == target.ProcessId || IsDescendant(processes, snapshot.ProcessId, target.ProcessId)))
                RestoreSession(state, takeUserChange: true, keepRecord: !processes.Processes.Contains(snapshot.ProcessId));
            else
            {
                lock (_gate)
                    _sessions.Remove(state.Key);
            }
        }
        bool changed = false;
        foreach (var snapshot in snapshots)
        {
            if (snapshot.ProcessId != target.ProcessId && !IsDescendant(processes, snapshot.ProcessId, target.ProcessId))
                continue;
            bool attached;
            lock (_gate)
                attached = _sessions.Values.Any(s => s.Key == snapshot.ExactKey);
            if (attached)
                continue;
            JournalRecord record;
            lock (_gate)
                record = FindJournalRecord(snapshot);
            if (record == null)
                continue;
            if ((Math.Abs(snapshot.Volume - record.Own) <= Epsilon || WriteVolume(snapshot.Control, record.Own))
                && processes.Processes.Contains(snapshot.ProcessId))
            {
                lock (_gate)
                    _journal.Remove(record);
                changed = true;
            }
        }
        lock (_gate)
        {
            foreach (var state in _sessions.Values.Where(s => s.RootProcessId == target.ProcessId).ToArray())
                _sessions.Remove(state.Key);
            _appliedByPid.Remove(target.ProcessId);
        }
        if (changed)
            SaveJournal();
    }

    private bool EnsureRecord(SessionState session, float desired, ref bool changed)
    {
        if (session.Record == null)
        {
            session.Record = new JournalRecord
            {
                EndpointId = session.EndpointId,
                SessionId = session.SessionId,
                InstanceId = session.InstanceId,
                ImagePath = session.ImagePath,
                Own = session.Own,
                Applied = desired,
                Factor = session.Factor,
            };
            lock (_gate)
                _journal.Add(session.Record);
            changed = true;
            return true;
        }
        if (Math.Abs(session.Record.Own - session.Own) > Epsilon)
        {
            session.Record.Own = session.Own;
            changed = true;
        }
        session.Record.Applied = desired;
        session.Record.Factor = session.Factor;
        return false;
    }

    /// <summary>
    /// Windows lists the session of a program for a moment after it ended, and may forget what is written there.
    /// Its record stays in the journal until the program runs again.
    /// </summary>
    private void RestoreSession(SessionState session, bool takeUserChange, bool keepRecord = false)
    {
        float own = session.Own;
        bool restored = true;
        bool needsWrite = true;
        if (takeUserChange && ReadCurrent(session, out float current, out _))
        {
            if (Math.Abs(current - session.LastApplied) > Epsilon)
            {
                own = Math.Clamp(current, 0f, 1f);
            }
            needsWrite = Math.Abs(current - own) > Epsilon;
        }
        if (needsWrite)
            restored = WriteVolume(session.Control, own);
        lock (_gate)
        {
            if (session.Record != null && restored)
            {
                if (keepRecord)
                    session.Record.Own = own;
                else
                    _journal.Remove(session.Record);
                session.Record = null;
            }
            _sessions.Remove(session.Key);
        }
        SaveJournal();
    }

    private void PublishApplied(Target target, SessionState state)
    {
        lock (_gate)
        {
            if (state.ProcessId == target.ProcessId || !_appliedByPid.ContainsKey(target.ProcessId))
                _appliedByPid[target.ProcessId] = state.Applied;
        }
    }

    // ---- journal -------------------------------------------------------------

    private void LoadJournal()
    {
        if (_journalPath.Length == 0 || !File.Exists(_journalPath))
            return;
        try
        {
            string text = File.ReadAllText(_journalPath, Encoding.UTF8);
            var file = JsonSerializer.Deserialize<JournalFile>(text, JsonOptions());
            if (file == null || file.Version != 1 || file.Sessions == null)
                throw new JsonException("unknown journal format");
            foreach (var record in file.Sessions)
            {
                if (record == null || string.IsNullOrEmpty(record.SessionId) || string.IsNullOrEmpty(record.EndpointId)
                    || !float.IsFinite(record.Own) || !float.IsFinite(record.Applied) || !float.IsFinite(record.Factor))
                    throw new JsonException("incomplete journal record");
                record.Own = Math.Clamp(record.Own, 0f, 1f);
                record.Applied = Math.Clamp(record.Applied, 0f, 1f);
                record.Factor = Math.Clamp(record.Factor, 0f, 1f);
                _journal.Add(record);
            }
        }
        catch (Exception e) when (e is JsonException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            _journal.Clear();
            _journalBroken = true;
            WarnOnce($"Game sound: cannot read the volume journal, Windows volumes are left alone: {e.Message}");
        }
    }

    private void SaveJournal()
    {
        if (_journalBroken || _journalPath.Length == 0)
            return;
        JournalFile file;
        lock (_gate)
            file = new JournalFile { Version = 1, Sessions = _journal.ToList() };
        try
        {
            string folder = Path.GetDirectoryName(_journalPath);
            if (!string.IsNullOrEmpty(folder))
                Directory.CreateDirectory(folder);
            string json = JsonSerializer.Serialize(file, JsonOptions());
            string temporary = _journalPath + ".tmp";
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    {
                        writer.Write(json);
                        writer.Flush();
                        stream.Flush(true);
                    }
                    File.Move(temporary, _journalPath, overwrite: true);
                    break;
                }
                catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && attempt < 20)
                {
                    Thread.Sleep(5);
                }
            }
        }
        catch (Exception e)
        {
            WarnOnce($"Game sound: cannot write the volume journal: {e.Message}");
        }
    }

    private JournalRecord FindJournalRecord(Snapshot snapshot)
    {
        lock (_gate)
        {
            if (_journal.Count == 0)
                return null;
            var referenced = new HashSet<JournalRecord>(
                _sessions.Values.Where(s => s.Record != null).Select(s => s.Record));
            var record = _journal.FirstOrDefault(r => !referenced.Contains(r) &&
                string.Equals(r.EndpointId, snapshot.EndpointId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.SessionId, snapshot.SessionId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(r.InstanceId, snapshot.InstanceId, StringComparison.OrdinalIgnoreCase));
            if (record == null)
            {
                var baseMatches = _journal.Where(r => !referenced.Contains(r) &&
                    string.Equals(r.EndpointId, snapshot.EndpointId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(r.SessionId, snapshot.SessionId, StringComparison.OrdinalIgnoreCase)).ToList();
                if (baseMatches.Count == 1)
                    record = baseMatches[0];
            }
            return record;
        }
    }

    private void WarnOnce(string message)
    {
        if (_journalWarningShown)
            return;
        _journalWarningShown = true;
        try { _warning?.Invoke(message); }
        catch (Exception) { }
    }

    private static JsonSerializerOptions JsonOptions() => new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    // ---- core audio ----------------------------------------------------------

    private List<Snapshot> EnumerateSessions(ProcessSnapshot processes)
    {
        var result = new List<Snapshot>();
        try
        {
            _enumerator ??= CreateEnumerator();
            if (_enumerator == null)
                return result;
            int hr = _enumerator.EnumAudioEndpoints(ERender, DeviceStateActive, out IMMDeviceCollection collection);
            if (hr < 0 || collection == null)
                return result;
            try
            {
                hr = collection.GetCount(out uint count);
                if (hr < 0)
                    return result;
                for (uint deviceIndex = 0; deviceIndex < count; deviceIndex++)
                {
                    if (_interruptPoll)
                    {
                        _abortedPoll = true;
                        return result;
                    }
                    hr = collection.Item(deviceIndex, out IMMDevice device);
                    if (hr < 0 || device == null)
                        continue;
                    try
                    {
                        EnumDeviceSessions(device, processes, result);
                    }
                    finally { }
                }
            }
            finally { }
        }
        catch (Exception e)
        {
            WarnOnceOnce("Game sound: cannot read audio sessions: " + e.Message);
        }
        return result;
    }

    private void EnumDeviceSessions(IMMDevice device, ProcessSnapshot processes, List<Snapshot> result)
    {
        string endpointId = DeviceId(device);
        Guid managerIid = IidAudioSessionManager2;
        int hr = device.Activate(ref managerIid, ClsctxAll, IntPtr.Zero, out IntPtr raw);
        if (hr < 0 || raw == IntPtr.Zero)
            return;
        object obj = null;
        try
        {
            obj = Marshal.GetTypedObjectForIUnknown(raw, typeof(IAudioSessionManager2));
            var manager = (IAudioSessionManager2)obj;
            hr = manager.GetSessionEnumerator(out IAudioSessionEnumerator sessions);
            if (hr < 0 || sessions == null)
                return;
            try
            {
                hr = sessions.GetCount(out int count);
                if (hr < 0)
                    return;
                for (int i = 0; i < count; i++)
                {
                    if (_interruptPoll)
                    {
                        _abortedPoll = true;
                        return;
                    }
                    if (sessions.GetSession(i, out IAudioSessionControl control) < 0 || control == null)
                        continue;
                    try
                    {
                        var snapshot = ReadSession(control, endpointId, processes);
                        if (snapshot != null)
                            result.Add(snapshot);
                    }
                    catch (InvalidCastException) { }
                    catch (COMException) { }
                }
            }
            finally
            {
                // RCWs are shared by identity with other enumerations in the process, so their
                // COM references are left to the finalizer instead of being released here.
            }
        }
        catch (Exception e)
        {
            WarnOnceOnce($"Game sound: cannot read sessions on {endpointId}: {e.Message}");
        }
        finally
        {
            Marshal.Release(raw);
        }
    }

    private Snapshot ReadSession(IAudioSessionControl control, string endpointId, ProcessSnapshot processes)
    {
        var control2 = (IAudioSessionControl2)control;
        int hr = control2.GetProcessId(out uint pid);
        if (hr == NoSingleProcess)
        {
            WarnOnceOnce("Game sound: a session is shared by several programs, leaving it alone");
            return null;
        }
        if (hr < 0 || pid == 0)
            return null;
        if (control2.IsSystemSoundsSession() == 0)
            return null;
        var volume = (ISimpleAudioVolume)control;
        string sessionId = CoString(control2.GetSessionIdentifier);
        string instanceId = CoString(control2.GetSessionInstanceIdentifier);
        if (sessionId.Length == 0)
            return null;
        if (instanceId.Length == 0)
            instanceId = $"{pid}";
        if (volume.GetMasterVolume(out float current) < 0)
            return null;
        volume.GetMute(out int mute);
        string image = PathFromSessionId(sessionId);
        if (image.Length == 0)
            image = processes.PathOf((int)pid);
        return new Snapshot
        {
            EndpointId = endpointId,
            SessionId = sessionId,
            InstanceId = instanceId,
            ImagePath = image,
            ProcessId = (int)pid,
            Control = volume,
            Volume = Math.Clamp(current, 0f, 1f),
            Muted = mute != 0,
        };
    }

    private IMMDeviceEnumerator CreateEnumerator()
    {
        Guid clsid = ClsidMMDeviceEnumerator;
        Guid iid = IidMMDeviceEnumerator;
        int hr = CoCreateInstance(ref clsid, IntPtr.Zero, ClsctxAll, ref iid, out IntPtr raw);
        if (hr < 0 || raw == IntPtr.Zero)
            return null;
        try
        {
            return (IMMDeviceEnumerator)Marshal.GetTypedObjectForIUnknown(raw, typeof(IMMDeviceEnumerator));
        }
        finally
        {
            Marshal.Release(raw);
        }
    }

    private static string DeviceId(IMMDevice device)
    {
        int hr = device.GetId(out IntPtr pointer);
        if (hr < 0 || pointer == IntPtr.Zero)
            return "";
        try { return Marshal.PtrToStringUni(pointer) ?? ""; }
        finally { Marshal.FreeCoTaskMem(pointer); }
    }

    private delegate int StringGetter(out IntPtr value);

    private static string CoString(StringGetter getter)
    {
        int hr = getter(out IntPtr pointer);
        if (hr < 0 || pointer == IntPtr.Zero)
            return "";
        try { return Marshal.PtrToStringUni(pointer) ?? ""; }
        finally { Marshal.FreeCoTaskMem(pointer); }
    }

    private static string PathFromSessionId(string id)
    {
        int separator = id.IndexOf('|');
        if (separator < 0)
            return "";
        int end = id.IndexOf("%b", separator, StringComparison.OrdinalIgnoreCase);
        return end > separator ? id[(separator + 1)..end] : id[(separator + 1)..];
    }

    private bool ReadCurrent(SessionState session, out float volume, out bool muted)
    {
        volume = 0;
        muted = false;
        try
        {
            if (session.Control.GetMasterVolume(out volume) < 0)
                return false;
            session.Control.GetMute(out int mute);
            muted = mute != 0;
            volume = Math.Clamp(volume, 0f, 1f);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool WriteVolume(ISimpleAudioVolume control, float volume, out float readBack)
    {
        readBack = 0;
        try
        {
            int hr = control.SetMasterVolume(Math.Clamp(volume, 0f, 1f), IntPtr.Zero);
            if (hr < 0)
                return false;
            hr = control.GetMasterVolume(out readBack);
            if (hr < 0)
                readBack = volume;
            readBack = Math.Clamp(readBack, 0f, 1f);
            return true;
        }
        catch (Exception)
        {
            readBack = 0;
            return false;
        }
    }

    private static bool WriteVolume(ISimpleAudioVolume control, float volume) =>
        WriteVolume(control, volume, out _);

    private static long Ticks(double seconds) => (long)(seconds * Stopwatch.Frequency);

    private static string KeyOf(string endpoint, string session, string instance) =>
        endpoint + "|" + session + "|" + instance;

    private static string StableKeyOf(string endpoint, string session) =>
        endpoint + "|" + session;

    private bool _nonJournalWarningShown;

    private void WarnOnceOnce(string message)
    {
        if (_nonJournalWarningShown)
            return;
        _nonJournalWarningShown = true;
        try { _warning?.Invoke(message); }
        catch (Exception) { }
    }

    // ---- process tree --------------------------------------------------------

    private sealed class ProcessSnapshot
    {
        public Dictionary<int, int> Parents = new();
        public Dictionary<int, string> Paths = new();
        public HashSet<int> Processes = new();

        public string PathOf(int pid)
        {
            if (Paths.TryGetValue(pid, out string path))
                return path;
            path = ProcessPath(pid);
            Paths[pid] = path;
            return path;
        }
    }

    private static ProcessSnapshot ReadProcessTree()
    {
        var result = new ProcessSnapshot();
        IntPtr snapshot = CreateToolhelp32Snapshot(0x00000002, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
            return result;
        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    int pid = (int)entry.th32ProcessID;
                    result.Processes.Add(pid);
                    result.Parents[pid] = (int)entry.th32ParentProcessID;
                } while (Process32NextW(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return result;
    }

    private static string ProcessPath(int pid)
    {
        IntPtr process = OpenProcess(0x1000, false, (uint)pid);
        if (process == IntPtr.Zero)
            return "";
        try
        {
            var buffer = new StringBuilder(1024);
            uint size = (uint)buffer.Capacity;
            return QueryFullProcessImageNameW(process, 0, buffer, ref size) ? buffer.ToString() : "";
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static bool IsDescendant(ProcessSnapshot snapshot, int pid, int root)
    {
        if (pid == root)
            return true;
        int current = pid;
        for (int depth = 0; depth < 64 && snapshot.Parents.TryGetValue(current, out int parent) && parent != 0; depth++)
        {
            if (parent == root)
                return true;
            if (parent == current)
                break;
            current = parent;
        }
        return false;
    }

    // ---- P/Invoke and COM declarations --------------------------------------

    [DllImport("ole32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int CoInitializeEx(IntPtr reserved, uint concurrencyModel);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", PreserveSig = true)]
    private static extern int CoCreateInstance(ref Guid classId, IntPtr outer, uint context, ref Guid interfaceId, out IntPtr instance);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32 entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint processId);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid interfaceId, uint context, IntPtr activationParams, out IntPtr instance);
        [PreserveSig] int OpenPropertyStore(uint access, out IntPtr properties);
        [PreserveSig] int GetId(out IntPtr id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, uint flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, uint flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        [PreserveSig] int RegisterSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterSessionNotification(IntPtr notification);
        [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr notification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr notification);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid grouping);
        [PreserveSig] int SetGroupingParam(IntPtr grouping, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notification);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid grouping);
        [PreserveSig] int SetGroupingParam(IntPtr grouping, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notification);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint processId);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(int optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, IntPtr context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute(int mute, IntPtr context);
        [PreserveSig] int GetMute(out int mute);
    }
}
