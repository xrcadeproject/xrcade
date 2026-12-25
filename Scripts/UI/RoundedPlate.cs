using Godot;

namespace Xrcade.UI;

/// <summary>
/// Flat slab with rounded corners for 3D menus: a coloured face with a thin outline around it.
/// Unshaded, so it has exactly the colour of the 2D menu drawn on it. The face lies at z = 0.
/// </summary>
public partial class RoundedPlate : Node3D
{
    private const int CornerSteps = 10;
    private const float OutlineWidth = 0.0015f;
    private const float OutlineStep = 0.0008f;

    private readonly StandardMaterial3D _face = Unshaded();
    private readonly StandardMaterial3D _outline = Unshaded();

    public RoundedPlate(Vector2 size, float radius, float depth, Color face, Color outline)
    {
        FaceColor = face;
        OutlineColor = outline;
        Add("Face", Build(size, radius, 0f), _face, 0f);
        Add("Outline", Build(size + Vector2.One * OutlineWidth * 2, radius + OutlineWidth, depth), _outline, -OutlineStep);
    }

    public Color FaceColor { set => _face.AlbedoColor = value; }
    public Color OutlineColor { set => _outline.AlbedoColor = value; }

    private static StandardMaterial3D Unshaded() => new() { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };

    private void Add(string name, Mesh mesh, Material material, float z) => AddChild(new MeshInstance3D
    {
        Name = name,
        Mesh = mesh,
        MaterialOverride = material,
        Position = new Vector3(0, 0, z),
        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
    });

    /// <summary>Front face at z = 0; with a depth also the rim and the back.</summary>
    private static ArrayMesh Build(Vector2 size, float radius, float depth)
    {
        int count = 4 * (CornerSteps + 1);
        var edge = new Vector2[count];
        for (int i = 0; i < count; i++)
        {
            int corner = i / (CornerSteps + 1);
            float angle = (corner + (float)(i % (CornerSteps + 1)) / CornerSteps) * Mathf.Pi / 2;
            var centre = new Vector2(corner is 0 or 3 ? 1 : -1, corner is 0 or 1 ? 1 : -1) * (size / 2 - Vector2.One * radius);
            edge[i] = centre + Vector2.FromAngle(angle) * radius;
        }

        var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        void Triangle(Vector3 a, Vector3 b, Vector3 c)
        {
            // Godot's front faces are clockwise.
            tool.AddVertex(a);
            tool.AddVertex(c);
            tool.AddVertex(b);
        }
        for (int i = 0; i < count; i++)
        {
            Vector2 p = edge[i], q = edge[(i + 1) % count];
            Vector3 a = new(p.X, p.Y, 0), b = new(q.X, q.Y, 0);
            Triangle(Vector3.Zero, a, b);
            if (depth <= 0f)
                continue;
            var back = new Vector3(0, 0, -depth);
            Triangle(back, b + back, a + back);
            Triangle(a, a + back, b);
            Triangle(b, a + back, b + back);
        }
        return tool.Commit();
    }
}
