using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Godot.Collections;
using Xrcade.Cabinets;
using Xrcade.Settings;

namespace Xrcade.GameState;

/// <summary>
/// What the game of one cabinet is doing. Every cabinet scene has one, directly below its root.
/// Read it here or, by cabinet id, from the autoload <see cref="GameStates"/>.
///
/// It follows the program chosen for the cabinet (<c>&lt;id&gt;.game_program</c> in the settings) with a
/// <see cref="GameStateWatcher"/>. The user argument <c>--record-game-signals</c> also writes down what
/// the game does, to make a profile from.
/// </summary>
[GlobalClass]
public partial class GameStateSource : Node
{
    /// <summary>The cabinet's id in CabinetRegistry, e.g. "ring".</summary>
    [Export] public string CabinetId { get; set; } = "";

    /// <summary>Program to follow instead of the one chosen for the cabinet, for use outside a cabinet.</summary>
    [Export] public string GameProgramOverride { get; set; } = "";

    /// <summary>Set while a cabinet is warmed before it is placed: the game is watched, but the state is not listed yet.</summary>
    internal bool DeferRegistration { get; set; }

    /// <summary>Emitted after <see cref="Phase"/> changed. Values are <see cref="GamePhase"/>.</summary>
    [Signal] public delegate void phase_changedEventHandler(GamePhase old, GamePhase @new);

    /// <summary>Emitted after <see cref="Detail"/> changed, also when the phase stayed the same.</summary>
    [Signal] public delegate void detail_changedEventHandler(Dictionary detail);

    /// <summary>A watched function of the game was called, see <see cref="FunctionWatch"/>.</summary>
    [Signal] public delegate void watch_calledEventHandler(string name, Dictionary arguments);

    /// <summary>Calls of one watch emitted in one frame; the rest follow in the next ones.</summary>
    public const int MaxCallsPerFrame = 256;

    public GamePhase Phase { get; private set; } = GamePhase.NotRunning;

    /// <summary>Seconds since <see cref="Phase"/> last changed.</summary>
    public double PhaseSeconds => (Time.GetTicksUsec() - _phaseSinceUsec) / 1e6;

    /// <summary>Extra facts the game's profile provides, e.g. a stage number. Often empty; treat every key as optional.</summary>
    public Dictionary Detail { get; private set; } = new();

    /// <summary>The running game whose LED frames can be read; null when it has none or its profile names no LED function.</summary>
    public LedFeed GameLeds => _watcher?.Leds;

    /// <summary>The notes of the running game; null while they cannot be read.</summary>
    public NoteReader Notes => _watcher?.Notes;

    /// <summary>True while <see cref="ForcePhase"/> overrides what the game reports.</summary>
    public bool IsForced { get; private set; }

    private ulong _phaseSinceUsec;
    private GamePhase _reportedPhase = GamePhase.NotRunning;
    private Dictionary _reportedDetail = new();

    private const string ProfileFolder = "user://game_profiles";
    private const string RecordArg = "--record-game-signals";
    private const string ProjectDll = "res://native/state_hook/bin/" + GameStateWatcher.DllFileName;

    private GameStateWatcher _watcher;
    private string _program = "";
    private string ProgramPath => CabinetId + ".game_program";

    // Watches that nodes bring along, merged with the profile's.
    private readonly List<(ulong Owner, WatchSpec Watch)> _ownWatches = new();
    // LED descriptions that nodes bring along; the first one counts.
    private readonly List<(ulong Owner, LedLayout Layout)> _ownLeds = new();
    private readonly List<GameStateWatcher.Call> _calls = new();

    /// <summary>
    /// The source a node of a cabinet listens to, so that one cabinet has one reader of its game. It is
    /// created when there is none. Call deferred, not from _Ready.
    /// </summary>
    internal static GameStateSource For(Node node, string programOverride)
    {
        var parent = CabinetContext.RootOf(node);
        string id = CabinetContext.IdOf(node);
        if (parent != null)
        {
            var found = parent.GetChildren().OfType<GameStateSource>().FirstOrDefault();
            if (found == null && GameStates.Instance?.GetSource(id) is { } listed && parent.IsAncestorOf(listed))
                found = listed;
            if (found != null)
                return found;
        }
        else
        {
            programOverride = programOverride?.Trim() ?? "";
            // Outside a cabinet: a source further up, or one shared by the siblings.
            for (var at = node.GetParent(); at != null; at = at.GetParent())
            {
                var found = at.GetChildren().OfType<GameStateSource>()
                    .FirstOrDefault(s => programOverride.Length == 0 || s.GameProgramOverride == programOverride);
                if (found != null)
                    return found;
            }
            if (programOverride.Length == 0)
            {
                Log($"{node.GetPath()} is in no cabinet: set its GameProgramOverride", true);
                return null;
            }
            parent = node.GetParent();
        }
        var source = new GameStateSource { Name = "GameStateSource", CabinetId = id, GameProgramOverride = id.Length == 0 ? programOverride : "" };
        parent.AddChild(source);
        return source;
    }

    internal void AddWatch(Node owner, WatchSpec watch)
    {
        _ownWatches.Add((owner.GetInstanceId(), watch));
        SendWatches();
    }

    internal void RemoveWatch(Node owner)
    {
        ulong id = owner.GetInstanceId();
        if (_ownWatches.RemoveAll(w => w.Owner == id) > 0)
            SendWatches();
    }

    private void SendWatches() => _watcher?.SetExtraWatches(_ownWatches.Select(w => w.Watch).ToArray());

    internal void AddLeds(Node owner, LedLayout layout)
    {
        _ownLeds.Add((owner.GetInstanceId(), layout));
        SendLeds();
    }

    internal void RemoveLeds(Node owner)
    {
        ulong id = owner.GetInstanceId();
        if (_ownLeds.RemoveAll(l => l.Owner == id) > 0)
            SendLeds();
    }

    private void SendLeds() => _watcher?.SetExtraLeds(_ownLeds.Count > 0 ? _ownLeds[0].Layout : null);

    /// <summary>True while the function of the watch is hooked in the running game.</summary>
    public bool IsWatchActive(string name) => _watcher?.IsWatching(name) ?? false;

    /// <summary>Calls of the watch that never arrived.</summary>
    public long GetWatchLost(string name) => _watcher?.LostCalls(name) ?? 0;

    /// <summary>Called by whatever watches the game, on the main thread. Also for testing without a game.</summary>
    public void ReportCall(string name, Dictionary arguments) => EmitSignal(SignalName.watch_called, name, arguments ?? new Dictionary());

    public override void _EnterTree()
    {
        _phaseSinceUsec = Time.GetTicksUsec();
        if (CabinetId.Length == 0)
            CabinetId = CabinetContext.IdOf(this); // added to a cabinet by hand
        if (!DeferRegistration && (CabinetId.Length > 0 || GameProgramOverride.Length == 0))
            GameStates.Instance?.Register(this);
        Config.Changed += OnConfigChanged;
        Watch();
    }

    /// <summary>Lists a warmed source with <see cref="GameStates"/> when its cabinet is placed.</summary>
    internal void RegisterDeferred()
    {
        if (!DeferRegistration)
            return;
        DeferRegistration = false;
        if (!IsInsideTree())
            return;
        if (CabinetId.Length > 0 || GameProgramOverride.Length == 0)
            GameStates.Instance?.Register(this);
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        _watcher?.Dispose();
        _watcher = null;
        _program = "";
        GameStates.Instance?.Unregister(this);
    }

    public override void _Process(double delta)
    {
        if (_watcher == null)
            return;
        EmitCalls();
        if (_watcher == null || !_watcher.TryTake(out var update))
            return;
        var detail = new Dictionary();
        foreach (var (key, value) in update.Detail)
            detail[key] = value is long number ? number : value.ToString();
        Report(update.Phase, detail);
    }

    private void EmitCalls()
    {
        _calls.Clear();
        _watcher.TakeCalls(_calls, MaxCallsPerFrame);
        foreach (var call in _calls)
        {
            var arguments = new Dictionary();
            for (int i = 0; i < call.Values.Length; i++)
            {
                arguments[call.Watch.Arguments[i].Name] = call.Values[i] switch
                {
                    long number => number,
                    byte[] bytes => bytes,
                    string text => text,
                    _ => default(Variant),
                };
            }
            ReportCall(call.Name, arguments);
        }
    }

    private void OnConfigChanged(string path)
    {
        if (path == ProgramPath || path == CabinetId)
            Watch();
    }

    private void Watch()
    {
        string program = GameProgramOverride.Trim();
        if (program.Length == 0 && CabinetId.Length > 0)
            program = Config.GetString(ProgramPath, "").Trim();
        if (program == _program)
            return;
        _program = program;
        _watcher?.Dispose();
        _watcher = null;
        Report(GamePhase.NotRunning);
        if (program.Length == 0)
            return;
        _watcher = new GameStateWatcher(program, new GameStateWatcher.Setup(
            ProjectSettings.GlobalizePath(ProfileFolder), FindDll(), OS.GetCmdlineUserArgs().Contains(RecordArg), Log));
        SendWatches();
        SendLeds();
    }

    // Like the serial hook: beside the executable in an exported build, else in the project.
    private static string FindDll()
    {
        string besideExe = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? "", GameStateWatcher.DllFileName);
        string inProject = ProjectSettings.GlobalizePath(ProjectDll);
        return !File.Exists(besideExe) && File.Exists(inProject) ? inProject : besideExe;
    }

    internal static void Log(string message, bool warning)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [GameState] {message}";
        if (warning)
            GD.PushWarning(line);
        else
            GD.Print(line);
    }

    /// <summary>Called by whatever watches the game, on the main thread. Ignored while a phase is forced, but remembered.</summary>
    public void Report(GamePhase phase, Dictionary detail)
    {
        _reportedPhase = phase;
        _reportedDetail = detail ?? new Dictionary();
        if (!IsForced)
            Apply(_reportedPhase, _reportedDetail);
    }

    // Overloads instead of optional parameters: GDScript cannot leave those out.
    public void Report(GamePhase phase) => Report(phase, null);

    /// <summary>Testing: shows this phase whatever the game does, until <see cref="ClearForcedPhase"/>.</summary>
    public void ForcePhase(GamePhase phase, Dictionary detail)
    {
        IsForced = true;
        Apply(phase, detail ?? new Dictionary());
    }

    public void ForcePhase(GamePhase phase) => ForcePhase(phase, null);

    /// <summary>Testing: back to what the game reports.</summary>
    public void ClearForcedPhase()
    {
        if (!IsForced)
            return;
        IsForced = false;
        Apply(_reportedPhase, _reportedDetail);
    }

    private void Apply(GamePhase phase, Dictionary detail)
    {
        // Detail first, so phase_changed handlers already see the facts of the new phase.
        bool detailChanged = !Detail.RecursiveEqual(detail);
        Detail = detail;
        if (phase != Phase)
        {
            var old = Phase;
            Phase = phase;
            _phaseSinceUsec = Time.GetTicksUsec();
            Log($"{(CabinetId.Length > 0 ? CabinetId : GameProgramOverride)}: {old} -> {phase}{(IsForced ? " (forced)" : "")}", false);
            EmitSignal(SignalName.phase_changed, (int)old, (int)phase);
        }
        if (detailChanged)
            EmitSignal(SignalName.detail_changed, Detail);
    }
}
