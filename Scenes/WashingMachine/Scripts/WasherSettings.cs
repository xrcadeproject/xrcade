using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Godot.Collections;
using Xrcade.Cabinets;
using Xrcade.Cards;
using Xrcade.IoBoard;
using Xrcade.Settings;

/// <summary>
/// "MaiDXR" settings page: touch, side buttons, screen capture, and everything about how this cabinet looks.
/// Values are stored under "washer." in user://settings.json (see Xrcade.Settings.Config).
/// </summary>
public partial class WasherSettings : Node, ISettingsPage
{
    /// <summary>"Touch Hitbox P1/P2": moved along their normal by the touch offset.</summary>
    [Export] public Array<Node3D> TouchRoots = new();
    /// <summary>Buttons on the side box; each takes the key of the setting named like its parent node.</summary>
    [Export] public Array<Area3DToKeyPress> SideButtons = new();
    [Export] public Array<WasherLightSerial> LightSerials = new();
    [Export] public Array<WasherTouchSerial> TouchSerials = new();
    /// <summary>The ProcessCapture node.</summary>
    [Export] public Node Capture;
    [Export] public WasherDisplayManager Display;

    private static readonly int[] CaptureFps = { 0, 30, 60, 90, 120, 144 };

    public static readonly FloatSetting TouchOffset = new()
    {
        Path = "washer.touch_offset_mm", Label = "Touch height", Unit = "mm", Format = "0",
        Min = -20f, Max = 30f, Step = 1f, Default = 0f,
        Hint = "Higher reacts before the hand reaches the glass.",
    };
    public static readonly BoolSetting LightsOn = new()
    {
        Path = "washer.lights", Label = "Cabinet lights", Default = true,
    };
    public static readonly FloatSetting ButtonBrightness = new()
    {
        Path = "washer.button_brightness", Label = "Button brightness", Unit = "x", Format = "0.0",
        Min = 0f, Max = 4f, Step = 0.1f, Default = 1.5f, Enabled = () => LightsOn.Value,
    };
    public static readonly FloatSetting CabinetBrightness = new()
    {
        Path = "washer.cabinet_light_brightness", Label = "Body and screen brightness", Unit = "x", Format = "0.0",
        Min = 0f, Max = 4f, Step = 0.1f, Default = 1f, Enabled = () => LightsOn.Value,
    };
    // The arrow buttons on the side box: blue is player 1, red is player 2.
    private static readonly KeySetting SelectP1 = Key("Player 1 select", "select", VirtualKeyCode.VK_3);
    private static readonly KeySetting SelectP2 = Key("Player 2 select", "select_p2", VirtualKeyCode.MULTIPLY);

    // The side box buttons. All of them are in the menu, whether or not the model has them.
    private static readonly KeySetting[] ButtonKeys =
    {
        Key("Button 1", "button_1", VirtualKeyCode.VK_1),
        Key("Button 2", "button_2", VirtualKeyCode.VK_0),
        Key("Button 3", "button_3", VirtualKeyCode.RETURN),
        Key("Button 4", "button_4", VirtualKeyCode.RETURN),
        Key("Enter", "enter", VirtualKeyCode.RETURN),
        SelectP1,
        SelectP2,
    };

    private static readonly KeySetting TestKey = Key("Test", "test", VirtualKeyCode.F1);
    private static readonly KeySetting ServiceKey = Key("Service", "service", VirtualKeyCode.F2);
    private static readonly KeySetting CoinKey = Key("Coin", "coin", VirtualKeyCode.F3);

    private static KeySetting Key(string label, string id, VirtualKeyCode key) =>
        new() { Path = "washer.key_" + id, Label = label, Default = key };

    public static readonly IoBoardInput Board = new("washer", IoBoardButtons.Test, IoBoardButtons.Service, IoBoardButtons.Coin);
    public static readonly GameProgram Game = new("washer", englishNumbers: true);
    public static readonly CardReaderSettings Cards = new("washer");
    public static readonly ChoiceSetting CaptureFpsLimit = new()
    {
        Path = "washer.capture_fps_limit", Label = "Capture frame limit",
        Options = new[] { "Unlimited", "30", "60", "90", "120", "144" }, Default = 0,
        Hint = "Takes effect the next time the game starts.",
    };
    public static readonly ChoiceSetting ScreenLayout = new()
    {
        Path = "washer.screen_layout", Label = "Screen layout",
        Options = new[] { "Mirrored", "Split", "Automatic" }, Default = 2,
        Hint = "Mirrored shows the game on both screens. Split shows the left half to player 1 and the right half to player 2. Automatic decides by the window shape.",
    };
    public static readonly PictureLook Picture = new("washer");
    public static readonly FloatSetting Reflections = new()
    {
        Path = "washer.reflections", Label = "Reflections", Unit = "x", Format = "0.0",
        Min = 0f, Max = 2f, Step = 0.1f, Default = 1f, MinText = "Off",
    };
    public static readonly BoolSetting FitPicture = new()
    {
        Path = "washer.fit_picture", Label = "Fit play field to the opening", Default = true,
    };
    public static readonly BoolSetting CameraOn = new()
    {
        Path = "washer.camera", Label = "Camera", Default = true,
        Hint = "The camera above the arrow buttons takes the game's photos. Restart the game after a change.",
    };
    public static readonly FloatSetting IdleTimeout = new()
    {
        Path = "washer.idle_timeout", Label = "Idle screen after", Unit = "s", Format = "0",
        Min = 0f, Max = 60f, Step = 1f, Default = 5f, MinText = "Never",
        Hint = "How long the last picture stays when the game sends no frames.",
    };

    private readonly List<(Area3DToKeyPress button, KeySetting setting)> _keys = new();
    private readonly List<(Node3D node, Vector3 rest)> _touchRest = new();
    private readonly List<(Light3D light, float energy)> _lights = new();
    private ReflectionProbe _probe;
    private float _probeIntensity;

    public string SettingsTitle => "MaiDXR";
    public int SettingsOrder => 100;
    public string SettingsSection => "washer";
    public string SettingsShortTitle => "MaiDXR";
    public string SettingsIcon => Xrcade.UI.Icons.WashingMachine;

    public IEnumerable<SettingDef> GetSettings()
    {
        var list = new List<SettingDef> { new TabBreak("Controls") };
        list.AddRange(ButtonKeys.Select(k => new HoldKeySetting(k)));
        list.Add(new HeaderSetting("Operator buttons"));
        list.AddRange(new SettingDef[]
        {
            Board.Button(TestKey, IoBoardButtons.Test), Board.Button(ServiceKey, IoBoardButtons.Service),
            Board.Button(CoinKey, IoBoardButtons.Coin), Board.Row,
        });
        list.Add(new TabBreak("Game"));
        list.AddRange(Game.Rows());
        list.AddRange(new SettingDef[] { CaptureFpsLimit, CameraOn });
        list.AddRange(Cards.Rows());
        list.AddRange(Game.SerialRows());
        list.AddRange(new SettingDef[] { new TabBreak("Touch and buttons"), TouchOffset, new HeaderSetting("Button keys") });
        list.AddRange(ButtonKeys);
        list.AddRange(new SettingDef[] { TestKey, ServiceKey, CoinKey });
        list.AddRange(Board.BoardRows());
        list.AddRange(new SettingDef[] { new TabBreak("Visuals"), new HeaderSetting("Screen") });
        list.AddRange(Picture.Rows());
        list.AddRange(new SettingDef[] { ScreenLayout, FitPicture, IdleTimeout });
        list.AddRange(new SettingDef[] { new HeaderSetting("Lights"), LightsOn, ButtonBrightness, CabinetBrightness });
        list.AddRange(new SettingDef[] { new HeaderSetting("Surfaces"), Reflections });
        return list;
    }

    public override void _EnterTree() => AddToGroup(ISettingsPage.Group);

    public override void _Ready()
    {
        foreach (var root in TouchRoots.Where(r => r != null))
            _touchRest.Add((root, root.Position));

        foreach (var button in SideButtons.Where(IsInstanceValid))
        {
            _keys.Add((button, button.Name == "P2" ? SelectP2 : SelectP1));
        }

        foreach (var serial in LightSerials.Where(IsInstanceValid))
        {
            foreach (var light in new[] { serial.BodyLight, serial.DisplayLight, serial.SideLight })
            {
                if (light != null)
                    _lights.Add((light, light.LightEnergy));
            }
        }

        _probe = GetNodeOrNull<ReflectionProbe>("../Reflections");
        _probeIntensity = _probe?.Intensity ?? 1f;

        Config.Changed += OnChanged;
        ApplyAll();
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnChanged;
        Game.Release();
        Board.Release();
    }

    private void OnChanged(string path)
    {
        if (path.StartsWith("washer", StringComparison.Ordinal))
            ApplyAll();
    }

    private void ApplyAll()
    {
        // Touch: shift the sensor planes along their local up axis (the screen normal).
        float offset = TouchOffset.Value / 1000f;
        foreach (var (node, rest) in _touchRest)
            node.Position = rest + node.Basis.Y.Normalized() * offset;

        foreach (var (button, setting) in _keys)
            button.SetKey(setting.Value);

        bool lightsOn = LightsOn.Value;
        foreach (var (light, energy) in _lights)
        {
            light.Visible = lightsOn;
            light.LightEnergy = energy * CabinetBrightness.Value;
        }
        foreach (var serial in LightSerials.Where(IsInstanceValid))
            serial.SetButtonEmission(lightsOn ? ButtonBrightness.Value : 0f);

        Game.Apply(Capture, TouchSerials.Where(IsInstanceValid).Select(s => s.Endpoint)
            .Concat(LightSerials.Where(IsInstanceValid).Select(s => s.Endpoint)).ToArray());
        Board.Apply();
        Capture?.Set("target_fps_limit", CaptureFps[CaptureFpsLimit.Value]);

        if (GetNodeOrNull<GameCamera>("../GameCamera") is { } camera)
            camera.Enabled = CameraOn.Value;

        if (_probe != null)
            _probe.Intensity = _probeIntensity * Reflections.Value;

        if (Display != null)
        {
            Display.SetLook(Picture);
            Display.IdleTimeout = IdleTimeout.Value;
            if (Display.Fit != null)
                Display.Fit.Enabled = FitPicture.Value;
            var layout = (WasherDisplayManager.Layout)ScreenLayout.Value;
            if (Display.ScreenLayout != layout)
            {
                Display.ScreenLayout = layout;
                Display.ApplyLayout();
            }
        }
    }
}
