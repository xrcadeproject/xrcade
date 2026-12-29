using System.Collections.Generic;
using Godot;
using Xrcade.Spectator;
using Xrcade.Worlds;

namespace Xrcade.Settings;

/// <summary>
/// Desktop / non-VR view with a smoothed camera ("Spectator" tab).
///
/// - First person: follows the headset camera with smoothing, so recordings and streams
///   don't shake with every head movement.
/// - Third person: a fixed camera; "Place camera here" stores the current head pose.
///
/// Where it draws: when the main window shows the headset (XR running), the spectator draws
/// into a SubViewport that takes the main window, while the headset keeps the root viewport.
/// Without a headset (desktop mode) it takes over the main window, and the "Desktop frame
/// limit" caps the frame rate.
/// </summary>
public partial class SpectatorCamera : Node, ISettingsPage
{
    public const string Section = "spectator";

    /// <summary>Camera to follow in first person. Empty: the first XRCamera3D in the scene.</summary>
    [Export] public Camera3D Head;

    /// <summary>What a camera sees by default.</summary>
    private const uint EveryLayer = 0xFFFFF;
    private static readonly int[] FpsLimits = { 0, 30, 60, 90, 120, 144 };

    public static readonly ChoiceSetting Mode = new()
    {
        Path = "spectator.mode", Label = "Camera",
        Options = new[] { "Off", "First person", "Third person" },
        Default = 0,
        Hint = "With a headset on, the view shows in this window on the PC. First person follows your head smoothly.",
    };
    public static readonly BoolSetting Models = new()
    {
        Path = "spectator.models", Label = "Show cameras in the room", Default = true,
        Hint = "Third person camera models stand in the room while the view is in third person.",
    };
    public static readonly BoolSetting Previews = new()
    {
        Path = "spectator.previews", Label = "Camera preview", Default = true,
        Hint = "Each camera model shows its picture on a screen beside it.",
    };
    public static readonly FloatSetting FollowSpeed = new()
    {
        Path = "spectator.follow_speed", Label = "Follow speed", Format = "0.0",
        Min = 0.5f, Max = 20f, Step = 0.5f, Default = 3f,
        Hint = "Lower is smoother, higher reacts faster.",
    };
    public static readonly FloatSetting Fov = new()
    {
        Path = "spectator.fov", Label = "Field of view", Unit = "°", Format = "0",
        Min = 30f, Max = 120f, Step = 1f, Default = 75f,
    };
    public static readonly FloatSetting HeightOffset = new()
    {
        Path = "spectator.fp_height_offset", Label = "First person height", Unit = "cm", Format = "0",
        Min = -30f, Max = 30f, Step = 1f, Default = 0f,
    };
    public static readonly ChoiceSetting FpsLimit = new()
    {
        Path = "spectator.fps_limit", Label = "Desktop frame limit",
        Options = new[] { "Unlimited", "30", "60", "90", "120", "144" },
        Default = 0,
        Hint = "Works without a headset only. In VR the headset sets the frame rate.",
    };

    public const string CamerasPrefix = "spectator.cameras.";
    public const string SelectedPrefix = "spectator.selected.";
    private const string LegacyPosition = "spectator.tp_position";
    private const string LegacyRotation = "spectator.tp_rotation";

    public string SettingsTitle => "Spectator";
    public int SettingsOrder => 10;
    public string SettingsSection => Section;
    public string SettingsIcon => UI.Icons.Video;

    public IEnumerable<SettingDef> GetSettings()
    {
        var options = new string[_cameras.Count];
        for (int i = 0; i < options.Length; i++)
            options[i] = CameraList.LabelOf(i);
        return new SettingDef[]
        {
            Mode,
            new ChoiceSetting
            {
                Path = SelectedPath(_roomId), Label = "Third person camera", Options = options, Default = 0,
                Enabled = () => !PlayerSettings.Locked.Value,
            },
            new ActionSetting
            {
                Label = "Add camera", ButtonText = "Add camera", DoneText = "Camera added",
                Hint = "Adds a camera half a metre in front of your head at eye height and shows it in third person.",
                Run = AddCamera, Enabled = () => !PlayerSettings.Locked.Value && _cameras.Count < CameraList.Max,
            },
            new ActionSetting
            {
                Label = "Remove camera", ButtonText = "Remove camera", DoneText = "Camera removed",
                Run = RemoveCamera, Enabled = () => !PlayerSettings.Locked.Value && _cameras.Count > CameraList.Min,
            },
            Models, Previews, Fov,
            new ActionSetting
            {
                Label = "Third person position", ButtonText = "Place camera here", DoneText = "Camera placed",
                Hint = "Stand where the camera should be and look at the cabinet, then press.",
                Run = SaveThirdPersonPose,
            },
            FollowSpeed, HeightOffset, FpsLimit, DesktopMenu.ButtonOn,
        };
    }

    public static string CamerasPath(string room) => CamerasPrefix + room;
    public static string SelectedPath(string room) => SelectedPrefix + room;

    public static Transform3D PoseTransform(CameraPose pose) =>
        new(new Basis(new Quaternion(pose.Qx, pose.Qy, pose.Qz, pose.Qw).Normalized()), new Vector3(pose.X, pose.Y, pose.Z));

    public static CameraPose PoseOf(Transform3D transform)
    {
        Quaternion rotation = transform.Basis.Orthonormalized().GetRotationQuaternion().Normalized();
        return new CameraPose(transform.Origin.X, transform.Origin.Y, transform.Origin.Z, rotation.X, rotation.Y, rotation.Z, rotation.W);
    }

    public CameraList Cameras => _cameras;
    public int CameraCount => _cameras.Count;
    public int SelectedIndex => _cameras.Selected;
    public string CamerasText => _cameras.Write();
    public Transform3D CameraTransform(int index) =>
        index >= 0 && index < _cameras.Count ? PoseTransform(_cameras[index]) : Transform3D.Identity;
    public Transform3D SelectedTransform => PoseTransform(_cameras[_cameras.Selected]);
    public SpectatorRig Rig => _rig;
    public string RoomId => _roomId;

    private Camera3D _camera;
    private SubViewport _view;
    private CameraList _cameras = CameraList.Default();
    private SpectatorRig _rig;
    private WorldLoader _world;
    private string _roomId = WorldRegistry.DefaultId;
    private string _lastBrokenRoom, _lastBrokenText;
    private bool _snap = true;
    private bool _xrSeen;

    public Camera3D Camera => _camera;
    /// <summary>The view the spectator draws into while a headset has the main window, null while there is none.</summary>
    public SubViewport View => _view;

    /// <summary>Raised when <see cref="View"/> is created or about to be freed.</summary>
    public static event System.Action ViewChanged;

    /// <summary>The active instance. A second copy (e.g. one in the cabinet and one in the main
    /// scene) stays inactive, so the rig can be instanced in more than one place.</summary>
    public static SpectatorCamera Instance { get; private set; }

    public override void _EnterTree()
    {
        if (Instance != null && Instance != this && IsInstanceValid(Instance))
            return;
        Instance = this;
        AddToGroup(ISettingsPage.Group);
    }

    private bool IsActive => Instance == this;

    public override void _Ready()
    {
        SetProcess(false);
        if (!IsActive)
            return;
        _camera = new Camera3D { Name = "SpectatorCamera", Current = false };
        Config.Changed += OnChanged;
        Callable.From(Setup).CallDeferred();
    }

    public override void _ExitTree()
    {
        if (!IsActive)
            return;
        Config.Changed -= OnChanged;
        if (IsInstanceValid(_world))
            _world.WorldLoaded -= OnWorldLoaded;
        _world = null;
        _rig = null;
        Instance = null;
        CloseView();
        if (_camera != null && _camera.GetParent() == null)
            _camera.Free();
        if (!GetViewport().UseXR)
            Engine.MaxFps = 0;
    }

    private void Setup()
    {
        Head ??= NodeFinder.FindFirst<XRCamera3D>(GetTree().CurrentScene ?? GetTree().Root);
        if (_rig == null)
        {
            _rig = new SpectatorRig { Name = "SpectatorRig", Spectator = this };
            AddChild(_rig);
        }
        _world = NodeFinder.FindFirst<WorldLoader>(GetTree().Root);
        if (_world != null)
            _world.WorldLoaded += OnWorldLoaded;
        LoadRoom(_world?.Current?.Id ?? WorldRegistry.DefaultId, warn: true);
        Apply();
    }

    private void OnChanged(string path)
    {
        if (!(path == Section || path.StartsWith(Section + ".", System.StringComparison.Ordinal)))
            return;
        if (path == Section || path == "spectator.cameras" || path == "spectator.selected"
            || path.StartsWith(CamerasPrefix, System.StringComparison.Ordinal)
            || path.StartsWith(SelectedPrefix, System.StringComparison.Ordinal))
            LoadRoom(_roomId, warn: true);
        Apply();
    }

    private bool XrOnMainWindow => GetViewport().UseXR;

    private void Apply()
    {
        int mode = Mode.Value;
        _camera.Fov = Fov.Value;
        // The player's own avatar: seen from their eyes without its head, from outside with it.
        _camera.CullMask = EveryLayer | (mode == 2 ? GameCamera.CameraOnlyLayer : Avatars.AvatarModel.OwnEyesLayer);
        bool showModels = mode == 2 && Models.Value;
        if (!showModels)
            _rig?.LetGoAll();
        _rig?.Refresh(showModels, Previews.Value);

        if (mode == 0)
        {
            Detach();
            if (!XrOnMainWindow)
                Engine.MaxFps = 0;
            _xrSeen = XrOnMainWindow;
            SetProcess(false);
            return;
        }

        if (XrOnMainWindow)
            AttachToView();
        else
            AttachToMainViewport();

        _xrSeen = XrOnMainWindow;
        // The headset paces VR; a cap would also throttle it.
        Engine.MaxFps = XrOnMainWindow ? 0 : FpsLimits[FpsLimit.Value];
        _snap = true;
        SetProcess(true);
    }

    private void AttachToMainViewport()
    {
        CloseView();
        if (_camera.GetParent() != this)
        {
            _camera.GetParent()?.RemoveChild(_camera);
            AddChild(_camera);
        }
        _camera.TopLevel = true;
        _camera.MakeCurrent();
    }

    private void AttachToView()
    {
        if (_view == null)
        {
            _view = new SubViewport
            {
                Name = "SpectatorView",
                Size = GetWindow().Size,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
                GuiEmbedSubwindows = true,
                Size2DOverrideStretch = true,
            };
            AddChild(_view);
            ViewChanged?.Invoke();
        }
        if (_camera.GetParent() != _view)
        {
            _camera.GetParent()?.RemoveChild(_camera);
            _view.AddChild(_camera);
        }
        _camera.TopLevel = true;
        _camera.MakeCurrent();
        AttachView();
    }

    private void Detach()
    {
        CloseView();
        if (_camera.GetParent() != null)
        {
            bool wasCurrent = _camera.Current;
            _camera.GetParent().RemoveChild(_camera);
            if (wasCurrent && Head != null && IsInstanceValid(Head))
                Head.MakeCurrent();
        }
    }

    private void CloseView()
    {
        if (_view == null)
            return;
        if (_camera.GetParent() == _view)
            _view.RemoveChild(_camera);
        _view.QueueFree();
        _view = null;
        ViewChanged?.Invoke();
        RestoreRoot();
    }

    private void RestoreRoot()
    {
        Window root = GetWindow();
        if (root == null)
            return;
        Vector2I size = root.Size;
        if (size.X < 2 || size.Y < 2 || DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Minimized)
            return;
        RenderingServer.ViewportAttachToScreen(root.GetViewportRid(), new Rect2(Vector2.Zero, (Vector2)size), (int)DisplayServer.MainWindowId);
    }

    /// <summary>Godot attaches the root window again on every resize or mode change.</summary>
    private void AttachView()
    {
        Window window = GetWindow();
        if (_view == null || window == null)
            return;
        Vector2I size = window.Size;
        if (size.X < 2 || size.Y < 2 || DisplayServer.WindowGetMode() == DisplayServer.WindowMode.Minimized)
            return;
        if (_view.Size != size)
            _view.Size = size;
        // The settings grow with the window as they do without a headset. The root cannot tell how much: with a headset
        // on, its 2D size is that of an eye.
        Vector2 room = (Vector2)size / window.ContentScaleSize;
        var canvas = (Vector2I)((Vector2)size / Mathf.Min(room.X, room.Y)).Round();
        if (_view.Size2DOverride != canvas)
            _view.Size2DOverride = canvas;
        RenderingServer.ViewportAttachToScreen(window.GetViewportRid(), new Rect2(), -1);
        RenderingServer.ViewportAttachToScreen(_view.GetViewportRid(), new Rect2(Vector2.Zero, (Vector2)size), (int)DisplayServer.MainWindowId);
    }

    public override void _Process(double delta)
    {
        if (_view != null)
        {
            if (!XrOnMainWindow)
            {
                Apply();
                return;
            }
            AttachView();
        }
        else if (XrOnMainWindow != _xrSeen)
        {
            Apply();
            return;
        }

        if (!_camera.IsInsideTree())
            return;

        Transform3D target = Target();
        if (_snap || (Mode.Value == 2 && _rig != null && _rig.IsHeld(_cameras.Selected)))
        {
            _camera.GlobalTransform = target;
            _snap = false;
            return;
        }
        // Frame-rate independent exponential smoothing.
        float t = 1f - Mathf.Exp(-FollowSpeed.Value * (float)delta);
        Transform3D current = _camera.GlobalTransform;
        var rotation = current.Basis.GetRotationQuaternion().Slerp(target.Basis.GetRotationQuaternion(), t);
        _camera.GlobalTransform = new Transform3D(new Basis(rotation), current.Origin.Lerp(target.Origin, t));
    }

    private Transform3D Target()
    {
        if (Mode.Value == 2)
        {
            if (_rig != null && _rig.TryGetPose(_cameras.Selected, out Transform3D live))
                return live;
            return PoseTransform(_cameras[_cameras.Selected]);
        }

        if (Head == null || !IsInstanceValid(Head))
            return _camera.GlobalTransform;
        Transform3D head = Head.GlobalTransform;
        // Keep the camera level: drop head roll, it is the most nauseating part on a flat screen.
        Vector3 forward = -head.Basis.Z;
        Basis level = forward.Cross(Vector3.Up).LengthSquared() > 1e-4f
            ? Basis.LookingAt(forward, Vector3.Up)
            : head.Basis.Orthonormalized();
        return new Transform3D(level, head.Origin + Vector3.Up * (HeightOffset.Value / 100f));
    }

    private void SaveThirdPersonPose()
    {
        if (Head == null || !IsInstanceValid(Head))
            return;
        _rig?.SyncHeldPoses();
        _cameras.Set(_cameras.Selected, PoseOf(Head.GlobalTransform));
        SaveCameras();
        if (Mode.Value != 2)
            Mode.Value = 2;
        else
            Apply();
    }

    private void AddCamera()
    {
        if (PlayerSettings.Locked.Value || _cameras.Count >= CameraList.Max)
            return;
        if (Head == null || !IsInstanceValid(Head))
            Head = NodeFinder.FindFirst<XRCamera3D>(GetTree().CurrentScene ?? GetTree().Root);
        if (Head == null || !IsInstanceValid(Head))
            return;
        Transform3D head = Head.GlobalTransform;
        Vector3 forward = -head.Basis.Z;
        var flat = new Vector3(forward.X, 0f, forward.Z);
        flat = flat.LengthSquared() > 1e-6f ? flat.Normalized() : new Vector3(0, 0, -1);
        Vector3 position = head.Origin + flat * 0.5f;
        Quaternion rotation = head.Basis.Orthonormalized().GetRotationQuaternion().Normalized();
        _rig?.SyncHeldPoses();
        _cameras.Add(new CameraPose(position.X, position.Y, position.Z, rotation.X, rotation.Y, rotation.Z, rotation.W));
        SaveCameras();
        Apply();
        SettingsPanel.RequestRebuild();
    }

    private void RemoveCamera()
    {
        if (PlayerSettings.Locked.Value || _cameras.Count <= CameraList.Min)
            return;
        _rig?.SyncHeldPoses();
        if (!_cameras.RemoveSelected())
            return;
        SaveCameras();
        Apply();
        SettingsPanel.RequestRebuild();
    }

    /// <summary>Ends a camera drag: stores its pose, optionally selects it, and saves once.</summary>
    public void FinishCamera(int index, CameraPose pose, bool select)
    {
        if (index < 0 || index >= _cameras.Count)
            return;
        _cameras.Set(index, pose);
        if (select && !PlayerSettings.Locked.Value)
        {
            _cameras.Select(index);
            _snap = true;
        }
        if (index == _cameras.Selected)
            _snap = true;
        SaveCameras();
    }

    public void SelectCamera(int index)
    {
        if (PlayerSettings.Locked.Value)
            return;
        _cameras.Select(index);
        SaveCameras();
        _snap = true;
        Apply();
    }

    private void SaveCameras()
    {
        string text = _cameras.Write();
        int selected = _cameras.Selected;
        Config.Set(CamerasPath(_roomId), text);
        Config.Set(SelectedPath(_roomId), selected);
    }

    private void OnWorldLoaded(string id)
    {
        _rig?.LetGoAll();
        LoadRoom(id, warn: true);
        _snap = true;
        Apply();
        SettingsPanel.RequestRebuild();
    }

    private void LoadRoom(string room, bool warn)
    {
        bool sameRoom = room == _roomId;
        int previousSelected = _cameras.Selected;
        int previousCount = _cameras.Count;
        _roomId = room;
        string camerasPath = CamerasPath(room);
        string selectedPath = SelectedPath(room);
        string text = Config.Has(camerasPath) ? Config.GetString(camerasPath, "") : null;
        bool hasLegacy = Config.Has(LegacyPosition) || Config.Has(LegacyRotation);
        CameraPose legacy = ReadLegacyPose(hasLegacy);
        _cameras = CameraList.FromSaved(text, Config.GetInt(selectedPath, 0), legacy, hasLegacy, out bool broken);
        if (sameRoom && PlayerSettings.Locked.Value)
            _cameras.Select(previousSelected);
        if (_cameras.Selected != previousSelected)
            _snap = true;
        if (!sameRoom || _cameras.Count != previousCount)
            SettingsPanel.RequestRebuild();
        if (broken)
        {
            if (warn && (room != _lastBrokenRoom || text != _lastBrokenText))
            {
                _lastBrokenRoom = room;
                _lastBrokenText = text;
                GD.PushWarning($"Spectator: the saved cameras of room '{room}' are broken, using the default camera");
            }
        }
        else
        {
            _lastBrokenRoom = null;
            _lastBrokenText = null;
        }
    }

    private static CameraPose ReadLegacyPose(bool hasLegacy)
    {
        CameraPose fallback = CameraPose.Default;
        if (!hasLegacy)
            return fallback;
        Vector3 pos = Config.GetVector3(LegacyPosition, new Vector3(fallback.X, fallback.Y, fallback.Z));
        Quaternion rot = Config.GetQuaternion(LegacyRotation, new Quaternion(fallback.Qx, fallback.Qy, fallback.Qz, fallback.Qw));
        return new CameraPose(pos.X, pos.Y, pos.Z, rot.X, rot.Y, rot.Z, rot.W);
    }
}
