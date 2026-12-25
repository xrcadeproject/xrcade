using System;
using Godot;
using Xrcade.Avatars;

/// <summary>A player's body: a head with a visor and an upper body that turns after it.</summary>
public partial class AvatarBody : Node3D
{
    private const int Around = 40, Between = 6;
    // The camera sits at the eyes, in front of the middle of the head.
    private static readonly Vector3 HeadFromEyes = new(0, 0.015f, 0.075f);
    private const float NeckBehindHead = 0.02f;
    private const float BodyTurnSpeed = 4f;

    private Node3D _head, _body;
    private float _yaw;

    private readonly uint _layers;
    private readonly bool _shadow;
    private AvatarLook _look;

    public AvatarBody() : this(AvatarLook.Plain(Colors.White), 1, true) { }

    /// <param name="layers">Render layers that see it.</param>
    public AvatarBody(AvatarLook look, uint layers, bool shadow)
    {
        (_look, _layers, _shadow) = (look, layers, shadow);
        Name = "AvatarBody";
        TopLevel = true;
    }

    /// <summary>Middle of the head, in the world.</summary>
    public Vector3 HeadPosition => _head.GlobalPosition;

    public AvatarLook Look
    {
        get => _look;
        set
        {
            if (value == _look)
                return;
            _look = value;
            if (_head != null)
                Build();
        }
    }

    public override void _Ready()
    {
        AddChild(_head = new Node3D { Name = "Head" });
        AddChild(_body = new Node3D { Name = "Body" });
        Build();
    }

    private void Build()
    {
        foreach (var part in new[] { _head, _body })
        {
            foreach (Node old in part.GetChildren())
            {
                part.RemoveChild(old);
                old.QueueFree();
            }
        }
        var style = _look.Style;
        Add(_head, Lathe(style.Head), _look.Head, 0.45f, style.HeadShape);
        Add(_head, Visor(style), _look.Visor, 0.08f, style.HeadShape);
        foreach (float side in new[] { -1f, 1f })
        {
            var ear = Add(_head, new CylinderMesh { TopRadius = 0.026f, BottomRadius = 0.034f, Height = 0.02f, RadialSegments = 32 }, _look.Body, 0.4f, Vector3.One);
            ear.Transform = new Transform3D(new Basis(Vector3.Back, -side * Mathf.Pi / 2), new Vector3(side * style.EarAt, 0.01f, 0.012f));
        }
        if (style.Antenna)
        {
            float top = style.Head[0].Y;
            Add(_head, new CylinderMesh { TopRadius = 0.004f, BottomRadius = 0.006f, Height = 0.05f, RadialSegments = 16 }, _look.Head, 0.4f, Vector3.One)
                .Position = new Vector3(0, top + 0.022f, 0);
            Add(_head, new SphereMesh { Radius = 0.013f, Height = 0.026f, RadialSegments = 24, Rings = 12 }, _look.Body, 0.4f, Vector3.One)
                .Position = new Vector3(0, top + 0.053f, 0);
        }

        var flat = new Vector3(1, 1, style.BodyDepth);
        Add(_body, Lathe(style.Body), _look.Body, 0.6f, flat);
        Add(_body, Lathe(style.Band), _look.Head, 0.45f, flat * new Vector3(1.012f, 1, 1.012f));
    }

    /// <summary>Moves the body to a player whose eyes are there. The upper body turns slower than the head.</summary>
    /// <param name="jump">Do not turn slowly: the player has just appeared.</param>
    public void Follow(Transform3D eyes, double delta, bool jump)
    {
        Transform3D view = eyes.Orthonormalized();
        Transform3D head = view.TranslatedLocal(HeadFromEyes);
        float yaw = Facing(view);
        _yaw = jump ? yaw : Mathf.LerpAngle(_yaw, yaw, 1 - Mathf.Exp(-BodyTurnSpeed * (float)delta));
        Vector3 size = Vector3.One * _look.Size;
        _head.GlobalTransform = head.ScaledLocal(size);
        Vector3 neck = head * (new Vector3(0, _look.Style.NeckHeight, NeckBehindHead) * _look.Size);
        _body.GlobalTransform = new Transform3D(new Basis(Vector3.Up, _yaw), neck).ScaledLocal(size);
    }

    /// <summary>Turn around the vertical axis of a player with this head, 0 along -Z.</summary>
    public static float Facing(Transform3D view)
    {
        // Looking straight up or down, the top of the head tells where the player faces.
        Vector3 forward = -view.Basis.Z;
        if (Mathf.Abs(forward.Y) > 0.9f)
            forward = view.Basis.Y * -Mathf.Sign(forward.Y);
        return Mathf.Atan2(-forward.X, -forward.Z);
    }

    private MeshInstance3D Add(Node3D parent, Mesh mesh, Color color, float roughness, Vector3 scale)
    {
        var part = new MeshInstance3D
        {
            Mesh = mesh,
            Scale = scale,
            Layers = _layers,
            CastShadow = _shadow ? GeometryInstance3D.ShadowCastingSetting.On : GeometryInstance3D.ShadowCastingSetting.Off,
            MaterialOverride = new StandardMaterial3D
            {
                AlbedoColor = color, Roughness = roughness,
                // Keeps the player recognizable in a dark room.
                EmissionEnabled = true, Emission = color, EmissionEnergyMultiplier = 0.12f,
            },
        };
        parent.AddChild(part);
        return part;
    }

    /// <summary>Turns a smooth outline around the Y axis.</summary>
    private static ArrayMesh Lathe(Vector2[] outline)
    {
        int rows = (outline.Length - 1) * Between + 1;
        var points = new Vector3[rows * (Around + 1)];
        var normals = new Vector3[points.Length];
        for (int row = 0; row < rows; row++)
        {
            Vector2 at = Smooth(outline, row), along = Smooth(outline, Math.Min(row + 1, rows - 1)) - Smooth(outline, Math.Max(row - 1, 0));
            Vector2 outward = new Vector2(-along.Y, along.X).Normalized();
            for (int i = 0; i <= Around; i++)
            {
                (float sin, float cos) = Mathf.SinCos(Mathf.Tau * i / Around);
                points[row * (Around + 1) + i] = new Vector3(at.X * sin, at.Y, at.X * cos);
                normals[row * (Around + 1) + i] = new Vector3(outward.X * sin, outward.Y, outward.X * cos).Normalized();
            }
        }
        return Grid(points, normals, rows);
    }

    /// <summary>A pane with round corners that lies on the front of the head.</summary>
    private static ArrayMesh Visor(AvatarStyle style)
    {
        const int Rows = 33;
        const float Above = 1.03f;
        var points = new Vector3[Rows * (Around + 1)];
        var normals = new Vector3[points.Length];
        for (int row = 0; row < Rows; row++)
        {
            float up = 1 - 2f * row / (Rows - 1), y = style.VisorMiddle + style.VisorHalfHeight * up;
            float width = style.VisorHalfAngle * Mathf.Pow(1 - Mathf.Pow(Mathf.Abs(up), 3), 1 / 3f), radius = HeadRadius(style.Head, y) * Above;
            for (int i = 0; i <= Around; i++)
            {
                (float sin, float cos) = Mathf.SinCos(width * (2f * i / Around - 1));
                // Left to right as seen from behind, so that the front faces away from the head.
                var at = new Vector3(-radius * sin, y, -radius * cos);
                points[row * (Around + 1) + i] = at;
                normals[row * (Around + 1) + i] = at.Normalized();
            }
        }
        return Grid(points, normals, Rows);
    }

    private static float HeadRadius(Vector2[] outline, float y)
    {
        int row = 0;
        while (Smooth(outline, row + 1).Y > y)
            row++;
        Vector2 above = Smooth(outline, row), below = Smooth(outline, row + 1);
        return Mathf.Lerp(above.X, below.X, (above.Y - y) / (above.Y - below.Y));
    }

    private static ArrayMesh Grid(Vector3[] points, Vector3[] normals, int rows)
    {
        var indices = new int[(rows - 1) * Around * 6];
        for (int row = 0, n = 0; row < rows - 1; row++)
        {
            for (int i = 0; i < Around; i++)
            {
                int a = row * (Around + 1) + i, b = a + Around + 1;
                foreach (int index in stackalloc[] { a, a + 1, b, a + 1, b + 1, b })
                    indices[n++] = index;
            }
        }
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = points;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Index] = indices;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private static Vector2 Smooth(Vector2[] outline, int row)
    {
        int i = Math.Min(row / Between, outline.Length - 2);
        float t = (float)(row - i * Between) / Between;
        Vector2 before = outline[Math.Max(i - 1, 0)], after = outline[Math.Min(i + 2, outline.Length - 1)];
        Vector2 at = outline[i].CubicInterpolate(outline[i + 1], before, after, t);
        return new Vector2(Math.Max(at.X, 0), at.Y);
    }
}
