using System;
using System.IO;
using System.Linq;
using Godot;
using Xrcade.Cabinets;

namespace Xrcade.Depth;

/// <summary>
/// Experimental: gives a <see cref="DepthScreen"/> the depth buffer of the cabinet's game, or <see cref="LayerScreen"/>s
/// the game's layers. While <see cref="Mode"/> asks for it, the depth hook runs in the game and its pictures arrive like
/// those of the capture. Without usable depth the screen stays flat.
/// </summary>
[GlobalClass]
public partial class GameDepth : Node
{
    /// <summary>The ProcessCapture node (addons/gpu_capture). Its target is the game.</summary>
    [Export] public Node Capture;
    /// <summary>Knows where the round play field is in the picture.</summary>
    [Export] public GameCircleFit Fit;
    [Export] public DepthScreen Screen;
    /// <summary>The screens that show the layers in mode 3.</summary>
    [Export] public Godot.Collections.Array<Node> LayerScreens = new();
    /// <summary>The part of the game window that mode 3 takes apart, 0..1.</summary>
    [Export] public Rect2 LayerArea = new(0f, 0f, 1f, 1f);
    /// <summary>Most layers the hook should keep, 2 to 16.</summary>
    [Export(PropertyHint.Range, "2,16,1")] public int LayerLimit = 5;
    /// <summary>True while the picture holds two players side by side, so each half gets its own layers.</summary>
    [Export] public bool TwoPlayers { get; set; }
    /// <summary>The rules that give each draw its layer, in the order they are tried.</summary>
    [Export] public LayerRule[] LayerRules { get; set; } = Array.Empty<LayerRule>();

    /// <summary>0 off, 1 the shape of a tunnel, 2 the game's own depth, 3 the game's layers.</summary>
    public int Mode
    {
        get => _mode;
        set
        {
            if (value == 3)
            {
                if (Screen != null)
                    Screen.DepthTexture = null;
            }
            else if (_mode == 3 || value == 2)
            {
                // The atlas must not stay over a mode that does not show the layers.
                ForgetLayers();
            }
            _mode = value;
            SetProcess(value == 2 || value == 3 || _link != null);
            if (Screen != null)
                Screen.Mode = value == 3 ? 0 : value;
        }
    }

    /// <summary>What keeps the game's depth back, or an empty text.</summary>
    public string GetProblem() => _link?.Problem ?? "";

    /// <summary>For tests and tools: what the hook found in the game.</summary>
    public string Describe()
    {
        if (_link == null)
            return "off";
        var info = _link.Info;
        string buffers = string.Join("; ", info.Candidates.Select(c =>
            FormattableString.Invariant($"{c.Width}x{c.Height} format {c.Format} samples {c.Samples} draws {c.DrawsPerFrame:0.0} clear {c.ClearDepth:0.##}{(c.Chosen != 0 ? " chosen" : "")}")));
        return FormattableString.Invariant($"{info.Status} {info.Width}x{info.Height} reversed {info.Reversed} frames {info.Frames} cost {info.CostMicroseconds:0} us rim {_rim:0.000000} [{buffers}] {_link.Problem}");
    }

    private const string ProjectDll = "res://native/depth_hook/bin/" + DepthLink.DllFileName;
    private const string SampleShader = "res://Scripts/Depth/depth_sample.gdshader";
    private const int SampleSide = 128, FramesUntilRead = 3;
    private const double SearchSeconds = 0.5, KnownSeconds = 2;
    private const float NarrowShare = 0.98f, Smoothing = 0.2f;

    private int _mode;
    private DepthLink _link;
    private string _program = "", _sender = "";
    private Node _receiver;
    private SubViewport _viewport;
    private ShaderMaterial _sampler;
    private double _untilSample;
    private int _framesUntilRead;
    private float _rim;
    private readonly float[] _depths = new float[DepthBlock.MaxLayers];
    private readonly float[] _lastDepths = new float[DepthBlock.MaxLayers];
    private int _layerCount = -1, _layerColumns, _tileWidth, _tileHeight;
    private LayerRule[] _ruleSource;
    private DepthRule[] _rules = Array.Empty<DepthRule>();

    static GameDepth() => DepthLink.Log = Write;

    public override void _Process(double delta)
    {
        bool wantsHook = _mode == 2 || _mode == 3;
        string program = wantsHook && Capture != null ? Capture.Get("target").AsString() : "";
        if (program != _program)
            Follow(program);
        if (_mode == 3)
            PlaceLayerArea();
        if (_link == null)
        {
            if (_mode == 3)
                ForgetLayers();
            SetProcess(wantsHook);
            return;
        }
        DepthRequest request = _mode == 3
            ? (TwoPlayers ? DepthRequest.LayersTwoHalves : DepthRequest.Layers)
            : DepthRequest.Depth;
        _link.Configure(request,
            LayerArea.Position.X, LayerArea.Position.Y, LayerArea.Size.X, LayerArea.Size.Y, LayerLimit, Rules());
        bool live = Receive(_mode == 3 ? 1 : 0);
        if (_mode == 3)
            ShowLayers(live);
        else
            Sample(delta);
    }

    public override void _Ready() => SetProcess(_mode == 2 || _mode == 3);

    public override void _ExitTree() => Follow("");

    private void Follow(string program)
    {
        _program = program;
        _link?.Dispose();
        _link = null;
        Connect("");
        if (program.Length > 0)
            _link = new DepthLink(program, FindDll());
    }

    private bool Receive(int kind)
    {
        if (_link.Sender != _sender)
            Connect(_link.Sender);
        var info = _link.Info;
        Texture2D texture = _receiver != null ? _receiver.Get("texture").As<Texture2D>() : null;
        bool live = _receiver != null && _receiver.Call("is_connected_to_sender").AsBool()
            && info.Status == DepthStatus.Sending && info.SentKind == kind && Fits(info, texture);
        if (!live)
            SetRim(0f);
        if (Screen != null && kind == 0)
            Screen.DepthTexture = live ? texture : null;
        return live;
    }

    private void ShowLayers(bool live)
    {
        var info = _link.Info;
        bool factsChanged = info.LayerCount != _layerCount || info.LayerColumns != _layerColumns
            || info.TileWidth != _tileWidth || info.TileHeight != _tileHeight;
        for (int i = 0; i < _lastDepths.Length && !factsChanged; i++)
            factsChanged = info.LayerDepths.Count <= i || info.LayerDepths[i] != _lastDepths[i];
        if (factsChanged)
        {
            _layerCount = info.LayerCount;
            _layerColumns = info.LayerColumns;
            _tileWidth = info.TileWidth;
            _tileHeight = info.TileHeight;
            for (int i = 0; i < _lastDepths.Length; i++)
            {
                _lastDepths[i] = i < info.LayerDepths.Count ? info.LayerDepths[i] : 0f;
                _depths[i] = _lastDepths[i];
            }
        }

        Texture2D texture = live ? _receiver.Get("texture").As<Texture2D>() : null;
        Texture2D picture = live && info.SentKind == 1 && Fits(info, texture) ? texture : null;
        Texture2D gameTexture = Capture != null ? Capture.Get("texture").As<Texture2D>() : null;
        foreach (Node node in LayerScreens)
        {
            if (node == null || !GodotObject.IsInstanceValid(node) || node is not LayerScreen screen)
                continue;
            screen.Area = LayerArea;
            screen.GameTexture = gameTexture;
            screen.Atlas = picture;
            screen.LayerCount = picture == null ? 0 : _layerCount;
            screen.LayerColumns = _layerColumns > 0 ? _layerColumns : 1;
            screen.TileSize = new Vector2I(_tileWidth, _tileHeight);
            screen.LayerDepths = _depths;
            screen.PlanId = info.PlanId;
            screen.RulesActive = info.RulesActive;
        }
    }

    private DepthRule[] Rules()
    {
        if (ReferenceEquals(_ruleSource, LayerRules))
            return _rules;
        _ruleSource = LayerRules;
        _rules = Array.ConvertAll(LayerRules ?? Array.Empty<LayerRule>(), rule => rule.ToDepthRule());
        return _rules;
    }

    private static bool Fits(DepthInfo info, Texture2D texture)
        => texture != null && info.Width > 0 && info.Height > 0
            && texture.GetWidth() == info.Width && texture.GetHeight() == info.Height;

    /// <summary>
    /// The square around the play field of a fitted cabinet, in 0..1 of the window. Written only when a side
    /// moved by more than 1 %, because the hook makes new textures for a new area.
    /// </summary>
    private void PlaceLayerArea()
    {
        if (Fit == null || !Fit.HasCircle)
            return;
        Vector3 circle = Fit.GetCircle();
        float aspect = Fit.RegionAspect;
        if (aspect <= 0f)
            return;
        Rect2 region = Fit.Region;
        Vector2 from = region.Position + new Vector2(circle.X - circle.Z, (circle.Y - circle.Z) / aspect) * region.Size;
        Vector2 to = region.Position + new Vector2(circle.X + circle.Z, (circle.Y + circle.Z) / aspect) * region.Size;
        Vector2 start = from.Clamp(Vector2.Zero, Vector2.One);
        Vector2 end = to.Clamp(Vector2.Zero, Vector2.One);
        var area = new Rect2(start, end - start);
        const float Moved = 0.01f;
        if (Mathf.Abs(area.Position.X - LayerArea.Position.X) <= Moved
            && Mathf.Abs(area.Position.Y - LayerArea.Position.Y) <= Moved
            && Mathf.Abs(area.Size.X - LayerArea.Size.X) <= Moved
            && Mathf.Abs(area.Size.Y - LayerArea.Size.Y) <= Moved)
            return;
        LayerArea = area;
    }

    private void ForgetLayers()
    {
        Texture2D gameTexture = Capture != null ? Capture.Get("texture").As<Texture2D>() : null;
        foreach (Node node in LayerScreens)
        {
            if (node == null || !GodotObject.IsInstanceValid(node) || node is not LayerScreen screen)
                continue;
            screen.Atlas = null;
            screen.LayerCount = 0;
            screen.GameTexture = gameTexture;
        }
    }

    private void Connect(string sender)
    {
        _sender = sender;
        SetRim(0f);
        // A sample on its way is of the old picture.
        _framesUntilRead = 0;
        _untilSample = 0;
        _sampler?.SetShaderParameter("depth_texture", default);
        if (sender.Length == 0)
        {
            if (Screen != null)
                Screen.DepthTexture = null;
            _receiver?.QueueFree();
            _receiver = null;
            return;
        }
        if (_receiver == null)
        {
            _receiver = ClassDB.Instantiate("GpuCaptureReceiver").As<Node>();
            if (_receiver == null)
                return;
            _receiver.Name = "DepthReceiver";
            AddChild(_receiver, false, InternalMode.Front);
        }
        _receiver.Set("sender_name", sender);
        _receiver.Set("active", true);
    }

    // ---- where the glass is ------------------------------------------------

    private void Sample(double delta)
    {
        if (_framesUntilRead > 0)
        {
            if (--_framesUntilRead == 0)
                Read();
            return;
        }
        _untilSample -= delta;
        if (_untilSample > 0 || Screen?.DepthTexture is not { } depth || Fit == null || !Fit.HasCircle)
            return;
        _untilSample = _rim > 0f ? KnownSeconds : SearchSeconds;
        if (PlaceOf(_link.Info) is not { } place)
        {
            SetRim(0f);
            return;
        }
        Screen.DepthPlace = place;
        Vector3 circle = Fit.GetCircle();
        Vector2 middle = new(circle.X, circle.Y / Fit.RegionAspect), radius = new(circle.Z, circle.Z / Fit.RegionAspect);
        Vector2 scale = new(place.X, place.Y), from = (middle - radius) * scale, size = 2f * radius * scale;
        EnsureViewport();
        _sampler.SetShaderParameter("depth_texture", depth);
        _sampler.SetShaderParameter("area", new Vector4(from.X, from.Y, size.X, size.Y));
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        _framesUntilRead = FramesUntilRead;
    }

    /// <summary>
    /// From a place in the window to the place in the depth buffer. Engines draw a 3D view into a buffer that starts at the
    /// window's top left corner and may be larger or end earlier. Null: too narrow for that.
    /// </summary>
    private Vector4? PlaceOf(DepthInfo info)
    {
        var window = Capture.Call("get_frame_size").AsVector2I();
        var buffer = info.Candidates.FirstOrDefault(c => c.Chosen != 0);
        if (window.X <= 0 || window.Y <= 0 || buffer.Width < window.X * NarrowShare || buffer.Height <= 0)
            return null;
        return new Vector4(window.X / (float)buffer.Width, window.Y / (float)buffer.Height, 0f, 0f);
    }

    private void EnsureViewport()
    {
        if (_viewport != null)
            return;
        _sampler = new ShaderMaterial { Shader = GD.Load<Shader>(SampleShader) };
        _viewport = new SubViewport
        {
            Disable3D = true, Size = new Vector2I(SampleSide, SampleSide),
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
        };
        _viewport.AddChild(new ColorRect { Size = _viewport.Size, Material = _sampler });
        AddChild(_viewport);
    }

    private void Read()
    {
        using var image = _viewport.GetTexture().GetImage();
        if (image == null || image.IsEmpty())
            return;
        image.Convert(Image.Format.Rgb8);
        byte[] pixels = image.GetData();
        var nearness = new float[SampleSide * SampleSide];
        for (int i = 0; i < nearness.Length; i++)
            nearness[i] = (pixels[i * 3] << 16 | pixels[i * 3 + 1] << 8 | pixels[i * 3 + 2]) / 16777215f;
        if (Array.TrueForAll(nearness, n => n == 0f))
        {
            // A screen without 3D: flat, until there is a tunnel again.
            SetRim(0f);
            return;
        }
        float found = RimFit.Find(nearness, SampleSide);
        // Without notes the last glass stays: the game's camera does not move.
        if (found > 0f)
            SetRim(_rim > 0f ? Mathf.Lerp(_rim, found, Smoothing) : found);
    }

    private void SetRim(float rim)
    {
        _rim = rim;
        if (Screen != null)
            Screen.RimNearness = rim;
    }

    // Like the other hooks: beside the executable in an exported build, else in the project.
    private static string FindDll()
    {
        string besideExe = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? "", DepthLink.DllFileName);
        string inProject = ProjectSettings.GlobalizePath(ProjectDll);
        return !File.Exists(besideExe) && File.Exists(inProject) ? inProject : besideExe;
    }

    private static void Write(string message, bool warning)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [Depth] {message}";
        if (warning)
            GD.PushWarning(line);
        else
            GD.Print(line);
    }

}
