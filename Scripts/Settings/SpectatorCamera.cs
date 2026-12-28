using System.Collections.Generic;
using Godot;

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

    // Default third-person pose: behind the player's right shoulder, looking at the cabinet.
    private static readonly Vector3 DefaultTpPosition = new(0.9f, 1.75f, 0.9f);
    private static readonly Vector3 DefaultTpTarget = new(0f, 1.2f, -1.5f);

    public string SettingsTitle => "Spectator";
    public int SettingsOrder => 10;
    public string SettingsSection => Section;
    public string SettingsIcon => UI.Icons.Video;

    public IEnumerable<SettingDef> GetSettings() => new SettingDef[]
    {
        Mode, Fov,
        new ActionSetting
        {
            Label = "Third person position", ButtonText = "Place camera here", DoneText = "Camera placed",
            Hint = "Stand where the camera should be and look at the cabinet, then press.",
            Run = SaveThirdPersonPose,
        },
        FollowSpeed, HeightOffset, FpsLimit, DesktopMenu.ButtonOn,
    };

    private Camera3D _camera;
    private SubViewport _view;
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
        Apply();
    }

    private void OnChanged(string path)
    {
        if (path == Section || path.StartsWith(Section + ".", System.StringComparison.Ordinal))
            Apply();
    }

    private bool XrOnMainWindow => GetViewport().UseXR;

    private void Apply()
    {
        int mode = Mode.Value;
        _camera.Fov = Fov.Value;
        // The player's own avatar: seen from their eyes without its head, from outside with it.
        _camera.CullMask = EveryLayer | (mode == 2 ? GameCamera.CameraOnlyLayer : Avatars.AvatarModel.OwnEyesLayer);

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
        if (_snap)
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
            var fallback = Transform3D.Identity.Translated(DefaultTpPosition).LookingAt(DefaultTpTarget, Vector3.Up);
            Vector3 pos = Config.GetVector3("spectator.tp_position", fallback.Origin);
            Quaternion rot = Config.GetQuaternion("spectator.tp_rotation", fallback.Basis.GetRotationQuaternion());
            return new Transform3D(new Basis(rot), pos);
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
        Transform3D head = Head.GlobalTransform;
        Config.Set("spectator.tp_position", head.Origin);
        Config.Set("spectator.tp_rotation", head.Basis.Orthonormalized().GetRotationQuaternion());
        if (Mode.Value != 2)
            Mode.Value = 2;
        else
            Apply();
    }
}
