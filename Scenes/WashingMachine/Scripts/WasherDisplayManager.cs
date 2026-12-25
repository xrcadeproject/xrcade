using Godot;
using Xrcade.Cabinets;

/// <summary>
/// Decides what the two cabinet screens show:
/// - the GPU Capture texture, either the whole game window on both screens or, for a
///   2P window, its left half on P1 and right half on P2;
/// - an idle picture when no frame arrived for <see cref="IdleTimeout"/> seconds, e.g. while the
///   game is not running or after it closed, so the screens
///   don't freeze on the last frame.
/// </summary>
public partial class WasherDisplayManager : Node
{
    public enum Layout { Mirror, SplitTwoPlayer, Automatic }

    /// <summary>A window wider than this, in heights, shows two players next to each other.</summary>
    private const float TwoPlayerAspect = 0.85f;

    /// <summary>The upper picture's share of the height of a player's picture.</summary>
    private const float TopShare = 450f / 1920f;

    /// <summary>The idle picture is laid out like the game: 1080 x 1920 with the play field at the bottom.</summary>
    private const float IdleAspect = 1920f / 1080f;
    private static readonly PixelCircle IdleCircle = new(0.5f, IdleAspect - 0.5f, 0.5f);

    /// <summary>The ProcessCapture node (addons/gpu_capture).</summary>
    [Export] public Node Capture;
    [Export] public MeshInstance3D DisplayP1;
    [Export] public MeshInstance3D DisplayP2;
    /// <summary>The upper screens. Each has a marker as first child where the play field's middle would be in its picture.</summary>
    [Export] public MeshInstance3D TopScreenP1;
    [Export] public MeshInstance3D TopScreenP2;
    /// <summary>Material both screens use in the scene; the capture writes into it.</summary>
    [Export] public StandardMaterial3D DisplayMaterial;
    [Export] public Texture2D IdleTexture;
    /// <summary>Seconds without a new frame before the idle picture shows. 0 = never.</summary>
    [Export] public float IdleTimeout = 5f;
    [Export] public Layout ScreenLayout = Layout.Automatic;
    /// <summary>Places the picture so the play field sits in the round opening.</summary>
    [Export] public GameCircleFit Fit;
    [Export] public Node3D OpeningP1;
    [Export] public Node3D OpeningP2;

    private StandardMaterial3D _p1, _p2, _top1, _top2;
    private double _sinceFrame;
    private bool _idle;
    private bool _anyFrame;

    public bool IsIdle => _idle;

    public override void _Ready()
    {
        if (DisplayMaterial == null)
        {
            GD.PushWarning($"{Name}: no display material set, screen idle and layout are off.");
            SetProcess(false);
            return;
        }
        // Own copies so P1 and P2 can show different halves; the scene's material stays the
        // capture's target and source of the texture.
        _p1 = (StandardMaterial3D)DisplayMaterial.Duplicate();
        _p2 = (StandardMaterial3D)DisplayMaterial.Duplicate();
        _top1 = (StandardMaterial3D)DisplayMaterial.Duplicate();
        _top2 = (StandardMaterial3D)DisplayMaterial.Duplicate();
        if (DisplayP1 != null) DisplayP1.MaterialOverride = _p1;
        if (DisplayP2 != null) DisplayP2.MaterialOverride = _p2;
        if (TopScreenP1 != null) TopScreenP1.MaterialOverride = _top1;
        if (TopScreenP2 != null) TopScreenP2.MaterialOverride = _top2;

        _ownCapture = Capture;
        Listen(Capture);
        if (Fit != null)
            Fit.Changed += PlacePictures;

        _idle = true; // nothing captured yet
        ApplyTextures();
        ApplyLayout();
    }

    private Node _ownCapture;

    private void Listen(Node capture)
    {
        if (capture != null && capture.HasSignal("frame_received"))
            capture.Connect("frame_received", Callable.From(() => { if (Capture == capture) OnFrame(); }));
        if (capture != null && capture.HasSignal("frame_size_changed"))
            capture.Connect("frame_size_changed", Callable.From((Vector2I _) => { if (Capture == capture) ApplyLayout(); }));
    }

    /// <summary>Shows a picture that comes from somewhere else, null for the captured game again. It needs the
    /// members of ProcessCapture that are used here.</summary>
    public void ShowSource(Node source)
    {
        source ??= _ownCapture;
        if (source == Capture)
            return;
        Capture = source;
        if (source != _ownCapture)
            Listen(source);
        Fit?.SetCapture(source);
        _idle = true;
        _anyFrame = false;
        ApplyTextures();
        ApplyLayout();
    }

    /// <summary>Two players next to each other in the picture.</summary>
    public bool ShowsTwoPlayers => IsSplit;

    /// <summary>Re-applies <see cref="ScreenLayout"/> after it was changed.</summary>
    public void ApplyLayout()
    {
        if (_p1 == null || Fit == null)
            return;
        Fit.Region = IsSplit ? new Rect2(0f, 0f, 0.5f, 1f) : new Rect2(0f, 0f, 1f, 1f);
        PlacePictures();
    }

    private bool IsSplit
    {
        get
        {
            if (ScreenLayout != Layout.Automatic)
                return ScreenLayout == Layout.SplitTwoPlayer;
            Vector2 size = Capture?.Call("get_frame_size").AsVector2() ?? Vector2.Zero;
            return size.Y > 0 && size.X / size.Y > TwoPlayerAspect;
        }
    }

    private void PlacePictures()
    {
        if (_p1 == null || Fit == null || !IsInsideTree())
            return;
        var second = Fit.Region with { Position = new Vector2(IsSplit ? 0.5f : 0f, 0f) };
        PlacePicture(_p1, DisplayP1, OpeningP1, Fit.Region);
        PlacePicture(_p2, DisplayP2, OpeningP2, second);
        PlaceTopPicture(_top1, TopScreenP1, Fit.Region);
        PlaceTopPicture(_top2, TopScreenP2, second);
    }

    private void PlaceTopPicture(StandardMaterial3D material, MeshInstance3D screen, Rect2 region)
    {
        if (screen == null)
            return;
        if (_idle)
            region = new Rect2(0f, 0f, 1f, 1f);
        bool followsCircle = !_idle && Fit.Enabled && Fit.Found != null;
        (material.Uv1Scale, material.Uv1Offset) = followsCircle
            ? Fit.Place(screen, screen.GetChild<Node3D>(0), region)
            : Fit.Place(screen, null, region with { Size = new Vector2(region.Size.X, region.Size.Y * TopShare) });
        material.TextureRepeat = false;
    }

    private void PlacePicture(StandardMaterial3D material, MeshInstance3D screen, Node3D opening, Rect2 region)
    {
        if (screen == null)
            return;
        (material.Uv1Scale, material.Uv1Offset) = _idle
            ? Fit.Place(screen, opening, new Rect2(0f, 0f, 1f, 1f), IdleCircle, IdleAspect)
            : Fit.Place(screen, opening, region);
        material.TextureRepeat = false;
    }

    private void OnFrame()
    {
        _sinceFrame = 0;
        _anyFrame = true;
        if (_idle)
        {
            _idle = false;
            ApplyTextures();
            ApplyLayout();
        }
    }

    public override void _Process(double delta)
    {
        _sinceFrame += delta;
        if (!_idle && IdleTimeout > 0f && _sinceFrame > IdleTimeout)
        {
            _idle = true;
            ApplyTextures();
            ApplyLayout();
        }
        else if (!_idle && _anyFrame && _p1.EmissionTexture != CaptureTexture)
        {
            // The capture texture object should never change, but follow it if it does.
            ApplyTextures();
        }
    }

    private Texture2D CaptureTexture =>
        Capture?.Get("texture").As<Texture2D>() ?? DisplayMaterial.EmissionTexture;

    private PictureLook _look;

    /// <summary>Colours the pictures. Call it again after the look changed.</summary>
    public void SetLook(PictureLook look)
    {
        _look = look;
        if (_p1 != null)
            ApplyTextures();
    }

    private void ApplyTextures()
    {
        Texture2D tex = _idle ? IdleTexture : CaptureTexture;
        foreach (var m in new[] { _p1, _p2, _top1, _top2 })
        {
            m.EmissionEnabled = true;
            m.EmissionTexture = tex;
            _look?.Apply(m);
        }
    }
}
