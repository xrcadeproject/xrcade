using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Api;
using Xrcade.Cabinets;
using Xrcade.GameState;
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

    /// <summary>The loaded world, or null.</summary>
    public WorldInfo Current { get; private set; }

    /// <summary>The loaded world's own copy of its Environment, or null.</summary>
    public Godot.Environment Environment => _environment;

    private Node _world;
    private readonly List<(Light3D light, float energy)> _lights = new();
    private Godot.Environment _environment;
    private float _ambientEnergy;
    private float _backgroundEnergy;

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
    }

    /// <summary>The imported room the player stands in was removed.</summary>
    private void OnRegistryChanged()
    {
        if (Current == null || WorldRegistry.All.Contains(Current))
            return;
        LoadWorld(WorldSelection.Saved);
        ReturnPlayerIfOutside();
    }

    public override void _Ready() => LoadWorld(WorldSelection.Load());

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

    /// <summary>Replaces the current world. When the scene cannot be loaded the current world stays.</summary>
    public void LoadWorld(WorldInfo info)
    {
        if (info == Current)
            return;
        var scene = ResourceLoader.Exists(info.ScenePath) ? GD.Load<PackedScene>(info.ScenePath) : null;
        var instance = scene?.Instantiate();
        if (instance == null)
        {
            GD.PushWarning($"World '{info.DisplayName}' could not be loaded from {info.ScenePath}");
            if (info.FromPackage)
                PackageStore.ReportFailure(info.Id, "The scene cannot be loaded");
            // Never leave the player without a floor.
            if (Current == null && info.Id != WorldRegistry.DefaultId)
                LoadWorld(WorldRegistry.Find(WorldRegistry.DefaultId));
            return;
        }

        bool hadRows = RoomRows.Length > 0;
        if (_world != null)
        {
            // Out of the tree first: only one WorldEnvironment may be active.
            RemoveChild(_world);
            _world.QueueFree();
        }
        _world = instance;
        Current = info;
        CabinetContext.MarkRoom(_world, info.Id);
        if (PackageStore.Find(info.Id)?.Manifest is { Settings.Count: > 0 } && NodeFinder.FindFirst<RoomSettings>(_world) == null)
            _world.AddChild(new RoomSettings { Name = "RoomSettings" });
        AddChild(_world);
        if (hadRows || RoomRows.Length > 0)
            SettingsPanel.RequestRebuild();

        _lights.Clear();
        _environment = null;
        Collect(_world);
        ApplyBrightness();
        GD.Print($"[{DateTime.Now:HH:mm:ss}] World '{info.DisplayName}' loaded");
        EmitSignal(SignalName.WorldLoaded, info.Id);
        Xrcade.Api.XRCadeApi.Instance?.RoomChanged(info.Id);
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
