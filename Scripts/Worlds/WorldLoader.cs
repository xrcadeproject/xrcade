using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Api;
using Xrcade.Cabinets;
using Xrcade.GameState;
using Xrcade.Loading;
using Xrcade.Packages;
using Xrcade.Settings;

namespace Xrcade.Worlds;

/// <summary>
/// Instances the selected world (see <see cref="WorldSelection"/>) as the child of this node and
/// swaps it when the choice changes on the "Room" settings page.
///
/// World scenes need no script: brightness is applied here to every light and to the
/// WorldEnvironment inside the world. Lights of the cabinets are not touched.
/// The settings of the loaded room (<see cref="RoomSettings"/>) are listed on the same page.
/// </summary>
public partial class WorldLoader : Node3D, ISettingsPage
{
    private const string BrightnessPath = "world.brightness";

    public static readonly FloatSetting Brightness = new()
    {
        Path = BrightnessPath, Label = "Room brightness", Percent = true,
        Min = 0.2f, Max = 2f, Step = 0.1f, Default = 1f,
        Hint = "Changes the room lights. Neon, cabinet lights and game screens keep their brightness.",
    };

    public static readonly FloatSetting AmbientLight = new()
    {
        Path = "world.ambient_light", Label = "Ambient light", Percent = true,
        Min = 0f, Max = 3f, Step = 0.1f, Default = 1f, MinText = "Off",
    };


    /// <summary>Emitted after a world was instanced. Argument: its id.</summary>
    [Signal] public delegate void WorldLoadedEventHandler(string id);

    /// <summary>Raised on the main thread while a room is loading or swapped, for the panel's card.</summary>
    public static event Action LoadingChanged;
    private static int _loadingLoaders;
    public static bool IsAnyLoading => _loadingLoaders > 0;

    /// <summary>The loaded world, or null.</summary>
    public WorldInfo Current { get; private set; }

    /// <summary>The loaded world's own copy of its Environment, or null.</summary>
    public Godot.Environment Environment => _environment;

    /// <summary>One line for the panel when the last room could not be loaded, "" when it could.</summary>
    public string LastError { get; private set; } = "";
    public bool IsLoading => _loading;

    private Node _world;
    private readonly List<(Light3D light, float energy)> _lights = new();
    private Godot.Environment _environment;
    private float _ambientEnergy;
    private float _backgroundEnergy;
    private LoadingSign _sign;
    private RoomFade _fade;
    private bool _loading;
    private WorldInfo _wanted;
    private Node _newRoom;
    private bool _hadRows;
    private StaticBody3D _firstFloor;
    private int _phase;

    public string SettingsTitle => "Room";
    public string SettingsIcon => UI.Icons.Room;
    public int SettingsOrder => -5;
    public string SettingsSection => "world";

    /// <summary>"Reset" on the page also brings the room's own settings back to their defaults.</summary>
    public string[] SettingsMoreSections => RoomRows.Length > 0 ? new[] { RoomSettings.SectionOf(Current.Id) } : Array.Empty<string>();

    public IEnumerable<SettingDef> GetSettings()
    {
        var list = new List<SettingDef>
        {
            new TabBreak("Rooms"), WorldSelection.Setting, PackageDialogs.ImportRow("room"),
            new TabBreak("Room settings"), Brightness, AmbientLight, PhaseEffects.RoomReacts,
        };
        var room = RoomRows;
        if (room.Length > 0)
            list.AddRange(room.Prepend(new HeaderSetting(Current.DisplayName)));
        return list;
    }

    private SettingDef[] RoomRows =>
        !IsInstanceValid(_world) ? Array.Empty<SettingDef>() : NodeFinder.FindFirst<RoomSettings>(_world)?.Rows.ToArray() ?? Array.Empty<SettingDef>();

    public override void _EnterTree()
    {
        AddToGroup(ISettingsPage.Group);
        Config.Changed += OnConfigChanged;
        WorldRegistry.Changed += OnRegistryChanged;
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        WorldRegistry.Changed -= OnRegistryChanged;
        LoadingQueue.CancelGroup("room");
        SetLoading(false);
        if (_fade != null && GodotObject.IsInstanceValid(_fade))
            _fade.QueueFree();
        if (_sign != null && GodotObject.IsInstanceValid(_sign))
            _sign.QueueFree();
    }

    /// <summary>The imported room the player stands in was removed.</summary>
    private void OnRegistryChanged()
    {
        if (Current == null || WorldRegistry.All.Contains(Current))
            return;
        LoadWorld(WorldSelection.Saved);
        ReturnPlayerIfOutside();
    }

    public override void _Ready()
    {
        _fade = new RoomFade { Name = "RoomFade" };
        LoadingFx.Host(this).AddChild(_fade);
        _sign = new LoadingSign { Name = "RoomSign" };
        LoadingFx.Host(this).AddChild(_sign);
        // The player would fall while the first room loads.
        _firstFloor = new StaticBody3D { Name = "FirstFloor" };
        _firstFloor.AddChild(new CollisionShape3D { Shape = new WorldBoundaryShape3D() });
        AddChild(_firstFloor);
        LoadWorld(WorldSelection.Load());
    }

    private void OnConfigChanged(string path)
    {
        // "world" alone: the whole section was reset.
        if (path is WorldSelection.SettingPath or "world")
        {
            var previous = Current;
            LoadWorld(WorldSelection.Saved);
            if (Current != previous)
                ReturnPlayerIfOutside();
        }
        if (path is BrightnessPath or "world" || path == AmbientLight.Path)
            ApplyBrightness();
    }

    /// <summary>
    /// Replaces the current world in the background while the old one stays usable. The swap happens
    /// behind a short fade. When the scene cannot be loaded the current world stays.
    /// </summary>
    public void LoadWorld(WorldInfo info)
    {
        info ??= WorldRegistry.Find(WorldRegistry.DefaultId);
        if (info == null)
            return;
        if (info == Current)
        {
            // Choosing the room that is already there again cancels a pending change.
            if (_loading)
            {
                LoadingQueue.CancelGroup("room");
                SetLoading(false);
            }
            return;
        }
        var job = new LoadingJob { Group = "room", Label = info.DisplayName };
        job.OnActivated = activated =>
        {
            _wanted = info;
            _phase = 0;
            _newRoom = null;
            SetLoading(true);
            LastError = "";
            BeginRoomSign();
            if (!ResourceLoader.Exists(info.ScenePath))
            {
                activated.FailMessage = $"World '{info.DisplayName}' could not be loaded from {info.ScenePath}";
                return;
            }
            activated.Paths = new[] { info.ScenePath };
        };
        job.Tick = StepRoom;
        job.OnDone = _ => EndRoomJob(false);
        job.Failed = message => FailWorld(info, message);
        job.Cancelled = () => EndRoomJob(true);
        LoadingQueue.Submit(job);
    }

    private void SetLoading(bool on)
    {
        if (_loading == on)
            return;
        _loading = on;
        _loadingLoaders = Math.Max(0, _loadingLoaders + (on ? 1 : -1));
        LoadingChanged?.Invoke();
    }

    private void BeginRoomSign()
    {
        if (_sign == null || !IsInstanceValid(_sign))
            return;
        Vector3 at = RoomSignTarget();
        _sign.GlobalPosition = at;
        _sign.SetWidth(LoadingSign.CabinetWidth);
        _sign.Begin();
    }

    private Vector3 RoomSignTarget()
    {
        Node scene = GetTree().CurrentScene ?? GetTree().Root;
        XROrigin3D origin = NodeFinder.FindFirst<XROrigin3D>(scene) ?? NodeFinder.FindFirst<XROrigin3D>(GetTree().Root);
        XRCamera3D head = origin == null ? null : NodeFinder.FindFirst<XRCamera3D>(origin);
        Camera3D camera = head ?? GetViewport().GetCamera3D();
        if (camera == null)
            return GlobalPosition + new Vector3(0, 1.5f, -LoadingSign.RoomDistance);
        Vector3 forward = -camera.GlobalBasis.Z;
        forward.Y = 0f;
        forward = forward.LengthSquared() > 1e-4f ? forward.Normalized() : Vector3.Forward;
        return camera.GlobalPosition + forward * LoadingSign.RoomDistance - Vector3.Up * LoadingSign.RoomBelowEyes;
    }

    public override void _Process(double delta)
    {
        if (_sign == null || !IsInstanceValid(_sign) || (!_sign.Running && !_sign.Showing))
            return;
        Vector3 target = RoomSignTarget();
        float t = 1f - Mathf.Exp(-3.5f * (float)delta);
        _sign.GlobalPosition = _sign.GlobalPosition.Lerp(target, t);
    }

    private bool StepRoom(LoadingJob job)
    {
        if (_phase == 0)
        {
            var scene = job.Scene(0) as PackedScene;
            _newRoom = scene?.Instantiate();
            if (_newRoom == null)
            {
                job.FailMessage = $"World '{_wanted.DisplayName}' could not be loaded from {_wanted.ScenePath}";
                return true;
            }
            CabinetContext.MarkRoom(_newRoom, _wanted.Id);
            if (PackageStore.Find(_wanted.Id)?.Manifest is { Settings.Count: > 0 } && NodeFinder.FindFirst<RoomSettings>(_newRoom) == null)
                _newRoom.AddChild(new RoomSettings { Name = "RoomSettings" });
            _hadRows = RoomRows.Length > 0;
            bool hadWorld = _world != null && IsInstanceValid(_world);
            if (hadWorld)
            {
                _fade.FadeOut();
                _phase = 1;
                return false;
            }
            _phase = 2;
        }
        if (_phase == 1)
        {
            if (!_fade.IsOpaque)
                return false;
            _phase = 2;
        }
        SwapRoom();
        return true;
    }

    private void SwapRoom()
    {
        WorldInfo info = _wanted;
        Node instance = _newRoom;
        _newRoom = null;
        bool hadWorld = _world != null && IsInstanceValid(_world);
        if (hadWorld)
        {
            // Out of the tree first: only one WorldEnvironment may be active.
            Node old = _world;
            RemoveChild(old);
            old.QueueFree();
        }
        _world = instance;
        Current = info;
        LastError = "";
        AddChild(_world);
        _firstFloor?.QueueFree();
        _firstFloor = null;
        if (_hadRows || RoomRows.Length > 0)
            SettingsPanel.RequestRebuild();

        _lights.Clear();
        _environment = null;
        Collect(_world);
        ApplyBrightness();
        GD.Print($"[{DateTime.Now:HH:mm:ss}] World '{info.DisplayName}' loaded");
        EmitSignal(SignalName.WorldLoaded, info.Id);
        Xrcade.Api.XRCadeApi.Instance?.RoomChanged(info.Id);
        ReturnPlayerIfOutside();
        if (hadWorld && _fade.IsActive)
            _fade.FadeIn();
    }

    private void EndRoomJob(bool cancelled)
    {
        if (cancelled && _newRoom != null && IsInstanceValid(_newRoom))
        {
            _newRoom.QueueFree();
            _newRoom = null;
        }
        _phase = 0;
        if (cancelled)
        {
            Uncover();
            _sign?.HideNow();
        }
        else
        {
            _sign?.End();
        }
        SetLoading(false);
    }

    private void Uncover()
    {
        if (_fade != null && IsInstanceValid(_fade) && _fade.IsActive)
            _fade.FadeIn();
    }

    private void FailWorld(WorldInfo info, string message)
    {
        LastError = message;
        GD.PushWarning($"[{DateTime.Now:HH:mm:ss}] {message}");
        if (info.FromPackage)
            PackageStore.ReportFailure(info.Id, "The scene cannot be loaded");
        if (_newRoom != null && IsInstanceValid(_newRoom))
        {
            _newRoom.QueueFree();
            _newRoom = null;
        }
        Uncover();
        _sign?.HideNow();
        _phase = 0;
        SetLoading(false);
        var panel = NodeFinder.FindFirst<SettingsPanel>(GetTree().CurrentScene ?? GetTree().Root);
        panel?.Tell(message);
        // Never leave the player without a floor.
        if (Current == null && info.Id != WorldRegistry.DefaultId)
            LoadWorld(WorldRegistry.Find(WorldRegistry.DefaultId));
    }

    private void Collect(Node node)
    {
        if (node is Light3D light)
        {
            _lights.Add((light, light.LightEnergy));
        }
        else if (node is WorldEnvironment { Environment: not null } world)
        {
            // Own copy, so the shared resource keeps its values.
            _environment = (Godot.Environment)world.Environment.Duplicate();
            world.Environment = _environment;
            _ambientEnergy = _environment.AmbientLightEnergy;
            _backgroundEnergy = _environment.BackgroundEnergyMultiplier;
        }
        foreach (var child in node.GetChildren())
            Collect(child);
    }

    private void ApplyBrightness()
    {
        float scale = Brightness.Value;
        foreach (var (light, energy) in _lights)
            light.LightEnergy = energy * scale;
        if (_environment != null)
        {
            _environment.AmbientLightEnergy = _ambientEnergy * scale * AmbientLight.Value;
            _environment.BackgroundEnergyMultiplier = _backgroundEnergy * scale;
        }
    }

    // The new world may have a wall or a prop where the player stands.
    private void ReturnPlayerIfOutside()
    {
        var origin = NodeFinder.FindFirst<XROrigin3D>(GetTree().CurrentScene ?? GetTree().Root);
        var head = origin == null ? null : NodeFinder.FindFirst<XRCamera3D>(origin);
        if (head == null)
            return;
        Vector3 at = ToLocal(head.GlobalPosition);
        if (Current.WalkArea.HasPoint(new Vector2(at.X, at.Z)))
            return;
        // The player body follows the head, so moving the origin moves the player.
        Vector3 move = GlobalPosition - head.GlobalPosition;
        origin.GlobalPosition += new Vector3(move.X, 0, move.Z);
    }
}
