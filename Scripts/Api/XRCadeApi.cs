using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Packages;

namespace Xrcade.Api;

/// <summary>
/// Autoload "XRCade": what a cabinet or room can ask XRCade, from GDScript or C#. See docs/api.md.
/// It also loads the imported packages, so it has to stay an autoload.
/// </summary>
public partial class XRCadeApi : Node
{
    /// <summary>Goes up by one when nodes or methods for creators are added. min_api of a package refers to it.</summary>
    public const int CurrentVersion = 5;

    /// <summary>A cabinet was placed in the room.</summary>
    [Signal] public delegate void cabinet_addedEventHandler(string cabinet_id);
    /// <summary>A cabinet was taken out of the room.</summary>
    [Signal] public delegate void cabinet_removedEventHandler(string cabinet_id);

    /// <summary>The autoload, null in tools that run without it.</summary>
    public static XRCadeApi Instance { get; private set; }

    // Feature names for Has(), and the class or autoload that brings each one. Looked up by name, so a
    // build without a class simply does not have the feature.
    private static readonly Dictionary<string, string> Features = new(StringComparer.OrdinalIgnoreCase)
    {
        ["screen"] = "GameScreen", ["keys"] = "GameKeys", ["serial"] = "GameSerialPort", ["press_area"] = "PressArea",
        ["settings"] = "CabinetSettings", ["phases"] = "autoload/GameStates", ["phase_effects"] = "PhaseEffects",
        ["io_board"] = "GameIoBoard", ["touch"] = "GameTouch", ["camera"] = "GameCamera", ["function_watch"] = "FunctionWatch",
        ["spots"] = "CabinetSpot", ["room_settings"] = "RoomSettings", ["led_texture"] = "LedTexture",
        ["shared_game"] = "SharedGame", ["circle_fit"] = "GameCircleFit", ["notes"] = "GameNotes",
        ["hands_row"] = "CabinetSettings", ["vibration"] = "CabinetSettings", ["play_page"] = "CabinetSettings",
        ["game_resolution"] = "CabinetSettings",
    };

    private const double RunningSeconds = 1;
    private readonly Dictionary<string, Node> _cabinets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RunningState> _running = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _classes;

    private sealed class RunningState
    {
        public volatile bool Runs;
        public volatile bool Looking;
        public long LookedAt;
    }

    /// <summary>Version of this API, a whole number.</summary>
    public int ApiVersion => CurrentVersion;

    /// <summary>Version of XRCade, for example "0.0.1".</summary>
    public string AppVersion => ProjectSettings.GetSetting("application/config/version", "").AsString();

    public override void _EnterTree()
    {
        Instance = this;
        PackageStore.LoadAll();
        UpdateChecker.Start();
        WatchRoom(true);
    }

    public override void _ExitTree()
    {
        WatchRoom(false);
        if (Instance == this)
            Instance = null;
    }

    // ---- abilities ---------------------------------------------------------

    /// <summary>Whether this XRCade has a feature, by its name in docs/api.md or by class name.</summary>
    public bool Has(string feature)
    {
        string name = feature ?? "";
        name = Features.GetValueOrDefault(name, name);
        if (name.StartsWith("autoload/", StringComparison.Ordinal))
            return ProjectSettings.HasSetting(name);
        _classes ??= ProjectSettings.GetGlobalClassList().Select(c => c["class"].AsString()).ToHashSet(StringComparer.Ordinal);
        return name.Length > 0 && (_classes.Contains(name) || ClassDB.ClassExists(name));
    }

    /// <summary>Names of the features this XRCade has.</summary>
    public string[] GetFeatures() => Features.Keys.Where(Has).ToArray();

    // ---- cabinets ------------------------------------------------------------

    /// <summary>Id of the cabinet that contains the node, "" outside of one.</summary>
    public string GetCabinetId(Node node) => CabinetContext.IdOf(node);

    /// <summary>Ids of the cabinets in the room.</summary>
    public string[] GetCabinetIds() => _cabinets.Keys.OrderBy(id => id, StringComparer.Ordinal).ToArray();

    /// <summary>Root node of a cabinet in the room, null when it is not there.</summary>
    public Node GetCabinet(string cabinetId) => _cabinets.GetValueOrDefault(cabinetId ?? "");

    /// <summary>Ids of the room's cabinet spots, in scene order. Empty: the room has none.</summary>
    public string[] GetSpotIds() => CabinetSpot.In(GetTree()).Select(s => s.GetId()).ToArray();

    /// <summary>A spot of the room, or null.</summary>
    public CabinetSpot GetSpot(string spotId) =>
        CabinetSpot.In(GetTree()).Find(s => string.Equals(s.GetId(), spotId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Id of the spot a cabinet stands in, "" for none.</summary>
    public string GetSpotOf(string cabinetId) => string.IsNullOrEmpty(cabinetId) ? "" :
        CabinetSpot.In(GetTree()).Find(s => string.Equals(s.CabinetId, cabinetId, StringComparison.OrdinalIgnoreCase))?.GetId() ?? "";

    /// <summary>Executable name of the game the player chose for the node's cabinet, "" for none.</summary>
    public string GetGameProgram(Node node) => CabinetContext.ProgramOf(node);

    /// <summary>
    /// Whether the game of the node's cabinet runs. The answer is up to a second old, so it can be
    /// asked every frame.
    /// </summary>
    public bool IsGameRunning(Node node)
    {
        string program = Path.GetFileNameWithoutExtension(CabinetContext.ProgramOf(node));
        if (program.Length == 0)
            return false;
        bool known = _running.TryGetValue(program, out var state);
        if (!known)
            _running[program] = state = new RunningState();
        if (state.Looking || (known && Stopwatch.GetElapsedTime(state.LookedAt).TotalSeconds < RunningSeconds))
            return state.Runs;
        state.LookedAt = Stopwatch.GetTimestamp();
        if (!known)
        {
            state.Runs = Runs(program);
            return state.Runs;
        }
        // Listing the processes takes milliseconds, too long for a frame in the headset.
        state.Looking = true;
        Task.Run(() =>
        {
            try { state.Runs = Runs(program); }
            finally { state.Looking = false; }
        });
        return state.Runs;
    }

    private static bool Runs(string program)
    {
        var found = Process.GetProcessesByName(program);
        foreach (var process in found)
            process.Dispose();
        return found.Length > 0;
    }

    internal void CabinetEntered(string id, Node root)
    {
        _cabinets[id] = root;
        EmitSignal(SignalName.cabinet_added, id);
    }

    internal void CabinetLeft(string id)
    {
        if (_cabinets.Remove(id))
            EmitSignal(SignalName.cabinet_removed, id);
    }

    // ---- hands and log -------------------------------------------------------

    /// <summary>Vibrates a controller. Hand "left" or "right", strength "touch", "light", "medium" or "heavy".</summary>
    public void HapticPulse(string hand, string strength)
    {
        if (hand is not ("left" or "right") || !Enum.TryParse(strength, true, out XRHaptic.HapticType _))
            Write(null, $"HapticPulse: \"{hand}\", \"{strength}\" is not a hand and a strength", true);
        else
            Pulse(hand, strength);
    }

    internal static void Pulse(string hand, string strength)
    {
        if (IsInstanceValid(XRHaptic.instance) && XRHaptic.instance.IsInsideTree() && Enum.TryParse(strength, true, out XRHaptic.HapticType type))
            XRHaptic.instance.SendHapticPulse(hand == "left" ? XRHaptic.Hand.Left : XRHaptic.Hand.Right, type);
    }

    /// <summary>Writes a line with the local time and the id of the node's cabinet or room to the log.</summary>
    public void Log(Node node, string message) => Write(node, message, false);

    /// <summary>The same as a warning.</summary>
    public void Warn(Node node, string message) => Write(node, message, true);

    internal static void Write(Node node, string message, bool warning)
    {
        string id = CabinetContext.OwnerIdOf(node);
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{(id.Length > 0 ? id : "XRCade")}] {message}";
        if (warning)
            GD.PushWarning(line);
        else
            GD.Print(line);
    }
}
