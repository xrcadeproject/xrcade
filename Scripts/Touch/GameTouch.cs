using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Settings;

namespace Xrcade.Touch;

/// <summary>
/// The touch screen of a cabinet's game. Fingers go down, move and lift in positions of 0..1 on the picture
/// (y down), also while the game's window is covered or in the background. See docs/touch-injection.md.
/// </summary>
[GlobalClass]
public partial class GameTouch : Node
{
    private const string ProjectDll = "res://native/touch_hook/bin/" + HookTouchLink.DllFileName;

    private TouchMode _mode = TouchMode.Automatic;
    private string _programOverride = "";
    private bool _reportTouchScreen;

    /// <summary>How the game gets the touches. Changing it lifts every finger.</summary>
    [Export] public TouchMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value)
                return;
            ReleaseAll();
            _mode = value;
            Connect();
        }
    }

    /// <summary>The part of the game's window that belongs to this screen, in shares of its client area.</summary>
    [Export] public Rect2 Region { get; set; } = new(0, 0, 1, 1);

    /// <summary>Width of a finger as a share of the shorter side of the window.</summary>
    [Export(PropertyHint.Range, "0,0.2,0.001")] public float ContactSize { get; set; } = 0.02f;

    /// <summary>Tells the game that the PC has a touch screen, for games that look for one when they start.</summary>
    [Export] public bool ReportTouchScreen
    {
        get => _reportTouchScreen;
        set
        {
            if (_reportTouchScreen == value)
                return;
            _reportTouchScreen = value;
            Connect();
        }
    }

    /// <summary>Executable name of the game, for use outside of a cabinet. Empty: the program chosen for the cabinet.</summary>
    [Export] public string GameProgramOverride
    {
        get => _programOverride;
        set
        {
            _programOverride = value ?? "";
            Connect();
        }
    }

    /// <summary>The game is there and takes touches, or is gone.</summary>
    [Signal] public delegate void connected_changedEventHandler(bool connected);

    /// <summary>Fingers that are down.</summary>
    public int ActiveCount => _slots.Count;

    /// <summary>The game runs and has a window that takes touches.</summary>
    public new bool IsConnected { get; private set; }

    private readonly Dictionary<int, int> _slots = new(); // finger id -> slot
    private TouchLink _link;
    private (string Program, bool System, bool TouchScreen) _linked;
    private bool _flushQueued;

    /// <summary>A finger touches the screen. The id is yours to choose; the same id moves and lifts it.</summary>
    public void Down(int id, Vector2 position)
    {
        if (_slots.ContainsKey(id))
        {
            Move(id, position);
            return;
        }
        if (_link == null)
            return;
        position = OnWindow(position);
        int slot = _link.Down(position.X, position.Y, ContactSize, _mode);
        if (slot < 0)
            return;
        _slots[id] = slot;
        QueueFlush();
    }

    public void Move(int id, Vector2 position)
    {
        if (!_slots.TryGetValue(id, out int slot))
            return;
        position = OnWindow(position);
        _link.Move(slot, position.X, position.Y);
        QueueFlush();
    }

    public void Up(int id)
    {
        if (!_slots.Remove(id, out int slot))
            return;
        _link.Up(slot);
        QueueFlush();
    }

    /// <summary>Lifts every finger of this node.</summary>
    public void ReleaseAll()
    {
        if (_slots.Count == 0)
            return;
        foreach (int slot in _slots.Values)
            _link.Up(slot);
        _slots.Clear();
        _link.Flush();
    }

    private Vector2 OnWindow(Vector2 position) => (Region.Position + position * Region.Size).Clamp(Vector2.Zero, Vector2.One);

    // Everything that happens in one frame reaches the game together, like one report of a touch screen.
    private void QueueFlush()
    {
        if (_flushQueued)
            return;
        _flushQueued = true;
        CallDeferred(MethodName.FlushNow);
    }

    private void FlushNow()
    {
        _flushQueued = false;
        _link?.Flush();
    }

    public override void _EnterTree()
    {
        Config.Changed += OnConfigChanged;
        Connect();
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        Disconnect();
    }

    public override void _Process(double delta) => UpdateConnected();

    private void UpdateConnected()
    {
        bool connected = _link?.IsConnected ?? false;
        if (connected == IsConnected)
            return;
        IsConnected = connected;
        EmitSignal(SignalName.connected_changed, connected);
    }

    private void OnConfigChanged(string path) => Connect();

    private void Connect()
    {
        if (!IsInsideTree() || Engine.IsEditorHint())
            return;
        string program = _programOverride.Trim();
        if (program.Length == 0)
            program = CabinetContext.ProgramOf(this);
        var wanted = (program, _mode == TouchMode.System, _reportTouchScreen);
        if (_link != null && wanted == _linked || _link == null && program.Length == 0)
            return;
        Disconnect();
        if (program.Length == 0)
            return;
        _linked = wanted;
        _link = TouchLink.Acquire(program, _mode == TouchMode.System, _reportTouchScreen, new TouchLink.Setup(FindDll(), Log));
    }

    private void Disconnect()
    {
        ReleaseAll();
        _link?.Release();
        _link = null;
        UpdateConnected();
    }

    // Like the other hooks: beside the executable in an exported build, else in the project.
    private static string FindDll()
    {
        string besideExe = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? "", HookTouchLink.DllFileName);
        string inProject = ProjectSettings.GlobalizePath(ProjectDll);
        return !File.Exists(besideExe) && File.Exists(inProject) ? inProject : besideExe;
    }

    private static void Log(string message, bool warning)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [Touch] {message}";
        if (warning)
            GD.PushWarning(line);
        else
            GD.Print(line);
    }
}
