using Godot;

namespace Xrcade.Avatars;

/// <summary>A picture of an avatar for the menu. It is drawn once whenever the look changes.</summary>
public partial class AvatarPicture : TextureRect
{
    private const float FieldOfView = 24, Distance = 2.35f, MiddleBelowEyes = 0.2f, Turn = 0.45f, HandSize = 0.035f;
    private static readonly Vector3[] HandsAt = { new(-0.29f, -0.33f, -0.1f), new(0.29f, -0.33f, -0.1f) };

    private readonly Vector2I _size;
    private AvatarLook _look;
    private SubViewport _viewport;
    private AvatarBody _body;
    private StandardMaterial3D _hands;

    public AvatarPicture() : this(new Vector2I(256, 256), AvatarLook.Mine) { }

    public AvatarPicture(Vector2I size, AvatarLook look)
    {
        (_size, _look) = (size, look);
        ExpandMode = ExpandModeEnum.IgnoreSize;
        StretchMode = StretchModeEnum.KeepAspectCentered;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public AvatarLook Look
    {
        set
        {
            if (value == _look)
                return;
            _look = value;
            Draw3D();
        }
    }

    public override void _Ready()
    {
        AddChild(_viewport = new SubViewport
        {
            Size = _size, OwnWorld3D = true, TransparentBg = true, Msaa3D = Viewport.Msaa.Msaa4X,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
        });
        _viewport.AddChild(new WorldEnvironment
        {
            Environment = new Environment
            {
                BackgroundMode = Environment.BGMode.Color, BackgroundColor = Colors.Black,
                AmbientLightSource = Environment.AmbientSource.Color, AmbientLightColor = new Color(0.85f, 0.87f, 0.92f), AmbientLightEnergy = 0.5f,
            },
        });
        _viewport.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-35, 215, 0), LightEnergy = 0.8f });
        _viewport.AddChild(_body = new AvatarBody(_look, 1, shadow: false));
        _hands = new StandardMaterial3D { Roughness = 0.5f };
        var eyes = new Transform3D(new Basis(Vector3.Up, Turn), Vector3.Zero);
        var ball = new SphereMesh { Radius = HandSize, Height = HandSize * 2, RadialSegments = 32, Rings = 16 };
        foreach (var at in HandsAt)
            _viewport.AddChild(new MeshInstance3D { Mesh = ball, MaterialOverride = _hands, Position = at });
        var middle = new Vector3(0, -MiddleBelowEyes, 0);
        // The avatar looks along -Z, so the camera stands there.
        _viewport.AddChild(new Camera3D
        {
            Fov = FieldOfView, Current = true, Transform = new Transform3D(new Basis(Vector3.Up, Mathf.Pi), middle + Vector3.Forward * Distance),
        });
        _body.Follow(eyes, 0, true);
        Texture = _viewport.GetTexture();
        Draw3D();
    }

    private void Draw3D()
    {
        if (_viewport == null)
            return;
        _body.Look = _look;
        _hands.AlbedoColor = _look.Hands;
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        QueueRedraw();
    }
}
