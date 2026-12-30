using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;

#pragma warning disable CA1416

namespace Xrcade.Sound;

public readonly record struct RoomPose(Vector3 Position, Vector3 Forward, Vector3 Up);

public readonly record struct RoomFallback(string Cabinet, string Reason);

/// <summary>
/// Godot-free Room mode controller. It owns the room sound engine slot per cabinet, attaches the
/// sound hook, decides when the game can be silenced, and falls back to GameVolume per cabinet.
/// </summary>
public sealed class RoomGameSoundCore : IDisposable
{
    public const string ReasonRestart = "simple sound until the game is started again";
    public const string ReasonHook = "simple sound, the sound hook could not load";
    public const string ReasonNoStream = "simple sound, no running sound stream";
    public const string ReasonNoDevice = "simple sound, no playback device";
    public const string ReasonNoSlot = "simple sound, no free room slot";

    private const float FrontPlane = 0.55f;
    private const float SpeakerHeight = 1.2f;
    private const double HookReadyTimeoutMs = 8000.0;
    private const double StreamWaitMs = 10000.0;
    private const double FrameFreshMs = 250.0;
    private const double EngineRetryMs = 2000.0;
    private const double ProblemCheckMs = 250.0;
    private const double ChildScanMs = 500.0;
    private const int MaxPids = 32;

    private sealed class Entry
    {
        public string Cabinet;
        public int Slot = -1;
        public int RootPid;
        public readonly object Gate = new();
        public readonly HashSet<int> Attached = new();
        public readonly HashSet<int> Pending = new();
        public SoundHookService Hooks;
        public bool HookFailed;
        public bool ScanPending;
        public long AttachStartedMs;
        public long HookReadyAtMs = -1;
        public long NextChildScanMs;
        public int SourcePid;
        public int SilencedPid;
        public int EngineSharedPid;
        public ulong LastWritten;
        public long LastFrameMs;
        public long LastCleanMs;
        public ulong EngineConfiguredFrame;
        public bool WasSilenced;
        public bool Fallback;
        public string FallbackReason = "";
        public float FallbackLevel;
        public float OutputScale;
        public float Reach;
        public float CabinetWidth;
        public float SpeakerWidth;
        public float Reverb;
        public float Bass;
        public float DelayMs;
        public float AppliedReach = -1f;
        public float AppliedDelay = -1f;
        public Vector3 AppliedLeft;
        public Vector3 AppliedRight;
        public Vector3 AppliedDirection;
        public bool SpeakersApplied;
        public RoomPreset Preset;
        public RoomPose Listener;
        public RoomPose CabinetPose;
        public bool HasCleanStream;
        public bool HasRunningStream;
        public bool HasGuessedStream;
    }

    private readonly GameVolume _volume;
    private readonly string _hookDll;
    private readonly string _roomDll;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly bool[] _slots = new bool[RoomSoundLayout.MaxGames];
    private readonly object _engineGate = new();
    private RoomFallback[] _notices = Array.Empty<RoomFallback>();
    private RoomSound _sound;
    private Thread _startThread;
    private bool _starting;
    private bool _engineReady;
    private bool _engineRequested;
    private bool _disposed;
    private bool _noticesDirty;
    private long _noticeVersion;
    private long _nextStartAttemptMs;
    private long _nextProblemCheckMs;
    private string _activeSelector = "\0";
    private string _engineError = "";
    private string _engineProblem = "";
    private ulong _framesRendered;
    private ulong _engineGeneration;
    private ulong _appliedEngineGeneration;
    private uint _playingGames;
    private bool _engineRunning;
    private bool _roomApplied;
    private float _appliedMaster = float.NaN;
    private RoomPreset _lastPreset;
    private float _lastReverb = float.NaN;
    private float _lastBass = float.NaN;
    private long _lastNowMs;

    public RoomGameSoundCore(GameVolume volume, string hookDllPath = null, string roomDllPath = null)
    {
        _volume = volume ?? throw new ArgumentNullException(nameof(volume));
        _hookDll = string.IsNullOrWhiteSpace(hookDllPath)
            ? SoundHookService.ResolveDll()
            : Path.GetFullPath(hookDllPath);
        _roomDll = string.IsNullOrWhiteSpace(roomDllPath)
            ? RoomSound.ResolveDllPath()
            : Path.GetFullPath(roomDllPath);
    }

    public long NoticeVersion => _noticeVersion;
    public IReadOnlyList<RoomFallback> Notices => _notices;

    public bool TryGetShareSource(string cabinet, out int processId)
    {
        if (!string.IsNullOrEmpty(cabinet) && _entries.TryGetValue(cabinet, out Entry entry)
                && entry.WasSilenced && entry.SilencedPid > 0 && !entry.Fallback)
        {
            processId = entry.SilencedPid;
            return true;
        }
        processId = 0;
        return false;
    }

    public bool IsFallback(string cabinet)
    {
        return !string.IsNullOrEmpty(cabinet) && _entries.TryGetValue(cabinet, out Entry entry)
            && entry.Fallback;
    }

    public string FallbackReasonOf(string cabinet)
    {
        return !string.IsNullOrEmpty(cabinet) && _entries.TryGetValue(cabinet, out Entry entry)
            ? entry.FallbackReason : "";
    }

    public bool IsEnginePlaying(string cabinet)
    {
        if (string.IsNullOrEmpty(cabinet) || !_entries.TryGetValue(cabinet, out Entry entry)
                || entry.Slot < 0 || entry.Fallback)
            return false;
        lock (_engineGate)
        {
            return !_starting && _engineReady && _sound != null && _engineRunning
                && _engineProblem.Length == 0
                && ( _playingGames & (1u << entry.Slot)) != 0;
        }
    }

    public bool IsRoomSilenced(string cabinet)
    {
        return !string.IsNullOrEmpty(cabinet) && _entries.TryGetValue(cabinet, out Entry entry)
            && entry.WasSilenced;
    }

    public void Update(
        string cabinet, int processId,
        float fallbackLevel, float outputScale, float reachMeters,
        RoomPose listener, RoomPose cabinetPose, float cabinetWidth,
        RoomPreset preset, float reverbPercent, float bassDb, float speakerWidthPercent, float delayMs,
        string deviceSelector)
    {
        if (_disposed || string.IsNullOrEmpty(cabinet) || processId <= 0)
            return;
        long now = Environment.TickCount64;
        _lastNowMs = now;

        if (!_entries.TryGetValue(cabinet, out Entry entry))
        {
            entry = new Entry { Cabinet = cabinet };
            entry.Slot = AllocateSlot();
            _entries[cabinet] = entry;
            entry.RootPid = processId;
            entry.AttachStartedMs = now;
            if (entry.Slot < 0)
            {
                SetFallback(entry, ReasonNoSlot);
                entry.FallbackLevel = fallbackLevel;
            }
        }
        else if (entry.RootPid != processId)
        {
            ResetEntry(entry, processId, now);
            entry.FallbackLevel = fallbackLevel;
        }

        entry.FallbackLevel = fallbackLevel;
        entry.OutputScale = Clamp01(outputScale);
        entry.Reach = Math.Clamp(float.IsFinite(reachMeters) ? reachMeters : 6f, 1.5f, 20f);
        entry.Listener = listener;
        entry.CabinetPose = cabinetPose;
        entry.CabinetWidth = Math.Max(0.05f, float.IsFinite(cabinetWidth) ? cabinetWidth : 1f);
        entry.Preset = preset;
        entry.Reverb = Math.Clamp(float.IsFinite(reverbPercent) ? reverbPercent : 50f, 0f, 100f);
        entry.Bass = Math.Clamp(float.IsFinite(bassDb) ? bassDb : 0f, -6f, 6f);
        entry.SpeakerWidth = Math.Clamp(float.IsFinite(speakerWidthPercent) ? speakerWidthPercent : 100f, 0f, 100f);
        entry.DelayMs = Math.Clamp(float.IsFinite(delayMs) ? delayMs : 0f, 0f, 150f);

        if (!File.Exists(_roomDll) || !File.Exists(_hookDll))
        {
            SetFallback(entry, File.Exists(_hookDll) ? ReasonNoDevice : ReasonHook);
            ApplyFallbackEntry(entry);
            FinishNotices();
            return;
        }

        EnsureEngine(deviceSelector ?? "", now);

        bool engineStarting;
        bool engineReady;
        string engineError;
        lock (_engineGate)
        {
            engineStarting = _starting;
            engineReady = _engineReady && !_starting && _sound != null;
            engineError = _engineError;
        }

        bool engineGenerationChanged = false;
        if (engineReady)
        {
            lock (_engineGate)
            {
                if (_appliedEngineGeneration != _engineGeneration)
                {
                    _appliedEngineGeneration = _engineGeneration;
                    engineGenerationChanged = true;
                    _nextProblemCheckMs = 0;
                }
            }
        }
        if (engineGenerationChanged)
        {
            for (int slot = 0; slot < _slots.Length; slot++)
                SetSharedMemory(slot, 0);
            _appliedMaster = float.NaN;
            _roomApplied = false;
            foreach (Entry current in _entries.Values)
            {
                current.EngineSharedPid = 0;
                current.EngineConfiguredFrame = 0;
                current.AppliedReach = -1f;
                current.AppliedDelay = -1f;
                current.SpeakersApplied = false;
            }
        }
        if (engineReady)
        {
            RefreshStatus(now);
            SetListener(listener);
            if (_appliedMaster != entry.OutputScale)
            {
                if (SetMasterVolume(entry.OutputScale))
                    _appliedMaster = entry.OutputScale;
            }
            ApplyRoom(entry);
        }
        if (entry.Slot < 0)
            entry.Slot = AllocateSlot();
        UpdateHooks(entry, now);
        EvaluateStreams(entry, now);
        bool engineBroken = engineReady ? EngineProblemNow() : !engineStarting && engineError.Length > 0;
        string reason = FallbackReason(entry, now, engineBroken);
        if (reason.Length > 0)
            SetFallback(entry, reason);
        else
            ClearFallback(entry);
        // Until the engine can play the game, its distance is heard through its volume in Windows.
        if (reason.Length == 0 && entry.HasCleanStream)
            _volume.SetRoomServed(entry.Cabinet, true);
        else
            ApplyFallbackEntry(entry);

        ApplyEngine(entry, now, engineReady);
        FinishNotices();
    }

    public void Release(string cabinet)
    {
        if (string.IsNullOrEmpty(cabinet) || !_entries.Remove(cabinet, out Entry entry))
            return;
        if (entry.Fallback)
            _noticesDirty = true;
        if (entry.WasSilenced)
            StopSilence(entry);
        UnsilenceAll(entry);
        if (entry.Slot >= 0)
        {
            if (EngineCanWrite())
                SetSharedMemory(entry.Slot, 0);
            _slots[entry.Slot] = false;
        }
        _volume.SetRoomServed(cabinet, false);
        _volume.Release(cabinet);
        SoundHookService hooks = entry.Hooks;
        entry.Hooks = null;
        if (hooks != null)
            QueueDispose(hooks);
        FinishNotices();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        bool hadNotice = _notices.Length > 0;
        foreach (Entry entry in _entries.Values)
        {
            if (entry.WasSilenced)
                StopSilence(entry);
            UnsilenceAll(entry);
            _volume.SetRoomServed(entry.Cabinet, false);
            _volume.Release(entry.Cabinet);
            SoundHookService hooks = entry.Hooks;
            entry.Hooks = null;
            if (hooks != null)
                QueueDispose(hooks);
        }
        _entries.Clear();
        Array.Clear(_slots, 0, _slots.Length);
        if (hadNotice)
        {
            _notices = Array.Empty<RoomFallback>();
            _noticeVersion++;
        }
        bool threadAlive;
        RoomSound sound = null;
        lock (_engineGate)
        {
            _engineReady = false;
            threadAlive = _startThread != null && _startThread.IsAlive;
            if (!threadAlive)
            {
                sound = _sound;
                _sound = null;
            }
        }
        if (sound != null)
            ThreadPool.QueueUserWorkItem(_ => sound.Dispose());
        GC.SuppressFinalize(this);
    }

    private int AllocateSlot()
    {
        for (int slot = 0; slot < _slots.Length; slot++)
        {
            if (_slots[slot]) continue;
            _slots[slot] = true;
            return slot;
        }
        return -1;
    }

    private void ResetEntry(Entry entry, int processId, long now)
    {
        if (entry.WasSilenced)
            StopSilence(entry);
        UnsilenceAll(entry);
        SoundHookService old = entry.Hooks;
        entry.Hooks = null;
        if (old != null)
            QueueDispose(old);
        if (entry.Slot >= 0 && EngineCanWrite())
            SetSharedMemory(entry.Slot, 0);
        _volume.SetRoomServed(entry.Cabinet, false);
        _volume.Release(entry.Cabinet);
        entry.RootPid = processId;
        entry.SourcePid = 0;
        entry.SilencedPid = 0;
        entry.EngineSharedPid = 0;
        entry.LastWritten = 0;
        entry.LastFrameMs = 0;
        entry.LastCleanMs = 0;
        entry.EngineConfiguredFrame = _framesRendered;
        entry.WasSilenced = false;
        bool hadFallback = entry.Fallback;
        entry.Fallback = false;
        entry.FallbackReason = "";
        if (hadFallback)
            _noticesDirty = true;
        entry.AttachStartedMs = now;
        entry.HookReadyAtMs = -1;
        entry.NextChildScanMs = 0;
        entry.HookFailed = false;
        entry.ScanPending = false;
        entry.HasCleanStream = false;
        entry.HasRunningStream = false;
        entry.HasGuessedStream = false;
        lock (entry.Gate)
        {
            entry.Attached.Clear();
            entry.Pending.Clear();
        }
        if (entry.Slot < 0)
        {
            entry.Slot = AllocateSlot();
            if (entry.Slot < 0)
                SetFallback(entry, ReasonNoSlot);
        }
        else if (entry.Fallback && entry.FallbackReason == ReasonNoSlot)
        {
            entry.Fallback = false;
            entry.FallbackReason = "";
            _noticesDirty = true;
        }
    }

    private void UpdateHooks(Entry entry, long now)
    {
        if (entry.Hooks == null)
        {
            if (!File.Exists(_hookDll))
            {
                entry.HookFailed = true;
                return;
            }
            entry.Hooks = new SoundHookService(_hookDll);
        }
        if (entry.AttachStartedMs == 0)
            entry.AttachStartedMs = now;
        RequestAttach(entry, entry.RootPid);
        ScanChildren(entry, now);
    }

    private void RequestAttach(Entry entry, int pid)
    {
        if (pid <= 0) return;
        SoundHookService hooks = entry.Hooks;
        if (hooks == null) return;
        lock (entry.Gate)
        {
            if (entry.Attached.Contains(pid) || entry.Pending.Contains(pid))
                return;
            entry.Pending.Add(pid);
        }
        bool root = pid == entry.RootPid;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            bool ok = false;
            try { ok = hooks.Attach(pid); }
            catch (Exception) { ok = false; }
            lock (entry.Gate)
            {
                entry.Pending.Remove(pid);
                if (ok)
                    entry.Attached.Add(pid);
                else if (root)
                    entry.HookFailed = true;
            }
        });
    }

    private void ScanChildren(Entry entry, long now)
    {
        if (entry.ScanPending || now < entry.NextChildScanMs)
            return;
        lock (entry.Gate)
        {
            if (entry.ScanPending) return;
            entry.ScanPending = true;
            entry.NextChildScanMs = now + (long)ChildScanMs;
        }
        int root = entry.RootPid;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            int[] children = ProcessTree.ChildrenOf(root);
            foreach (int pid in children)
                RequestAttach(entry, pid);
            lock (entry.Gate)
                entry.ScanPending = false;
        });
    }

    private void EvaluateStreams(Entry entry, long now)
    {
        entry.HasCleanStream = false;
        entry.HasRunningStream = false;
        entry.HasGuessedStream = false;
        int cleanPid = 0;
        ulong cleanWritten = 0;
        int anyPid = 0;
        bool anyGuessed = false;
        SoundHookService hooks = entry.Hooks;
        if (hooks == null)
            return;

        Span<int> pids = stackalloc int[MaxPids];
        int pidCount = hooks.CopyProcessIds(pids);
        Span<SoundStreamInfo> streams = stackalloc SoundStreamInfo[SoundBlock.MaxStreams];
        for (int i = 0; i < pidCount; i++)
        {
            int pid = pids[i];
            if (hooks.IsConnected(pid) && entry.HookReadyAtMs < 0)
                entry.HookReadyAtMs = now;
            int count = hooks.ReadStreams(pid, streams);
            for (int s = 0; s < count; s++)
            {
                SoundStreamInfo stream = streams[s];
                bool running = stream.IsRunning && stream.Serial != 0
                    && stream.Rate >= 8000 && stream.Rate <= 384000
                    && stream.Channels >= 1 && stream.Channels <= 8;
                if (!running) continue;
                entry.HasRunningStream = true;
                anyPid = pid;
                ulong written = stream.Written;
                if (stream.Guessed)
                {
                    entry.HasGuessedStream = true;
                    anyGuessed = true;
                }
                else if (written > 0 && (cleanPid == 0 || written > cleanWritten))
                {
                    cleanPid = pid;
                    cleanWritten = written;
                    entry.HasCleanStream = true;
                }
            }
        }

        if (cleanPid > 0)
        {
            entry.LastCleanMs = now;
            if (entry.SourcePid != cleanPid)
            {
                if (entry.WasSilenced)
                    StopSilence(entry);
                entry.SourcePid = cleanPid;
                entry.LastWritten = 0;
                entry.LastFrameMs = now;
            }
            if (cleanWritten != entry.LastWritten)
            {
                entry.LastWritten = cleanWritten;
                entry.LastFrameMs = now;
            }
        }
        else
        {
            if (entry.WasSilenced)
                StopSilence(entry);
            if (entry.SourcePid != 0)
            {
                entry.SourcePid = 0;
                entry.LastWritten = 0;
            }
            if (anyGuessed && anyPid > 0)
                entry.SourcePid = 0;
        }
    }

    private static bool HookFailed(Entry entry)
    {
        if (entry.HookFailed) return true;
        SoundHookService hooks = entry.Hooks;
        if (hooks == null) return true;
        bool connected = false;
        Span<int> pids = stackalloc int[MaxPids];
        int count = hooks.CopyProcessIds(pids);
        for (int i = 0; i < count; i++)
        {
            if (hooks.IsConnected(pids[i]))
            {
                connected = true;
                break;
            }
        }
        if (connected) return false;
        return hooks.ProblemOf(entry.RootPid).Length > 0;
    }

    /// <summary>Asked anew every time: a game may start its sound late, a device may come back.</summary>
    private static string FallbackReason(Entry entry, long now, bool engineBroken)
    {
        if (entry.Slot < 0)
            return ReasonNoSlot;
        if (engineBroken)
            return ReasonNoDevice;
        if (entry.HasCleanStream)
            return "";
        if (entry.HasGuessedStream)
            return ReasonRestart;
        if (HookFailed(entry))
            return ReasonHook;
        if (entry.HookReadyAtMs < 0)
            return now - entry.AttachStartedMs >= HookReadyTimeoutMs ? ReasonHook : "";
        return now - Math.Max(entry.HookReadyAtMs, entry.LastCleanMs) >= StreamWaitMs ? ReasonNoStream : "";
    }

    private void ClearFallback(Entry entry)
    {
        if (!entry.Fallback)
            return;
        entry.Fallback = false;
        entry.FallbackReason = "";
        _noticesDirty = true;
    }

    private void SetFallback(Entry entry, string reason)
    {
        if (entry.Fallback && entry.FallbackReason == reason)
            return;
        entry.Fallback = true;
        entry.FallbackReason = reason;
        _noticesDirty = true;
    }

    private void ApplyFallbackEntry(Entry entry)
    {
        if (entry.WasSilenced)
            StopSilence(entry);
        if (entry.EngineSharedPid != 0)
        {
            if (EngineCanWrite())
                SetSharedMemory(entry.Slot, 0);
            entry.EngineSharedPid = 0;
        }
        _volume.SetRoomServed(entry.Cabinet, false);
        if (entry.RootPid > 0)
            _volume.SetTarget(entry.Cabinet, entry.RootPid, entry.FallbackLevel);
    }

    private void ApplyEngine(Entry entry, long now, bool engineReady)
    {
        if (entry.Slot < 0 || entry.Fallback || !engineReady)
            return;
        if (!entry.HasCleanStream || entry.SourcePid <= 0)
            return;

        if (entry.EngineSharedPid != entry.SourcePid)
        {
            if (entry.EngineSharedPid != 0)
            {
                if (EngineCanWrite())
                    SetSharedMemory(entry.Slot, 0);
                entry.EngineSharedPid = 0;
                entry.EngineConfiguredFrame = _framesRendered;
                return;
            }
            if (!SetSharedMemory(entry.Slot, (uint)entry.SourcePid))
                return;
            entry.EngineSharedPid = entry.SourcePid;
            entry.EngineConfiguredFrame = _framesRendered;
        }

        if (entry.AppliedReach != entry.Reach)
        {
            if (SetReach(entry.Slot, entry.Reach))
                entry.AppliedReach = entry.Reach;
        }
        if (entry.AppliedDelay != entry.DelayMs)
        {
            if (SetDelay(entry.Slot, entry.DelayMs))
                entry.AppliedDelay = entry.DelayMs;
        }
        SetGameVolume(entry.Slot, 1f);
        SetSpeakers(entry);

        bool running = _engineRunning;
        bool problem = _engineProblem.Length > 0;
        if (_framesRendered < entry.EngineConfiguredFrame)
            entry.EngineConfiguredFrame = _framesRendered;
        bool playing = running && !problem
            && entry.EngineSharedPid == entry.SourcePid
            && (_playingGames & (1u << entry.Slot)) != 0
            && _framesRendered > entry.EngineConfiguredFrame;
        bool fresh = entry.LastWritten > 0 && now - entry.LastFrameMs <= (long)FrameFreshMs;
        if (playing && fresh)
        {
            if (!entry.WasSilenced)
            {
                if (Silence(entry, entry.SourcePid, true))
                {
                    entry.WasSilenced = true;
                    entry.SilencedPid = entry.SourcePid;
                }
            }
        }
        else if (entry.WasSilenced)
        {
            StopSilence(entry);
        }
    }

    private void ApplyRoom(Entry entry)
    {
        if (_roomApplied && _lastPreset == entry.Preset && _lastReverb == entry.Reverb
                && _lastBass == entry.Bass)
            return;
        RoomParameters room = RoomEffects.For(entry.Preset, entry.Reverb, entry.Bass);
        if (!SetRoom(room))
            return;
        _roomApplied = true;
        _lastPreset = entry.Preset;
        _lastReverb = entry.Reverb;
        _lastBass = entry.Bass;
    }

    private void StopSilence(Entry entry)
    {
        int pid = entry.SilencedPid != 0 ? entry.SilencedPid : entry.SourcePid;
        if (pid > 0)
            Silence(entry, pid, false);
        entry.WasSilenced = false;
        entry.SilencedPid = 0;
    }

    private void UnsilenceAll(Entry entry)
    {
        SoundHookService hooks = entry.Hooks;
        if (hooks == null) return;
        Span<int> pids = stackalloc int[MaxPids];
        int count = hooks.CopyProcessIds(pids);
        for (int i = 0; i < count; i++)
        {
            bool attached;
            lock (entry.Gate)
                attached = entry.Attached.Contains(pids[i]);
            if (attached)
                hooks.Silence(pids[i], false);
        }
    }

    private static bool Silence(Entry entry, int pid, bool on)
    {
        SoundHookService hooks = entry.Hooks;
        return hooks != null && hooks.Silence(pid, on);
    }

    private void FinishNotices()
    {
        if (!_noticesDirty)
            return;
        _noticesDirty = false;
        var list = new List<RoomFallback>();
        foreach (Entry entry in _entries.Values)
        {
            if (entry.Fallback)
                list.Add(new RoomFallback(entry.Cabinet, entry.FallbackReason));
        }
        list.Sort(static (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Cabinet, b.Cabinet));
        _notices = list.Count == 0 ? Array.Empty<RoomFallback>() : list.ToArray();
        _noticeVersion++;
    }

    private void QueueDispose(SoundHookService hooks)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try { hooks.Dispose(); }
            catch (Exception) { }
        });
    }

    private void EnsureEngine(string selector, long now)
    {
        if (!File.Exists(_roomDll))
        {
            lock (_engineGate)
                _engineError = "xrcade_room_sound.dll not found";
            return;
        }
        lock (_engineGate)
        {
            if (_disposed || _starting) return;
            bool changed = !_engineRequested || selector != _activeSelector;
            bool retry = _engineError.Length > 0 && now >= _nextStartAttemptMs;
            if (!changed && !retry) return;
            _starting = true;
            _engineRequested = true;
            _engineReady = false;
            _engineError = "";
            _engineProblem = "";
            _activeSelector = selector;
            _startThread = new Thread(() => EngineStartWorker(selector))
            {
                IsBackground = true,
                Name = "XRCade room sound engine",
            };
            _startThread.Start();
        }
    }

    private void EngineStartWorker(string selector)
    {
        string error = "";
        RoomSound sound;
        lock (_engineGate)
        {
            if (_sound == null)
            {
                try { _sound = new RoomSound(); }
                catch (Exception e) { _engineError = e.Message; _starting = false; return; }
            }
            sound = _sound;
        }
        try
        {
            sound.Start(string.IsNullOrEmpty(selector) ? null : selector);
        }
        catch (Exception e)
        {
            error = e is RoomSoundException exception ? exception.Message : e.Message;
        }
        bool dispose = false;
        lock (_engineGate)
        {
            _starting = false;
            if (error.Length > 0)
            {
                _engineReady = false;
                _engineError = error;
                _nextStartAttemptMs = Environment.TickCount64 + (long)EngineRetryMs;
            }
            else
            {
                _engineReady = true;
                _engineError = "";
                _engineGeneration++;
                _nextStartAttemptMs = 0;
            }
            dispose = _disposed;
        }
        if (dispose)
        {
            try { sound.Dispose(); } catch (Exception) { }
        }
    }

    private bool EngineCanWrite()
    {
        lock (_engineGate)
            return !_disposed && !_starting && _engineReady && _sound != null;
    }

    private bool EngineProblemNow()
    {
        lock (_engineGate)
            return _engineProblem.Length > 0;
    }

    private RoomSoundStatus RefreshStatus(long now)
    {
        RoomSoundStatus status = default;
        lock (_engineGate)
        {
            if (_disposed || _starting || !_engineReady || _sound == null)
                return status;
            try
            {
                status = _sound.Status;
                _engineRunning = status.Running != 0;
                _framesRendered = status.FramesRendered;
                _playingGames = status.PlayingGames;
                if (now >= _nextProblemCheckMs)
                {
                    _nextProblemCheckMs = now + (long)ProblemCheckMs;
                    _engineProblem = _sound.Problem;
                }
            }
            catch (Exception e)
            {
                _engineProblem = e.Message;
            }
        }
        return status;
    }

    private bool SetListener(RoomPose pose)
    {
        lock (_engineGate)
        {
            if (_disposed || _starting || !_engineReady || _sound == null) return false;
            try
            {
                _sound.SetListener(ToRoomVec(pose.Position), ToRoomVec(pose.Forward), ToRoomVec(pose.Up));
                return true;
            }
            catch (Exception) { return false; }
        }
    }

    private bool SetSpeakers(Entry entry)
    {
        RoomPose pose = entry.CabinetPose;
        Vector3 right = Normalize(pose.Forward == Vector3.Zero ? Vector3.UnitZ : Vector3.Cross(pose.Up, pose.Forward));
        Vector3 up = Normalize(pose.Up == Vector3.Zero ? Vector3.UnitY : pose.Up);
        Vector3 front = Normalize(pose.Forward == Vector3.Zero ? Vector3.UnitZ : pose.Forward);
        float half = entry.CabinetWidth * 0.5f * (entry.SpeakerWidth / 100f);
        Vector3 center = pose.Position + up * SpeakerHeight + front * FrontPlane;
        Vector3 leftPoint = center - right * half;
        Vector3 rightPoint = center + right * half;
        if (entry.SpeakersApplied && entry.AppliedLeft == leftPoint && entry.AppliedRight == rightPoint
                && entry.AppliedDirection == front)
            return true;
        RoomVec3 left = ToRoomVec(leftPoint);
        RoomVec3 rightPos = ToRoomVec(rightPoint);
        RoomVec3 direction = ToRoomVec(front);
        lock (_engineGate)
        {
            if (_disposed || _starting || !_engineReady || _sound == null) return false;
            try
            {
                _sound.SetCabinet((uint)entry.Slot, left, rightPos, direction);
                entry.AppliedLeft = leftPoint;
                entry.AppliedRight = rightPoint;
                entry.AppliedDirection = front;
                entry.SpeakersApplied = true;
                return true;
            }
            catch (Exception) { return false; }
        }
    }

    private bool SetSharedMemory(int slot, uint pid)
    {
        if (slot < 0) return false;
        lock (_engineGate)
        {
            if (_disposed || _starting || !_engineReady || _sound == null) return false;
            try { _sound.SetSharedMemory((uint)slot, pid); return true; }
            catch (Exception) { return false; }
        }
    }

    private bool SetReach(int slot, float reach)
    {
        lock (_engineGate)
        {
            if (_disposed || _starting || !_engineReady || _sound == null) return false;
            try { _sound.SetReach((uint)slot, reach); return true; }
            catch (Exception) { return false; }
        }
    }

    private bool SetGameVolume(int slot, float volume)
    {
        lock (_engineGate)
        {
            if (_disposed || _starting || !_engineReady || _sound == null) return false;
            try { _sound.SetGameVolume((uint)slot, volume); return true; }
            catch (Exception) { return false; }
        }
    }

    private bool SetMasterVolume(float volume)
    {
        lock (_engineGate)
        {
            if (_disposed || _starting || !_engineReady || _sound == null) return false;
            try { _sound.SetMasterVolume(volume); return true; }
            catch (Exception) { return false; }
        }
    }

    private bool SetDelay(int slot, float delayMs)
    {
        lock (_engineGate)
        {
            if (_disposed || _starting || !_engineReady || _sound == null) return false;
            try { _sound.SetDelay((uint)slot, delayMs); return true; }
            catch (Exception) { return false; }
        }
    }

    private bool SetRoom(RoomParameters room)
    {
        lock (_engineGate)
        {
            if (_disposed || _starting || !_engineReady || _sound == null) return false;
            try { _sound.SetRoom(room); return true; }
            catch (Exception) { return false; }
        }
    }

    private static Vector3 Normalize(Vector3 value)
    {
        float length = value.Length();
        return length > 1.0e-6f ? value / length : Vector3.Zero;
    }

    private static float Clamp01(float value) => float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f;

    private static RoomVec3 ToRoomVec(Vector3 value) => new(value.X, value.Y, value.Z);

    private static class ProcessTree
    {
        private const uint SnapProcesses = 0x00000002;
        private static readonly IntPtr InvalidHandle = new(-1);

        public static int[] ChildrenOf(int parentPid)
        {
            if (parentPid <= 0) return Array.Empty<int>();
            IntPtr snapshot = CreateToolhelp32Snapshot(SnapProcesses, 0);
            if (snapshot == IntPtr.Zero || snapshot == InvalidHandle)
                return Array.Empty<int>();
            try
            {
                var entries = new List<int>();
                var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
                for (bool ok = Process32FirstW(snapshot, ref entry); ok; ok = Process32NextW(snapshot, ref entry))
                {
                    if (entry.ParentProcessId == parentPid && entry.ProcessId != parentPid)
                        entries.Add((int)entry.ProcessId);
                }
                return entries.ToArray();
            }
            finally
            {
                CloseHandle(snapshot);
            }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ProcessEntry
        {
            public uint Size;
            public uint Usage;
            public uint ProcessId;
            public IntPtr DefaultHeapId;
            public uint ModuleId;
            public uint Threads;
            public uint ParentProcessId;
            public int PriClassBase;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string ExeFile;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry entry);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }
}

#pragma warning restore CA1416
