using System;
using System.Diagnostics;
using Godot;
using Xrcade.Cabinets;
using Xrcade.UI;
using Xrcade.Worlds;

/// <summary>
/// First picture of a run: a neutral grey floor grid with the XRCade title and version, while
/// the main scene is loaded in the background. The window uses the vector SVG floor; a headset
/// gets the same floor as a world-space shader and the title standing in the room.
/// </summary>
public partial class StartScreen : Node3D
{
    public const string DefaultMainScenePath = "res://Scenes/Main/main.tscn";
    public const string GridPath = "res://Images/Start/grid.svg";
    public const string SkipArgument = "--no-start-screen";
    private const string LoadErrorMessage = "The room could not be loaded.";

    public static readonly Color Grey = new("1f1f1f");

    [Export] public string MainScenePath = DefaultMainScenePath;
    [Export] public float FadeInSeconds = 0.4f;
    [Export] public float FadeOutSeconds = 0.5f;
    [Export] public float MinimumSeconds = 2.0f;
    [Export] public float FailureSeconds = 6.0f;
    /// <summary>At most this long after the screen appears, even when a chosen part never arrives.</summary>
    [Export] public float ReadyTimeoutSeconds = 15.0f;
    /// <summary>Lets a headless test exercise the screen instead of taking the direct-load path.</summary>
    [Export] public bool AllowHeadless = false;
    /// <summary>Lets a test exercise the skip path without restarting the process.</summary>
    [Export] public bool Skip = false;
    /// <summary>Shows the headset version in a normal window, for camera checks and pictures.</summary>
    [Export] public bool Preview3D = false;

    public bool MainLoaded => _mainScene != null;
    public Node MainScene => _mainScene;
    public int MainFramesDrawn => _framesDrawn;
    public bool ProgressVisible => _showProgress;
    public bool IsContentReady => MainContentReady();
    public float CurrentProgress => _progress;
    public bool IsFadingOut => _phase == Phase.FadingOut;
    public bool IsFinished => _phase == Phase.Finished;
    public bool IsFailed => _phase == Phase.Failed;
    public string ErrorMessage => _errorMessage;
    public string LastLogLine => _lastLogLine;
    public bool IsHeadsetMode => _headsetMode;
    public double InstantiateMilliseconds { get; private set; }
    public double MainReadyMilliseconds { get; private set; }
    public double FirstMainFrameMilliseconds { get; private set; }

    private enum Phase { Loading, FadingOut, Failed, Finished }

    private const string FloorShaderCode = """
        shader_type spatial;
        render_mode unshaded, blend_mix, depth_test_disabled, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled;

        uniform vec4 line_color : source_color = vec4(0.847, 0.827, 0.792, 1.0);
        uniform float spacing = 0.5;
        uniform float fade_distance = 12.0;
        uniform float opacity : hint_range(0.0, 1.0) = 1.0;

        varying vec3 world_position;
        varying vec3 camera_position;

        void vertex() {
            world_position = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
            camera_position = (INV_VIEW_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
        }

        void fragment() {
            vec2 cell = world_position.xz / spacing;
            vec2 pixel_size = fwidth(world_position.xz);
            vec2 distance_to_line = abs(fract(cell - 0.5) - 0.5) * spacing;
            vec2 line_pixels = distance_to_line / max(pixel_size, vec2(0.0001));
            float line = 1.0 - smoothstep(0.45, 1.45, min(line_pixels.x, line_pixels.y));
            float distance = length(world_position.xz - camera_position.xz);
            float fade = 1.0 - smoothstep(fade_distance * 0.75, fade_distance, distance);
            ALBEDO = line_color.rgb;
            ALPHA = line * fade * 0.24 * opacity;
        }
        """;

    private const string SurroundShaderCode = """
        shader_type spatial;
        render_mode unshaded, blend_mix, depth_test_disabled, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled;

        uniform vec4 color : source_color = vec4(0.121569, 0.121569, 0.121569, 1.0);
        uniform float opacity : hint_range(0.0, 1.0) = 1.0;

        void fragment() {
            ALBEDO = color.rgb;
            ALPHA = color.a * opacity;
        }
        """;

    private const string ProgressShaderCode = """
        shader_type spatial;
        render_mode unshaded, blend_mix, depth_test_disabled, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled;

        uniform float progress : hint_range(0.0, 1.0) = 0.0;
        uniform float opacity : hint_range(0.0, 1.0) = 1.0;
        uniform vec4 track_color : source_color = vec4(0.291, 0.275, 0.252, 0.65);
        uniform vec4 fill_color : source_color = vec4(0.69, 0.66, 0.62, 1.0);

        void fragment() {
            vec4 color = mix(track_color, fill_color, step(UV.x, progress));
            ALBEDO = color.rgb;
            ALPHA = color.a * opacity;
        }
        """;

    private const float Title2DSize = 144f;
    private const float Version2DSize = 26f;
    private const int Title3DFontSize = 256;
    private const int Version3DFontSize = 96;
    private const int Error3DFontSize = 64;

    private Phase _phase = Phase.Loading;
    private double _elapsed;
    private double _failureElapsed;
    private double _fadeOutStart;
    private bool _minimumCancelled;
    private bool _resourceRequested;
    private bool _resourceLoaded;
    private bool _mainAdded;
    private bool _frameHandlerConnected;
    private int _framesDrawn;
    private float _progress;
    private bool _showProgress;
    private string _errorMessage = "";
    private string _lastLogLine = "";
    private bool _headsetMode;
    private bool _show3D;
    private bool _headless;
    private bool _poseLocked;
    private int _trackingFrames;
    private double _mainAddedAt;
    private string _versionText;

    private Godot.Environment _greyEnvironment;
    private World3D _world3D;
    private Node _mainScene;
    private XROrigin3D _xrOrigin;
    private XRCamera3D _xrCamera;
    private Camera3D _previewCamera;
    private XROrigin3D _mainOrigin;
    private Camera3D _mainCamera;
    private Godot.Environment _mainCameraEnvironment;
    private MeshInstance3D _floor;
    private ShaderMaterial _floorMaterial;
    private MeshInstance3D _surround;
    private ShaderMaterial _surroundMaterial;
    private Node3D _titleAnchor;
    private Label3D _title3D;
    private Label3D _version3D;
    private Label3D _error3D;
    private MeshInstance3D _progress3D;
    private ShaderMaterial _progress3DMaterial;
    private CanvasLayer _uiLayer;
    private Control _uiRoot;
    private ColorRect _background;
    private Control _contentRoot;
    private TextureRect _grid;
    private Label _titleLabel;
    private Label _versionLabel;
    private Label _errorLabel;
    private ColorRect _progressTrack;
    private ColorRect _progressFill;
    private Vector2I _gridPixels;
    private Vector2 _laidOutSize;
    private readonly Godot.Collections.Array _loadProgress = new() { 0.0f };

    public override void _Ready()
    {
        // After the player has walked, so that the grid moves in the same frame.
        ProcessPriority = 1000;
        string version = ProjectSettings.GetSetting("application/config/version", "").AsString();
        _versionText = version.Length > 0 ? "v" + version : "";
        _headless = string.Equals(DisplayServer.GetName(), "headless", StringComparison.OrdinalIgnoreCase);
        _headsetMode = !Preview3D && (GetViewport().UseXR || XRStartup.SessionReady);
        _show3D = Preview3D || _headsetMode;
        _xrOrigin = GetNodeOrNull<XROrigin3D>("XROrigin3D");
        _xrCamera = GetNodeOrNull<XRCamera3D>("XROrigin3D/XRCamera3D");

        if (Skip || ShouldSkipNow())
        {
            // Root is still setting up its children during the engine's first scene _Ready.
            BuildEnvironment();
            Callable.From(SkipToMain).CallDeferred();
            SetProcess(false);
            SetProcessInput(false);
            return;
        }
        BuildScreen();
        BeginLoad();
        SetProcessInput(true);
    }

    public override void _ExitTree()
    {
        DisconnectFrameHandler();
        GiveBackEnvironment();
        ClearGreyEnvironment();
        SetProcess(false);
    }

    public override void _Input(InputEvent @event)
    {
        bool pressed = @event is InputEventKey { Pressed: true } or InputEventMouseButton { Pressed: true };
        if (!pressed)
            return;
        if (_phase == Phase.Failed)
        {
            GetViewport().SetInputAsHandled();
            GetTree().Quit(1);
            return;
        }
        if (_phase == Phase.Loading && !_minimumCancelled)
        {
            _minimumCancelled = true;
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        _elapsed += delta;
        if (_phase == Phase.Finished)
            return;
        FollowMainOrigin();

        if (_phase == Phase.Failed)
        {
            _failureElapsed += delta;
            if (_failureElapsed >= FailureSeconds)
            {
                Finish();
                GetTree().Quit(1);
            }
            UpdateVisuals();
            return;
        }

        if (_phase == Phase.FadingOut)
        {
            float fade = FadeOutSeconds <= 0f ? 1f : (float)((_elapsed - _fadeOutStart) / FadeOutSeconds);
            if (fade >= 1f)
            {
                Finish();
                return;
            }
            UpdateVisuals();
            return;
        }

        if (_headsetMode && !_poseLocked)
            TryLockHeadPose();
        if (XrTriggerPressed())
            _minimumCancelled = true;

        PollLoad();
        if (_phase != Phase.Loading)
            return;
        if (_headless && _mainAdded)
            CountDrawnFrame();

        if (!_show3D)
            UpdateWindowLayout();

        bool minimumMet = _minimumCancelled || _elapsed >= Math.Max(FadeInSeconds, MinimumSeconds - FadeOutSeconds);
        _showProgress = !_minimumCancelled && _elapsed >= MinimumSeconds && _framesDrawn < 3;
        bool timedOut = _elapsed >= Math.Max(0f, ReadyTimeoutSeconds - Math.Max(0f, FadeOutSeconds));
        bool ready = _minimumCancelled || MainContentReady() || timedOut;
        if (_framesDrawn >= 3 && minimumMet && ready)
        {
            _phase = Phase.FadingOut;
            _fadeOutStart = _elapsed;
            GiveBackEnvironment();
            _showProgress = false;
        }
        UpdateVisuals();
    }

    private bool MainContentReady()
    {
        if (_mainScene == null || !GodotObject.IsInstanceValid(_mainScene))
            return false;
        var world = FindFirst<WorldLoader>(_mainScene);
        if (world != null && (world.Current == null || world.IsLoading))
            return false;
        var cabinets = FindFirst<CabinetLoader>(_mainScene);
        if (cabinets != null && cabinets.IsBusy)
            return false;
        return true;
    }

    /// <summary>Whether a run with these arguments and display server skips the start screen.</summary>
    public static bool ShouldSkip(string[] args, string displayServer)
    {
        if (string.Equals(displayServer, "headless", StringComparison.OrdinalIgnoreCase))
            return true;
        return Array.IndexOf(args ?? Array.Empty<string>(), SkipArgument) >= 0;
    }

    /// <summary>Places the title ahead of this head pose and locks it in the room.</summary>
    public void SetInitialHeadPose(Transform3D headPose)
    {
        _poseLocked = true;
        PlaceTitle(headPose);
    }

    private bool ShouldSkipNow()
    {
        if (Skip || Array.IndexOf(OS.GetCmdlineArgs(), SkipArgument) >= 0 || Array.IndexOf(OS.GetCmdlineUserArgs(), SkipArgument) >= 0)
            return true;
        return !AllowHeadless && string.Equals(DisplayServer.GetName(), "headless", StringComparison.OrdinalIgnoreCase);
    }

    private void SkipToMain()
    {
        if (!ResourceLoader.Exists(MainScenePath))
        {
            FailSkipped("the scene is missing");
            return;
        }
        if (GD.Load<PackedScene>(MainScenePath) is not { } scene)
        {
            FailSkipped("the scene could not be loaded");
            return;
        }
        Node main;
        try
        {
            main = scene.Instantiate();
        }
        catch (Exception error)
        {
            FailSkipped(error.Message);
            return;
        }
        if (main == null)
        {
            FailSkipped("the scene could not be instanced");
            return;
        }
        GetTree().Root.AddChild(main);
        GetTree().CurrentScene = main;
        ClearGreyEnvironment();
        QueueFree();
    }

    private void FailSkipped(string detail)
    {
        BuildScreen();
        Fail(LoadErrorMessage, detail);
        SetProcess(true);
        SetProcessInput(true);
    }

    private void BuildScreen()
    {
        BuildEnvironment();
        BuildWindowUi();
        BuildHeadsetWorld();

        if (Preview3D && _xrCamera != null)
        {
            _xrCamera.Position = new Vector3(0f, 1.6f, 0f);
            _xrCamera.Rotation = Vector3.Zero;
            _xrCamera.Fov = 60f;
        }
        if (_xrCamera != null)
            _xrCamera.Current = true;
        if (_previewCamera == null && Preview3D)
            _previewCamera = _xrCamera;

        PlaceTitle(DefaultHeadPose);
        _poseLocked = !_headsetMode || Preview3D;
        ApplyModeVisibility();
        UpdateWindowLayout();
        UpdateVisuals();
    }

    private void BeginLoad()
    {
        if (!ResourceLoader.Exists(MainScenePath))
        {
            Fail(LoadErrorMessage, "the scene is missing");
            return;
        }
        Error error = ResourceLoader.LoadThreadedRequest(MainScenePath, "", false, ResourceLoader.CacheMode.Reuse);
        if (error != Error.Ok)
        {
            Fail(LoadErrorMessage, $"the loader returned {error}");
            return;
        }
        _resourceRequested = true;
    }

    private void PollLoad()
    {
        if (!_resourceRequested || _resourceLoaded || _mainAdded)
            return;

        ResourceLoader.ThreadLoadStatus status = ResourceLoader.LoadThreadedGetStatus(MainScenePath, _loadProgress);
        if (_loadProgress.Count > 0)
            _progress = Mathf.Clamp(_loadProgress[0].AsSingle(), 0f, 1f);

        if (status == ResourceLoader.ThreadLoadStatus.InProgress)
            return;
        if (status != ResourceLoader.ThreadLoadStatus.Loaded)
        {
            Fail(LoadErrorMessage, $"the loader returned {status}");
            return;
        }

        _resourceLoaded = true;
        _progress = 1f;
        Resource resource = ResourceLoader.LoadThreadedGet(MainScenePath);
        if (resource is not PackedScene packed)
        {
            Fail(LoadErrorMessage, "the scene is not a scene resource");
            return;
        }

        Node main;
        var instantiateClock = Stopwatch.StartNew();
        try
        {
            main = packed.Instantiate();
        }
        catch (Exception error)
        {
            Fail(LoadErrorMessage, error.Message);
            return;
        }
        instantiateClock.Stop();
        InstantiateMilliseconds = instantiateClock.Elapsed.TotalMilliseconds;
        if (main == null)
        {
            Fail(LoadErrorMessage, "the scene could not be instanced");
            return;
        }

        _mainScene = main;
        _mainAdded = true;
        _mainAddedAt = Stopwatch.GetTimestamp();
        if (!_headless)
        {
            RenderingServer.FramePostDraw += CountDrawnFrame;
            _frameHandlerConnected = true;
        }

        World3D world = _world3D ?? GetViewport().FindWorld3D();
        if (world != null && world.Environment == _greyEnvironment)
            world.Environment = null;

        var readyClock = Stopwatch.StartNew();
        GetTree().Root.AddChild(main);
        GetTree().CurrentScene = main;
        readyClock.Stop();
        MainReadyMilliseconds = readyClock.Elapsed.TotalMilliseconds;

        if (world != null && world.Environment == null)
            world.Environment = _greyEnvironment;

        HandOverView(main);
    }

    /// <summary>
    /// The headset draws from the current origin. The room's takes over at once and the grid and title
    /// go with it, otherwise the player would jump to the room's place when this scene is freed.
    /// </summary>
    private void HandOverView(Node main)
    {
        _mainCamera = FindFirst<Camera3D>(main);
        if (_mainCamera != null)
        {
            _mainCameraEnvironment = _mainCamera.Environment;
            _mainCamera.Environment = _greyEnvironment;
        }
        if (Preview3D)
            return;
        _mainOrigin = FindFirst<XROrigin3D>(main);
        if (_mainOrigin != null)
            _mainOrigin.Current = true;
        _mainCamera?.MakeCurrent();
        FollowMainOrigin();
    }

    private void FollowMainOrigin()
    {
        if (_mainOrigin != null && GodotObject.IsInstanceValid(_mainOrigin) && _mainOrigin.IsInsideTree())
            GlobalTransform = _mainOrigin.GlobalTransform.Orthonormalized();
    }

    private void GiveBackEnvironment()
    {
        if (_mainCamera != null && GodotObject.IsInstanceValid(_mainCamera) && _mainCamera.Environment == _greyEnvironment)
            _mainCamera.Environment = _mainCameraEnvironment;
        _mainCamera = null;
    }

    private void CountDrawnFrame()
    {
        if (_phase is Phase.Failed or Phase.Finished || !_mainAdded || _mainScene == null || !GodotObject.IsInstanceValid(_mainScene))
            return;
        _framesDrawn++;
        if (_framesDrawn == 1)
            FirstMainFrameMilliseconds = (Stopwatch.GetTimestamp() - _mainAddedAt) * 1000.0 / Stopwatch.Frequency;
        if (_framesDrawn >= 3)
            DisconnectFrameHandler();
    }

    private void Finish()
    {
        if (_phase == Phase.Finished)
            return;
        _phase = Phase.Finished;
        DisconnectFrameHandler();
        GiveBackEnvironment();
        ClearGreyEnvironment();
        QueueFree();
    }

    private void DisconnectFrameHandler()
    {
        if (!_frameHandlerConnected)
            return;
        _frameHandlerConnected = false;
        RenderingServer.FramePostDraw -= CountDrawnFrame;
    }

    private void Fail(string message, string detail)
    {
        if (_phase is Phase.Failed or Phase.Finished)
            return;
        _phase = Phase.Failed;
        _showProgress = false;
        _errorMessage = message;
        _lastLogLine = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [Start] {message} ({MainScenePath}): {detail}";
        GD.Print(_lastLogLine);
        _failureElapsed = 0;
        if (_errorLabel != null)
            _errorLabel.Text = message;
        if (_error3D != null)
            _error3D.Text = message;
        UpdateVisuals();
    }

    private void BuildEnvironment()
    {
        _greyEnvironment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = Grey,
            BackgroundEnergyMultiplier = 1f,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = Colors.White,
            AmbientLightEnergy = 0.7f,
            TonemapMode = Godot.Environment.ToneMapper.Linear,
        };
        if (GetViewport().FindWorld3D() is { } world)
            _world3D = world;
        if (_world3D != null)
            _world3D.Environment = _greyEnvironment;
    }

    private void ClearGreyEnvironment()
    {
        if (_greyEnvironment == null || _world3D == null)
            return;
        if (GodotObject.IsInstanceValid(_world3D) && _world3D.Environment == _greyEnvironment)
            _world3D.Environment = null;
    }

    private void BuildWindowUi()
    {
        _uiLayer = new CanvasLayer { Name = "StartWindow", Layer = 100 };
        AddChild(_uiLayer);
        _uiRoot = new Control { Name = "WindowRoot", MouseFilter = Control.MouseFilterEnum.Ignore };
        _uiRoot.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _uiLayer.AddChild(_uiRoot);

        _background = new ColorRect
        {
            Name = "Background", Color = Grey, MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _background.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _uiRoot.AddChild(_background);

        _contentRoot = new Control { Name = "Content", MouseFilter = Control.MouseFilterEnum.Ignore };
        _contentRoot.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _uiRoot.AddChild(_contentRoot);

        _grid = new TextureRect
        {
            Name = "Grid", ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _grid.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _contentRoot.AddChild(_grid);
        RebuildGridTexture();

        _titleLabel = new Label
        {
            Name = "Title", Text = "XRCade", HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _titleLabel.AddThemeFontOverride("font", VrTheme.TitleFont);
        _titleLabel.AddThemeColorOverride("font_color", VrTheme.Text);
        _contentRoot.AddChild(_titleLabel);

        _versionLabel = new Label
        {
            Name = "Version", Text = _versionText, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _versionLabel.AddThemeFontOverride("font", VrTheme.BodyFont);
        _versionLabel.AddThemeColorOverride("font_color", VrTheme.TextDim);
        _contentRoot.AddChild(_versionLabel);

        _progressTrack = new ColorRect
        {
            Name = "ProgressLine", Color = VrTheme.Border with { A = 0.55f },
            MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false,
        };
        _contentRoot.AddChild(_progressTrack);
        _progressFill = new ColorRect
        {
            Name = "ProgressFill", Color = VrTheme.TextDim, MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _progressTrack.AddChild(_progressFill);

        _errorLabel = new Label
        {
            Name = "Error", Text = "", HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore, Visible = false,
        };
        _errorLabel.AddThemeFontOverride("font", VrTheme.BodyFont);
        _errorLabel.AddThemeColorOverride("font_color", VrTheme.Danger);
        _contentRoot.AddChild(_errorLabel);
    }

    private void BuildHeadsetWorld()
    {
        _surroundMaterial = new ShaderMaterial
        {
            Shader = new Shader { Code = SurroundShaderCode },
            RenderPriority = 10,
        };
        _surround = new MeshInstance3D
        {
            Name = "Surround",
            Mesh = new SphereMesh { Radius = 100f, Height = 200f, RadialSegments = 16, Rings = 8 },
            MaterialOverride = _surroundMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(_surround);

        _floorMaterial = new ShaderMaterial
        {
            Shader = new Shader { Code = FloorShaderCode },
            RenderPriority = 20,
        };
        _floor = new MeshInstance3D
        {
            Name = "Floor", Mesh = new PlaneMesh { Size = new Vector2(200f, 200f) },
            MaterialOverride = _floorMaterial, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(_floor);

        _titleAnchor = new Node3D { Name = "TitlePanel" };
        AddChild(_titleAnchor);

        Font titleFont = VrTheme.TitleFont;
        Vector2 titlePixels = titleFont.GetStringSize("XRCade", HorizontalAlignment.Left, -1, Title3DFontSize);
        float titlePixelSize = 1f / Mathf.Max(titlePixels.X, 1f);
        float titleHeight = titlePixels.Y * titlePixelSize;
        _title3D = new Label3D
        {
            Name = "Title3D", Text = "XRCade", Font = titleFont, FontSize = Title3DFontSize,
            PixelSize = titlePixelSize, Width = titlePixels.X + 2f, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.Off,
            Modulate = VrTheme.Text, Shaded = false, DoubleSided = false, NoDepthTest = true,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps,
            RenderPriority = 20,
        };
        _titleAnchor.AddChild(_title3D);

        Font bodyFont = VrTheme.BodyFont;
        Vector2 versionPixels = bodyFont.GetStringSize(_versionText, HorizontalAlignment.Left, -1, Version3DFontSize);
        float versionPixelSize = 0.16f / Mathf.Max(versionPixels.X, 1f);
        float versionHeight = versionPixels.Y * versionPixelSize;
        float versionY = -titleHeight * 0.40f;
        _version3D = new Label3D
        {
            Name = "Version3D", Text = _versionText, Font = bodyFont, FontSize = Version3DFontSize,
            PixelSize = versionPixelSize, Width = versionPixels.X + 2f, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.Off,
            Modulate = VrTheme.TextDim, Shaded = false, DoubleSided = false, NoDepthTest = true,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps,
            Position = new Vector3(0f, versionY, 0f),
            RenderPriority = 20,
        };
        _titleAnchor.AddChild(_version3D);

        _progress3DMaterial = new ShaderMaterial
        {
            Shader = new Shader { Code = ProgressShaderCode },
            RenderPriority = 20,
        };
        _progress3D = new MeshInstance3D
        {
            Name = "Progress3D", Mesh = new QuadMesh { Size = new Vector2(0.42f, 0.008f) },
            MaterialOverride = _progress3DMaterial, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Position = new Vector3(0f, versionY - versionHeight * 0.5f - 0.08f, 0f), Visible = false,
        };
        _titleAnchor.AddChild(_progress3D);

        Vector2 errorPixels = bodyFont.GetStringSize(LoadErrorMessage, HorizontalAlignment.Left, -1, Error3DFontSize);
        float errorPixelSize = 0.7f / Mathf.Max(errorPixels.X, 1f);
        _error3D = new Label3D
        {
            Name = "Error3D", Text = "", Font = bodyFont, FontSize = Error3DFontSize,
            PixelSize = errorPixelSize, Width = 0.7f / errorPixelSize, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Modulate = VrTheme.Danger, Shaded = false, DoubleSided = false, NoDepthTest = true,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmaps,
            Position = new Vector3(0f, versionY - versionHeight * 0.5f - 0.08f, 0f), Visible = false,
            RenderPriority = 20,
        };
        _titleAnchor.AddChild(_error3D);
    }

    private void RebuildGridTexture()
    {
        Vector2I pixels = DisplayServer.WindowGetSize();
        if (pixels.X <= 0 || pixels.Y <= 0)
        {
            Vector2 logical = GetViewport().GetVisibleRect().Size;
            pixels = new Vector2I(Math.Max(1, Mathf.RoundToInt(logical.X)), Math.Max(1, Mathf.RoundToInt(logical.Y)));
        }
        if (pixels == _gridPixels && _grid.Texture != null)
            return;

        if (FileAccess.FileExists(GridPath))
        {
            string svg = FileAccess.GetFileAsString(GridPath);
            if (svg.TrimStart().StartsWith("<svg", StringComparison.Ordinal))
            {
                svg = svg.Replace("width=\"1600\" height=\"900\"", $"width=\"{pixels.X}\" height=\"{pixels.Y}\"");
                var image = new Image();
                if (image.LoadSvgFromString(svg, 1f) == Error.Ok)
                {
                    _gridPixels = pixels;
                    _grid.Texture = ImageTexture.CreateFromImage(image);
                    return;
                }
            }
        }
        // Exported builds pack the SVG as an imported texture instead of the source file.
        Texture2D imported = GD.Load<Texture2D>(GridPath);
        if (imported == null)
            return;
        _gridPixels = pixels;
        _grid.Texture = imported;
    }

    private void UpdateWindowLayout()
    {
        if (_uiRoot == null || _show3D)
            return;
        Vector2 logical = GetViewport().GetVisibleRect().Size;
        if (logical.X <= 0f || logical.Y <= 0f)
            return;
        if (logical != _laidOutSize)
        {
            _laidOutSize = logical;
            RebuildGridTexture();
        }
        float scale = Mathf.Clamp(logical.Y / 720f, 0.5f, 3f);
        float titleSize = Mathf.RoundToInt(Title2DSize * scale);
        float versionSize = Mathf.RoundToInt(Version2DSize * scale);
        float titleTop = logical.Y * 0.145f;
        float titleHeight = titleSize * 1.35f;
        _titleLabel.AddThemeFontSizeOverride("font_size", (int)titleSize);
        _titleLabel.Position = new Vector2(0f, titleTop);
        _titleLabel.Size = new Vector2(logical.X, titleHeight);

        float versionHeight = versionSize * 1.5f;
        float versionTop = titleTop + titleHeight + 2f * scale;
        _versionLabel.AddThemeFontSizeOverride("font_size", (int)versionSize);
        _versionLabel.Position = new Vector2(0f, versionTop);
        _versionLabel.Size = new Vector2(logical.X, versionHeight);

        float lineTop = Mathf.Round(logical.Y * 0.492f);
        float lineWidth = Mathf.Clamp(logical.X * 0.30f, 240f, 560f);
        _progressTrack.Position = new Vector2((logical.X - lineWidth) * 0.5f, lineTop);
        _progressTrack.Size = new Vector2(lineWidth, Math.Max(2f, 2f * scale));
        UpdateProgressFill();

        _errorLabel.AddThemeFontSizeOverride("font_size", (int)Mathf.RoundToInt(24f * scale));
        _errorLabel.Position = new Vector2(logical.X * 0.15f, lineTop - 8f * scale);
        _errorLabel.Size = new Vector2(logical.X * 0.70f, 80f * scale);
    }

    private void UpdateProgressFill()
    {
        if (_progressTrack == null || _progressFill == null)
            return;
        _progressFill.Position = Vector2.Zero;
        _progressFill.Size = new Vector2(_progressTrack.Size.X * Mathf.Clamp(_progress, 0f, 1f), _progressTrack.Size.Y);
        if (_progress3DMaterial != null)
            _progress3DMaterial.SetShaderParameter("progress", Mathf.Clamp(_progress, 0f, 1f));
    }

    private void ApplyModeVisibility()
    {
        if (_uiLayer != null)
            _uiLayer.Visible = !_show3D;
        if (_floor != null)
            _floor.Visible = _show3D;
        if (_surround != null)
            _surround.Visible = _show3D;
        if (_titleAnchor != null)
            _titleAnchor.Visible = _show3D;
        if (_previewCamera != null && Preview3D)
            _previewCamera.Current = true;
    }

    private float FadeOutAmount()
    {
        if (_phase != Phase.FadingOut)
            return 0f;
        return FadeOutSeconds <= 0f ? 1f : Mathf.Clamp((float)((_elapsed - _fadeOutStart) / FadeOutSeconds), 0f, 1f);
    }

    private void UpdateVisuals()
    {
        float fadeIn = FadeInSeconds <= 0f ? 1f : Mathf.Clamp((float)(_elapsed / FadeInSeconds), 0f, 1f);
        float fadeOut = FadeOutAmount();
        float fade = _phase == Phase.Failed ? 1f : (1f - fadeOut) * fadeIn;

        _showProgress = _phase != Phase.Failed && _phase != Phase.Finished && _showProgress;
        UpdateProgressFill();
        if (_show3D)
        {
            if (_surroundMaterial != null)
                _surroundMaterial.SetShaderParameter("opacity", 1f - fadeOut);
            if (_floorMaterial != null)
                _floorMaterial.SetShaderParameter("opacity", fade);
            if (_progress3DMaterial != null)
                _progress3DMaterial.SetShaderParameter("opacity", fade);
            if (_title3D != null)
                _title3D.Modulate = VrTheme.Text with { A = fade };
            if (_version3D != null)
                _version3D.Modulate = VrTheme.TextDim with { A = fade };
            if (_error3D != null)
                _error3D.Modulate = VrTheme.Danger with { A = fade };
            if (_floor != null)
                _floor.Visible = _show3D;
            if (_surround != null)
                _surround.Visible = _show3D;
            if (_titleAnchor != null)
                _titleAnchor.Visible = _show3D;
            if (_progress3D != null)
                _progress3D.Visible = _showProgress;
            if (_error3D != null)
                _error3D.Visible = _phase == Phase.Failed;
            return;
        }

        if (_background != null)
            _background.Color = Grey with { A = 1f - fadeOut };
        if (_contentRoot != null)
            _contentRoot.Modulate = Colors.White with { A = fade };
        if (_progressTrack != null)
            _progressTrack.Visible = _showProgress && fade > 0f;
        if (_errorLabel != null)
            _errorLabel.Visible = _phase == Phase.Failed;
    }

    private void PlaceTitle(Transform3D headPose)
    {
        if (_titleAnchor == null)
            return;
        Vector3 forward = -headPose.Basis.Z;
        forward.Y = 0f;
        if (forward.LengthSquared() < 0.000001f)
            forward = Vector3.Forward;
        forward = forward.Normalized();
        Vector3 position = new(headPose.Origin.X + forward.X * 2.5f, 1.55f, headPose.Origin.Z + forward.Z * 2.5f);
        Basis basis = Basis.LookingAt(forward, Vector3.Up);
        _titleAnchor.GlobalTransform = new Transform3D(basis, position);
    }

    private void TryLockHeadPose()
    {
        if (_poseLocked)
            return;
        XRInterface xr = XRServer.PrimaryInterface;
        if (xr == null || xr.GetTrackingStatus() != XRInterface.TrackingStatus.NormalTracking)
            return;
        _trackingFrames++;
        if (_trackingFrames < 2)
            return;
        Transform3D pose = _xrCamera != null ? _xrCamera.GlobalTransform : XRServer.GetHmdTransform();
        PlaceTitle(pose);
        _poseLocked = true;
    }

    private static readonly Transform3D DefaultHeadPose = new(Basis.Identity, new Vector3(0f, 1.6f, 0f));
    private static readonly string[] XrTrackerNames = { "left_hand", "right_hand" };
    private static readonly string[] XrButtonNames = { "trigger_click", "menu_button", "ax_button", "by_button" };
    private static readonly StringName TriggerInput = "trigger";

    private static T FindFirst<T>(Node root) where T : Node
    {
        if (root is T match)
            return match;
        foreach (Node child in root.GetChildren())
        {
            T found = FindFirst<T>(child);
            if (found != null)
                return found;
        }
        return null;
    }

    private static bool XrTriggerPressed()
    {
        foreach (string trackerName in XrTrackerNames)
        {
            if (XRServer.GetTracker(trackerName) is not XRControllerTracker tracker)
                continue;
            Variant trigger = tracker.Call(XRPositionalTracker.MethodName.GetInput, TriggerInput);
            if (trigger.VariantType is Variant.Type.Float or Variant.Type.Int && trigger.AsSingle() > 0.5f)
                return true;
            foreach (string button in XrButtonNames)
            {
                Variant value = tracker.Call(XRPositionalTracker.MethodName.GetInput, new StringName(button));
                if (value.VariantType == Variant.Type.Bool && value.AsBool())
                    return true;
            }
        }
        return false;
    }
}
