using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using Xrcade.Serial;

namespace Xrcade.GameState;

/// <summary>
/// Follows one game program from a background thread: waits for it, loads the state hook DLL into it
/// and turns the signals into phases with the program's <see cref="GameProfile"/>. The hook is only
/// loaded when there is a profile, or a recording was asked for. Whatever goes wrong is logged once
/// and leaves the phase Unknown.
/// </summary>
public sealed class GameStateWatcher : IDisposable
{
    public const string DllFileName = "xrcade_state_hook.dll";

    public readonly record struct Update(GamePhase Phase, IReadOnlyDictionary<string, object> Detail);

    /// <summary>One call of a watched function: long, byte[], string or null per argument of <paramref name="Watch"/>.</summary>
    public readonly record struct Call(string Name, WatchSpec Watch, object[] Values);

    /// <summary>Calls of one watch that wait to be taken; older ones are dropped and counted as lost.</summary>
    public const int MaxQueuedCalls = 4096;

    /// <param name="ProfileFolder">Folder with &lt;program&gt;.json files.</param>
    /// <param name="DllPath">Full path of the state hook DLL.</param>
    /// <param name="RecordSignals">Write every signal to &lt;program&gt;.signals.log beside the profiles, to make a profile from.</param>
    /// <param name="Log">Called on the watcher's thread; true: a warning.</param>
    public sealed record Setup(string ProfileFolder, string DllPath, bool RecordSignals, Action<string, bool> Log);

    private const int ReadIntervalMs = 30, SearchIntervalMs = 500, MaxAttempts = 20;

    private readonly Setup _setup;
    private readonly string _exe;
    private readonly string _profilePath, _notesPath;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new();
    private Update? _pending;
    private readonly object _pendingLock = new();

    public GameStateWatcher(string program, Setup setup)
    {
        _setup = setup;
        _exe = SerialHookNames.NormalizeExe(program);
        _profilePath = Path.Combine(setup.ProfileFolder, GameProfile.FileName(_exe));
        _notesPath = Path.Combine(setup.ProfileFolder, NoteSpec.FileName(_exe));
        _thread = new Thread(Run) { IsBackground = true, Name = "XRCade game state" };
        _thread.Start();
    }

    /// <summary>The newest state, when it changed since the last call.</summary>
    public bool TryTake(out Update update)
    {
        lock (_pendingLock)
        {
            update = _pending ?? default;
            bool any = _pending != null;
            _pending = null;
            return any;
        }
    }

    /// <summary>Watches that are followed besides the profile's; the profile's win where names are the same.</summary>
    public void SetExtraWatches(WatchSpec[] watches) => _extraWatches = watches;

    /// <summary>The LED description a cabinet brings along; null: none. The profile's wins.</summary>
    public void SetExtraLeds(LedLayout layout) => _extraLeds = layout;

    /// <summary>Moves at most <paramref name="perName"/> waiting calls of every watch to <paramref name="into"/>.</summary>
    public void TakeCalls(List<Call> into, int perName)
    {
        if (_queued == 0)
            return;
        lock (_calls)
        {
            foreach (var queue in _calls.Values)
            {
                for (int i = 0; i < perName && queue.TryDequeue(out var call); i++)
                {
                    into.Add(call);
                    _queued--;
                }
            }
        }
    }

    /// <summary>True while the function of the watch is hooked in the running game.</summary>
    public bool IsWatching(string name) => _watching.ContainsKey(name);

    /// <summary>Calls of the watch that never arrived.</summary>
    public long LostCalls(string name) => _lost.GetValueOrDefault(name) + _dropped.GetValueOrDefault(name);

    /// <summary>The notes of the running game; null while they cannot be read.</summary>
    public NoteReader Notes => _notes;

    /// <summary>Where the game's LED frames can be read; null while there are none to expect.</summary>
    public LedFeed Leds => _ledFeed;

    public void Dispose()
    {
        _stop.Set();
        if (_thread.Join(1000))
            _stop.Dispose();
    }

    // ---- watcher thread ----------------------------------------------------

    private SerialHookInjector.GameProcess _game;
    private SignalRing _ring;
    private LedHook _ledHook;
    private LedHook.State _ledState;
    private LedLayout _ledWanted;
    private LedLayout _ledLayout;
    private bool _ledStandin;
    private volatile LedFeed _ledFeed;
    private volatile LedLayout _extraLeds;
    private volatile NoteReader _notes;
    private bool _ledsFailed, _notesFailed;
    private NoteSpec _noteSpec;
    private DateTime _notesTime;
    private int _attempts;
    private bool _hookFailed;
    private GameProfile _profile;
    private PhaseTracker _tracker;
    private DateTime _profileTime;
    private bool _toldNoProfile;
    private StreamWriter _recording;
    private Update _last = new(GamePhase.NotRunning, new Dictionary<string, object>());
    private readonly HashSet<string> _warned = new();

    private void Run()
    {
        long nextSearch = 0;
        try
        {
            while (!_stop.Wait(_ring != null ? ReadIntervalMs : SearchIntervalMs / 2))
            {
                try
                {
                    if (Environment.TickCount64 >= nextSearch)
                    {
                        nextSearch = Environment.TickCount64 + SearchIntervalMs;
                        FindGame();
                        if (_game.Pid != 0)
                        {
                            LoadProfile();
                            LoadHook();
                            FollowLeds();
                            FollowWatches();
                            FollowNotes();
                        }
                    }
                    ReadSignals();
                    ReadWatches();
                    Publish();
                }
                catch (Exception e) { WarnOnce(e.Message); }
            }
        }
        finally { Detach(); }
    }

    private void FindGame()
    {
        // A loader may start the game through a short-lived process of the same name: follow the newest.
        var game = SerialHookInjector.Find(new[] { _exe }).OrderByDescending(g => g.CreationTime).FirstOrDefault();
        if (game == _game)
            return;
        Detach();
        _game = game;
        _warned.Clear();
        _toldNoProfile = false;
    }

    private void Detach()
    {
        if (_ring != null)
        {
            var (calls, average, worstCall, worstFrame) = _ring.Cost();
            Info(FormattableString.Invariant($"{_exe}: hook cost {calls} calls, {average:0.00} us on average, {worstCall:0} us at worst, {worstFrame:0} us in the busiest 16 ms; {_ring.Lost} signals lost"));
        }
        _ring?.Dispose();
        _ring = null;
        DropLeds();
        DropWatches();
        DropNotes();
        _recording?.Dispose();
        _recording = null;
        _attempts = 0;
        _hookFailed = false;
        _tracker = _profile == null ? null : new PhaseTracker(_profile);
    }

    // Also picks up a profile that is edited while the game runs.
    private void LoadProfile()
    {
        var time = File.Exists(_profilePath) ? File.GetLastWriteTimeUtc(_profilePath) : default;
        if (time == default && !_toldNoProfile)
        {
            _toldNoProfile = true;
            Info($"no profile for {_exe} ({_profilePath}), so its phase stays Unknown; see docs/game-state.md");
        }
        if (time == _profileTime)
            return;
        _profileTime = time;
        _profile = null;
        _tracker = null;
        // Read the past again with the new rules.
        _ring?.Dispose();
        _ring = null;
        DropLeds();
        if (time == default)
            return;
        try
        {
            _profile = GameProfile.Parse(File.ReadAllText(_profilePath));
            _tracker = new PhaseTracker(_profile);
            Info($"profile {_profilePath} loaded, {_profile.Rules.Count} rules");
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
        {
            Warn($"profile {_profilePath} cannot be used: {e.Message}");
        }
    }

    private void LoadHook()
    {
        if (_ring != null || _hookFailed || _profile == null && !_setup.RecordSignals && _extraWatches.Length == 0 && _extraLeds == null)
            return;
        if (!File.Exists(_setup.DllPath))
        {
            Fail($"{DllFileName} not found at {_setup.DllPath}. Build it with native/state_hook/build.ps1 or put it next to the XRCade executable");
            return;
        }
        var outcome = SerialHookInjector.Inject(_game.Pid, _setup.DllPath, out string message);
        if (outcome is SerialHookInjector.Outcome.Injected or SerialHookInjector.Outcome.AlreadyLoaded)
        {
            _ring = SignalRing.Open(_game.Pid);
            message = "the hook gives no answer";
            if (_ring is { Hooked: false })
                Fail("the hook could not watch the game's files");
            else if (_ring != null)
                Info(FormattableString.Invariant($"state hook {(outcome == SerialHookInjector.Outcome.Injected ? "loaded into" : "was already in")} {_exe} (pid {_game.Pid}), {SerialHookInjector.AgeSeconds(_game.CreationTime):0.0} s after it started"));
        }
        if (_ring != null || _hookFailed)
            return;
        if (outcome == SerialHookInjector.Outcome.Unsupported)
            Fail("it is a 32-bit program; the state hook is 64-bit only");
        else if (++_attempts >= MaxAttempts)
            Fail(message);
    }

    private void FollowLeds()
    {
        if (_ring == null)
            return;
        var wanted = _profile?.Leds ?? _extraLeds;
        if (wanted == null)
        {
            if (_ledWanted != null)
            {
                DropLeds();
                _ledWanted = null;
            }
            return;
        }
        if (wanted != _ledWanted)
        {
            DropLeds();
            _ledWanted = wanted;
        }
        if (_ledsFailed)
            return;
        if (_ledHook == null)
        {
            _ledHook = LedHook.Open(_game.Pid);
            _ledState = LedHook.State.Idle;
            _ledStandin = false;
            if (_ledHook == null)
            {
                FailLeds("the hook in the game is from an older XRCade; restart the game");
                return;
            }
            var layout = _ledWanted;
            if (layout.Open != null && !_ledHook.SupportsOpen)
            {
                layout = layout with { Open = null };
                Info($"{_exe}: the hook in the game is from an older XRCade; its LED open function is ignored");
            }
            _ledLayout = layout;
            if (!_ledHook.Supports(layout))
                FailLeds("the hook in the game is from an older XRCade; restart the game");
            else if (!_ledHook.Request(layout))
                FailLeds("the hook still follows the function of the old profile; restart the game");
            return;
        }
        if (_ledHook.Standin != _ledStandin)
        {
            _ledStandin = _ledHook.Standin;
            if (_ledStandin)
                Info($"{_exe}: No LED board: XRCade answers in its place.");
        }
        var state = _ledHook.Current;
        if (state == _ledState)
            return;
        _ledState = state;
        _ledFeed = state == LedHook.State.Hooked ? new LedFeed(_game.Pid, _ledLayout) : null;
        switch (state)
        {
            case LedHook.State.Waiting:
                Info($"{_exe}: waiting for the game to load {_ledLayout.Module}");
                break;
            case LedHook.State.Hooked:
                Info($"{_exe}: reading the LED colours the game sends");
                break;
            case LedHook.State.NoFunction:
                FailLeds(_ledLayout.Open != null
                    ? $"{_ledLayout.Module} has no function {_ledLayout.Function} or {_ledLayout.Open.Function}"
                    : $"{_ledLayout.Module} has no function {_ledLayout.Function}");
                break;
            case LedHook.State.BadBuffer:
                FailLeds($"argument {_ledLayout.Argument} of {_ledLayout.Function} does not point to {_ledLayout.Count} LEDs");
                break;
            case LedHook.State.Failed:
                FailLeds($"{_ledLayout.Function} cannot be hooked");
                break;
        }
    }

    private void FailLeds(string reason)
    {
        DropLeds();
        _ledsFailed = true;
        Warn($"{_exe}: no LED colours: {reason}");
    }

    private void DropLeds()
    {
        _ledFeed = null;
        if (_ledHook != null)
        {
            var (calls, average, worst) = _ledHook.Cost();
            if (calls > 0)
                Info(FormattableString.Invariant($"{_exe}: LED copy {calls} frames, {average:0.00} us on average, {worst:0} us at worst"));
        }
        _ledHook?.Dispose();
        _ledHook = null;
        _ledLayout = null;
        _ledStandin = false;
        _ledsFailed = false;
    }

    // Works without the hook. Also picks up a file that is edited while the game runs.
    private void FollowNotes()
    {
        var time = File.Exists(_notesPath) ? File.GetLastWriteTimeUtc(_notesPath) : default;
        if (time != _notesTime)
        {
            DropNotes();
            _notesTime = time;
            _noteSpec = null;
            if (time == default)
                return;
            try
            {
                _noteSpec = NoteSpec.Parse(File.ReadAllText(_notesPath));
                Info($"notes description {_notesPath} loaded");
            }
            catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
            {
                Warn($"{_notesPath} cannot be used: {e.Message}");
            }
        }
        if (_notes != null || _notesFailed || _noteSpec == null)
            return;
        try { _notes = new NoteReader(_game.Pid, _noteSpec, (message, warning) => _setup.Log($"{_exe}: {message}", warning)); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            _notesFailed = true;
            Warn($"{_exe}: the notes cannot be read: {e.Message}");
        }
    }

    private void DropNotes()
    {
        var notes = _notes;
        _notes = null;
        notes?.Dispose();
        _notesFailed = false;
    }

    // ---- watched functions -------------------------------------------------

    private volatile WatchSpec[] _extraWatches = Array.Empty<WatchSpec>();
    private readonly Dictionary<string, Queue<Call>> _calls = new();
    private volatile int _queued;
    private readonly ConcurrentDictionary<string, bool> _watching = new();
    private readonly ConcurrentDictionary<string, long> _lost = new(), _dropped = new();
    private readonly Dictionary<string, long> _lostBefore = new(); // in games that ended
    private readonly Dictionary<string, LedHook.State> _watchStates = new();
    private WatchHook _watchHook;
    private WatchSpec[] _watches = Array.Empty<WatchSpec>();
    private WatchSpec[] _requestedExtra;
    private GameProfile _requestedProfile;
    private bool _watchesRequested, _watchesUnsupported;

    private void FollowWatches()
    {
        if (_watchesUnsupported || _ring == null && _watchHook == null)
            return;
        var extra = _extraWatches;
        if (!_watchesRequested || extra != _requestedExtra || _profile != _requestedProfile)
        {
            var own = _profile?.Watches ?? Array.Empty<WatchSpec>();
            _watches = own.Concat(extra).DistinctBy(w => w.Name).ToArray();
            foreach (var other in extra)
            {
                if (_watches.Any(w => w.Name == other.Name && w.Id != other.Id) && !own.Any(w => w.Name == other.Name))
                    WarnOnce($"two different watches are called \"{other.Name}\", the first one counts");
            }
            if (_watchHook == null && _watches.Length == 0)
                return;
            _watchHook ??= WatchHook.Open(_game.Pid);
            if (_watchHook == null)
            {
                _watchesUnsupported = true;
                Warn($"{_exe}: no watched functions: the hook in the game is from an older XRCade; restart the game");
                return;
            }
            if (!_watchHook.Request(_watches))
                Warn($"{_exe}: more than {WatchHook.MaxWatches} watches, the last ones are left out");
            (_watchesRequested, _requestedExtra, _requestedProfile) = (true, extra, _profile);
            foreach (string name in _watchStates.Keys.Except(_watches.Select(w => w.Name)).ToArray())
            {
                _watchStates.Remove(name);
                _watching.TryRemove(name, out _);
            }
        }
        if (_watchHook == null)
            return;
        foreach (var watch in _watches)
        {
            var state = _watchHook.StateOf(watch.Id);
            if (state == _watchStates.GetValueOrDefault(watch.Name))
                continue;
            _watchStates[watch.Name] = state;
            if (state == LedHook.State.Hooked)
                _watching[watch.Name] = true;
            else
                _watching.TryRemove(watch.Name, out _);
            switch (state)
            {
                case LedHook.State.Waiting:
                    Info($"{_exe}: watch \"{watch.Name}\" waits for the game to load {watch.Module}");
                    break;
                case LedHook.State.Hooked:
                    Info($"{_exe}: watch \"{watch.Name}\" follows {watch.Function}");
                    break;
                case LedHook.State.NoFunction:
                    Warn($"{_exe}: watch \"{watch.Name}\": {watch.Module} has no function {watch.Function}");
                    break;
                case LedHook.State.Failed:
                    Warn($"{_exe}: watch \"{watch.Name}\": {watch.Function} cannot be hooked");
                    break;
            }
        }
    }

    private void ReadWatches()
    {
        if (_watchHook == null)
            return;
        _watchHook.Read(Queue);
        foreach (var watch in _watches)
        {
            long lost = _lostBefore.GetValueOrDefault(watch.Name) + _watchHook.Lost(watch.Id);
            if (lost != 0)
                _lost[watch.Name] = lost;
        }
    }

    private void Queue(WatchEvent e)
    {
        foreach (var watch in _watches)
        {
            if (watch.Id != e.Id)
                continue;
            var call = new Call(watch.Name, watch, watch.Decode(e.Data, e.Lengths));
            lock (_calls)
            {
                if (!_calls.TryGetValue(watch.Name, out var queue))
                    _calls[watch.Name] = queue = new Queue<Call>();
                while (queue.Count > 0 && (watch.LatestOnly || queue.Count >= MaxQueuedCalls))
                {
                    queue.Dequeue();
                    _queued--;
                    if (!watch.LatestOnly)
                        _dropped.AddOrUpdate(watch.Name, 1, (_, n) => n + 1);
                }
                queue.Enqueue(call);
                _queued++;
            }
        }
    }

    private void DropWatches()
    {
        if (_watchHook != null)
        {
            ReadWatches();
            var (calls, average, worst) = _watchHook.Cost();
            if (calls > 0)
                Info(FormattableString.Invariant($"{_exe}: watched functions {calls} calls, {average:0.00} us on average, {worst:0} us at worst"));
            _watchHook.Dispose();
            _watchHook = null;
        }
        foreach (var (name, lost) in _lost)
            _lostBefore[name] = lost;
        _watching.Clear();
        _watchStates.Clear();
        _watchesRequested = _watchesUnsupported = false;
    }

    private void Fail(string reason)
    {
        _hookFailed = true;
        Warn($"{_exe}: {reason}. Its phase stays Unknown");
    }

    private readonly List<GameSignal> _signals = new();

    private void ReadSignals()
    {
        if (_ring == null)
            return;
        _signals.Clear();
        _ring.Read(_signals);
        foreach (var signal in _signals)
        {
            bool matched = _tracker?.Feed(signal) ?? false;
            if (_setup.RecordSignals)
                Record(signal, matched);
        }
        _recording?.Flush();
    }

    private void Record(GameSignal signal, bool matched)
    {
        if (_recording == null)
        {
            string path = Path.ChangeExtension(_profilePath, ".signals.log");
            Directory.CreateDirectory(_setup.ProfileFolder);
            _recording = new StreamWriter(path, append: false);
            Info($"recording signals to {path}");
        }
        string phase = matched ? $"  -> {_tracker.PhaseAt(double.MaxValue)}" : "";
        _recording.WriteLine($"{signal.Time:yyyy-MM-dd HH:mm:ss.fff} {signal.Kind} {signal.Text}{phase}");
    }

    private void Publish()
    {
        GamePhase phase = _game.Pid == 0 ? GamePhase.NotRunning
            : _tracker == null || _hookFailed ? GamePhase.Unknown
            : _tracker.PhaseAt(SerialHookInjector.AgeSeconds(_game.CreationTime));
        var detail = phase is GamePhase.NotRunning or GamePhase.Unknown || _tracker == null
            ? new Dictionary<string, object>()
            : new Dictionary<string, object>(_tracker.Detail);
        if (phase == _last.Phase && detail.Count == _last.Detail.Count
            && detail.All(d => _last.Detail.TryGetValue(d.Key, out var old) && Equals(old, d.Value)))
            return;
        _last = new Update(phase, detail);
        lock (_pendingLock)
            _pending = _last;
    }

    private void Info(string message) => _setup.Log(message, false);
    private void Warn(string message) => _setup.Log(message, true);

    private void WarnOnce(string message)
    {
        if (_warned.Add(message))
            Warn($"{_exe}: {message}");
    }
}
