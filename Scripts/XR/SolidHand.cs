using Godot;

/// <summary>
/// Keeps a hand ball outside solid cabinet parts. The ball follows its controller exactly while the way
/// is free; at a surface on <see cref="SolidLayer"/> it stops and slides along it, and a faint copy
/// shows where the real hand is. Pushed further than <see cref="MaxStretch"/>, the ball lets go and
/// jumps back to the hand, so it can never get stuck behind something.
/// Put it below the ball, a sphere mesh that is a child of the XRController3D.
/// </summary>
public partial class SolidHand : Node
{
    /// <summary>Physics layer 22: cabinet surfaces hands can't pass through.</summary>
    public const uint SolidLayer = 1u << 21;

    /// <summary>How far the ball may lag behind the hand (metres).</summary>
    [Export] public float MaxStretch = 0.2f;

    private const int MaxSlides = 4;
    private const int MaxContacts = 8;
    private const float Skin = 0.0005f;
    // A shape that just touches a surface is not reported as a contact without some margin.
    private const float ContactMargin = 0.003f;

    private static readonly System.Collections.Generic.List<SolidHand> All = new();
    private static bool _solid = true;

    private MeshInstance3D _ball, _ghost;
    private Node3D _hand;
    private Transform3D _rest;
    private float _meshRadius;
    private readonly SphereShape3D _shape = new();
    private PhysicsShapeQueryParameters3D _query;
    private Vector3 _position;
    private bool _touching, _placed;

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
        UseRest(_ball.Transform);
        // After the controllers got their poses.
        ProcessPriority = 10;
        ProcessPhysicsPriority = 10;
        All.Add(this);
    }

    public override void _ExitTree() => All.Remove(this);

    public override void _PhysicsProcess(double delta)
    {
        if (!_solid)
            return;
        Vector3 target = _hand.GlobalTransform * _rest.Origin;
        if (!_placed || (target - _position).Length() > MaxStretch)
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
        _touching = false;
        if (_ball != null)
            _ball.Transform = _rest;
        if (_ghost != null)
            _ghost.Visible = false;
    }
}
