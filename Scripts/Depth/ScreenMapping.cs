using Godot;

namespace Xrcade.Depth;

/// <summary>
/// Where a screen mesh's UVs lie in the opening's metres: xy is the U and V change per metre along x, zw along y.
/// One instance per screen node; it repeats the fit only after the mesh or a transform changed.
/// </summary>
internal sealed class ScreenMapping
{
    private Transform3D _lastOpening;
    private Transform3D _lastScreen;
    private Mesh _lastMesh;
    private bool _hasMapping;
    private Vector4 _mapping;

    public bool TryGet(MeshInstance3D screen, Node3D opening, out Vector4 mapping)
    {
        mapping = _mapping;
        var mesh = screen?.Mesh;
        if (mesh == null || mesh.GetSurfaceCount() == 0 || opening == null)
            return false;

        var openingTransform = opening.GlobalTransform;
        var screenTransform = screen.GlobalTransform;
        if (openingTransform == _lastOpening && screenTransform == _lastScreen && mesh == _lastMesh)
            return _hasMapping;
        (_lastOpening, _lastScreen, _lastMesh, _hasMapping) = (openingTransform, screenTransform, mesh, false);

        var arrays = mesh.SurfaceGetArrays(0);
        if (arrays == null || arrays.Count <= (int)Mesh.ArrayType.TexUV)
            return false;
        var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var uvs = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        if (points.Length < 3 || uvs.Length < points.Length)
            return false;

        var toOpening = openingTransform.AffineInverse();
        Vector2 At(int i)
        {
            Vector3 local = toOpening * (screenTransform * points[i]);
            return new Vector2(local.X, local.Y);
        }

        int count = Mathf.Min(points.Length, 64);
        for (int a = 0; a < count; a++)
        {
            Vector2 pa = At(a);
            for (int b = a + 1; b < count; b++)
            {
                Vector2 ab = At(b) - pa;
                for (int c = b + 1; c < count; c++)
                {
                    Vector2 ac = At(c) - pa;
                    float det = ab.X * ac.Y - ab.Y * ac.X;
                    if (Mathf.Abs(det) < 1e-10f)
                        continue;
                    Vector2 ua = uvs[b] - uvs[a];
                    Vector2 ub = uvs[c] - uvs[a];
                    float duDx = (ua.X * ac.Y - ub.X * ab.Y) / det;
                    float duDy = (ub.X * ab.X - ua.X * ac.X) / det;
                    float dvDx = (ua.Y * ac.Y - ub.Y * ab.Y) / det;
                    float dvDy = (ub.Y * ab.X - ua.Y * ac.X) / det;

                    _mapping = new Vector4(duDx, dvDx, duDy, dvDy);
                    _hasMapping = true;
                    mapping = _mapping;
                    return true;
                }
            }
        }

        return false;
    }
}
