using System;
using System.Collections.Generic;
using Godot;
using Xrcade.Cards;
using Xrcade.IoBoard;
using Xrcade.Settings;

namespace Xrcade.Cabinets.Ring;

/// <summary>
/// "WACVR" settings page: touch cell size and height, test/service/coin keys, capture, and everything
/// about how this cabinet looks. Values are stored under "ring." in user://settings.json (see Xrcade.Settings.Config)
/// and shown on the shared settings panel.
/// </summary>
public partial class RingSettings : Node, ISettingsPage
{
    [Export] public RingTouchCells TouchRing;
    [Export] public RingLights RingLights;
    [Export] public RingTouchSerial TouchSerial;
    [Export] public Light3D CabinetLight;
    /// <summary>The ProcessCapture node.</summary>
    [Export] public Node Capture;
    [Export] public GameCircleFit CircleFit;
    [Export] public ScoreBanner Banner;
    [Export] public RingPanelLight PanelLight;

    private static readonly StringName ReflectionStrength = "reflection_strength";
    private const string OldReflections = "graphics.reflections";
    private static readonly int[] CaptureFps = { 0, 30, 60, 90, 120, 144 };

    public static readonly FloatSetting TouchSize = new()
    {
        Path = "ring.touch_size", Label = "Touch cell size", Unit = "%", Format = "0",
        Min = 50f, Max = 200f, Step = 5f, Default = 100f,
    };
    public static readonly FloatSetting TouchOffset = new()
    {
        Path = "ring.touch_offset_mm", Label = "Touch height", Unit = "mm", Format = "0",
        Min = -20f, Max = 40f, Step = 1f, Default = 0f,
        Hint = "Higher reacts before the hand reaches the ring.",
    };
    public static readonly BoolSetting ShowHitboxes = new()
    {
        Path = "ring.show_hitboxes", Label = "Show touch cells", Default = false,
    };
    public static readonly BoolSetting LedsOn = new()
    {
        Path = "ring.leds", Label = "Ring LEDs", Default = true,
    };
    public static readonly FloatSetting LedBrightness = new()
    {
        Path = "ring.led_brightness", Label = "Ring LED brightness", Unit = "x", Format = "0.0",
        Min = 0.1f, Max = 8f, Step = 0.1f, Default = 2f, Enabled = () => LedsOn.Value,
    };
    public static readonly BoolSetting UseGameLeds = new()
    {
        Path = "ring.use_game_leds", Label = "LED colours from the game", Default = true,
        Hint = "When off, touched cells light up white.",
    };
    public static readonly BoolSetting PanelFromGame = new()
    {
        Path = "ring.panel_light_from_game", Label = "Panel light colour from the game", Default = true,
    };
    public static readonly FloatSetting PanelBrightness = new()
    {
        Path = "ring.panel_light", Label = "Panel light brightness", Unit = "x", Format = "0.0",
        Min = 0f, Max = 4f, Step = 0.1f, Default = 1.5f,
    };
    public static readonly FloatSetting CabinetLightBrightness = new()
    {
        Path = "ring.cabinet_light_brightness", Label = "Cabinet brightness", Unit = "x", Format = "0.0",
        Min = 0f, Max = 4f, Step = 0.1f, Default = 1f,
    };
    public static readonly KeySetting TestKey = new()
    {
        Path = "ring.key_test", Label = "Test", Default = VirtualKeyCode.F1,
    };
    public static readonly KeySetting ServiceKey = new()
    {
        Path = "ring.key_service", Label = "Service", Default = VirtualKeyCode.F2,
    };
    public static readonly KeySetting CoinKey = new()
    {
        Path = "ring.key_coin", Label = "Coin", Default = VirtualKeyCode.F3,
    };
    public static readonly KeySetting VolumeUpKey = new()
    {
        Path = "ring.key_volume_up", Label = "Volume up", Default = VirtualKeyCode.F4,
    };
    public static readonly KeySetting VolumeDownKey = new()
    {
        Path = "ring.key_volume_down", Label = "Volume down", Default = VirtualKeyCode.F5,
    };
    public static readonly IoBoardInput Board = new("ring", IoBoardButtons.Test, IoBoardButtons.Service, IoBoardButtons.Coin,
        IoBoardButtons.VolumeUp, IoBoardButtons.VolumeDown);
    public static readonly GameProgram Game = new("ring");
    public static readonly CardReaderSettings Cards = new("ring");
    public static readonly BoolSetting FitPicture = new()
    {
        Path = "ring.fit_picture", Label = "Fit play field to the opening", Default = true,
    };
    public static readonly PictureLook Picture = new("ring");
    public static readonly FloatSetting Reflections = new()
    {
        Path = "ring.reflections", Label = "Reflections", Unit = "x", Format = "0.0",
        Min = 0f, Max = 2f, Step = 0.1f, Default = 1f, MinText = "Off",
    };
    public static readonly FloatSetting IdleTimeout = new()
    {
        Path = "ring.idle_timeout", Label = "Idle screen after", Unit = "s", Format = "0",
        Min = 0f, Max = 60f, Step = 1f, Default = 5f, MinText = "Never",
        Hint = "How long the last picture stays when the game sends no frames.",
    };
    public static readonly ChoiceSetting ShowStatistics = new()
    {
        Path = "ring.statistics", Label = "Statistics banner",
        Options = new[] { "Off", "While playing", "Always" }, Default = 1,
    };
    public static readonly ChoiceSetting CaptureFpsLimit = new()
    {
        Path = "ring.capture_fps_limit", Label = "Capture frame limit",
        Options = new[] { "Unlimited", "30", "60", "90", "120", "144" }, Default = 0,
        Hint = "Takes effect the next time the game starts.",
    };

    private float _cabinetLightEnergy;

    public string SettingsTitle => "WACVR";
    public int SettingsOrder => 110;
    public string SettingsSection => "ring";
    public string SettingsShortTitle => "WACVR";
    public string SettingsIcon => UI.Icons.Ring;

    public IEnumerable<SettingDef> GetSettings()
    {
        var list = new List<SettingDef>
        {
            new TabBreak("Controls"), Board.Button(TestKey, IoBoardButtons.Test), Board.Button(ServiceKey, IoBoardButtons.Service),
            Board.Button(CoinKey, IoBoardButtons.Coin),
            Board.Button(VolumeUpKey, IoBoardButtons.VolumeUp), Board.Button(VolumeDownKey, IoBoardButtons.VolumeDown), Board.Row,
            new TabBreak("Game"),
        };
        list.AddRange(Game.Rows());
        list.Add(CaptureFpsLimit);
        list.AddRange(Cards.Rows());
        list.AddRange(Game.SerialRows());
        list.AddRange(new SettingDef[] { new TabBreak("Touch and buttons"), TouchSize, TouchOffset, ShowHitboxes });
        list.Add(new HeaderSetting("Button keys"));
        list.AddRange(new SettingDef[] { TestKey, ServiceKey, CoinKey, VolumeUpKey, VolumeDownKey });
        list.AddRange(Board.BoardRows());
        list.AddRange(new SettingDef[] { new TabBreak("Visuals"), new HeaderSetting("Screen") });
        list.AddRange(Picture.Rows());
        list.AddRange(new SettingDef[] { FitPicture, IdleTimeout, ShowStatistics });
        list.AddRange(new SettingDef[] { new HeaderSetting("Lights"), LedsOn, LedBrightness, UseGameLeds, PanelBrightness, PanelFromGame, CabinetLightBrightness });
        list.AddRange(new SettingDef[] { new HeaderSetting("Surfaces"), Reflections });
        return list;
    }

    public override void _EnterTree()
    {
        // It was on the Graphics page before.
        if (Config.Has(OldReflections))
        {
            if (!Config.Has(Reflections.Path))
                Reflections.Value = Config.GetFloat(OldReflections, Reflections.Default);
            Config.Remove(OldReflections);
        }
        AddToGroup(ISettingsPage.Group);
    }

    public override void _Ready()
    {
        _cabinetLightEnergy = CabinetLight?.LightEnergy ?? 0f;

        Config.Changed += OnChanged;
        // The touch cells are measured in world space: wait until the cabinet is placed.
        Callable.From(ApplyAll).CallDeferred();
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnChanged;
        Game.Release();
        Board.Release();
    }

    private void OnChanged(string path)
    {
        if (path.StartsWith("ring", StringComparison.Ordinal))
            ApplyAll();
    }

    private void ApplyAll()
    {
        if (!IsInsideTree())
            return;
        if (TouchRing != null)
        {
            TouchRing.SetHitboxAdjust(TouchSize.Value / 100f, TouchOffset.Value / 1000f);
            TouchRing.SetHitboxesVisible(ShowHitboxes.Value);
        }

        if (RingLights != null)
        {
            RingLights.UseGameLeds = UseGameLeds.Value;
            RingLights.SetBrightness(LedsOn.Value ? LedBrightness.Value : 0f);
        }
        if (PanelLight != null)
        {
            PanelLight.UseGameColor = PanelFromGame.Value;
            PanelLight.Brightness = PanelBrightness.Value;
        }
        RenderingServer.GlobalShaderParameterSet(ReflectionStrength, Reflections.Value);
        if (GetNodeOrNull<CaptureIdleScreen>("../IdleScreen") is { } screen)
        {
            if (screen.DisplayMaterial is BaseMaterial3D material)
                Picture.Apply(material);
            screen.SetTint(Picture.AsColor());
            screen.IdleTimeout = IdleTimeout.Value;
        }
        GetNodeOrNull<RingMirror>("../Mirror")?.SetTint(Picture.AsColor());
        if (CabinetLight != null)
            CabinetLight.LightEnergy = _cabinetLightEnergy * CabinetLightBrightness.Value;

        Game.Apply(Capture, TouchSerial?.RightEndpoint, TouchSerial?.LeftEndpoint);
        Board.Apply();
        if (CircleFit != null)
            CircleFit.Enabled = FitPicture.Value;
        if (Banner != null)
            Banner.Mode = (ScoreBanner.When)ShowStatistics.Value;
        Capture?.Set("target_fps_limit", CaptureFps[CaptureFpsLimit.Value]);
    }
}
