using Godot;

/// <summary>
/// Keeps a hand ball outside solid cabinet parts. The ball follows its controller exactly while the way
/// is free; at a surface on <see cref="SolidLayer"/> it stops and slides along it, and a faint copy
/// shows where the real hand is. Pushed further than <see cref="MaxStretch"/>, the ball lets go and
/// jumps back to the hand, so it can never get stuck behind something.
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

    /// <summary>Hands stick to notes. Also makes cabinets solid, whatever <see cref="Solid"/> says.</summary>
    public static bool Sticky
    {
        get => _sticky;
        set
        {
            if (value == _sticky)
                return;
            _sticky = value;
            foreach (var hand in All)
                hand.Release();
        }
    }

    /// <summary>How far a hand has to be pulled away from a note to come off (metres).</summary>
    public static float StickDistance = 0.02f, HoldStickDistance = 0.06f;

    /// <summary>Radius of the spot that touches cells (metres). 0: only the point where the ball meets the surface.</summary>
    public static float SpotRadius = 0.02f;

    /// <summary>How far the ball may lag behind the hand (metres).</summary>
    [Export] public float MaxStretch = 0.2f;

    private const int MaxSlides = 4;
    private const int MaxContacts = 8;
    private const float Skin = 0.0005f;
    // A shape that just touches a surface is not reported as a contact without some margin.
    private const float ContactMargin = 0.003f;

    private static readonly System.Collections.Generic.List<SolidHand> All = new();
    private static bool _solid = true, _sticky;
    // A ball that comes off moves back to the hand this fast (m/s), so that it does not blink from place to place.
    private const float ReturnSpeed = 5f;
    private const float SpeedMemory = 0.06f;

    private MeshInstance3D _ball, _ghost;
    private Node3D _hand;
    private Transform3D _rest;
    private float _meshRadius;
    private readonly SphereShape3D _shape = new();
    private PhysicsShapeQueryParameters3D _query;
    private Vector3 _position;
    private bool _touching, _placed, _returning;
    private Vector3 _normal, _lastTarget;
    private float _speed;
    private Area3D _area, _stuckTo;
    private Area3D _spotArea;
    private CollisionShape3D _spot;
    private readonly SphereShape3D _spotShape = new();

    /// <summary>Off: hands pass through cabinets.</summary>
    public static bool Solid
    {
        get => _solid;
        set
        {
            _solid = value;
            foreach (var hand in All)
                hand.Release();
        }
    }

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
        // After the controllers got their poses.
        ProcessPriority = 10;
        ProcessPhysicsPriority = 10;
        All.Add(this);
    }

    public override void _ExitTree() => All.Remove(this);

    public override void _PhysicsProcess(double delta)
    {
        Vector3 target = _hand.GlobalTransform * _rest.Origin;
        float speed = _placed ? (target - _lastTarget).Length() / (float)delta : 0f;
        _speed = Mathf.Max(speed, _speed * Mathf.Exp((float)-delta / SpeedMemory));
        _lastTarget = target;
        if (!_solid && !_sticky)
        {
            _placed = true;
            return;
        }
        if (Sticks(target))
            return;
        if (_returning && _placed)
        {
            Vector3 way = (target - _position).LimitLength(speed * (float)delta + ReturnSpeed * (float)delta);
            _returning = (target - _position - way).LengthSquared() > 1e-6f;
            _position = Slide(_hand.GetWorld3D().DirectSpaceState, _position, _position + way);
        }
        else if (!_placed || (target - _position).Length() > MaxStretch)
        {
            _position = target;
            _placed = true;
        }
        else
        {
            _position = Slide(_hand.GetWorld3D().DirectSpaceState, _position, target);
            if ((target - _position).Length() > MaxStretch)
                _position = target;
        }
        bool touching = (target - _position).LengthSquared() > 1e-6f;
        if (_touching && !touching)
            Release();
        _touching = touching;
        if (touching)
            Place();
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
        var kind = IsInstanceValid(_stuckTo) ? HandNotes.Of(_stuckTo) : HandNotes.Kind.None;
        if (kind == HandNotes.Kind.None)
        {
            // A hold may move on to the next cell under the hand.
            _stuckTo = HandNotes.Under(_area, _spotArea);
            kind = HandNotes.Of(_stuckTo);
        }
        float limit = kind == HandNotes.Kind.Hold ? HoldStickDistance : StickDistance;
        Vector3 pull = target - _position;
        // Pressing harder is not pulling away.
        pull -= _normal * Mathf.Min(0f, pull.Dot(_normal));
        if (kind != HandNotes.Kind.None && pull.Length() <= limit)
        {
            _touching = true;
            Place();
            XRHaptic.instance?.SetPull(_hand, pull.Length() / Mathf.Max(limit, 0.001f));
            return true;
        }
        if (kind != HandNotes.Kind.None)
            XRHaptic.instance?.SnapOff(_hand);
        LetGo();
        _returning = true;
        return false;
    }

    private void LetGo()
    {
        if (_stuckTo is null)
            return;
        _stuckTo = null;
        XRHaptic.instance?.SetPull(_hand, 0f);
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
            Place();
    }

    private Vector3 Slide(PhysicsDirectSpaceState3D space, Vector3 from, Vector3 target)
    {
        Vector3 motion = target - from;
        for (int i = 0; i < MaxSlides && motion.LengthSquared() > 1e-10f; i++)
        {
            _query.Transform = new Transform3D(Basis.Identity, from);
            _query.Motion = motion;
            float[] fraction = space.CastMotion(_query);
            if (fraction.Length < 2 || fraction[0] >= 1f)
                return from + motion;

            Vector3 contact = from + motion * fraction[1];
            from += motion * fraction[0];
            motion *= 1f - fraction[0];
            _query.Transform = new Transform3D(Basis.Identity, contact);
            _query.Motion = Vector3.Zero;
            _shape.Radius += ContactMargin;
            var pairs = space.CollideShape(_query, MaxContacts);
            _shape.Radius -= ContactMargin;
            Vector3 normal = Vector3.Zero;
            // Pairs of points: on the ball, on the surface. The nearest surface point decides.
            float nearest = float.MaxValue;
            for (int pair = 0; pair + 1 < pairs.Count; pair += 2)
            {
                Vector3 away = contact - pairs[pair + 1];
                if (away.LengthSquared() >= nearest || away.LengthSquared() < 1e-10f)
                    continue;
                nearest = away.LengthSquared();
                normal = away.Normalized();
            }
            if (normal == Vector3.Zero)
                return from;
            _normal = normal;
            from += normal * Skin;
            motion = motion.Slide(normal);
        }
        return from;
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

    private void Place()
    {
        _ball.GlobalPosition = _position;
        _ghost.Visible = true;
    }

    private void Release()
    {
        _touching = _returning = false;
        LetGo();
        ShowSpot(false);
        if (_ball != null)
            _ball.Transform = _rest;
        if (_ghost != null)
            _ghost.Visible = false;
    }
}
