using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Avatars;

namespace Xrcade.Settings;

/// <summary>
/// "Player" settings tab and the code that applies it to the XR rig: hand ball size and
/// offset, view height, moving and turning, haptics, physics (touch) rate and play lock. The "Menu" tab
/// is applied by <see cref="SettingsPanel3D"/>, play lock is switched in the menu's navigation.
///
/// Finds the XROrigin3D of the running scene by itself, so it works wherever it is instanced.
/// </summary>
public partial class PlayerSettings : Node, ISettingsPage
{
    public const string LockedPath = "player.locked";

    /// <summary>Rig to configure. Empty: the first XROrigin3D in the scene.</summary>
    [Export] public XROrigin3D Origin;

    private static readonly int[] PhysicsRates = { 0, 60, 72, 90, 120, 144, 180, 200 };

    public static readonly FloatSetting HandSize = new()
    {
        Path = "player.hand_size", Label = "Hand ball size", Unit = "cm", Format = "0.0",
        Min = 2f, Max = 15f, Step = 0.5f, Default = 8f,
    };
    public static readonly BoolSetting SolidHands = new()
    {
        Path = "player.solid_hands", Label = "Hands stop at cabinets", Default = true, Enabled = () => !StickyHands.Value,
    };
    public static readonly FloatSetting TouchSpot = new()
    {
        Path = "player.touch_spot", Label = "Touch area size", Unit = "cm", Format = "0.0", MinText = "Point",
        Min = 0f, Max = 12f, Step = 0.5f, Default = 4f, Enabled = () => SolidHands.Value || StickyHands.Value,
        Hint = "How wide a hand touches the glass when it stops there.",
    };
    public static readonly BoolSetting StickyHands = new()
    {
        Path = "player.sticky_hands", Label = "Hands stick to notes (experimental)", Default = false,
        Hint = "Hands stay on a button or touch cell while the game has a note there. Pull away to let go. Hands always stop at cabinets while this is on.",
    };
    public static readonly FloatSetting StickDistance = new()
    {
        Path = "player.stick_distance", Label = "Let go after", Unit = "cm", Format = "0.0",
        Min = 0.5f, Max = 15f, Step = 0.5f, Default = 2f, Enabled = () => StickyHands.Value,
    };
    public static readonly FloatSetting HoldStickDistance = new()
    {
        Path = "player.hold_stick_distance", Label = "Let go of holds after", Unit = "cm", Format = "0.0",
        Min = 0.5f, Max = 20f, Step = 0.5f, Default = 6f, Enabled = () => StickyHands.Value,
    };
    public static readonly FloatSetting HandOffsetX = new()
    {
        Path = "player.hand_offset_x", Label = "Move hands inward", Unit = "cm", Format = "0.0",
        Min = -10f, Max = 10f, Step = 0.5f, Default = 0f,
    };
    public static readonly FloatSetting HandOffsetY = new()
    {
        Path = "player.hand_offset_y", Label = "Move hands up", Unit = "cm", Format = "0.0",
        Min = -10f, Max = 10f, Step = 0.5f, Default = 0f,
    };
    public static readonly FloatSetting HandOffsetZ = new()
    {
        Path = "player.hand_offset_z", Label = "Move hands forward", Unit = "cm", Format = "0.0",
        Min = -15f, Max = 15f, Step = 0.5f, Default = 0f,
    };
    public static readonly FloatSetting HeightOffset = new()
    {
        Path = "player.height_offset", Label = "View height", Unit = "cm", Format = "0",
        Min = -60f, Max = 60f, Step = 1f, Default = 0f,
    };
    public static readonly BoolSetting SmoothTurn = new()
    {
        Path = "player.smooth_turn", Label = "Turning", OffText = "In steps", OnText = "Smooth", Default = false,
    };
    public static readonly FloatSetting SnapTurn = new()
    {
        Path = "player.snap_turn_degrees", Label = "Turn step", Unit = "°", Format = "0",
        Min = 10f, Max = 90f, Step = 5f, Default = 30f, Enabled = () => !SmoothTurn.Value,
    };
    public static readonly FloatSetting TurnSpeed = new()
    {
        Path = "player.turn_speed", Label = "Turning speed", Unit = "°/s", Format = "0",
        Min = 30f, Max = 240f, Step = 10f, Default = 120f, Enabled = () => SmoothTurn.Value,
    };
    public static readonly BoolSetting MoveWithLeft = new()
    {
        Path = "player.move_with_left", Label = "Walking stick", OffText = "Right", OnText = "Left", Default = false,
    };
    public static readonly FloatSetting StickDeadZone = new()
    {
        Path = "player.stick_dead_zone", Label = "Stick dead zone", Unit = "%", Format = "0",
        Min = 5f, Max = 60f, Step = 5f, Default = 20f,
        Hint = "Raise it when you move without touching the stick.",
    };
    public static readonly FloatSetting MoveSpeed = new()
    {
        Path = "player.move_speed", Label = "Walking speed", Unit = "m/s", Format = "0.0",
        Min = 0.2f, Max = 4f, Step = 0.1f, Default = 1f,
    };
    public static readonly BoolSetting HapticsOn = new()
    {
        Path = "player.haptics", Label = "Controller vibration", Default = true,
    };
    public static readonly FloatSetting HapticStrength = new()
    {
        Path = "player.haptic_strength", Label = "Vibration strength", Percent = true,
        Min = 0f, Max = 2f, Step = 0.05f, Default = 1f, Enabled = () => HapticsOn.Value,
    };
    public static readonly FloatSetting HapticDuration = new()
    {
        Path = "player.haptic_duration", Label = "Vibration length", Percent = true,
        Min = 0.25f, Max = 4f, Step = 0.25f, Default = 1f, Enabled = () => HapticsOn.Value,
    };
    public static readonly BoolSetting HapticsFromGame = new()
    {
        Path = "player.haptics_from_game", Label = "Feel the notes", Default = true, Enabled = () => HapticsOn.Value,
        Hint = "Hits and holds of the game have a vibration of their own.",
    };
    public static readonly ChoiceSetting PhysicsRate = new()
    {
        Path = "player.physics_rate", Label = "Touch checks per second",
        Options = new[] { "Headset rate", "60 Hz", "72 Hz", "90 Hz", "120 Hz", "144 Hz", "180 Hz", "200 Hz" },
        Default = 0,
        Hint = "Higher is more precise and costs CPU time.",
    };
    public static readonly BoolSetting Locked = new()
    {
        Path = LockedPath, Label = "Play lock", Default = false,
        Hint = "Closes this menu and stops stick movement. The lock button stays beside the cabinet: hold it to unlock.",
    };
    public static readonly ChoiceSetting MenuSize = new()
    {
        Path = "player.menu_size", Label = "Menu size", Options = new[] { "Small", "Medium", "Large" }, Default = 1,
    };
    public static readonly FloatSetting MenuDistance = new()
    {
        Path = "player.menu_distance", Label = "Menu distance", Unit = "cm", Format = "0",
        Min = 45f, Max = 120f, Step = 5f, Default = 65f,
        Hint = "How far away the menu opens when you call it with the menu button.",
    };
    public static readonly BoolSetting MenuOnHold = new()
    {
        Path = "player.menu_on_hold", Label = "Hold B or Y to open the menu", Default = true,
    };

    public string SettingsTitle => "Player";
    public int SettingsOrder => -4;
    public bool SettingsResetByTab => true;
    public string SettingsSection => "player";
    public string SettingsIcon => UI.Icons.Account;

    public IEnumerable<SettingDef> GetSettings()
    {
        var none = System.Array.Empty<SettingDef>();
        var avatar = AvatarPage.Instance;
        return new SettingDef[] { new TabBreak("Avatar") }.Concat(avatar?.Profile ?? new SettingDef[] { Play.PlayRoom.PlayerName })
            .Concat(avatar == null ? none : avatar.Colours.Prepend(new TabBreak("Colours")))
            .Concat(new SettingDef[] { new TabBreak("Body") }).Concat(avatar?.Body ?? none).Append(HeightOffset)
            .Concat(new SettingDef[]
            {
                new TabBreak("Movement"), MoveSpeed, MoveWithLeft, StickDeadZone, SmoothTurn, SnapTurn, TurnSpeed,
                new TabBreak("Hands"), HandSize, HandOffsetX, HandOffsetY, HandOffsetZ, PhysicsRate,
                new HeaderSetting("Touch"), SolidHands, TouchSpot, StickyHands, StickDistance, HoldStickDistance,
                new HeaderSetting("Vibration"), HapticsOn, HapticStrength, HapticDuration, HapticsFromGame,
                new TabBreak("Menu"), MenuSize, MenuDistance, MenuOnHold,
            });
    }

    private readonly List<(Node3D ball, Transform3D rest, bool left)> _balls = new();
    private XRPlayerBody _body;
    private OpenXRInterface _headset;

    /// <summary>The active instance. A second copy (e.g. one in the cabinet and one in the main
    /// scene) stays inactive, so the rig can be instanced in more than one place.</summary>
    public static PlayerSettings Instance { get; private set; }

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
        if (!IsActive)
            return;
        Config.Changed += OnChanged;
        // Let the rest of the scene (rig, XRStartup) finish _Ready first.
        Callable.From(Setup).CallDeferred();
    }

    public override void _ExitTree()
    {
        Config.Flush();
        if (!IsActive)
            return;
        Config.Changed -= OnChanged;
        if (_headset != null)
            _headset.RefreshRateChanged -= OnRefreshRate;
        Instance = null;
    }

    private void Setup()
    {
        Node scene = GetTree().CurrentScene ?? GetTree().Root;
        Origin ??= NodeFinder.FindFirst<XROrigin3D>(scene);
        if (Origin == null)
        {
            GD.PushWarning("PlayerSettings: no XROrigin3D in the scene, player settings are not applied.");
            return;
        }
        _body = NodeFinder.FindFirst<XRPlayerBody>(Origin);

        foreach (Node child in Origin.GetChildren())
        {
            if (child is not XRController3D controller)
                continue;
            bool left = controller.Tracker == "left_hand";
            foreach (Node c in controller.GetChildren())
            {
                if (c is MeshInstance3D ball)
                {
                    _balls.Add((ball, ball.Transform, left));
                    break;
                }
            }
        }

        if (NodeFinder.FindFirst<XRStartup>(scene) is XRStartup startup)
            startup.XRStarted += ApplyPhysicsRate; // XRStartup sets the headset rate; re-apply ours after it
        _headset = XRServer.FindInterface("OpenXR") as OpenXRInterface;
        if (_headset != null)
            _headset.RefreshRateChanged += OnRefreshRate;

        ApplyAll();
    }

    private void OnRefreshRate(double rate) => ApplyPhysicsRate();

    private void OnChanged(string path)
    {
        if (path.StartsWith("player", System.StringComparison.Ordinal))
            ApplyAll();
        else if (path == AvatarLook.HandsSetting.Path || path == AvatarLook.Section)
            ApplyHandColour();
    }

    private readonly StandardMaterial3D _handMaterial = new();

    /// <summary>White keeps the hands as they are in the scene.</summary>
    private void ApplyHandColour()
    {
        bool plain = AvatarLook.HandsSetting.Value == AvatarLook.HandsSetting.Default;
        _handMaterial.AlbedoColor = AvatarLook.Mine.Hands;
        foreach (var (ball, _, _) in _balls)
        {
            if (IsInstanceValid(ball) && ball is MeshInstance3D mesh)
                mesh.MaterialOverride = plain ? null : _handMaterial;
        }
    }

    private void ApplyAll()
    {
        ApplyHands();
        ApplyHandColour();

        if (_body != null)
        {
            _body.HeightOffset = HeightOffset.Value / 100f;
            _body.SmoothTurn = SmoothTurn.Value;
            _body.SnapTurnDegrees = SnapTurn.Value;
            _body.SmoothTurnDegreesPerSecond = TurnSpeed.Value;
            _body.SwapSticks = MoveWithLeft.Value;
            _body.Deadzone = StickDeadZone.Value / 100f;
            _body.MaxSpeed = MoveSpeed.Value;
            _body.LocomotionLocked = Locked.Value;
        }

        XRHaptic.Enabled = HapticsOn.Value;
        XRHaptic.AmplitudeScale = HapticStrength.Value;
        XRHaptic.DurationScale = HapticDuration.Value;
        XRHaptic.FollowGame = HapticsFromGame.Value;

        ApplyPhysicsRate();
    }

    private void ApplyHands()
    {
        const float modelSizeCm = 7f; // the balls in main.tscn
        float scale = HandSize.Value / modelSizeCm;
        SolidHand.Solid = SolidHands.Value;
        SolidHand.Sticky = StickyHands.Value;
        SolidHand.SpotRadius = TouchSpot.Value / 200f;
        SolidHand.StickDistance = StickDistance.Value / 100f;
        SolidHand.HoldStickDistance = HoldStickDistance.Value / 100f;
        foreach (var (ball, rest, left) in _balls)
        {
            if (!IsInstanceValid(ball))
                continue;
            // Positive X moves both hands towards the middle.
            var offset = new Vector3(left ? HandOffsetX.Value : -HandOffsetX.Value, HandOffsetY.Value, -HandOffsetZ.Value) / 100f;
            SolidHand.SetRest(ball, new Transform3D(rest.Basis.Scaled(Vector3.One * scale), rest.Origin + offset));
        }
    }

    private void ApplyPhysicsRate()
    {
        int rate = PhysicsRates[PhysicsRate.Value];
        if (rate == 0)
        {
            var xr = XRServer.FindInterface("OpenXR") as OpenXRInterface;
            float headset = xr != null && xr.IsInitialized() ? xr.DisplayRefreshRate : 0f;
            rate = headset > 0f
                ? Mathf.RoundToInt(headset)
                : (int)ProjectSettings.GetSetting("physics/common/physics_ticks_per_second", 120);
        }
        Engine.PhysicsTicksPerSecond = rate;
    }
}
