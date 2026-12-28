using System;
using System.Threading.Tasks;
using Godot;

namespace Xrcade.Cabinets;

/// <summary>
/// Keeps the round play field of a game exactly inside the round opening of its cabinet. It looks at a
/// small copy of the captured picture now and then, finds the circle (<see cref="CircleDetector"/>) and
/// moves and scales the picture on the screen so that it fills the opening, whatever window size, scaling
/// or layout the game uses. Until a circle was found the whole picture fills the screen.
/// </summary>
[GlobalClass]
public partial class GameCircleFit : Node
{
    /// <summary>The ProcessCapture node (addons/gpu_capture).</summary>
    [Export] public Node Capture;
    /// <summary>Flat mesh that shows the picture. Leave empty when a script places the picture with <see cref="Place"/>.</summary>
    [Export] public MeshInstance3D Screen;
    /// <summary>Material of <see cref="Screen"/>.</summary>
    [Export] public BaseMaterial3D Material;
    /// <summary>Middle of the cabinet's opening. It is projected onto the screen, so it does not have to lie on it.</summary>
    [Export] public Node3D Opening;
    /// <summary>Radius of the opening in metres.</summary>
    [Export] public float OpeningRadius = 0.28f;
    /// <summary>
    /// Play field of the game's usual layout, in units of <see cref="Region"/>'s width: x and y of the
    /// middle, z the radius. Zero: the layout is not known, the circle is looked for as before.
    /// </summary>
    [Export] public Vector3 KnownCircle = Vector3.Zero;
    /// <summary>Height of <see cref="Region"/> in units of its width that <see cref="KnownCircle"/> belongs to.</summary>
    [Export] public float KnownAspect;

    /// <summary>The circle or the part of the window it was looked for in changed; the picture moves for a moment.</summary>
    public event Action Changed;
    /// <summary>The same for GDScript.</summary>
    [Signal] public delegate void placement_changedEventHandler();

    /// <summary>Raised after every look at the picture while a circle is known, also when nothing changed.</summary>
    public event Action Looked;

    /// <summary>
    /// What the game draws below the circle, in texture coordinates, as of the last look. Null while that area is black.
    /// </summary>
    public Rect2? Below { get; private set; }

    /// <summary>Look every second instead of every few seconds.</summary>
    public bool WatchClosely { get; set; }

    /// <summary>Off: the whole picture fills the screen.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            _blendFrom = Circle;
            _blend = 1f;
            Refresh();
        }
    }

    /// <summary>Part of the game window that holds one play field, 0..1. The left half for a window with two.</summary>
    public Rect2 Region
    {
        get => _region;
        set
        {
            if (_region == value) return;
            _region = value;
            Forget();
        }
    }

    /// <summary>Found circle in units of <see cref="Region"/>'s width, measured from its top left corner.</summary>
    public PixelCircle? Found => _found;

    /// <summary>A circle was found.</summary>
    public bool HasCircle => _found != null;

    /// <summary>x, y and radius of <see cref="Found"/>, zero while there is none.</summary>
    public Vector3 GetCircle() => _found is { } c ? new Vector3(c.X, c.Y, c.Radius) : Vector3.Zero;

    /// <summary>Height of <see cref="Region"/> in units of its width.</summary>
    public float RegionAspect
    {
        get
        {
            Vector2 size = FrameSize;
            return size.X > 0 && size.Y > 0 ? size.Y * _region.Size.Y / (size.X * _region.Size.X) : 16f / 9f;
        }
    }

    /// <summary>The play field of the usual layout while <see cref="Region"/> has the shape it belongs to.</summary>
    private PixelCircle? Known =>
        KnownCircle.Z > 0f && KnownAspect > 0f && Math.Abs(RegionAspect - KnownAspect) < KnownAspect * 0.01f
            ? new PixelCircle(KnownCircle.X, KnownCircle.Y, KnownCircle.Z)
            : null;

    private const int SampleWidth = 270;
    private const int FramesUntilRead = 3;
    private const double SearchSeconds = 0.5;
    private const double WatchSeconds = 4;
    private const double CloseWatchSeconds = 1;
    private const float Same = 0.006f;
    private const int AgreeToAccept = 3;
    // A smaller circle inside the known one is usually only a dark scene, so it has to stay for long.
    private const int AgreeToShrink = 8;
    private const float BlendSeconds = 0.35f;

    private bool _enabled = true;
    private Rect2 _region = new(0, 0, 1, 1);
    private PixelCircle? _found, _candidate, _blendFrom;
    private int _agreed;
    private float _blend = 1f;
    private double _untilSample = SearchSeconds;
    private int _framesUntilRead;
    private bool _busy;
    private int _generation;
    private bool _frames;
    private Vector2 _knownSize;
    private SubViewport _viewport;
    private TextureRect _picture;

    private Vector2 FrameSize => Capture?.Call("get_frame_size").AsVector2() ?? Vector2.Zero;

    private PixelCircle? Circle
    {
        get
        {
            if (!_enabled) return Known;
            if (_found is not { } to) return null;
            if (_blend >= 1f || _blendFrom is not { } from) return to;
            float t = 1f - (1f - _blend) * (1f - _blend) * (1f - _blend);
            return new PixelCircle(Mathf.Lerp(from.X, to.X, t), Mathf.Lerp(from.Y, to.Y, t), Mathf.Lerp(from.Radius, to.Radius, t));
        }
    }

    public override void _Ready()
    {
        if (Capture == null || !Capture.HasSignal("frame_received"))
        {
            GD.PushWarning($"{Name}: no capture set, the picture is not fitted to the opening.");
            SetProcess(false);
            return;
        }
        _viewport = new SubViewport
        {
            Disable3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            RenderTargetClearMode = SubViewport.ClearMode.Always,
        };
        _picture = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale };
        _viewport.AddChild(_picture);
        AddChild(_viewport);
        Listen(Capture);
        Forget();
    }

    private void Listen(Node capture)
    {
        capture.Connect("frame_received", Callable.From(() => { _frames |= Capture == capture; }));
        if (capture.HasSignal("frame_size_changed"))
            capture.Connect("frame_size_changed", Callable.From((Vector2I size) => OnSizeChanged(capture, size)));
    }

    private Node _firstCapture;

    /// <summary>Looks at another picture from now on.</summary>
    public void SetCapture(Node capture)
    {
        if (capture == Capture)
            return;
        _firstCapture ??= Capture;
        Capture = capture;
        if (capture != _firstCapture)
            Listen(capture);
        _knownSize = default;
        Forget();
    }

    public override void _Process(double delta)
    {
        if (_blend < 1f)
        {
            _blend = Mathf.Min(1f, _blend + (float)delta / BlendSeconds);
            Refresh();
        }
        if (_framesUntilRead > 0)
        {
            if (--_framesUntilRead == 0)
                Read();
            return;
        }
        _untilSample -= delta;
        if ((!_enabled && !WatchClosely) || _busy || !_frames || _untilSample > 0)
            return;
        _frames = false;
        TakeSample();
    }

    /// <summary>Looks at the picture again soon, for example after the game changed its screen.</summary>
    public void LookNow() => _untilSample = Math.Min(_untilSample, SearchSeconds);

    /// <summary>
    /// Texture scale and offset that put the picture on a flat screen: the circle on the opening, or the
    /// whole <paramref name="region"/> on the whole screen while no circle is known.
    /// </summary>
    public (Vector3 Scale, Vector3 Offset) Place(MeshInstance3D screen, Node3D opening, Rect2 region) =>
        Place(screen, opening, region, Circle, RegionAspect);

    /// <summary>The same for a picture whose <paramref name="play"/> field and height (both in units of its width) are known.</summary>
    public (Vector3 Scale, Vector3 Offset) Place(MeshInstance3D screen, Node3D opening, Rect2 region, PixelCircle? play, float aspect)
    {
        var arrays = screen.Mesh.SurfaceGetArrays(0);
        var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var uvs = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        Vector3 normal = (screen.GlobalBasis * arrays[(int)Mesh.ArrayType.Normal].AsVector3Array()[0]).Normalized();
        Vector3 up = (Vector3.Up - normal * normal.Y).Normalized();
        Vector3 right = up.Cross(normal);

        Vector2 min = Vector2.Inf, max = -Vector2.Inf, uvAtMin = default, uvAtMax = default;
        for (int i = 0; i < points.Length; i++)
        {
            Vector3 world = screen.GlobalTransform * points[i];
            var flat = new Vector2(world.Dot(right), -world.Dot(up));
            if (flat.X < min.X) { min.X = flat.X; uvAtMin.X = uvs[i].X; }
            if (flat.Y < min.Y) { min.Y = flat.Y; uvAtMin.Y = uvs[i].Y; }
            if (flat.X > max.X) { max.X = flat.X; uvAtMax.X = uvs[i].X; }
            if (flat.Y > max.Y) { max.Y = flat.Y; uvAtMax.Y = uvs[i].Y; }
        }

        // Picture coordinates (0..1 within the region) at the screen's top left and bottom right corner.
        Vector2 from = Vector2.Zero, to = Vector2.One;
        if (play is { } circle && opening != null)
        {
            Vector3 middle = opening.GlobalPosition;
            var centre = new Vector2(middle.Dot(right), -middle.Dot(up));
            var perMetre = new Vector2(1f, 1f / aspect) * (circle.Radius / OpeningRadius);
            var at = new Vector2(circle.X, circle.Y / aspect);
            from = at + (min - centre) * perMetre;
            to = at + (max - centre) * perMetre;
        }
        from = region.Position + from * region.Size;
        to = region.Position + to * region.Size;
        Vector2 scale = (to - from) / (uvAtMax - uvAtMin);
        Vector2 offset = from - uvAtMin * scale;
        return (new Vector3(scale.X, scale.Y, 1f), new Vector3(offset.X, offset.Y, 0f));
    }

    /// <summary>
    /// Moves and scales the picture of a material so that it lies on a flat screen: the circle on the opening, or the whole
    /// <paramref name="region"/> on the whole screen while no circle is known or <paramref name="opening"/> is null.
    /// </summary>
    public void PlaceMaterial(BaseMaterial3D material, MeshInstance3D screen, Node3D opening, Rect2 region) =>
        SetPlace(material, Place(screen, opening, region));

    /// <summary>The same for a picture whose play field (x, y, radius) and height, both in units of its width, are known: an idle picture.</summary>
    public void PlaceKnownMaterial(BaseMaterial3D material, MeshInstance3D screen, Node3D opening, Vector3 circle, float aspect) =>
        SetPlace(material, Place(screen, opening, new Rect2(0, 0, 1, 1), new PixelCircle(circle.X, circle.Y, circle.Z), aspect));

    private static void SetPlace(BaseMaterial3D material, (Vector3 Scale, Vector3 Offset) place)
    {
        (material.Uv1Scale, material.Uv1Offset) = place;
        material.TextureRepeat = false;
    }

    private void Refresh()
    {
        if (Screen != null && Material != null && Screen.IsInsideTree())
            PlaceMaterial(Material, Screen, Opening, _region);
        Changed?.Invoke();
        EmitSignal(SignalName.placement_changed);
    }

    private void Forget()
    {
        _generation++;
        _candidate = _blendFrom = null;
        _found = Known;
        Below = null;
        _agreed = 0;
        _blend = 1f;
        _untilSample = SearchSeconds;
        Refresh();
    }

    // The capture has a signal for the picture size: react at once, without looking every quarter second.
    private void OnSizeChanged(Node capture, Vector2I size)
    {
        if (Capture != capture || _knownSize == size)
            return;
        _knownSize = size;
        Forget();
    }

    private void TakeSample()
    {
        Vector2 size = FrameSize;
        var texture = Capture.Get("texture").As<Texture2D>();
        if (size.X < 16 || size.Y < 16 || texture == null)
        {
            _untilSample = SearchSeconds;
            return;
        }
        if (_knownSize != size)
        {
            _knownSize = size;
            Forget();
        }
        int width = Mathf.RoundToInt(SampleWidth / _region.Size.X);
        var sample = new Vector2I(width, Mathf.RoundToInt(width * size.Y / size.X));
        _viewport.Size = sample;
        _picture.Size = sample;
        _picture.Texture = texture;
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        // Reading a few frames later finds the GPU done, so the frame does not wait for it.
        _framesUntilRead = FramesUntilRead;
    }

    private void Read()
    {
        Image image = _viewport.GetTexture().GetImage();
        if (image == null || image.IsEmpty())
        {
            image?.Dispose();
            _untilSample = WatchSeconds;
            return;
        }
        int stride = image.GetWidth(), height = image.GetHeight();
        int left = Mathf.RoundToInt(_region.Position.X * stride);
        int width = Math.Min(SampleWidth, stride - left);
        int generation = _generation;
        var known = _found;
        _busy = true;
        Task.Run(() =>
        {
            byte[] pixels;
            using (image)
            {
                image.Convert(Image.Format.Rgb8);
                pixels = image.GetData();
            }
            var circle = CircleDetector.Find(pixels, 3, stride, left, width, height);
            Rect2? below = null;
            if ((circle ?? Scaled(known, width)) is { } play
                && CircleDetector.FindBelow(pixels, 3, stride, left, width, height, play) is { } area)
                below = new Rect2((left + area.Left) / (float)stride, area.Top / (float)height,
                    (area.Right - area.Left) / (float)stride, (area.Bottom - area.Top) / (float)height);
            Callable.From(() => Take(circle, below, width, generation)).CallDeferred();
        });
    }

    private static PixelCircle? Scaled(PixelCircle? circle, int width) =>
        circle is { } c ? new PixelCircle(c.X * width, c.Y * width, c.Radius * width) : null;

    private void Take(PixelCircle? pixels, Rect2? below, int width, int generation)
    {
        _busy = false;
        if (!IsInsideTree())
            return;
        _untilSample = _found == null ? SearchSeconds : WatchClosely ? CloseWatchSeconds : WatchSeconds;
        if (generation != _generation)
            return;
        if (_found != null || pixels != null)
        {
            Below = below;
            Looked?.Invoke();
        }
        if (pixels is not { } p)
            return;
        var circle = new PixelCircle(p.X / width, p.Y / width, p.Radius / width);
        if (_found is { } known && Close(known, circle))
        {
            _candidate = null;
            return;
        }
        _agreed = _candidate is { } before && Close(before, circle) ? _agreed + 1 : 1;
        _candidate = circle;
        _untilSample = SearchSeconds;
        bool shrinks = _found is { } old && Distance(old, circle) + circle.Radius <= old.Radius + Same;
        if (_agreed < (shrinks ? AgreeToShrink : AgreeToAccept))
            return;

        _blendFrom = _found;
        _blend = _found == null ? 1f : 0f;
        _found = circle;
        _candidate = null;
        _untilSample = WatchSeconds;
        GD.Print($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [Screen] {Owner?.Name}: play field found at {circle.X:P1} / {circle.Y / RegionAspect:P1} of the picture, radius {circle.Radius:P1} of its width");
        Refresh();
    }

    private static float Distance(PixelCircle a, PixelCircle b) =>
        new Vector2(a.X - b.X, a.Y - b.Y).Length();

    private static bool Close(PixelCircle a, PixelCircle b) =>
        Distance(a, b) < Same && Math.Abs(a.Radius - b.Radius) < Same;
}
