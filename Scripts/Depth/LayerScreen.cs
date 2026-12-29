using System;
using System.Collections.Generic;
using Godot;

namespace Xrcade.Depth;

/// <summary>
/// Shows the layers of a flat game's picture on one screen: every layer at its depth in the opening, drawn over
/// the screen's material with <see cref="MeshInstance3D.MaterialOverlay"/>, like <see cref="DepthScreen"/>.
/// </summary>
[GlobalClass]
public partial class LayerScreen : Node
{
    private const string ShaderPath = "res://Scripts/Depth/layer_screen.gdshader";
    private const float IdealDistance = 0.55f;
    private const double DepthRiseSeconds = 0.4;

    /// <summary>Mesh that shows the picture.</summary>
    [Export] public MeshInstance3D Screen;
    /// <summary>Middle of the opening. Its local x is right, y is up and +z points to the player.</summary>
    [Export] public Node3D Opening;
    /// <summary>Radius of the opening in metres.</summary>
    [Export] public float OpeningRadius = 0.28f;
    /// <summary>How far the farthest layer lies behind the glass in metres.</summary>
    [Export(PropertyHint.Range, "0,1,0.001")] public float TotalDepth = 0.15f;
    /// <summary>How far the farthest layer may move in the picture, in metres.</summary>
    [Export(PropertyHint.Range, "0,1,0.001")] public float MaxShift = 0.12f;
    /// <summary>The part of the window that belongs to this screen, 0..1. Two players share one window.</summary>
    [Export] public Rect2 Region = new(0f, 0f, 1f, 1f);

    /// <summary>The material the screen uses now. Its uv scale, offset and emission say how the picture lies.</summary>
    public BaseMaterial3D Material { get; private set; }
    /// <summary>The atlas of the hook, null while there is no picture.</summary>
    public Texture2D Atlas { get; set; }
    /// <summary>The capture's texture. An idle picture is not this one, and then the layers stay off.</summary>
    public Texture2D GameTexture { get; set; }
    /// <summary>The part of the window the atlas covers.</summary>
    public Rect2 Area { get; set; } = new(0f, 0f, 1f, 1f);
    /// <summary>Tiles in <see cref="Atlas"/>, layer 0 is the background.</summary>
    public int LayerCount { get; set; }
    public int LayerColumns { get; set; } = 1;
    /// <summary>Pixels of one tile in <see cref="Atlas"/>.</summary>
    public Vector2I TileSize { get; set; }
    /// <summary>The layer facts as one value: count, columns and depths.</summary>
    public Godot.Collections.Dictionary Layers => new()
    {
        ["count"] = LayerCount,
        ["columns"] = LayerColumns,
        ["depths"] = LayerDepths,
    };
    /// <summary>Depth of each layer, 1 is the back and 0 the glass. Always <see cref="DepthBlock.MaxLayers"/> long.</summary>
    public float[] LayerDepths
    {
        get => _depths;
        set
        {
            if (value != null && value.Length == _depths.Length && SameDepths(value, _depths))
                return;
            _depths = new float[DepthBlock.MaxLayers];
            Array.Copy(value ?? Array.Empty<float>(), _depths, Math.Min(value?.Length ?? 0, _depths.Length));
        }
    }
    /// <summary>Goes up in the hook when draws get other layers; a change starts the depth rise.</summary>
    public int PlanId { get; set; }
    /// <summary>True while the hook uses the layer rules instead of the learned split.</summary>
    public bool RulesActive { get; set; }

    private readonly Dictionary<string, Variant> _uniforms = new();
    private readonly ScreenMapping _mapping = new();
    private float[] _depths = new float[DepthBlock.MaxLayers];
    private readonly float[] _appliedDepths = new float[DepthBlock.MaxLayers];
    private ShaderMaterial _overlay;
    private bool _warned;
    private bool _shaderMissing;
    private Texture2D _lastAtlas;
    private int _lastPlanId;
    private bool _lastRulesActive;
    private float _depthRise = 1f;

    /// <summary>True while the overlay is drawn instead of the plain screen.</summary>
    public bool IsShown() => CanShow();

    public override void _Ready()
    {
        SetProcess(true);
        Refresh(0);
    }

    public override void _Process(double delta) => Refresh(delta);

    public override void _ExitTree()
    {
        if (Screen != null && Screen.MaterialOverlay == _overlay)
            Screen.MaterialOverlay = null;
    }

    private void Refresh(double delta)
    {
        bool atlasAppeared = Atlas != null && _lastAtlas == null;
        _lastAtlas = Atlas;
        if (atlasAppeared || PlanId != _lastPlanId || RulesActive != _lastRulesActive)
        {
            _lastPlanId = PlanId;
            _lastRulesActive = RulesActive;
            _depthRise = 0f;
        }
        if (_depthRise < 1f)
            _depthRise = Math.Min(1f, _depthRise + (float)(delta / DepthRiseSeconds));

        Material = Screen?.GetActiveMaterial(0) as BaseMaterial3D;
        if (Screen == null || Material == null || Opening == null)
        {
            WarnOnce("screen, material or opening not set, the layer picture is off.");
            Hide();
            return;
        }

        if (!EnsureOverlay())
        {
            Hide();
            return;
        }

        bool show = CanShow();
        if (show)
        {
            UpdateUniforms();
            if (Screen.MaterialOverlay != _overlay)
                Screen.MaterialOverlay = _overlay;
        }
        else if (Screen.MaterialOverlay == _overlay)
        {
            // The depth screen shares this mesh: only its own overlay may be taken away.
            Screen.MaterialOverlay = null;
        }
    }

    private bool CanShow()
    {
        if (Atlas == null || TotalDepth <= 0f || LayerCount <= 0)
            return false;
        if (Screen == null || Material == null || Screen.Mesh == null || Screen.Mesh.GetSurfaceCount() == 0)
            return false;
        if (Screen.GetActiveMaterial(0) != Material)
            return false;
        if (GameTexture == null || Material.EmissionTexture != GameTexture)
            return false;
        return _overlay != null;
    }

    private bool EnsureOverlay()
    {
        if (_overlay != null)
            return true;
        if (_shaderMissing)
            return false;
        var shader = GD.Load<Shader>(ShaderPath);
        if (shader == null)
        {
            _shaderMissing = true;
            WarnOnce($"shader {ShaderPath} not found, the layer picture is off.");
            return false;
        }
        // Before the glass in front of the screen, which adds its reflections.
        _overlay = new ShaderMaterial { Shader = shader, RenderPriority = -1 };
        return true;
    }

    private void Hide()
    {
        if (Screen != null && Screen.MaterialOverlay == _overlay)
            Screen.MaterialOverlay = null;
    }

    private void UpdateUniforms()
    {
        SetUniform("opening_from_world", Opening.GlobalTransform.AffineInverse());
        SetUniform("atlas", Atlas);
        SetUniform("uv_scale", new Vector2(Material.Uv1Scale.X, Material.Uv1Scale.Y));
        SetUniform("uv_offset", new Vector2(Material.Uv1Offset.X, Material.Uv1Offset.Y));
        SetUniform("atlas_area", new Vector4(Area.Position.X, Area.Position.Y, Area.Size.X, Area.Size.Y));
        SetUniform("region", new Vector4(Region.Position.X, Region.Position.Y, Region.Size.X, Region.Size.Y));
        SetUniform("layer_count", LayerCount);
        SetUniform("layer_columns", Mathf.Max(LayerColumns, 1));
        SetUniform("tile_size", new Vector2(TileSize.X, TileSize.Y));
        if (_depthRise < 1f || !SameDepths(_depths, _appliedDepths))
        {
            for (int i = 0; i < _depths.Length; i++)
                _appliedDepths[i] = _depths[i] * _depthRise;
            SetUniform("layer_depths", _appliedDepths);
        }
        SetUniform("total_depth", TotalDepth);
        SetUniform("max_shift", MaxShift);
        SetUniform("ideal_distance", IdealDistance);
        SetUniform("emission_color", Material.Emission);
        SetUniform("emission_energy", Material.EmissionEnergyMultiplier);
        SetUniform("emission_operator", Material.EmissionOperator == BaseMaterial3D.EmissionOperatorEnum.Multiply ? 1 : 0);

        if (_mapping.TryGet(Screen, Opening, out var mapping))
        {
            Vector3 scale = Material.Uv1Scale;
            SetUniform("uv_per_metre", new Vector4(
                mapping.X * scale.X, mapping.Y * scale.Y, mapping.Z * scale.X, mapping.W * scale.Y));
        }
    }

    private void SetUniform(string name, Variant value)
    {
        if (_uniforms.TryGetValue(name, out var old) && old.Equals(value))
            return;
        _uniforms[name] = value;
        _overlay.SetShaderParameter(name, value);
    }

    private void WarnOnce(string message)
    {
        if (_warned)
            return;
        _warned = true;
        GD.PushWarning($"{Name}: {message}");
    }

    private static bool SameDepths(float[] a, float[] b)
    {
        for (int i = 0; i < DepthBlock.MaxLayers; i++)
            if (a[i] != b[i])
                return false;
        return true;
    }
}
