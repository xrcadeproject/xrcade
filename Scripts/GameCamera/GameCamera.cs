using System;
using System.IO;
using Godot;
using Xrcade.Cabinets;
using Xrcade.GameCameras;
using Xrcade.Serial;
using Xrcade.Settings;

/// <summary>
/// Gives the cabinet's game a camera. The node is the lens: its position, looking along -Z. The camera
/// exists only inside the game's process, nothing is installed on the PC. Pictures are made only while the
/// game has the camera open. See docs/game-camera.md.
/// </summary>
[GlobalClass]
public partial class GameCamera : Node3D
{
    public enum PictureSource
    {
        /// <summary>What a camera at this place sees in the room, the player included.</summary>
        Room = 0,
        /// <summary>A camera of the PC. Not available yet, shows <see cref="Picture"/>.</summary>
        Webcam = 1,
        /// <summary><see cref="Picture"/>, scaled to the size the game wants.</summary>
        Texture = 2,
    }

    /// <summary>
    /// Render layer 21, for things that only game cameras see, e.g. the player's body. Godot's cameras and
    /// mirrors look at layers 1 to 20 unless told otherwise.
    /// </summary>
    public const uint CameraOnlyLayer = 1u << 20;

    private const int MaxRate = 30;
    private const string ProjectDll = "res://native/camera_hook/bin/" + CameraLink.DllFileName;

    /// <summary>The game was told about the camera and started it.</summary>
    [Signal] public delegate void openedEventHandler();
    /// <summary>The game stopped the camera, or the game ended.</summary>
    [Signal] public delegate void closedEventHandler();

    private bool _enabled = true, _mirror, _hideOtherCameras;
    private string _cameraName = "XRCade Camera", _override = "";
    private Vector2I _resolution;
    private int _frameRate, _extraDevices;

    /// <summary>Off: the game does not find this camera.</summary>
    [Export] public bool Enabled { get => _enabled; set { _enabled = value; Reconnect(); } }

    [ExportGroup("Picture")]
    [Export] public PictureSource Source { get; set; }
    /// <summary>For the source Texture: any texture, also a ViewportTexture.</summary>
    [Export] public Texture2D Picture { get; set; }
    /// <summary>Vertical field of view in degrees.</summary>
    [Export(PropertyHint.Range, "10,140,0.5")] public float Fov { get; set; } = 60;
    /// <summary>Swaps left and right.</summary>
    [Export] public bool Mirror { get => _mirror; set { _mirror = value; Reconnect(); } }

    [ExportGroup("Device")]
    /// <summary>What the game reads as the name of the camera.</summary>
    [Export] public string CameraName { get => _cameraName; set { _cameraName = value ?? ""; Reconnect(); } }
    /// <summary>The only size the game can choose. 0 x 0: the usual sizes from 320 x 240 to 1920 x 1080.</summary>
    [Export] public Vector2I Resolution { get => _resolution; set { _resolution = value; Reconnect(); } }
    /// <summary>Pictures per second, at most 30. 0: what the game wants.</summary>
    [Export(PropertyHint.Range, "0,30,1")] public int FrameRate { get => _frameRate; set { _frameRate = value; Reconnect(); } }
    /// <summary>More cameras with a plain dark picture, at most 640 x 480, for games that count their cameras.</summary>
    [Export(PropertyHint.Range, "0,3,1")] public int ExtraDevices { get => _extraDevices; set { _extraDevices = value; Reconnect(); } }
    /// <summary>The game sees only XRCade's cameras. For games that refuse to work with more cameras than theirs.</summary>
    [Export] public bool HideOtherCameras { get => _hideOtherCameras; set { _hideOtherCameras = value; Reconnect(); } }

    [ExportGroup("Game")]
    /// <summary>Executable name of the game, for use outside a cabinet. Empty: the program chosen for the cabinet.</summary>
    [Export] public string GameProgramOverride { get => _override; set { _override = value ?? ""; Reconnect(); } }

    /// <summary>The game takes pictures now.</summary>
    public bool IsOpen { get; private set; }
    /// <summary>The game runs and can find the camera.</summary>
    public new bool IsConnected => _port is { Connected: true };
    /// <summary>Size of the pictures the game takes, 0 x 0 while closed.</summary>
    public Vector2I PictureSize { get; private set; }

    /// <summary>Cameras in use right now, so the player's body is only there when someone looks.</summary>
    public static int OpenCount { get; private set; }

    private CameraPort _port;
    private (string Program, CameraOffer Offer) _served;
    private PictureReader _reader;
    private SubViewport _viewport;
    private Camera3D _camera;
    private TextureRect _texture;
    private double _untilNext;
    private bool _drawing;

    static GameCamera() => CameraLink.Log = Log;

    public override void _EnterTree()
    {
        if (Engine.IsEditorHint())
            return;
        Config.Changed += OnConfigChanged;
        Reconnect();
    }

    public override void _ExitTree()
    {
        if (Engine.IsEditorHint())
            return;
        Config.Changed -= OnConfigChanged;
        _port?.Dispose();
        _port = null;
        _served = default;
        Close();
    }

    private void OnConfigChanged(string path) => Reconnect();

    private void Reconnect()
    {
        if (!IsInsideTree() || Engine.IsEditorHint())
            return;
        string program = SerialHookNames.NormalizeExe(_override.Trim().Length > 0 ? _override : CabinetContext.ProgramOf(this));
        int rate = _frameRate > 0 ? Math.Min(_frameRate, MaxRate) : MaxRate;
        bool fixedSize = _resolution.X >= 16 && _resolution.Y >= 16;
        var offer = new CameraOffer(_cameraName.Trim().Length > 0 ? _cameraName.Trim() : "Camera",
            fixedSize ? Math.Min(_resolution.X, CameraBlock.MaxWidth) & ~1 : 0, fixedSize ? Math.Min(_resolution.Y, CameraBlock.MaxHeight) & ~1 : 0,
            rate, _mirror, _hideOtherCameras, Math.Clamp(_extraDevices, 0, CameraBlock.MaxExtraDevices));
        var wanted = _enabled && program.Length > 0 ? (program, offer) : default;
        if (wanted == _served)
            return;
        bool sameGame = wanted.program == _served.Program;
        _served = wanted;
        if (sameGame || _enabled)
            _port?.Dispose();
        else
            _port?.Withdraw();
        _port = wanted.program == null ? null : CameraLink.Add(program, FindDll(), offer);
    }

    // Like the serial hook: beside the executable in an exported build, else in the project.
    private static string FindDll()
    {
        string besideExe = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? "", CameraLink.DllFileName);
        string inProject = ProjectSettings.GlobalizePath(ProjectDll);
        return !File.Exists(besideExe) && File.Exists(inProject) ? inProject : besideExe;
    }

    private static void Log(string message, bool warning)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [GameCamera] {message}";
        if (warning)
            GD.PushWarning(line);
        else
            GD.Print(line);
    }

    public override void _Process(double delta)
    {
        bool open = _port is { Open: true, Width: > 0, Height: > 0 };
        if (open != IsOpen)
        {
            if (open)
                Open();
            else
                Close();
        }
        if (!IsOpen)
            return;
        _untilNext -= delta;
        if (_untilNext > 0 || _drawing || _reader.Busy)
            return;
        double interval = Math.Max(_port.IntervalSeconds, 1.0 / MaxRate);
        _untilNext = Math.Max(_untilNext + interval, 0);
        Draw(new Vector2I(_port.Width, _port.Height));
    }

    private void Open()
    {
        IsOpen = true;
        OpenCount++;
        _untilNext = 0;
        _reader ??= new PictureReader();
        if (_viewport == null)
        {
            _viewport = new SubViewport
            {
                Name = "Picture", RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
                Msaa3D = Viewport.Msaa.Msaa2X, PositionalShadowAtlasSize = 0, HandleInputLocally = false,
                GuiDisableInput = true, AudioListenerEnable3D = false,
            };
            _camera = new Camera3D { Near = 0.05f, Far = 50, CullMask = 0xFFFFF | CameraOnlyLayer };
            _texture = new TextureRect { ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale };
            _viewport.AddChild(_camera);
            _viewport.AddChild(_texture);
            AddChild(_viewport);
            _camera.MakeCurrent();
        }
        PictureSize = new Vector2I(_port.Width, _port.Height);
        Log($"{_served.Program} opened {_served.Offer.Name}, {PictureSize.X} x {PictureSize.Y}, {1 / Math.Max(_port.IntervalSeconds, 0.001):0.#} per second", false);
        EmitSignal(SignalName.opened);
    }

    private void Close()
    {
        if (_drawing)
            RenderingServer.FramePostDraw -= OnDrawn;
        _drawing = false;
        _reader?.Dispose();
        _reader = null;
        _viewport?.QueueFree();
        _viewport = null;
        if (!IsOpen)
            return;
        IsOpen = false;
        OpenCount--;
        PictureSize = Vector2I.Zero;
        EmitSignal(SignalName.closed);
    }

    private void Draw(Vector2I size)
    {
        PictureSize = size;
        if (_viewport.Size != size)
            _viewport.Size = size;
        bool room = Source == PictureSource.Room;
        _viewport.Disable3D = !room;
        _texture.Visible = !room;
        if (room)
        {
            _camera.GlobalTransform = GlobalTransform.Orthonormalized();
            _camera.Fov = Fov;
        }
        else
        {
            _texture.Texture = Picture;
            _texture.Size = size;
        }
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        _drawing = true;
        RenderingServer.FramePostDraw += OnDrawn;
    }

    private void OnDrawn()
    {
        RenderingServer.FramePostDraw -= OnDrawn;
        _drawing = false;
        if (_port != null)
            _reader.Start(RenderingServer.ViewportGetTexture(_viewport.GetViewportRid()), _viewport.Size.X, _viewport.Size.Y, _port);
    }
}
