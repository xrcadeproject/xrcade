using System;
using Godot;
using Xrcade.Settings;

namespace Xrcade.Loading;

/// <summary>
/// The short fade to the dark grey of the start screen around a change of room: 0.15 s out and
/// 0.25 s in. A full-window rectangle covers the window; a sphere around the head covers both
/// eyes of a headset. Neither takes input, and both are hidden again when the fade ends.
/// </summary>
public partial class RoomFade : Node3D
{
    public const float OutSeconds = 0.15f;
    public const float InSeconds = 0.25f;

    private const string SphereShader = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, depth_test_disabled, depth_draw_never, shadows_disabled, fog_disabled;
        uniform vec4 color : source_color = vec4(0.121569, 0.121569, 0.121569, 1.0);
        uniform float opacity : hint_range(0.0, 1.0) = 0.0;
        void fragment() {
            ALBEDO = color.rgb;
            ALPHA = color.a * opacity;
        }
        """;

    private CanvasLayer _windowLayer;
    private ColorRect _rect;
    private MeshInstance3D _sphere;
    private ShaderMaterial _sphereMaterial;
    private bool _active;
    private double _startUs;
    private float _from, _to;
    private float _duration;
    private float _opacity;

    /// <summary>0 to 1 of the dark grey now.</summary>
    public float Opacity => _opacity;
    public bool IsActive => _windowLayer != null && _windowLayer.Visible;
    public bool IsOpaque => IsActive && _opacity >= 0.999f;
    public bool IsFadingIn => IsActive && _to < _from;
    public bool IsFadingOut => IsActive && _to > _from;
    public bool WindowVisible => _windowLayer != null && _windowLayer.Visible;
    public bool EyeSphereVisible => _sphere != null && _sphere.Visible;
    public Color FadeColor => StartScreen.Grey;

    public override void _Ready()
    {
        ProcessPriority = -100;
        _windowLayer = new CanvasLayer { Name = "FadeWindow", Layer = 95, Visible = false };
        AddChild(_windowLayer);
        _rect = new ColorRect
        {
            Name = "Cover",
            Color = StartScreen.Grey with { A = 0f },
            MouseFilter = Control.MouseFilterEnum.Ignore,
            FocusMode = Control.FocusModeEnum.None,
            Visible = false,
        };
        _rect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _windowLayer.AddChild(_rect);

        _sphereMaterial = new ShaderMaterial
        {
            Shader = new Shader { Code = SphereShader },
            RenderPriority = 100,
        };
        _sphere = new MeshInstance3D
        {
            Name = "FadeEyes",
            Mesh = new SphereMesh { Radius = 0.5f, Height = 1f, RadialSegments = 16, Rings = 8 },
            MaterialOverride = _sphereMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false,
        };
        AddChild(_sphere);
        SetProcess(false);
    }

    /// <summary>Fades to the grey in <see cref="OutSeconds"/>.</summary>
    public void FadeOut()
    {
        Start(_opacity, 1f, OutSeconds);
    }

    /// <summary>Fades back from the grey in <see cref="InSeconds"/>.</summary>
    public void FadeIn()
    {
        Start(_opacity, 0f, InSeconds);
    }

    /// <summary>Stops the fade at once and hides both covers (a cancelled change).</summary>
    public void Reset()
    {
        _active = false;
        _opacity = 0f;
        _from = _to = 0f;
        SetProcess(false);
        Apply(0f);
    }

    private void Start(float from, float to, float seconds)
    {
        if (!IsInsideTree())
            return;
        EnsureReady();
        _from = from;
        _to = to;
        _duration = Math.Max(0.001f, seconds);
        _startUs = Time.GetTicksUsec();
        _active = true;
        AttachSphereToCamera();
        SetProcess(true);
        Apply(from);
    }

    private void EnsureReady()
    {
        if (_windowLayer == null || !GodotObject.IsInstanceValid(_windowLayer))
        {
            _windowLayer = new CanvasLayer { Name = "FadeWindow", Layer = 95, Visible = false };
            AddChild(_windowLayer);
            _rect = new ColorRect
            {
                Name = "Cover", Color = StartScreen.Grey with { A = 0f }, MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false,
            };
            _rect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            _windowLayer.AddChild(_rect);
        }
        if (_sphere == null || !GodotObject.IsInstanceValid(_sphere))
        {
            _sphereMaterial = new ShaderMaterial { Shader = new Shader { Code = SphereShader }, RenderPriority = 100 };
            _sphere = new MeshInstance3D
            {
                Name = "FadeEyes",
                Mesh = new SphereMesh { Radius = 0.5f, Height = 1f, RadialSegments = 16, Rings = 8 },
                MaterialOverride = _sphereMaterial,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                Visible = false,
            };
            AddChild(_sphere);
        }
    }

    private void AttachSphereToCamera()
    {
        Camera3D camera = GetViewport()?.GetCamera3D()
            ?? NodeFinder.FindFirst<XRCamera3D>(GetTree().CurrentScene ?? GetTree().Root);
        if (camera == null)
            return;
        if (_sphere.GetParent() != camera)
        {
            _sphere.GetParent()?.RemoveChild(_sphere);
            camera.AddChild(_sphere);
            _sphere.Transform = Transform3D.Identity;
        }
    }

    public override void _Process(double delta)
    {
        if (!_active)
            return;
        double elapsed = (Time.GetTicksUsec() - _startUs) / 1_000_000.0;
        float t = Mathf.Clamp((float)(elapsed / _duration), 0f, 1f);
        float value = Mathf.Lerp(_from, _to, t);
        Apply(value);
        if (t < 1f)
            return;
        _active = false;
        Apply(_to);
        SetProcess(false);
    }

    private void Apply(float opacity)
    {
        _opacity = opacity;
        bool visible = opacity > 0.0005f;
        if (_windowLayer != null)
        {
            _windowLayer.Visible = visible;
            if (_rect != null)
            {
                _rect.Visible = visible;
                _rect.Color = StartScreen.Grey with { A = opacity };
            }
        }
        if (_sphere != null)
        {
            _sphere.Visible = visible;
            _sphereMaterial?.SetShaderParameter("opacity", opacity);
        }
    }
}
