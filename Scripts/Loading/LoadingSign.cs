using System;
using System.Collections.Generic;
using Godot;
using Xrcade.Settings;
using Xrcade.UI;

namespace Xrcade.Loading;

/// <summary>Holds loading signs and fades outside the loaders' own child lists.</summary>
public static class LoadingFx
{
    /// <summary>The window takes no children while its first scene is still coming in; the autoload does.</summary>
    internal static Node Parent(SceneTree tree) => Api.XRCadeApi.Instance is { } api && api.IsInsideTree() ? api : tree.Root;

    public static Node3D Host(Node context)
    {
        Node root = Parent(context.GetTree());
        var host = root.GetNodeOrNull<Node3D>("LoadingFx");
        if (host == null || !GodotObject.IsInstanceValid(host))
        {
            host = new Node3D { Name = "LoadingFx" };
            root.AddChild(host);
        }
        return host;
    }
}

/// <summary>
/// A ring of 12 short off-white bars, turning while a job takes longer than
/// <see cref="ShowAfterSeconds"/> and staying for at least <see cref="MinShowSeconds"/>.
/// Drawn by a time shader, so the turn keeps its pace when a frame is late.
/// </summary>
public partial class LoadingSign : Node3D
{
    public const int Bars = 12;
    public const float ShowAfterSeconds = 0.25f;
    public const float MinShowSeconds = 0.4f;
    /// <summary>Width of the sign at a cabinet, in metres.</summary>
    public const float CabinetWidth = 0.25f;
    public const float CabinetHeight = 1.2f;
    public const float RoomDistance = 1.5f, RoomBelowEyes = 0.25f;

    /// <summary>All signs in the tree, for the corner sign on the PC window.</summary>
    public static readonly List<LoadingSign> All = new();

    private const float OuterRadius = 0.5f, InnerRadius = 0.29f, BarHalfWidth = 0.035f;

    private const string SignShader = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, depth_test_disabled, depth_draw_never, shadows_disabled, fog_disabled;
        uniform vec4 color : source_color = vec4(0.953, 0.941, 0.922, 1.0);
        uniform float speed = 2.6;
        uniform float opacity : hint_range(0.0, 1.0) = 1.0;
        void vertex() {
            float a = TIME * speed;
            float c = cos(a);
            float s = sin(a);
            VERTEX.xy = mat2(vec2(c, s), vec2(-s, c)) * VERTEX.xy;
        }
        void fragment() {
            ALBEDO = color.rgb;
            ALPHA = color.a * opacity;
        }
        """;

    private static Mesh _mesh;
    private static Shader _shader;
    private MeshInstance3D _meshInstance;
    private ShaderMaterial _material;
    private bool _running;
    private bool _shown;
    private double _beganUs;
    private double _shownUs;
    private double _keepUntilUs;

    /// <summary>Width of the ring in metres.</summary>
    public float Width { get; set; } = CabinetWidth;
    /// <summary>The ring is being drawn now.</summary>
    public bool Showing => _shown;
    /// <summary>A job is running for this sign.</summary>
    public bool Running => _running;
    public double ShownTime => _shown && _beganUs > 0 ? Math.Max(0, (Time.GetTicksUsec() - _shownUs) / 1_000_000.0) : 0;
    public double RunningTime => _running && _beganUs > 0 ? Math.Max(0, (Time.GetTicksUsec() - _beganUs) / 1_000_000.0) : 0;
    public double KeepRemaining => _shown ? Math.Max(0, (_keepUntilUs - Time.GetTicksUsec()) / 1_000_000.0) : 0;

    public static double NowSeconds => Time.GetTicksUsec() / 1_000_000.0;

    public override void _EnterTree() => All.Add(this);

    public override void _ExitTree() => All.Remove(this);

    public override void _Ready()
    {
        BuildVisual();
        Visible = false;
        SetProcess(true);
    }

    private void BuildVisual()
    {
        if (_meshInstance != null)
            return;
        _shader ??= new Shader { Code = SignShader };
        _mesh ??= BuildMesh();
        _material = new ShaderMaterial { Shader = _shader, RenderPriority = 30 };
        _material.SetShaderParameter("color", VrTheme.Text);
        _meshInstance = new MeshInstance3D
        {
            Name = "Ring",
            Mesh = _mesh,
            MaterialOverride = _material,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Scale = Vector3.One * Width,
        };
        AddChild(_meshInstance);
    }

    private static Mesh BuildMesh()
    {
        var mesh = new ArrayMesh();
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        var vertices = new List<Vector3>();
        for (int i = 0; i < Bars; i++)
        {
            float angle = Mathf.Tau * i / Bars;
            Vector3 radial = new(Mathf.Cos(angle), Mathf.Sin(angle), 0);
            Vector3 tangent = new Vector3(-Mathf.Sin(angle), Mathf.Cos(angle), 0) * BarHalfWidth;
            Vector3 innerLeft = radial * InnerRadius - tangent;
            Vector3 innerRight = radial * InnerRadius + tangent;
            Vector3 outerLeft = radial * OuterRadius - tangent;
            Vector3 outerRight = radial * OuterRadius + tangent;
            vertices.Add(innerLeft); vertices.Add(innerRight); vertices.Add(outerRight);
            vertices.Add(innerLeft); vertices.Add(outerRight); vertices.Add(outerLeft);
        }
        arrays[(int)Mesh.ArrayType.Vertex] = vertices.ToArray();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    /// <summary>A job starts waiting on this sign.</summary>
    public void Begin()
    {
        BuildVisual();
        if (_running)
            return;
        _running = true;
        _beganUs = Time.GetTicksUsec();
    }

    /// <summary>The job finished normally: the sign stays at least <see cref="MinShowSeconds"/> once shown.</summary>
    public void End()
    {
        _running = false;
        if (!_shown)
            HideNow();
    }

    /// <summary>The job failed or was replaced: the sign goes away at once.</summary>
    public void HideNow()
    {
        _running = false;
        _shown = false;
        _beganUs = 0;
        _shownUs = 0;
        _keepUntilUs = 0;
        Visible = false;
    }

    /// <summary>Width of the ring, scaled mesh.</summary>
    public void SetWidth(float width)
    {
        Width = width;
        if (_meshInstance != null)
            _meshInstance.Scale = Vector3.One * width;
    }

    /// <summary>Tests and placement code: where the sign stands for a cabinet place.</summary>
    public static Vector3 AtCabinetPlace(Transform3D place) => place.Origin + Vector3.Up * CabinetHeight;

    public override void _Process(double delta)
    {
        UpdateTiming();
        if (_shown)
            FaceCamera();
    }

    private void UpdateTiming()
    {
        long now = (long)Time.GetTicksUsec();
        if (_running)
        {
            if (!_shown && (now - (long)_beganUs) >= (long)(ShowAfterSeconds * 1_000_000.0))
            {
                _shown = true;
                _shownUs = now;
                _keepUntilUs = now + MinShowSeconds * 1_000_000.0;
                Visible = true;
            }
        }
        else if (_shown && now >= (long)_keepUntilUs)
        {
            _shown = false;
            Visible = false;
        }
    }

    private void FaceCamera()
    {
        Camera3D camera = GetViewport()?.GetCamera3D();
        if (camera == null)
        {
            Node scene = GetTree().CurrentScene ?? GetTree().Root;
            camera = NodeFinder.FindFirst<XRCamera3D>(scene) ?? NodeFinder.FindFirst<XRCamera3D>(GetTree().Root);
        }
        if (camera == null)
            return;
        Vector3 to = camera.GlobalPosition - GlobalPosition;
        if (to.LengthSquared() < 1e-6f)
            return;
        Vector3 up = Vector3.Up;
        float alignment = Mathf.Abs(to.Normalized().Dot(up));
        if (alignment > 0.999f)
        {
            up = camera.GlobalBasis.Z;
            if (Mathf.Abs(to.Normalized().Dot(up)) > 0.999f)
                up = camera.GlobalBasis.X;
        }
        GlobalBasis = Basis.LookingAt(to, up);
    }
}

/// <summary>A small vector ring of bars for the panel cards and the corner of the PC window.</summary>
public partial class LoadingSign2D : Control
{
    private const int Bars = 12;

    private bool _running;
    private bool _shown;
    private double _beganUs;
    private double _shownUs;
    private double _keepUntilUs;

    public bool Showing => _shown;
    public bool Running => _running;
    public double RunningTime => _running && _beganUs > 0 ? Math.Max(0, (Time.GetTicksUsec() - _beganUs) / 1_000_000.0) : 0;

    public LoadingSign2D()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        FocusMode = FocusModeEnum.None;
        Visible = false;
    }

    public void Begin()
    {
        if (_running)
            return;
        _running = true;
        _beganUs = Time.GetTicksUsec();
        SetProcess(true);
    }

    public void End()
    {
        _running = false;
        if (!_shown)
            HideNow();
    }

    public void HideNow()
    {
        _running = false;
        _shown = false;
        _beganUs = 0;
        _shownUs = 0;
        _keepUntilUs = 0;
        Visible = false;
    }

    /// <summary>The corner sign follows the already timed 3D signs directly.</summary>
    public void Follow(bool show)
    {
        _running = show;
        _shown = show;
        Visible = show;
        if (show)
            QueueRedraw();
    }

    public override void _Ready()
    {
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        long now = (long)Time.GetTicksUsec();
        if (_running)
        {
            if (!_shown && (now - (long)_beganUs) >= (long)(LoadingSign.ShowAfterSeconds * 1_000_000.0))
            {
                _shown = true;
                _shownUs = now;
                _keepUntilUs = now + LoadingSign.MinShowSeconds * 1_000_000.0;
                Visible = true;
            }
        }
        else if (_shown && now >= (long)_keepUntilUs)
        {
            _shown = false;
            Visible = false;
        }
        if (_shown)
            QueueRedraw();
    }

    public override void _Draw()
    {
        Vector2 centre = Size * 0.5f;
        float radius = Mathf.Min(Size.X, Size.Y) * 0.46f;
        if (radius < 1f)
            return;
        float inner = radius * 0.52f;
        float width = Mathf.Max(2f, radius * 0.16f);
        double phase = Time.GetTicksMsec() / 1000.0 * 2.6;
        Color color = VrTheme.Text;
        for (int i = 0; i < Bars; i++)
        {
            float angle = (float)(phase + Mathf.Tau * i / Bars);
            Vector2 direction = new(Mathf.Cos(angle), Mathf.Sin(angle));
            DrawLine(centre + direction * inner, centre + direction * radius, color, width, true);
        }
    }
}
