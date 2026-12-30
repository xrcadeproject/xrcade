using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Xrcade.Cabinets;

/// <summary>
/// The looks of a cabinet without its game, touch and lights, for the cabinets of other players. It is taken from
/// the cabinet's scene, so it works for imported cabinets too.
/// </summary>
public sealed class CabinetModel
{
    private sealed record Part(string Path, Mesh Mesh, Transform3D Place, Material Override, Material[] Surfaces, List<int> Screens);

    private static readonly Dictionary<string, CabinetModel> Known = new();

    private readonly List<Part> _parts = new();
    private readonly Dictionary<Material, Material> _still = new();
    private Material _display;

    /// <summary>The surfaces that show the game's picture, by node path in the cabinet and surface number.</summary>
    public IEnumerable<(string Path, int Surface)> Screens => _parts.SelectMany(p => p.Screens.Select(s => (p.Path, s)));

    /// <summary>Null when the cabinet's scene cannot be loaded.</summary>
    public static CabinetModel Of(CabinetInfo cabinet)
    {
        if (Known.TryGetValue(cabinet.ScenePath, out var known))
            return known;
        CabinetModel model = null;
        if (ResourceLoader.Exists(cabinet.ScenePath) && Loading.KeptScenes.Keep(GD.Load<PackedScene>(cabinet.ScenePath))?.Instantiate() is { } scene)
        {
            // It never enters the tree, so none of its scripts start.
            model = new CabinetModel { _display = FindCapture(scene)?.Get("apply_to_material").As<Material>() };
            model.Collect(scene, "", Transform3D.Identity);
            scene.Free();
        }
        return Known[cabinet.ScenePath] = model;
    }

    /// <summary>The cabinet's ProcessCapture (addons/gpu_capture), or null.</summary>
    public static Node FindCapture(Node node)
    {
        if (node.HasSignal("frame_received") && node.Get("apply_to_material").Obj is Material)
            return node;
        return node.GetChildren().Select(FindCapture).FirstOrDefault(found => found != null);
    }

    private void Collect(Node node, string path, Transform3D place)
    {
        if (node is Node3D at)
        {
            if (!at.Visible && path.Length > 0)
                return;
            // The root's own place is up to whoever shows the copy.
            place = path.Length > 0 ? place * at.Transform : place;
        }
        if (node is MeshInstance3D { Mesh: { } mesh } shown && shown.GetScript().Obj == null)
        {
            var surfaces = Enumerable.Range(0, mesh.GetSurfaceCount()).ToArray();
            _parts.Add(new Part(path, mesh, place, Still(shown.MaterialOverride), surfaces.Select(i => Still(shown.GetSurfaceOverrideMaterial(i) ?? mesh.SurfaceGetMaterial(i))).ToArray(),
                surfaces.Where(i => _display != null && shown.GetActiveMaterial(i) == _display).ToList()));
        }
        foreach (var child in node.GetChildren())
            Collect(child, path.Length > 0 ? $"{path}/{child.Name}" : child.Name, place);
    }

    private Material Still(Material material)
    {
        if (material is not ShaderMaterial shader || LivePictures(shader) is not { Count: > 0 } live)
            return material;
        if (_still.TryGetValue(material, out var still))
            return still;
        var copy = (ShaderMaterial)shader.Duplicate();
        foreach (var name in live)
            copy.SetShaderParameter(name, default);
        return _still[material] = copy;
    }

    /// <summary>Pictures that the own cabinet makes while it runs, such as its lit LEDs: they come from no file.</summary>
    private static List<StringName> LivePictures(ShaderMaterial material) => material.Shader == null ? new() : material.Shader.GetShaderUniformList()
        .Select(uniform => uniform.AsGodotDictionary()["name"].AsStringName())
        .Where(name => material.GetShaderParameter(name).Obj is Texture2D { ResourcePath: "" }).ToList();

    /// <summary>Adds the meshes to a node. Returns the screens with their nodes.</summary>
    public List<(string Path, int Surface, MeshInstance3D Mesh)> Build(Node3D parent)
    {
        var screens = new List<(string, int, MeshInstance3D)>();
        foreach (var part in _parts)
        {
            var mesh = new MeshInstance3D { Mesh = part.Mesh, Transform = part.Place, MaterialOverride = part.Override, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            for (int i = 0; i < part.Surfaces.Length; i++)
                mesh.SetSurfaceOverrideMaterial(i, part.Surfaces[i]);
            parent.AddChild(mesh);
            screens.AddRange(part.Screens.Select(s => (part.Path, s, mesh)));
        }
        return screens;
    }
}
