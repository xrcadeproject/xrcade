using System;
using System.Collections.Generic;
using Godot;
using Xrcade.Settings;
using Xrcade.UI;

namespace Xrcade.Cabinets;

/// <summary>
/// One place as the player sees and moves it: an outline on the floor with an arrow to the front,
/// a bar at 1 m to grab it, and for a free added place a small "Remove" button. Only the outline
/// follows while it is held; the cabinet moves when the place is let go.
/// </summary>
public partial class AnchorHandle : Node3D, IPointerTarget
{
    private const float FootprintDepth = 1.2f;
    private const float BarHeight = 1.0f;
    private const float BarWidth = 0.5f;
    private const float BarThickness = 0.07f;
    private const float BarDepth = 0.02f;
    private const float ThickLine = 0.04f;
    private const float ThinLine = 0.014f;
    private const float TurnStep = Mathf.Pi / 12f;

    private static readonly Color DimOutline = VrTheme.Outline with { A = 0.65f };
    private static readonly Dictionary<ulong, bool> SqueezeNow = new();
    private static readonly Dictionary<ulong, bool> SqueezeBefore = new();
    private static readonly HashSet<ulong> FreshSqueezes = new();
    private static ulong _squeezedFrame = ulong.MaxValue;

    private CabinetAnchors _anchors;
    private string _id = "";
    private bool _built;

    private MeshInstance3D _outline;
    private StandardMaterial3D _outlineMaterial;
    private Color _outlineColor;
    private float _meshWidth = -1f;
    private float _meshThickness = -1f;
    private bool _meshGuides = true;

    private Node3D _bar;
    private RoundedPlate _plate;
    private PlateLabel _label;
    private StaticBody3D _body;
    private PokeSensor _poke;
    private RemoveButton _remove;
    private Label3D _refusal;

    private bool _hover;
    private bool _nearHand;
    private XRController3D _hand;
    private UiPointer _laser;
    private bool _mouseHeld;
    private Camera3D _mouseCamera;
    private Vector2 _mousePixel;

    private bool _dragging;
    private AnchorPose _dragPose;
    private Vector2 _grabOffset;
    private float _grabAnchorYaw;
    private float _grabHandYaw;
    private float _extraYaw;
    private float _anchorY;
    private bool _stickLatched;
    private string _previewError = "";
    private bool _locked;
    private ulong _heldStick;

    public string AnchorId => _id;
    public bool IsDragging => _dragging;
    public bool OutlineVisible => _outline != null && _outline.Visible;
    public bool BarVisible => _bar != null && _bar.Visible;
    public bool RemoveVisible => _remove != null && _remove.Visible;
    public bool RefusalVisible => _refusal != null && _refusal.Visible;
    public string Refusal => _previewError;
    public bool PreviewAllowed => _previewError.Length == 0;
    public Color OutlineColor => _outlineColor;
    public Vector3 PreviewPosition => GlobalPosition;
    public float PreviewYaw
    {
        get
        {
            Vector3 front = GlobalBasis.Z with { Y = 0 };
            return front.LengthSquared() > 1e-6f ? Mathf.Atan2(front.X, front.Z) : 0f;
        }
    }
    public Node3D RemoveNode => _remove;
    public Vector3 BarPosition => _bar != null ? _bar.GlobalPosition : GlobalPosition;

    internal void Bind(CabinetAnchors anchors, string id)
    {
        _anchors = anchors;
        _id = id;
        Name = "Handle_" + id;
    }

    public override void _Ready()
    {
        Build();
        RefreshLook();
    }

    public override void _ExitTree()
    {
        ReleaseHandStick();
    }

    private void Build()
    {
        _outlineMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            DisableReceiveShadows = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        };
        _outline = new MeshInstance3D
        {
            Name = "Outline",
            MaterialOverride = _outlineMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(_outline);

        _bar = new Node3D { Name = "Bar", Position = new Vector3(0, BarHeight, FootprintDepth / 2) };
        AddChild(_bar);
        _plate = new RoundedPlate(new Vector2(BarWidth, BarThickness), 0.014f, BarDepth, VrTheme.Raised, VrTheme.Border)
        {
            Name = "Plate",
            Position = new Vector3(0, 0, BarDepth / 2),
        };
        _bar.AddChild(_plate);
        _label = new PlateLabel { Name = "Label", Position = new Vector3(0, 0, BarDepth / 2 + 0.001f) };
        _bar.AddChild(_label);

        _body = new StaticBody3D { Name = "PointerBody", CollisionLayer = UiPointer.PointableLayer, CollisionMask = 0 };
        _body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(BarWidth, BarThickness, BarDepth) } });
        _bar.AddChild(_body);
        _body.InputEvent += OnBodyMouse;
        _body.MouseExited += () => { _hover = false; UpdateBarLook(); };

        _poke = new PokeSensor
        {
            Name = "Poke",
            FaceSize = new Vector2(BarWidth, BarThickness + 0.07f),
            HoverDistance = 0.07f,
            Position = new Vector3(0, 0, BarDepth / 2),
        };
        _bar.AddChild(_poke);
        _poke.Moved += (_, _, distance) => SetNear(distance < 0.025f);
        _poke.Left += _ => SetNear(false);

        _refusal = new Label3D
        {
            Name = "Refusal",
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            Font = VrTheme.BodyFont,
            FontSize = 56,
            PixelSize = 0.0007f,
            Modulate = VrTheme.Danger,
            OutlineSize = 10,
            OutlineModulate = new Color(0, 0, 0, 0.9f),
            NoDepthTest = true,
            Position = new Vector3(0, BarHeight + 0.24f, FootprintDepth / 2),
            Visible = false,
        };
        AddChild(_refusal);

        _remove = new RemoveButton
        {
            Name = "RemoveButton",
            Position = new Vector3(0, BarHeight - 0.19f, FootprintDepth / 2),
        };
        AddChild(_remove);
        _remove.Pressed += () => _anchors?.Remove(_id, _ => { });
        _built = true;
    }

    private void SetNear(bool near)
    {
        if (near == _nearHand)
            return;
        _nearHand = near;
        UpdateBarLook();
    }

    // ---- look ------------------------------------------------------------

    /// <summary>Updates the look and, when not dragging, puts the handle on its place.</summary>
    public void RefreshLook()
    {
        if (!_built || _anchors == null)
            return;
        Anchor anchor = _anchors.FindAnchor(_id);
        if (anchor == null)
        {
            Visible = false;
            return;
        }
        Visible = true;
        _anchorY = _anchors.AnchorHeight(_id);
        if (!_dragging)
        {
            _previewError = "";
            _refusal.Visible = false;
            SetPose(anchor.Pose);
        }
        Claim? claimed = _anchors.FindClaim(_id);
        float width = claimed is { } claim ? claim.Width : anchor.MaxWidth > 0 ? anchor.MaxWidth : 1f;
        _label.Show(Icons.Move, anchor.Label);

        bool move = _anchors.MoveMode;
        bool foreign = claimed is { } owner && owner.Owner != _anchors.OwnerNumber;
        bool active = move && !PlayerSettings.Locked.Value && !foreign;
        bool taken = claimed != null;
        bool freeAdded = anchor.Added && !taken;
        if (!move)
            _hover = false;

        if (_dragging)
        {
            _outline.Visible = true;
            bool bad = _previewError.Length > 0;
            SetOutline(width, ThickLine, bad ? VrTheme.Danger : VrTheme.Accent, true);
            _refusal.Text = _previewError;
            _refusal.Visible = bad;
        }
        else if (active)
        {
            _outline.Visible = true;
            SetOutline(width, ThickLine, VrTheme.Accent, true);
            _refusal.Visible = false;
        }
        else
        {
            _outline.Visible = !taken;
            if (!taken)
                SetOutline(width, ThinLine, DimOutline, false);
            _refusal.Visible = false;
        }

        _bar.Visible = active;
        _body.CollisionLayer = active ? UiPointer.PointableLayer : 0;
        _body.InputRayPickable = active;
        _poke.Enabled = active;
        _remove.Enabled = active && freeAdded;
        UpdateBarLook();
    }

    private void UpdateBarLook()
    {
        if (_plate == null)
            return;
        bool lit = _hover || _nearHand || _dragging;
        _plate.FaceColor = _dragging ? VrTheme.Accent : lit ? VrTheme.SurfaceHover : VrTheme.Raised;
        _plate.OutlineColor = _dragging ? VrTheme.Accent : lit ? VrTheme.Outline : VrTheme.Border;
        _label.Colour = _dragging ? VrTheme.OnAccent : lit ? VrTheme.Text : VrTheme.TextDim;
    }

    private void SetPose(AnchorPose pose) =>
        Transform = new Transform3D(new Basis(Vector3.Up, pose.Yaw), new Vector3(pose.X, _anchorY, pose.Z));

    private void SetOutline(float width, float thickness, Color color, bool guides)
    {
        if (Mathf.Abs(width - _meshWidth) > 1e-4f || Mathf.Abs(thickness - _meshThickness) > 1e-4f || guides != _meshGuides)
        {
            _meshWidth = width;
            _meshThickness = thickness;
            _meshGuides = guides;
            _outline.Mesh = BuildOutline(width, thickness, guides);
        }
        if (_outlineColor != color)
        {
            _outlineColor = color;
            _outlineMaterial.AlbedoColor = color;
            _outlineMaterial.Transparency = color.A < 1f
                ? BaseMaterial3D.TransparencyEnum.Alpha
                : BaseMaterial3D.TransparencyEnum.Disabled;
        }
    }

    private static ImmediateMesh BuildOutline(float width, float thickness, bool guides)
    {
        float halfWidth = width / 2f, halfDepth = FootprintDepth / 2f, y = 0.015f, halfLine = thickness / 2f;
        var mesh = new ImmediateMesh();
        mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles);

        void Triangle(Vector3 a, Vector3 b, Vector3 c)
        {
            mesh.SurfaceAddVertex(a);
            mesh.SurfaceAddVertex(b);
            mesh.SurfaceAddVertex(c);
        }
        void Ribbon(float ax, float az, float bx, float bz)
        {
            float dx = bx - ax, dz = bz - az;
            float length = Mathf.Sqrt(dx * dx + dz * dz);
            if (length < 1e-5f)
                return;
            float nx = -dz / length * halfLine, nz = dx / length * halfLine;
            Vector3 a1 = new(ax + nx, y, az + nz), a2 = new(ax - nx, y, az - nz);
            Vector3 b1 = new(bx + nx, y, bz + nz), b2 = new(bx - nx, y, bz - nz);
            Triangle(a1, b1, b2);
            Triangle(a1, b2, a2);
        }

        Ribbon(-halfWidth, -halfDepth, halfWidth, -halfDepth);
        Ribbon(halfWidth, -halfDepth, halfWidth, halfDepth);
        Ribbon(halfWidth, halfDepth, -halfWidth, halfDepth);
        Ribbon(-halfWidth, halfDepth, -halfWidth, -halfDepth);

        if (guides)
        {
            float tip = halfDepth + 0.85f, headBack = halfDepth + 0.58f, headHalf = 0.19f;
            Ribbon(0f, halfDepth, 0f, headBack + 0.01f);
            Triangle(new Vector3(0, y, tip), new Vector3(headHalf, y, headBack), new Vector3(-headHalf, y, headBack));

            // A slim post joins the bar above the front edge to the floor outline.
            float px = 0.012f, postTop = BarHeight;
            Vector3 p1 = new(-px, 0f, halfDepth), p2 = new(px, 0f, halfDepth);
            Vector3 p3 = new(px, postTop, halfDepth), p4 = new(-px, postTop, halfDepth);
            Triangle(p1, p2, p3);
            Triangle(p1, p3, p4);
        }
        mesh.SurfaceEnd();
        return mesh;
    }

    // ---- dragging --------------------------------------------------------

    private void BeginDrag(Vector3 floor, float handYaw)
    {
        Anchor anchor = _anchors?.FindAnchor(_id);
        if (anchor == null || _anchors.IsForeignClaim(_id))
            return;
        _dragging = true;
        _dragPose = anchor.Pose;
        _grabOffset = new Vector2(anchor.Pose.X - floor.X, anchor.Pose.Z - floor.Z);
        _grabAnchorYaw = anchor.Pose.Yaw;
        _grabHandYaw = handYaw;
        _extraYaw = 0f;
        _stickLatched = false;
        _previewError = "";
        UpdatePreview(floor, handYaw);
        UpdateBarLook();
    }

    private void UpdatePreview(Vector3 floor, float handYaw)
    {
        if (!_dragging || _anchors == null)
            return;
        float delta = Mathf.Wrap(handYaw - _grabHandYaw, -Mathf.Pi, Mathf.Pi);
        var raw = new AnchorPose(floor.X + _grabOffset.X, floor.Z + _grabOffset.Y, _grabAnchorYaw + delta + _extraYaw);
        AnchorPose snapped = AnchorBoard.Snap(raw);
        _dragPose = snapped;
        string error = _anchors.CheckMove(_id, snapped);
        _previewError = error;
        SetPose(snapped);

        Anchor anchor = _anchors.FindAnchor(_id);
        if (anchor == null)
            return;
        Claim? claimed = _anchors.FindClaim(_id);
        float width = claimed is { } claim ? claim.Width : anchor.MaxWidth > 0 ? anchor.MaxWidth : 1f;
        bool bad = error.Length > 0;
        _outline.Visible = true;
        SetOutline(width, ThickLine, bad ? VrTheme.Danger : VrTheme.Accent, true);
        _refusal.Text = error;
        _refusal.Visible = bad;
    }

    private void FinishDrag(bool commit)
    {
        if (!_dragging)
        {
            _laser = null;
            _hand = null;
            _mouseHeld = false;
            _mouseCamera = null;
            return;
        }
        AnchorPose pose = _dragPose;
        bool allowed = _previewError.Length == 0;
        _dragging = false;
        ReleaseHandStick();
        _laser = null;
        _hand = null;
        _mouseHeld = false;
        _mouseCamera = null;
        if (commit && allowed && _anchors != null)
        {
            _anchors.Move(_id, pose, error =>
            {
                if (!IsInstanceValid(this))
                    return;
                RefreshLook();
                if (!string.IsNullOrEmpty(error) && _previewError.Length == 0)
                {
                    _previewError = error;
                    _refusal.Text = error;
                    _refusal.Visible = true;
                }
            });
        }
        else
            RefreshLook();
    }

    /// <summary>Stops a hold without moving the place, e.g. when the room changes.</summary>
    public void CancelDrag() => FinishDrag(false);

    private static float HandYaw(Node3D node)
    {
        Vector3 forward = -node.GlobalBasis.Z;
        forward.Y = 0f;
        return forward.LengthSquared() > 1e-6f ? Mathf.Atan2(forward.X, forward.Z) : 0f;
    }

    private static string StickActionOf(XRController3D hand) =>
        hand?.GetNodeOrNull<UiPointer>("UiPointer")?.StickAction ?? "primary";

    private void ReleaseHandStick()
    {
        if (_heldStick == 0)
            return;
        UiPointer.HoldStick(_heldStick, false);
        _heldStick = 0;
    }

    private void ApplyHandStick()
    {
        if (_hand == null || !IsInstanceValid(_hand))
            return;
        Vector2 stick = _hand.GetVector2(StickActionOf(_hand));
        if (stick.Length() < 0.25f || Mathf.Abs(stick.X) < 0.25f)
        {
            _stickLatched = false;
            return;
        }
        if (_stickLatched || Mathf.Abs(stick.X) < 0.6f)
            return;
        _stickLatched = true;
        _extraYaw += Mathf.Sign(stick.X) * TurnStep;
    }

    private static float PointerYaw(UiPointer pointer)
    {
        if (pointer == null)
            return 0f;
        Vector3 forward = -pointer.GlobalBasis.Z;
        forward.Y = 0f;
        if (forward.LengthSquared() > 1e-6f)
            return Mathf.Atan2(forward.X, forward.Z);
        return pointer.Controller != null && IsInstanceValid(pointer.Controller) ? HandYaw(pointer.Controller) : 0f;
    }

    private static void SampleSqueezes(SceneTree tree)
    {
        ulong frame = Engine.GetPhysicsFrames();
        if (frame == _squeezedFrame)
            return;
        _squeezedFrame = frame;
        SqueezeBefore.Clear();
        foreach (var (id, down) in SqueezeNow)
            SqueezeBefore[id] = down;
        SqueezeNow.Clear();
        FreshSqueezes.Clear();
        Node root = tree?.CurrentScene ?? tree?.Root;
        if (root == null)
            return;
        foreach (Node node in root.FindChildren("*", "XRController3D", true, false))
        {
            if (node is not XRController3D controller)
                continue;
            ulong id = controller.GetInstanceId();
            bool down = XRHands.Squeeze(controller) >= XRHands.GrabLevel;
            if (down && SqueezeBefore.TryGetValue(id, out bool was) && !was)
                FreshSqueezes.Add(id);
            SqueezeNow[id] = down;
        }
    }

    private static bool IsFreshSqueeze(XRController3D controller) =>
        controller != null && FreshSqueezes.Contains(controller.GetInstanceId());

    private Vector3 HandFloor(Node3D hand) => new(hand.GlobalPosition.X, _anchorY, hand.GlobalPosition.Z);

    private bool RayFloor(Vector3 origin, Vector3 direction, out Vector3 hit)
    {
        hit = default;
        if (Mathf.Abs(direction.Y) < 1e-4f)
            return false;
        var plane = new Plane(Vector3.Up, _anchorY);
        if (plane.IntersectsRay(origin, direction) is not Vector3 point)
            return false;
        hit = point;
        return true;
    }

    private bool CameraFloor(Camera3D camera, Vector2 pixel, out Vector3 hit)
    {
        hit = default;
        if (camera == null || !IsInstanceValid(camera))
            return false;
        return RayFloor(camera.ProjectRayOrigin(pixel), camera.ProjectRayNormal(pixel), out hit);
    }

    private void UpdateMousePreview()
    {
        if (!_mouseHeld || !_dragging)
            return;
        if (CameraFloor(_mouseCamera, _mousePixel, out Vector3 floor))
            UpdatePreview(floor, 0f);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!_built || _anchors == null)
            return;
        SampleSqueezes(GetTree());
        bool locked = PlayerSettings.Locked.Value;
        if (locked != _locked)
        {
            _locked = locked;
            if (locked)
                CancelDrag();
            RefreshLook();
        }
        if (locked)
            return;
        bool move = _anchors.MoveMode;
        if (!move && _dragging)
        {
            CancelDrag();
            return;
        }
        if (_hand != null)
        {
            if (!IsInstanceValid(_hand) || XRHands.Squeeze(_hand) < XRHands.DropLevel)
            {
                FinishDrag(true);
                return;
            }
            if (move)
            {
                ApplyHandStick();
                UpdatePreview(HandFloor(_hand), HandYaw(_hand));
            }
            return;
        }
        if (_laser != null)
        {
            if (!IsInstanceValid(_laser))
            {
                FinishDrag(false);
                return;
            }
            if (move && RayFloor(_laser.GlobalPosition, -_laser.GlobalBasis.Z.Normalized(), out Vector3 floor))
                UpdatePreview(floor, PointerYaw(_laser));
            return;
        }
        if (_mouseHeld)
        {
            if (move)
                UpdateMousePreview();
            return;
        }

        XRController3D grabber = null;
        foreach (XRController3D controller in _poke.Controllers)
        {
            if (IsFreshSqueeze(controller))
            {
                grabber = controller;
                break;
            }
        }
        if (move && grabber != null && !_anchors.IsForeignClaim(_id))
        {
            _hand = grabber;
            _heldStick = grabber.GetInstanceId();
            UiPointer.HoldStick(_heldStick, true);
            BeginDrag(HandFloor(grabber), HandYaw(grabber));
            XRHands.Pulse(grabber, XRHaptic.HapticType.Medium);
            UpdateBarLook();
        }
    }

    // ---- laser -----------------------------------------------------------

    public void PointerMove(UiPointer pointer, Vector3 point)
    {
        if (!_hover)
        {
            _hover = true;
            UpdateBarLook();
        }
    }

    public void PointerPress(UiPointer pointer, Vector3 point)
    {
        if (!_anchors.MoveMode || _dragging || PlayerSettings.Locked.Value || _anchors.IsForeignClaim(_id))
            return;
        _laser = pointer;
        Vector3 origin = pointer != null ? pointer.GlobalPosition : point;
        Vector3 direction = pointer != null ? -pointer.GlobalBasis.Z.Normalized() : Vector3.Down;
        if (!RayFloor(origin, direction, out Vector3 floor))
        {
            _laser = null;
            return;
        }
        BeginDrag(floor, PointerYaw(pointer));
        if (pointer?.Controller != null)
            XRHands.Pulse(pointer.Controller, XRHaptic.HapticType.Light);
        UpdateBarLook();
    }

    public void PointerRelease(UiPointer pointer, Vector3 point)
    {
        if (_laser == pointer)
            FinishDrag(true);
    }

    public void PointerExit(UiPointer pointer)
    {
        _hover = false;
        UpdateBarLook();
    }

    public bool IsHandNear(XRController3D controller) => _poke.Tracks(controller);

    public bool WantsStick(UiPointer pointer)
    {
        if (_laser != pointer || _anchors == null || !_anchors.MoveMode || PlayerSettings.Locked.Value || _anchors.IsForeignClaim(_id))
            return false;
        if (pointer?.Controller != null && IsInstanceValid(pointer.Controller)
            && pointer.Controller.GetVector2(pointer.StickAction).Length() < 0.25f)
            _stickLatched = false;
        return true;
    }

    public void PointerStick(UiPointer pointer, Vector2 stick, float delta)
    {
        if (_laser != pointer || !_dragging || PlayerSettings.Locked.Value)
            return;
        if (Mathf.Abs(stick.X) < 0.25f)
        {
            _stickLatched = false;
            return;
        }
        if (_stickLatched || Mathf.Abs(stick.X) < 0.6f)
            return;
        _stickLatched = true;
        _extraYaw += Mathf.Sign(stick.X) * TurnStep;
        if (RayFloor(_laser.GlobalPosition, -_laser.GlobalBasis.Z.Normalized(), out Vector3 floor))
            UpdatePreview(floor, PointerYaw(_laser));
        else
        {
            var held = new Vector3(GlobalPosition.X - _grabOffset.X, _anchorY, GlobalPosition.Z - _grabOffset.Y);
            UpdatePreview(held, _grabHandYaw);
        }
    }

    // ---- mouse -----------------------------------------------------------

    private void OnBodyMouse(Node camera, InputEvent ev, Vector3 position, Vector3 normal, long shapeIdx)
    {
        if (!_anchors.MoveMode || PlayerSettings.Locked.Value || _anchors.IsForeignClaim(_id))
            return;
        if (!_hover)
        {
            _hover = true;
            UpdateBarLook();
        }
        if (ev is not InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
            return;
        if (button.Pressed && !_dragging && !_mouseHeld)
        {
            _mouseCamera = camera as Camera3D;
            _mousePixel = button.Position;
            if (!CameraFloor(_mouseCamera, _mousePixel, out Vector3 floor))
                return;
            _mouseHeld = true;
            BeginDrag(floor, 0f);
        }
        else if (!button.Pressed && _mouseHeld)
        {
            FinishDrag(true);
        }
    }

    public override void _Input(InputEvent ev)
    {
        if (!_mouseHeld || PlayerSettings.Locked.Value)
            return;
        switch (ev)
        {
            case InputEventMouseMotion motion:
                _mousePixel = motion.Position;
                UpdateMousePreview();
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false }:
                FinishDrag(true);
                break;
            case InputEventKey key when key.Pressed && !key.Echo:
                if (key.Keycode == Key.Q || key.PhysicalKeycode == Key.Q)
                {
                    _extraYaw -= TurnStep;
                    UpdateMousePreview();
                }
                else if (key.Keycode == Key.E || key.PhysicalKeycode == Key.E)
                {
                    _extraYaw += TurnStep;
                    UpdateMousePreview();
                }
                break;
        }
    }

    /// <summary>Small "Remove" button of a free added place.</summary>
    private sealed partial class RemoveButton : Node3D, IPointerTarget
    {
        private const float Width = 0.26f, Height = 0.065f, Depth = 0.016f;

        public Action Pressed;

        private RoundedPlate _plate;
        private PlateLabel _label;
        private StaticBody3D _body;
        private PokeSensor _poke;
        private bool _enabled = true;
        private bool _hover;
        private bool _near;

        public bool Enabled
        {
            get => _enabled;
            set
            {
                _enabled = value;
                Visible = value;
                if (_body != null)
                {
                    _body.CollisionLayer = value ? UiPointer.PointableLayer : 0;
                    _body.InputRayPickable = value;
                    _poke.Enabled = value;
                }
            }
        }

        public override void _Ready()
        {
            AddChild(_plate = new RoundedPlate(new Vector2(Width, Height), 0.014f, Depth, VrTheme.Surface, VrTheme.Border)
            {
                Name = "Plate",
                Position = new Vector3(0, 0, Depth / 2),
            });
            AddChild(_label = new PlateLabel { Name = "Label", Position = new Vector3(0, 0, Depth / 2 + 0.001f) });
            _label.Show(Icons.Delete, "Remove");
            _body = new StaticBody3D { Name = "PointerBody", CollisionLayer = UiPointer.PointableLayer, CollisionMask = 0 };
            _body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(Width, Height, Depth) } });
            AddChild(_body);
            _body.InputEvent += OnMouse;
            _body.MouseExited += () => { _hover = false; UpdateLook(); };

            _poke = new PokeSensor
            {
                Name = "Poke",
                FaceSize = new Vector2(Width, Height + 0.03f),
                HoverDistance = 0.05f,
                Position = new Vector3(0, 0, Depth / 2),
            };
            AddChild(_poke);
            _poke.Moved += (_, _, distance) =>
            {
                bool near = distance < 0.02f;
                if (near == _near)
                    return;
                _near = near;
                UpdateLook();
            };
            _poke.Left += _ =>
            {
                _near = false;
                UpdateLook();
            };
            _poke.Pressed += (controller, _) =>
            {
                XRHands.Pulse(controller, XRHaptic.HapticType.Light);
                Fire();
            };
            UpdateLook();
        }

        private void UpdateLook()
        {
            if (_plate == null)
                return;
            bool lit = _hover || _near;
            _plate.FaceColor = lit ? VrTheme.SurfaceHover : VrTheme.Surface;
            _plate.OutlineColor = lit ? VrTheme.Danger : VrTheme.Border;
            _label.Colour = lit ? VrTheme.Text : VrTheme.TextDim;
        }

        private void Fire()
        {
            if (_enabled)
                Pressed?.Invoke();
        }

        public void PointerMove(UiPointer pointer, Vector3 point)
        {
            if (!_hover)
            {
                _hover = true;
                UpdateLook();
            }
        }

        public void PointerPress(UiPointer pointer, Vector3 point)
        {
            if (_enabled)
                Fire();
        }

        public void PointerRelease(UiPointer pointer, Vector3 point) { }

        public void PointerExit(UiPointer pointer)
        {
            _hover = false;
            UpdateLook();
        }

        public bool IsHandNear(XRController3D controller) => _poke.Tracks(controller);
        public bool WantsStick(UiPointer pointer) => false;
        public void PointerStick(UiPointer pointer, Vector2 stick, float delta) { }

        private void OnMouse(Node camera, InputEvent ev, Vector3 position, Vector3 normal, long shapeIdx)
        {
            _hover = true;
            UpdateLook();
            if (ev is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
                Fire();
        }
    }
}
