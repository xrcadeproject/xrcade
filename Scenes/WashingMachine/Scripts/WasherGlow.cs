using System.Linq;
using Godot;
using Xrcade.GameState;
using Xrcade.Settings;
using Xrcade.WashingMachine;

/// <summary>
/// Passes the light levels and light box colours the game sends, and the brightness setting, to the
/// cabinet's materials, so its translucent parts glow together with the lights.
/// </summary>
public partial class WasherGlow : Node
{
    private static readonly StringName BodyLight = "body_light", SideLight = "side_light", RingLight = "ring_light",
        TopLight = "top_light", TopColorP1 = "top_color_p1", TopColorP2 = "top_color_p2", ButtonLight = "button_light";
    private const float MaxButtonLight = 4f; // the highest button brightness setting

    [Export] public WasherLightSerial Player1, Player2;
    /// <summary>Materials of the parts only one player has.</summary>
    [Export] public ShaderMaterial Player1Material, Player2Material;
    /// <summary>Material of the parts between and around the players.</summary>
    [Export] public ShaderMaterial SharedMaterial;
    /// <summary>Material of the plates over the upper screens, which mirror the light box.</summary>
    [Export] public ShaderMaterial GlassMaterial;

    private readonly WasherTopLight _top = new();
    private readonly Vector3[] _buttonsP1 = new Vector3[WasherButtonLights.Count], _buttonsP2 = new Vector3[WasherButtonLights.Count];
    private GameStateSource _game;
    private LedFeed _feed;
    private Levels _shown;
    private float _brightness;
    private bool _written, _ringP1, _ringP2;

    private readonly record struct Levels(Vector2 Body, Vector2 Side, Vector2 Ring, float Top, Vector3 TopP1, Vector3 TopP2);

    public override void _EnterTree()
    {
        Config.Changed += OnConfigChanged;
        ReadBrightness();
    }

    private void OnConfigChanged(string path)
    {
        if (path.StartsWith("washer", System.StringComparison.Ordinal))
            ReadBrightness();
    }

    // Kept, because looking a setting up allocates.
    private void ReadBrightness() => _brightness = WasherSettings.LightsOn.Value ? WasherSettings.CabinetBrightness.Value : 0f;

    // Every cabinet scene has its GameStateSource directly below the root, like this node.
    public override void _Ready() => _game = GetParent().GetChildren().OfType<GameStateSource>().FirstOrDefault();

    public override void _Process(double delta)
    {
        var feed = _game?.GameLeds;
        if (feed != _feed)
        {
            _feed = feed;
            if (feed != null && !WasherTopLight.Fits(feed.Layout))
                GD.PushWarning($"{Name}: the game's profile has {feed.Layout.Count} LEDs, the light box needs {WasherTopLight.Players}");
        }
        _top.Update(feed, (float)delta);

        Write(new Levels(
            new Vector2(Level(Player1?.BodyLight), Level(Player2?.BodyLight)) * _brightness,
            new Vector2(Level(Player1?.SideLight), Level(Player2?.SideLight)) * _brightness,
            new Vector2(Ring(Player1, ref _ringP1), Ring(Player2, ref _ringP2)) * _brightness,
            _brightness, TopColors.P1, TopColors.P2));
        ShowButtons(Player1, Player1Material, _buttonsP1);
        ShowButtons(Player2, Player2Material, _buttonsP2);
    }

    // The materials are shared with the next instance of the scene: hand them back as they were saved.
    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        _top.Dispose();
        _written = false;
        Write(new Levels(Vector2.One, Vector2.One, Vector2.One, 1f, Vector3.One, Vector3.One));
        _written = false;
        Clear(Player1Material, _buttonsP1);
        Clear(Player2Material, _buttonsP2);
    }

    // The button LEDs also shine through the shell beside each button.
    private static void ShowButtons(WasherLightSerial player, ShaderMaterial material, Vector3[] shown)
    {
        if (player == null || material == null)
            return;
        bool changed = false;
        for (int i = 0; i < shown.Length; i++)
        {
            Vector3 light = (player.ButtonColors[i] * player.ButtonEmissionMultiplier).Clamp(0f, MaxButtonLight);
            changed |= light != shown[i];
            shown[i] = light;
        }
        if (!changed)
            return;
        using Variant value = shown; // frees its native copy now, not at the next garbage collection
        material.SetShaderParameter(ButtonLight, value);
    }

    /// <summary>Colours of the light box on top.</summary>
    public (Vector3 P1, Vector3 P2) TopColors => TopFromElsewhere ?? (Rgb(_top[0]), Rgb(_top[1]));

    /// <summary>Colours that arrived from another PC, shown in place of the own game's. Null: none.</summary>
    public (Vector3 P1, Vector3 P2)? TopFromElsewhere { get; set; }

    private static void Clear(ShaderMaterial material, Vector3[] shown)
    {
        System.Array.Clear(shown);
        material?.SetShaderParameter(ButtonLight, shown);
    }

    private static float Level(Light3D light) => light?.LightColor.R ?? 0f;

    // The screen light stays black until the game sends a level. Until then the ring glows with the body.
    private static float Ring(WasherLightSerial player, ref bool heard)
    {
        float level = Level(player?.DisplayLight);
        heard |= level > 0f;
        return heard ? level : Level(player?.BodyLight);
    }

    private static Vector3 Rgb(System.Numerics.Vector3 color) => new(color.X, color.Y, color.Z);

    private void Write(Levels now)
    {
        if (!_written || now.Body != _shown.Body)
        {
            Player1Material?.SetShaderParameter(BodyLight, new Vector2(now.Body.X, now.Body.X));
            Player2Material?.SetShaderParameter(BodyLight, new Vector2(now.Body.Y, now.Body.Y));
            SharedMaterial?.SetShaderParameter(BodyLight, now.Body);
        }
        if (!_written || now.Ring != _shown.Ring)
        {
            Player1Material?.SetShaderParameter(RingLight, new Vector2(now.Ring.X, now.Ring.X));
            Player2Material?.SetShaderParameter(RingLight, new Vector2(now.Ring.Y, now.Ring.Y));
            SharedMaterial?.SetShaderParameter(RingLight, now.Ring);
            Player1?.SetRingLight(now.Ring.X);
            Player2?.SetRingLight(now.Ring.Y);
        }
        if (!_written || now.Side != _shown.Side)
            SetAll(SideLight, now.Side);
        if (!_written || now.Top != _shown.Top)
            SetTop(TopLight, now.Top);
        if (!_written || now.TopP1 != _shown.TopP1)
            SetTop(TopColorP1, now.TopP1);
        if (!_written || now.TopP2 != _shown.TopP2)
            SetTop(TopColorP2, now.TopP2);
        (_shown, _written) = (now, true);
    }

    private void SetTop(StringName name, Variant value)
    {
        SetAll(name, value);
        GlassMaterial?.SetShaderParameter(name, value);
    }

    private void SetAll(StringName name, Variant value)
    {
        Player1Material?.SetShaderParameter(name, value);
        Player2Material?.SetShaderParameter(name, value);
        SharedMaterial?.SetShaderParameter(name, value);
    }
}
