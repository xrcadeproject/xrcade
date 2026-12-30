using Godot;
using Xrcade.Cabinets;

namespace Xrcade.Api;

/// <summary>
/// A screen that shows the cabinet's game. Use it as the screen itself (it is a mesh; without one it
/// makes a flat rectangle of <see cref="ScreenSize"/>), or let it draw on a part of a model with
/// <see cref="Target"/>. Several screens of one cabinet can show different parts of the game with
/// <see cref="Crop"/>; the game is captured once.
/// </summary>
[GlobalClass]
public partial class GameScreen : MeshInstance3D
{
    /// <summary>The game's picture arrived, or stopped and the idle picture is shown.</summary>
    [Signal] public delegate void live_changedEventHandler(bool live);

    /// <summary>Metres. Only without a mesh and a target.</summary>
    [Export] public Vector2 ScreenSize { get; set; } = new(0.8f, 0.45f);

    /// <summary>The part of the game's window to show, from 0 to 1: x, y, width, height.</summary>
    [Export]
    public Rect2 Crop
    {
        get => _crop;
        set { _crop = value; ApplyPicture(); }
    }

    /// <summary>Shown while the game is not running or sends no frames. Empty: black.</summary>
    [Export]
    public Texture2D IdlePicture
    {
        get => _idlePicture;
        set { _idlePicture = value; ApplyPicture(); }
    }

    /// <summary>Seconds without a new frame until the idle picture shows. 0: keep the last frame.</summary>
    [Export(PropertyHint.Range, "0,60,1,suffix:s")] public float IdleSeconds { get; set; } = 5f;

    [Export(PropertyHint.Range, "0,4,0.05")]
    public float Brightness
    {
        get => _brightness;
        set { _brightness = value; ApplyPicture(); }
    }

    [ExportGroup("Part of a model")]
    /// <summary>Mesh to draw on in place of this node.</summary>
    [Export] public MeshInstance3D Target { get; set; }
    [Export(PropertyHint.Range, "0,31,1")] public int Surface { get; set; }
    /// <summary>
    /// Own material. A StandardMaterial3D gets the picture as its emission. A ShaderMaterial gets
    /// "capture_texture" (sampler2D), "crop" (vec4: x, y, width, height) and "live" (bool).
    /// </summary>
    [Export] public Material ScreenMaterial { get; set; }

    [ExportGroup("Testing")]
    /// <summary>Executable name to use in place of the cabinet's game, for test scenes.</summary>
    [Export] public string GameProgramOverride { get; set; } = "";

    private Rect2 _crop = new(0, 0, 1, 1);
    private Texture2D _idlePicture;
    private float _brightness = 1f;
    private SharedCapture _capture;
    private Callable _onFrame;
    private Material _material;
    private double _sinceFrame;

    /// <summary>The game's picture is on the screen.</summary>
    public bool IsLive { get; private set; }

    /// <summary>The captured picture, for own materials. The object stays the same. Null before the first frame.</summary>
    public Texture2D GetTexture() => _capture?.Node.Get("texture").As<Texture2D>();

    /// <summary>Size of the game's picture in pixels, (0, 0) before the first frame.</summary>
    public Vector2I GetFrameSize() => _capture == null ? Vector2I.Zero : _capture.Node.Call("get_frame_size").AsVector2I();

    public override void _EnterTree()
    {
        _capture = SharedCapture.Take(this, GameProgramOverride);
        if (_capture == null)
        {
            XRCadeApi.Write(this, $"{Name}: the screen capture is not available", true);
            return;
        }
        _onFrame = Callable.From(OnFrame);
        _capture.Node.Connect("frame_received", _onFrame);
    }

    public override void _ExitTree()
    {
        if (_capture == null)
            return;
        if (IsInstanceValid(_capture.Node))
            _capture.Node.Disconnect("frame_received", _onFrame);
        _capture.Return();
        _capture = null;
        SetLive(false);
    }

    public override void _Ready()
    {
        if (Target == null && Mesh == null)
            Mesh = new QuadMesh { Size = ScreenSize };
        var screen = Target ?? this;
        int surfaces = screen.Mesh?.GetSurfaceCount() ?? 0;
        if (Surface >= surfaces)
        {
            XRCadeApi.Write(this, $"{Name}: {screen.Name} has no surface {Surface}", true);
            return;
        }
        // Own copy: the same scene can be in the room twice.
        _material = (Material)ScreenMaterial?.Duplicate() ?? new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, TextureRepeat = false,
        };
        screen.SetSurfaceOverrideMaterial(Surface, _material);
        ApplyPicture();
    }

    public override void _Process(double delta)
    {
        if (!IsLive)
            return;
        if (_capture != null && _capture.Node != null && GamePause.IsPaused(_capture.Node.Get("pid").AsInt32()))
        {
            _sinceFrame = 0;
            return;
        }
        if (IdleSeconds <= 0f)
            return;
        _sinceFrame += delta;
        if (_sinceFrame > IdleSeconds)
            SetLive(false);
    }

    private void OnFrame()
    {
        _sinceFrame = 0;
        if (!IsLive)
            SetLive(true);
    }

    private void SetLive(bool live)
    {
        if (IsLive == live)
            return;
        IsLive = live;
        ApplyPicture();
        EmitSignal(SignalName.live_changed, live);
    }

    private void ApplyPicture()
    {
        var picture = IsLive ? GetTexture() : _idlePicture;
        var part = IsLive ? _crop : new Rect2(0, 0, 1, 1);
        switch (_material)
        {
            case ShaderMaterial shader:
                shader.SetShaderParameter("capture_texture", picture);
                shader.SetShaderParameter("crop", new Vector4(part.Position.X, part.Position.Y, part.Size.X, part.Size.Y));
                shader.SetShaderParameter("live", IsLive);
                break;
            case BaseMaterial3D plain:
                plain.Uv1Scale = new Vector3(part.Size.X, part.Size.Y, 1f);
                plain.Uv1Offset = new Vector3(part.Position.X, part.Position.Y, 0f);
                float light = picture == null ? 0f : _brightness;
                if (ScreenMaterial == null)
                {
                    plain.AlbedoTexture = picture;
                    plain.AlbedoColor = new Color(light, light, light);
                }
                else
                {
                    plain.EmissionEnabled = true;
                    plain.EmissionTexture = picture;
                    plain.EmissionEnergyMultiplier = light;
                }
                break;
        }
    }
}
