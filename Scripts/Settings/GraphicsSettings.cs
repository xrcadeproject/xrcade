using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Worlds;

namespace Xrcade.Settings;

/// <summary>
/// "Graphics" settings page: sharpness, effects and colours, applied to the viewports and to the loaded
/// world's own copy of its Environment. Colours start from what the room itself asks for.
/// Lens effects cover only the desktop picture, never the headset, where they are unpleasant.
/// </summary>
public partial class GraphicsSettings : Node, ISettingsPage
{
    public const string Section = "graphics";

    private static readonly StringName Vignette = "vignette", Grain = "grain", Fringe = "fringe";

    private const int CustomPreset = 4;
    private static readonly float[] RefreshRates = { 144, 72, 80, 90, 120 };
    /// <summary>Pixels a simpler model may differ from the full one.</summary>
    private static readonly float[] LodPixels = { 4f, 1f, 0f };

    public static readonly ChoiceSetting Preset = new()
    {
        Path = "graphics.preset", Label = "Preset",
        Options = new[] { "Fast", "Balanced", "High", "Ultra", "Custom" }, Default = 1,
    };
    public static readonly ChoiceSetting Smoothing = new()
    {
        Path = "graphics.edge_smoothing", Label = "Edge smoothing",
        Options = new[] { "Off", "2x", "4x", "8x" }, Default = 2,
    };
    public static readonly FloatSetting RenderScale = new()
    {
        Path = "graphics.render_scale", Label = "Resolution", Unit = "%", Format = "0",
        Min = 50f, Max = 150f, Step = 5f, Default = 100f,
    };
    public static readonly ChoiceSetting RefreshRate = new()
    {
        Path = "graphics.refresh_rate", Label = "Headset refresh rate",
        Options = new[] { "Highest", "72 Hz", "80 Hz", "90 Hz", "120 Hz" }, Default = 0, Enabled = () => InHeadset,
        Hint = "Uses the next lower rate when the headset does not have this one.",
    };
    public static readonly ChoiceSetting ModelDetail = new()
    {
        Path = "graphics.model_detail", Label = "Distant models",
        Options = new[] { "Simple", "Normal", "Full" }, Default = 1,
    };
    public static readonly ChoiceSetting Foveation = new()
    {
        Path = "graphics.foveation", Label = "Foveated rendering",
        Options = new[] { "Off", "Low", "Medium", "High" }, Default = 3, Enabled = CanFoveate,
    };
    public static readonly BoolSetting FoveationDynamic = new()
    {
        Path = "graphics.foveation_dynamic", Label = "Adapt to load", Default = true,
        Enabled = () => CanFoveate() && Foveation.Value > 0,
    };
    public static readonly BoolSetting VSync = new()
    {
        Path = "graphics.vsync", Label = "Desktop V-Sync", Default = true, Enabled = () => !InHeadset,
    };

    public static readonly BoolSetting Glow = new() { Path = "graphics.glow", Label = "Glow", Default = true };
    public static readonly FloatSetting GlowStrength = Times("glow_strength", "Glow strength", 0.1f, 3f, 1.2f, () => Glow.Value);
    public static readonly FloatSetting GlowThreshold = Times("glow_threshold", "Glow starts at brightness", 0.5f, 1.5f, 0.9f, () => Glow.Value);
    public static readonly FloatSetting GlowHaze = Times("glow_haze", "Glow haze", 0f, 0.5f, 0.12f, () => Glow.Value, 0.02f);
    public static readonly BoolSetting Shade = new() { Path = "graphics.contact_shadows", Label = "Contact shadows", Default = false };
    public static readonly FloatSetting ShadeStrength = Times("contact_shadow_strength", "Shadow strength", 0.2f, 6f, 3f, () => Shade.Value);
    public static readonly FloatSetting ShadeSize = new()
    {
        Path = "graphics.contact_shadow_size", Label = "Shadow size", Unit = "cm", Format = "0",
        Min = 5f, Max = 100f, Step = 5f, Default = 30f, Enabled = () => Shade.Value,
    };

    public static readonly ChoiceSetting Look = new()
    {
        Path = "graphics.look", Label = "Look",
        Options = new[] { "Room's own", "Plain", "Film", "Strong", "Soft" }, Default = 0,
    };
    public static readonly FloatSetting Exposure = Times("exposure", "Exposure", 0.4f, 2.5f, 1f);
    public static readonly FloatSetting Brightness = Times("brightness", "Brightness", 0.5f, 1.5f, 1f);
    public static readonly FloatSetting Contrast = Times("contrast", "Contrast", 0.5f, 1.5f, 1f);
    public static readonly FloatSetting Saturation = Times("saturation", "Saturation", 0f, 2f, 1f);

    public static readonly FloatSetting VignetteAmount = Percent("vignette", "Dark corners");
    public static readonly FloatSetting GrainAmount = Percent("film_grain", "Film grain");
    public static readonly FloatSetting FringeAmount = Percent("colour_fringes", "Colour fringes");

    /// <summary>What a quality level sets: smoothing, resolution, glow, contact shadows.</summary>
    private static readonly (int Smoothing, float Scale, bool Glow, bool Shade)[] Levels =
    {
        (1, 100f, false, false), (2, 100f, true, false), (2, 100f, true, true), (3, 120f, true, true),
    };

    private static readonly string[] LevelPaths = { Smoothing.Path, RenderScale.Path, Glow.Path, Shade.Path };

    /// <summary>What the loaded room asked for before any setting was applied.</summary>
    private readonly record struct RoomLook(Godot.Environment.ToneMapper Mapper, float Exposure, bool Adjusted,
        float Brightness, float Contrast, float Saturation);

    private WorldLoader _world;
    private XRStartup _headset;
    private Godot.Environment _environment;
    private RoomLook _room;
    private bool _applyingLevel;
    private bool _pending;
    private CanvasLayer _lens;
    private ShaderMaterial _lensMaterial;

    public string SettingsTitle => "Graphics";
    public string SettingsIcon => UI.Icons.Graphics;
    public int SettingsOrder => 5;
    public string SettingsSection => Section;

    public IEnumerable<SettingDef> GetSettings() => new SettingDef[]
    {
        new TabBreak("Quality"), Preset, RenderScale, Smoothing, RefreshRate,
        new FoldSetting("Advanced"), ModelDetail, Foveation, FoveationDynamic, VSync,
        new TabBreak("Effects"), Glow, GlowStrength, Shade, ShadeStrength,
        new FoldSetting("Fine tuning"), GlowThreshold, GlowHaze, ShadeSize,
        new TabBreak("Colours"), Look, Exposure, Brightness, Contrast, Saturation,
        new TabBreak("Desktop lens"), VignetteAmount, GrainAmount, FringeAmount,
    };

    private static bool InHeadset => (Engine.GetMainLoop() as SceneTree)?.Root is { UseXR: true };

    private static OpenXRInterface Headset => XRServer.FindInterface("OpenXR") as OpenXRInterface;

    private static bool CanFoveate() => InHeadset && Headset is { } xr && xr.IsFoveationSupported();

    private static FloatSetting Times(string name, string label, float min, float max, float value,
        Func<bool> enabled = null, float step = 0.05f) => new()
    {
        Path = $"{Section}.{name}", Label = label, Percent = true,
        Min = min, Max = max, Step = step, Default = value, Enabled = enabled,
    };

    private static FloatSetting Percent(string name, string label) => new()
    {
        Path = $"{Section}.{name}", Label = label, Unit = "%", Format = "0", MinText = "Off",
        Min = 0f, Max = 100f, Step = 5f, Default = 0f,
    };

    public override void _EnterTree()
    {
        AddToGroup(ISettingsPage.Group);
        Config.Changed += OnChanged;
        SpectatorCamera.ViewChanged += OnSpectatorViewChanged;
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnChanged;
        SpectatorCamera.ViewChanged -= OnSpectatorViewChanged;
        if (IsInstanceValid(_lens))
            _lens.QueueFree();
    }

    public override void _Ready() => Callable.From(Setup).CallDeferred();

    private void Setup()
    {
        _headset = NodeFinder.FindFirst<XRStartup>(GetTree().CurrentScene ?? GetTree().Root);
        _world = NodeFinder.FindFirst<WorldLoader>(GetTree().CurrentScene ?? GetTree().Root);
        if (_world != null)
        {
            _world.WorldLoaded += _ => TakeRoom();
            TakeRoom();
        }
        ApplyAll();
    }

    private void OnChanged(string path)
    {
        if (path == Preset.Path && !_applyingLevel && Preset.Value < Levels.Length)
            ApplyLevel(Levels[Preset.Value]);
        else if (LevelPaths.Contains(path) && !_applyingLevel)
            NameLevel();
        // The spectator camera moves between windows, and the lens follows it.
        if (path != Section && !path.StartsWith(Section + ".", StringComparison.Ordinal)
            && !path.StartsWith(SpectatorCamera.Section, StringComparison.Ordinal))
            return;
        if (_pending)
            return;
        _pending = true;
        Callable.From(ApplyAll).CallDeferred();
    }

    /// <summary>The view the spectator draws into appeared or went away: its smoothing and lens follow it.</summary>
    private void OnSpectatorViewChanged() => OnChanged(SpectatorCamera.Section);

    private void ApplyLevel((int Smoothing, float Scale, bool Glow, bool Shade) level)
    {
        _applyingLevel = true;
        (Smoothing.Value, RenderScale.Value, Glow.Value, Shade.Value) = level;
        _applyingLevel = false;
    }

    /// <summary>Shows which quality level the values amount to after one was changed by hand.</summary>
    private void NameLevel()
    {
        int level = Array.IndexOf(Levels, (Smoothing.Value, RenderScale.Value, Glow.Value, Shade.Value));
        level = level < 0 ? CustomPreset : level;
        if (level == Preset.Value)
            return;
        _applyingLevel = true;
        Preset.Value = level;
        _applyingLevel = false;
    }

    private void TakeRoom()
    {
        _environment = _world.Environment;
        if (_environment == null)
            return;
        _room = new RoomLook(_environment.TonemapMode, _environment.TonemapExposure, _environment.AdjustmentEnabled,
            _environment.AdjustmentBrightness, _environment.AdjustmentContrast, _environment.AdjustmentSaturation);
        ApplyEnvironment();
    }

    private void ApplyAll()
    {
        _pending = false;
        if (!IsInsideTree())
            return;
        ApplyViewports();
        ApplyEnvironment();
        ApplyLens();
    }

    private void ApplyViewports()
    {
        var smoothing = (Viewport.Msaa)Smoothing.Value;
        Window main = GetTree().Root;
        float scale = RenderScale.Value / 100f;
        main.Msaa3D = smoothing;
        main.MeshLodThreshold = LodPixels[ModelDetail.Value];
        if (SpectatorView is { } view)
        {
            view.Msaa3D = smoothing;
            view.MeshLodThreshold = LodPixels[ModelDetail.Value];
        }
        if (main.UseXR)
        {
            // Never the RenderTargetSizeMultiplier of a running headset: it replaces the headset's pictures or uses
            // only a corner of them, and the view came out stretched and out of place.
            main.Scaling3DScale = scale / XRStartup.PictureScale;
            if (_headset != null && _headset.MaximumRefreshRate != RefreshRates[RefreshRate.Value])
            {
                _headset.MaximumRefreshRate = RefreshRates[RefreshRate.Value];
                _headset.ApplyRefreshRate();
            }
            if (Headset is { } xr && xr.IsFoveationSupported())
                (xr.FoveationLevel, xr.FoveationDynamic) = (Foveation.Value, FoveationDynamic.Value);
            return;
        }
        main.Scaling3DScale = scale;
        DisplayServer.WindowSetVsyncMode(VSync.Value ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled);
    }

    private void ApplyEnvironment()
    {
        if (_environment == null)
            return;
        _environment.TonemapMode = Look.Value switch
        {
            1 => Godot.Environment.ToneMapper.Linear,
            2 => Godot.Environment.ToneMapper.Filmic,
            3 => Godot.Environment.ToneMapper.Aces,
            4 => Godot.Environment.ToneMapper.Agx,
            _ => _room.Mapper,
        };
        _environment.TonemapExposure = _room.Exposure * Exposure.Value;

        // Switched on only when it changes something: the pass costs GPU time.
        _environment.AdjustmentEnabled = _room.Adjusted || Brightness.Value != 1f || Contrast.Value != 1f || Saturation.Value != 1f;
        _environment.AdjustmentBrightness = (_room.Adjusted ? _room.Brightness : 1f) * Brightness.Value;
        _environment.AdjustmentContrast = (_room.Adjusted ? _room.Contrast : 1f) * Contrast.Value;
        _environment.AdjustmentSaturation = (_room.Adjusted ? _room.Saturation : 1f) * Saturation.Value;

        _environment.GlowEnabled = Glow.Value;
        _environment.GlowIntensity = GlowStrength.Value;
        _environment.GlowHdrThreshold = GlowThreshold.Value;
        _environment.GlowBloom = GlowHaze.Value;

        _environment.SsaoEnabled = Shade.Value;
        _environment.SsaoIntensity = ShadeStrength.Value;
        _environment.SsaoRadius = ShadeSize.Value / 100f;
    }

    private static Viewport SpectatorView =>
        SpectatorCamera.Instance?.Camera is { } camera && camera.IsInsideTree() ? camera.GetViewport() : null;

    private void ApplyLens()
    {
        Viewport view = InHeadset ? SpectatorView : GetTree().Root;
        bool wanted = view != null && !(view is Window { UseXR: true })
            && (VignetteAmount.Value > 0 || GrainAmount.Value > 0 || FringeAmount.Value > 0);
        if (!IsInstanceValid(_lens))
            _lens = null;
        if (_lens != null && (!wanted || _lens.GetParent() != view))
        {
            _lens.QueueFree();
            _lens = null;
        }
        if (!wanted)
            return;
        if (_lens == null)
        {
            _lensMaterial = new ShaderMaterial { Shader = GD.Load<Shader>("res://Scripts/Settings/lens.gdshader") };
            var glass = new ColorRect { Material = _lensMaterial, MouseFilter = Control.MouseFilterEnum.Ignore };
            glass.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            _lens = new CanvasLayer { Name = "Lens", Layer = -1 };
            _lens.AddChild(glass);
            view.AddChild(_lens);
        }
        _lensMaterial.SetShaderParameter(Vignette, VignetteAmount.Value / 100f);
        _lensMaterial.SetShaderParameter(Grain, GrainAmount.Value / 100f);
        _lensMaterial.SetShaderParameter(Fringe, FringeAmount.Value / 100f);
    }
}
