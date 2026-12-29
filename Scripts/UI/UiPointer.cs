using System.Collections.Generic;
using Godot;

namespace Xrcade.UI;

/// <summary>
/// Laser pointer for one controller . Add it as a child
/// of an XRController3D. The beam and hit dot only show while the controller points at a menu, and
/// disappear when the hand is close enough to touch it. Trigger clicks, the thumbstick scrolls.
/// </summary>
public partial class UiPointer : Node3D
{
    /// <summary>Physics layer 21 "Pointable": only menus are on it, so cabinets never react to the laser.</summary>
    public const uint PointableLayer = 1u << 20;

    [Export] public float MaxLength = 4f;
    [Export] public string TriggerAction = "trigger";
    /// <summary>Click button of controllers without an analog trigger.</summary>
    [Export] public string SelectAction = "select_button";
    [Export] public string StickAction = "primary";

    private const float PressLevel = 0.6f;
    private const float ReleaseLevel = 0.4f;
    private const float MinDistance = 0.05f;
    private const float StickDeadzone = 0.25f;

    private static readonly HashSet<XRController3D> StickOwners = new();
    private static readonly HashSet<ulong> HeldSticks = new();

    /// <summary>Whether a menu uses this controller's thumbstick right now, so it must not move the player.</summary>
    public static bool CapturesStick(XRController3D controller) =>
        controller != null && (StickOwners.Contains(controller) || HeldSticks.Contains(controller.GetInstanceId()));

    /// <summary>Marks this controller's thumbstick as used by something held by hand, not by a laser target.</summary>
    public static void HoldStick(XRController3D controller, bool held)
    {
        if (controller == null)
            return;
        HoldStick(controller.GetInstanceId(), held);
    }

    /// <summary>Same as <see cref="HoldStick(XRController3D, bool)"/>, with an instance id safe after the controller frees.</summary>
    public static void HoldStick(ulong controller, bool held)
    {
        if (held)
            HeldSticks.Add(controller);
        else
            HeldSticks.Remove(controller);
    }

    public XRController3D Controller { get; private set; }

    private MeshInstance3D _beam;
    private MeshInstance3D _dot;
    private StandardMaterial3D _beamMaterial;
    private StandardMaterial3D _dotMaterial;
    private IPointerTarget _target;
    private bool _triggerDown;
    private bool _pressed;
    private Vector3 _point;
    private float _length;

    public override void _Ready()
    {
        Controller = XRHands.ControllerOf(GetParent());
        if (Controller == null)
        {
            GD.PushWarning("UiPointer: must be a child of an XRController3D, the laser pointer is off.");
            SetPhysicsProcess(false);
            return;
        }

        _beamMaterial = Material(VrTheme.Accent with { A = 0.55f });
        _dotMaterial = Material(Colors.White);
        _beam = new MeshInstance3D
        {
            Name = "Beam",
            Mesh = new CylinderMesh { TopRadius = 0.0012f, BottomRadius = 0.002f, Height = 1f, RadialSegments = 8, Rings = 0 },
            MaterialOverride = _beamMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false,
        };
        _dot = new MeshInstance3D
        {
            Name = "Dot",
            Mesh = new SphereMesh { Radius = 0.007f, Height = 0.014f, RadialSegments = 16, Rings = 8 },
            MaterialOverride = _dotMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false,
        };
        AddChild(_beam);
        AddChild(_dot);
    }

    public override void _ExitTree()
    {
        SetTarget(null);
        StickOwners.Remove(Controller);
    }

    private static StandardMaterial3D Material(Color color) => new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        AlbedoColor = color,
        Transparency = color.A < 1f ? BaseMaterial3D.TransparencyEnum.Alpha : BaseMaterial3D.TransparencyEnum.Disabled,
        DisableReceiveShadows = true,
    };

    public override void _PhysicsProcess(double delta)
    {
        bool active = Controller.GetIsActive() && Controller.IsVisibleInTree();
        float trigger = active ? Controller.GetFloat(TriggerAction) : 0f;
        if (active && Controller.IsButtonPressed(SelectAction))
            trigger = 1f;
        bool wasDown = _triggerDown;
        _triggerDown = trigger > (wasDown ? ReleaseLevel : PressLevel);

        if (_pressed && (!_triggerDown || !IsAlive(_target)))
        {
            _pressed = false;
            if (IsAlive(_target))
                _target.PointerRelease(this, _point);
        }

        if (_pressed)
        {
            // Keep a drag going when the laser slips off the edge.
            if (Cast(out _, out Vector3 hit) || HitPlane((Node3D)_target, out hit))
                SetPoint(hit);
            _target.PointerMove(this, _point);
        }
        else
        {
            IPointerTarget next = null;
            Vector3 hit = default;
            if (active && Cast(out next, out hit) && (next.IsHandNear(Controller) || GlobalPosition.DistanceTo(hit) < MinDistance))
                next = null;
            SetTarget(next);
            if (_target != null)
            {
                SetPoint(hit);
                _target.PointerMove(this, _point);
                // Only a fresh pull clicks: sweeping over a menu with the trigger held does nothing.
                if (_triggerDown && !wasDown)
                {
                    _pressed = true;
                    XRHands.Pulse(Controller, XRHaptic.HapticType.Light);
                    _target.PointerPress(this, _point);
                }
            }
        }

        UpdateStick(active, (float)delta);
        UpdateVisuals();
    }

    private static bool IsAlive(IPointerTarget target) =>
        target is Node node && IsInstanceValid(node) && node.IsInsideTree();

    private void SetTarget(IPointerTarget target)
    {
        if (ReferenceEquals(target, _target))
            return;
        if (IsAlive(_target))
        {
            if (_pressed)
                _target.PointerRelease(this, _point);
            _target.PointerExit(this);
        }
        _pressed = false;
        _target = target;
    }

    private void SetPoint(Vector3 point)
    {
        _point = point;
        _length = GlobalPosition.DistanceTo(point);
    }

    private bool Cast(out IPointerTarget target, out Vector3 point)
    {
        target = null;
        point = default;
        Vector3 from = GlobalPosition;
        var query = PhysicsRayQueryParameters3D.Create(from, from + Forward() * MaxLength, PointableLayer);
        query.HitFromInside = false;
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(query);
        if (hit.Count == 0)
            return false;
        for (var node = hit["collider"].AsGodotObject() as Node; node != null; node = node.GetParent())
        {
            if (node is not IPointerTarget found)
                continue;
            if (_pressed && !ReferenceEquals(found, _target))
                return false;
            target = found;
            point = hit["position"].AsVector3();
            return true;
        }
        return false;
    }

    private bool HitPlane(Node3D node, out Vector3 point)
    {
        point = default;
        var plane = new Plane(node.GlobalBasis.Z.Normalized(), node.GlobalPosition);
        if (plane.IntersectsRay(GlobalPosition, Forward()) is not Vector3 hit)
            return false;
        point = hit;
        return true;
    }

    private Vector3 Forward() => -GlobalBasis.Z.Normalized();

    private void UpdateStick(bool active, float delta)
    {
        Vector2 stick = active ? Controller.GetVector2(StickAction) : Vector2.Zero;
        bool rest = stick.Length() < StickDeadzone;
        bool wants = IsAlive(_target) && _target.WantsStick(this);

        // Decided while the stick is at rest: walking towards a menu is not cut short by the laser hitting it.
        if (!wants)
            StickOwners.Remove(Controller);
        else if (rest)
            StickOwners.Add(Controller);

        if (!rest && wants && StickOwners.Contains(Controller))
            _target.PointerStick(this, stick, delta);
    }

    private void UpdateVisuals()
    {
        bool show = _target != null;
        _beam.Visible = show;
        _dot.Visible = show;
        if (!show)
            return;
        _beam.Transform = new Transform3D(
            new Basis(Vector3.Right, -Mathf.Pi / 2).Scaled(new Vector3(1, 1, Mathf.Max(_length, 0.001f))),
            new Vector3(0, 0, -_length / 2));
        _dot.GlobalPosition = _point;
        _dot.Scale = Vector3.One * Mathf.Clamp(_length, 0.5f, 2f) * (_pressed ? 0.7f : 1f);
        _dotMaterial.AlbedoColor = _pressed ? VrTheme.Accent : Colors.White;
        _beamMaterial.AlbedoColor = VrTheme.Accent with { A = _pressed ? 0.9f : 0.55f };
    }
}
