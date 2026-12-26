using System.Linq;
using Godot;

/// <summary>
/// Keeps a hand ball outside solid cabinet parts. The ball follows its controller exactly while the way
/// is free; at a surface on <see cref="SolidLayer"/> it stops. Pushing deeper keeps it on the spot, also on a slope, so
/// a held button stays held; moving the hand sideways takes it along the surface. A faint copy
/// shows where the real hand is. However far or fast the hand goes, the ball stays outside. Once it lags more than
/// <see cref="MaxStretch"/> behind it may jump, but only to where it can get from the player's head without
/// passing through anything, so it never gets stuck behind something either.
/// With <see cref="Sticky"/> it stays where it touched a button or cell for as long as the game has a note there, until
/// the hand is pulled away far enough. While it touches, a wider spot around the contact touches cells as well.
/// Put it below the ball, a sphere mesh that is a child of the XRController3D.
/// </summary>
public partial class SolidHand : Node
{
    /// <summary>Physics layer 22: cabinet surfaces hands can't pass through.</summary>
    public const uint SolidLayer = 1u << 21;

    /// <summary>Physics layer 23: the spot of a touching hand, for touch cells.</summary>
    public const uint SpotLayer = 1u << 22;

    /// <summary>Hands stick to notes. Every cabinet is solid then, whatever <see cref="SetSolid"/> says.</summary>
    public static bool Sticky
    {
        get => _sticky;
        set
        {
            if (value == _sticky)
                return;
            _sticky = value;
            foreach (var hand in All)
                hand.PassThroughOpen();
        }
    }

    /// <summary>How far a hand has to be pulled away from a note to come off (metres).</summary>
    public static float StickDistance = 0.02f, HoldStickDistance = 0.06f;

    /// <summary>Radius of the spot that touches cells (metres). 0: only the point where the ball meets the surface.</summary>
    public static float SpotRadius = 0.02f;

    /// <summary>How far the ball lags behind the hand before it looks for another way there (metres).</summary>
    [Export] public float MaxStretch = 0.2f;

    private const int MaxSlides = 4;
    private const int MaxContacts = 8;
    private const float Skin = 0.0005f;
    // A shape that just touches a surface is not reported as a contact without some margin.
    private const float ContactMargin = 0.003f;
    private const float LeastLook = 0.05f;
    // The way back along the push starts this far before the ball.
    private const float PushReach = 0.15f;
    // After this much way along the surface the push points straight into it, wherever it came from.
    private const float PushTurn = 0.1f;
    private const float LeastPush = 0.5f;
    // A hand that is this far away is not pushing any more, but behind something.
    private const float LostStretch = 0.5f;
    // A ball that comes off moves back to the hand this fast (m/s), so that it does not blink from place to place.
    private const float ReturnSpeed = 5f;
    private const float SpeedMemory = 0.06f;

    private static readonly System.Collections.Generic.List<SolidHand> All = new();
    // Cabinets that hands pass through, and their bodies.
    private static readonly System.Collections.Generic.Dictionary<Node, Godot.Collections.Array<Rid>> Open = new();

    private static bool _sticky;

    private MeshInstance3D _ball, _ghost;
    private Node3D _hand;
    private XRCamera3D _head;
    private Transform3D _rest;
    private float _meshRadius;
    private readonly SphereShape3D _shape = new();
    private PhysicsShapeQueryParameters3D _query;
    private readonly PhysicsRayQueryParameters3D _ray = new() { CollisionMask = SolidLayer };
    private Vector3 _position, _target;
    // Direction the hand pushed into the surface, zero while nothing is touched, and the surface there.
    private Vector3 _push, _normal;
    // How far the way of the hand is free, for frames that are drawn before the next physics step.
    private float _free = float.PositiveInfinity;
    private bool _touching, _placed, _held, _returning;
    private float _speed;
    private Area3D _area, _stuckTo;
    private Area3D _spotArea;
    private CollisionShape3D _spot;
    private readonly SphereShape3D _spotShape = new();

    /// <summary>
    /// Off: hands pass through this cabinet, unless they are <see cref="Sticky"/>. Its bodies stay on <see cref="SolidLayer"/>, where a card is laid down with
    /// the mouse. Switch it on again before the cabinet is freed.
    /// </summary>
    public static void SetSolid(Node cabinet, bool solid)
    {
        if (solid ? !Open.Remove(cabinet) : Open.ContainsKey(cabinet))
            return;
        if (!solid)
            Open[cabinet] = new(BodiesOf(cabinet).Select(b => b.GetRid()));
        foreach (var hand in All)
            hand.PassThroughOpen();
    }

    /// <summary>True when the cabinet has a surface that hands stop at.</summary>
    public static bool HasSurface(Node cabinet) => BodiesOf(cabinet).Any();

    private static System.Collections.Generic.IEnumerable<CollisionObject3D> BodiesOf(Node cabinet) =>
        cabinet.FindChildren("*", nameof(CollisionObject3D), true, false).OfType<CollisionObject3D>().Where(b => (b.CollisionLayer & SolidLayer) != 0);

    /// <summary>True while a surface holds the ball back.</summary>
    public bool IsTouching => _touching;

    /// <summary>The button or cell the ball sticks to, or null.</summary>
    public Area3D StuckTo => _stuckTo;

    /// <summary>How fast the hand of a hand area moves, the most of the last moments (m/s). 0 for anything else.</summary>
    public static float SpeedOf(Area3D handArea) => All.Find(h => h._ball.IsAncestorOf(handArea))?._speed ?? 0f;

    /// <summary>Moves or scales a ball relative to its controller (hand size and offset settings).</summary>
    public static void SetRest(Node3D ball, Transform3D rest)
    {
        ball.Transform = rest;
        foreach (var hand in All)
            if (hand._ball == ball)
                hand.UseRest(rest);
    }

    public override void _Ready()
    {
        _ball = GetParentOrNull<MeshInstance3D>();
        _hand = _ball?.GetParentOrNull<Node3D>();
        if (_hand == null || _ball.Mesh is not SphereMesh sphere)
        {
            GD.PushWarning($"{Name}: needs a sphere mesh below a controller as parent, solid hands are off");
            SetPhysicsProcess(false);
            SetProcess(false);
            return;
        }
        _head = _hand.GetParent()?.GetChildren().OfType<XRCamera3D>().FirstOrDefault();
        _meshRadius = sphere.Radius;
        _query = new PhysicsShapeQueryParameters3D { Shape = _shape, CollisionMask = SolidLayer };
        _ghost = new MeshInstance3D
        {
            Mesh = sphere,
            Visible = false,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = new StandardMaterial3D
            {
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoColor = new Color(0.53f, 0.53f, 0.53f, 0.12f),
            },
        };
        _hand.CallDeferred(Node.MethodName.AddChild, _ghost);
        foreach (Node child in _ball.GetChildren())
            _area ??= child as Area3D;
        // Named like the hand area: cabinets tell left from right by the first letter.
        _spotArea = new Area3D { Name = (_hand is XRNode3D { Tracker: var tracker } && tracker == "left_hand" ? "L" : "R") + "Spot", CollisionLayer = SpotLayer, CollisionMask = 0, Monitoring = false };
        _spot = new CollisionShape3D { Shape = _spotShape, Disabled = true };
        _spotArea.AddChild(_spot);
        _ball.CallDeferred(Node.MethodName.AddChild, _spotArea);
        UseRest(_ball.Transform);
        PassThroughOpen();
        // After the controllers got their poses.
        ProcessPriority = 10;
        ProcessPhysicsPriority = 10;
        All.Add(this);
    }

    public override void _ExitTree()
    {
        LetGo();
        All.Remove(this);
    }

    public override void _PhysicsProcess(double delta)
    {
        var space = _hand.GetWorld3D().DirectSpaceState;
        Vector3 target = _hand.GlobalTransform * _rest.Origin;
        Vector3 step = _placed ? target - _target : Vector3.Zero;
        _target = target;
        float speed = step.Length() / (float)delta;
        _speed = Mathf.Max(speed, _speed * Mathf.Exp((float)-delta / SpeedMemory));
        if (Sticks(target))
            return;
        bool pushing = false;
        if (_placed)
        {
            Vector3 goal = _touching ? PushedTo(space, target, step, out pushing) : target;
            if (_returning)
            {
                Vector3 way = (goal - _position).LimitLength((speed + ReturnSpeed) * (float)delta);
                _returning = (goal - _position - way).LengthSquared() > 1e-6f;
                goal = _position + way;
            }
            _position = Slide(space, _position, goal);
        }
        if (!_placed || !_returning && (target - _position).Length() > (pushing ? LostStretch : MaxStretch))
        {
            Vector3? reached = FromHead(space, target);
            if (!_placed || reached is { } point && point.DistanceTo(target) < _position.DistanceTo(target))
                _position = reached ?? target;
            _placed = true;
        }
        bool touching = (target - _position).LengthSquared() > 1e-6f;
        if (!touching && (_touching || _held))
            Release();
        _touching = touching;
        if (touching)
        {
            if (_push == Vector3.Zero)
                _push = step.Normalized().Dot(-_normal) > LeastPush ? step.Normalized() : -_normal;
            Place(_position);
        }
        else
            _free = FreeWay(space, target, step);
        // On the way back the ball lags behind the hand without touching anything.
        bool pressed = touching && !_returning;
        ShowSpot(pressed);
        if (_sticky && pressed && _area != null)
            _stuckTo = HandNotes.Under(_area, _spotArea);
    }

    /// <summary>Keeps the ball where it is while it sticks. False: it is free, or just came off.</summary>
    private bool Sticks(Vector3 target)
    {
        if (_stuckTo == null)
            return false;
        var kind = IsInstanceValid(_stuckTo) ? HandNotes.StickyOf(_stuckTo) : HandNotes.Kind.None;
        if (kind == HandNotes.Kind.None)
        {
            // A hold may move on to the next cell under the hand.
            _stuckTo = HandNotes.Under(_area, _spotArea);
            kind = HandNotes.StickyOf(_stuckTo);
        }
        float limit = kind == HandNotes.Kind.Hold ? HoldStickDistance : StickDistance;
        Vector3 pull = target - _position;
        // Pressing harder is not pulling away.
        pull -= _normal * Mathf.Min(0f, pull.Dot(_normal));
        if (kind != HandNotes.Kind.None && pull.Length() <= limit)
        {
            _touching = true;
            Place(_position);
            XRHaptic.instance?.SetPull(_hand, pull.Length() / Mathf.Max(limit, 0.001f), _stuckTo);
            return true;
        }
        if (kind != HandNotes.Kind.None)
            XRHaptic.instance?.SnapOff(_hand, _stuckTo);
        LetGo();
        _returning = true;
        return false;
    }

    private void LetGo()
    {
        _stuckTo = null;
        XRHaptic.instance?.SetPull(_hand, 0f, null);
    }

    private void ShowSpot(bool on)
    {
        on &= SpotRadius > 0f;
        if (on)
        {
            // Cuts the surface, one ball radius away, in a circle of SpotRadius.
            float radius = Mathf.Sqrt(_shape.Radius * _shape.Radius + SpotRadius * SpotRadius);
            _spotShape.Radius = radius / Mathf.Max(_rest.Basis.Scale.X, 0.001f);
        }
        if (_spot != null && _spot.Disabled == on)
            _spot.Disabled = !on;
    }

    public override void _Process(double delta)
    {
        if (_touching)
        {
            Place(_position);
            return;
        }
        // The hand moved on since the last physics step.
        Vector3 moved = _hand.GlobalTransform * _rest.Origin - _position;
        if (moved.Length() > _free)
        {
            _held = true;
            Place(_position + moved.LimitLength(_free));
        }
        else if (_held)
        {
            Release();
        }
    }

    /// <summary>Where the hand's push meets the surface. The hand itself when nothing is in its way along the push.</summary>
    private Vector3 PushedTo(PhysicsDirectSpaceState3D space, Vector3 target, Vector3 step, out bool pushing)
    {
        pushing = false;
        if (_push == Vector3.Zero)
            return target;
        // Only the hand turns the push. Turned by where the ball goes, it would carry itself away.
        float turned = Mathf.Min(step.Slide(_push).Length() / PushTurn, 1f);
        if (turned > 0f && FaceBelow(space) is { } face && _push.Dot(-face) > 0f)
            _push = _push.Lerp(-face, turned).Normalized();
        Vector3 way = _push * ((target - _position).Length() + PushReach);
        float part = Cast(space, target - way, way);
        if (part is <= 0f or >= 1f)
            return target;
        pushing = true;
        return target - way * (1f - part);
    }

    /// <summary>The exact direction of the surface the ball lies on. What a shape reports is only near it.</summary>
    private Vector3? FaceBelow(PhysicsDirectSpaceState3D space)
    {
        _ray.From = _position;
        _ray.To = _position + _push * _shape.Radius * 3f;
        var hit = space.IntersectRay(_ray);
        return hit.Count == 0 ? null : hit["normal"].AsVector3();
    }

    /// <summary>Where the ball gets on the straight way from the player's head to the hand, null when the head is in something.</summary>
    private Vector3? FromHead(PhysicsDirectSpaceState3D space, Vector3 target)
    {
        if (_head == null)
            return null;
        Vector3 from = _head.GlobalPosition;
        float way = Cast(space, from, target - from);
        if (way <= 0f)
            return null;
        Vector3 to = from + (target - from) * way;
        return Step(space, from, to) == to ? to : null;
    }

    private float FreeWay(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 step)
    {
        if (step.LengthSquared() < 1e-10f)
            return float.PositiveInfinity;
        float length = Mathf.Max(step.Length() * 2f, LeastLook);
        float way = Cast(space, from, step.Normalized() * length);
        return way >= 1f ? float.PositiveInfinity : way * length;
    }

    /// <summary>The part of the way the ball gets before it touches something, 1 for all of it.</summary>
    private float Cast(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 motion)
    {
        _query.Transform = new Transform3D(Basis.Identity, from);
        _query.Motion = motion;
        float[] fraction = space.CastMotion(_query);
        return fraction.Length < 2 ? 1f : fraction[0];
    }

    private Vector3 Slide(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 target)
    {
        // A ball that sank in a little would not notice the surface any more.
        if (SurfaceNormal(space, from, 0f, out float gap) is { } outwards && gap < _shape.Radius)
            from = Step(space, from, from + outwards * (_shape.Radius - gap + Skin));
        Vector3 motion = target - from;
        for (int i = 0; i < MaxSlides && motion.LengthSquared() > 1e-10f; i++)
        {
            _query.Transform = new Transform3D(Basis.Identity, from);
            _query.Motion = motion;
            float[] fraction = space.CastMotion(_query);
            if (fraction.Length < 2 || fraction[0] >= 1f)
                return Step(space, from, from + motion);

            Vector3 contact = from + motion * fraction[1];
            from = Step(space, from, from + motion * fraction[0]);
            motion *= 1f - fraction[0];
            if (SurfaceNormal(space, contact, ContactMargin, out _) is not { } normal)
                return from;
            _normal = normal;
            from = Step(space, from, from + normal * Skin);
            motion = motion.Slide(normal);
        }
        return from;
    }

    /// <summary>
    /// Moves the ball, unless its centre would cross a surface. The casts are not exact, and the shapes are hollow: a
    /// ball that got in once would stay in.
    /// </summary>
    private Vector3 Step(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 to)
    {
        if (from.IsEqualApprox(to))
            return from;
        _ray.From = from;
        // A little further, so that the centre cannot come to lie on the surface.
        _ray.To = to + (to - from).Normalized() * Skin;
        return space.IntersectRay(_ray).Count == 0 ? to : from;
    }

    /// <summary>From the nearest point of a surface to the ball, null when it touches none.</summary>
    private Vector3? SurfaceNormal(PhysicsDirectSpaceState3D space, Vector3 at, float margin, out float distance)
    {
        _query.Transform = new Transform3D(Basis.Identity, at);
        _query.Motion = Vector3.Zero;
        _shape.Radius += margin;
        var pairs = space.CollideShape(_query, MaxContacts);
        _shape.Radius -= margin;
        Vector3? normal = null;
        distance = float.MaxValue;
        // Pairs of points: on the ball, on the surface. The nearest surface point decides.
        for (int pair = 0; pair + 1 < pairs.Count; pair += 2)
        {
            Vector3 away = at - pairs[pair + 1];
            if (away.Length() >= distance || away.LengthSquared() < 1e-10f)
                continue;
            distance = away.Length();
            normal = away.Normalized();
        }
        return normal;
    }

    private void PassThroughOpen()
    {
        _query.Exclude = _ray.Exclude = _sticky ? new() : new(Open.Values.SelectMany(bodies => bodies));
        _placed = false;
        Release();
    }

    private void UseRest(Transform3D rest)
    {
        _rest = rest;
        _shape.Radius = _meshRadius * rest.Basis.Scale.X;
        if (_ghost != null)
            _ghost.Transform = rest;
        _placed = false;
        Release();
    }

    private void Place(Vector3 at)
    {
        _ball.GlobalPosition = at;
        _ghost.Visible = true;
    }

    private void Release()
    {
        _touching = _held = _returning = false;
        LetGo();
        ShowSpot(false);
        _push = Vector3.Zero;
        _free = float.PositiveInfinity;
        if (_ball != null)
            _ball.Transform = _rest;
        if (_ghost != null)
            _ghost.Visible = false;
    }
}
