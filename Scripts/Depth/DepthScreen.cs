using System.Collections.Generic;
using Godot;

namespace Xrcade.Depth;

/// <summary>
/// Makes the flat game picture on a cabinet screen recede behind the glass, with a different
/// picture for each eye. Draws over <see cref="Material"/> with <see cref="MeshInstance3D.MaterialOverlay"/>,
/// so the material and the capture that writes into it stay untouched.
/// </summary>
[GlobalClass]
public partial class DepthScreen : Node
{
    private const string ShaderPath = "res://Scripts/Depth/depth_screen.gdshader";
    private const float IdealDistance = 0.55f;

    /// <summary>The ProcessCapture node (addons/gpu_capture).</summary>
    [Export] public Node Capture;
    /// <summary>Mesh that shows the picture.</summary>
    [Export] public MeshInstance3D Screen;
    /// <summary>Material of <see cref="Screen"/>. Its emission texture is the picture.</summary>
    [Export] public BaseMaterial3D Material;
    /// <summary>Middle of the opening. Its local x is right, y is up and +z points to the player.</summary>
    [Export] public Node3D Opening;
    /// <summary>Radius of the opening in metres.</summary>
    [Export] public float OpeningRadius = 0.28f;

    /// <summary>0 off, 1 shape from the opening's radius, 2 nearness from <see cref="DepthTexture"/>.</summary>
    [Export(PropertyHint.Range, "0,2,1")]
    public int Mode
    {
        get => _mode;
        set
        {
            _mode = value;
            SetProcess(value != 0);
            if (value == 0)
                Hide();
        }
    }

    [Export(PropertyHint.Range, "0,1.5,0.01")] public float Strength = 1f;
    [Export(PropertyHint.Range, "0,0.3,0.001")] public float Convergence;
    [Export(PropertyHint.Range, "0,1,0.001")] public float MaxShift = 0.12f;
    [Export(PropertyHint.Range, "0,2,0.001")] public float MaxDepth = 0.85f;
    /// <summary>Nearness picture: R is the high, G the middle and B the low byte of a 24-bit value.</summary>
    [Export] public Texture2D DepthTexture;
    /// <summary>Nearness on the glass. What is nearer than this lies on the glass too.</summary>
    [Export] public float RimNearness = 1f;
    /// <summary>Scale (x, y) and offset (z, w) from a place in the picture to the place in <see cref="DepthTexture"/>.</summary>
    [Export] public Vector4 DepthPlace = new(1f, 1f, 0f, 0f);

    private readonly Dictionary<string, Variant> _uniforms = new();
    private int _mode;
    private ShaderMaterial _overlay;
    private bool _warned;
    private bool _shaderMissing;
    private readonly ScreenMapping _mapping = new();

    /// <summary>True while the overlay is drawn instead of the plain screen.</summary>
    public bool IsShown() => CanShow();

    public override void _Ready()
    {
        SetProcess(_mode != 0);
        if (_mode != 0)
            Refresh();
    }

    public override void _Process(double delta) => Refresh();

    private void Refresh()
    {
        if (Screen == null || Material == null || Opening == null)
        {
            WarnOnce("screen, material or opening not set, the depth picture is off.");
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
            // The layer screen shares this mesh: only its own overlay may be taken away.
            Screen.MaterialOverlay = null;
        }
    }

    public override void _ExitTree()
    {
        if (Screen != null && Screen.MaterialOverlay == _overlay)
            Screen.MaterialOverlay = null;
    }

    private bool CanShow()
    {
        if (Mode != 1 && Mode != 2)
            return false;
        if (Screen == null || Material == null || Screen.Mesh == null || Screen.Mesh.GetSurfaceCount() == 0)
            return false;
        if (Screen.GetActiveMaterial(0) != Material)
            return false;
        if (Material.EmissionTexture == null)
            return false;
        if (Mode == 2 && (DepthTexture == null || RimNearness <= 0f))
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
            WarnOnce($"shader {ShaderPath} not found, the depth picture is off.");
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
        SetUniform("picture", Material.EmissionTexture);
        SetUniform("emission_color", Material.Emission);
        SetUniform("emission_energy", Material.EmissionEnergyMultiplier);
        SetUniform("emission_operator", Material.EmissionOperator == BaseMaterial3D.EmissionOperatorEnum.Multiply ? 1 : 0);
        SetUniform("uv_scale", new Vector2(Material.Uv1Scale.X, Material.Uv1Scale.Y));
        SetUniform("uv_offset", new Vector2(Material.Uv1Offset.X, Material.Uv1Offset.Y));
        SetUniform("ideal_distance", IdealDistance);
        SetUniform("opening_radius", OpeningRadius);
        SetUniform("mode", Mode);
        SetUniform("strength", Strength);
        SetUniform("convergence", Convergence);
        SetUniform("max_shift", MaxShift);
        SetUniform("max_w", MaxDepth);
        SetUniform("rim_nearness", RimNearness);
        SetUniform("depth_place", DepthPlace);
        if (DepthTexture != null)
            SetUniform("depth_texture", DepthTexture);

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
}
