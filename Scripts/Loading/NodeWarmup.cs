using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Godot;
using Xrcade.Settings;

namespace Xrcade.Loading;

/// <summary>
/// Draws a node that is already in the tree, tiny at the bottom edge of the view, for a few
/// frames in parts: shaders and textures are uploaded over several frames before it is shown
/// at its real size. Parts are hidden by their render layers, because scripts of a cabinet may
/// change the visibility meanwhile. The caller keeps the node's processing stopped.
/// </summary>
public sealed class NodeWarmup
{
    private const float WarmScale = 0.003f;
    private static readonly Vector3 WarmScreenPoint = new(0f, -0.94f, -2f);

    private readonly Node3D _node;
    private readonly List<(GeometryInstance3D Part, uint Layers)> _parts = new();
    private readonly List<GeometryInstance3D> _samples = new();
    private readonly Transform3D _originalTransform;
    private readonly int _frames;
    private readonly int _firstFrame;
    private int _frame;
    private GeometryInstance3D _shown;

    public bool Done { get; private set; }
    public int FramesTaken => _frame - _firstFrame;

    public NodeWarmup(Node3D node, int frames = 5)
    {
        _node = node;
        _originalTransform = node.Transform;
        _frames = Math.Max(2, frames);
        _firstFrame = (int)Engine.GetProcessFrames();
        if (node is GeometryInstance3D geometry)
            _parts.Add((geometry, geometry.Layers));
        foreach (GeometryInstance3D part in node.FindChildren("*", nameof(GeometryInstance3D), true, false).OfType<GeometryInstance3D>())
            _parts.Add((part, part.Layers));
        var seen = new HashSet<string>();
        foreach (var (part, _) in _parts)
        {
            if (part.Visible && seen.Add(MaterialKey(part)))
                _samples.Add(part);
            part.Layers = 0;
        }
    }

    private static string MaterialKey(GeometryInstance3D part)
    {
        if (part is not MeshInstance3D mesh || mesh.Mesh == null)
            return part.GetType().Name;
        var key = new StringBuilder();
        for (int surface = 0; surface < mesh.Mesh.GetSurfaceCount(); surface++)
        {
            Material material = mesh.GetActiveMaterial(surface) ?? mesh.Mesh.SurfaceGetMaterial(surface);
            key.Append(material?.GetInstanceId() ?? 0).Append('|');
        }
        return key.ToString();
    }

    /// <summary>Call once per frame after the node entered the tree.</summary>
    public bool Step(SceneTree tree)
    {
        if (Done)
            return true;
        if (!GodotObject.IsInstanceValid(_node))
        {
            Done = true;
            return true;
        }
        if (DisplayServer.GetName() == "headless")
        {
            Restore();
            Done = true;
            return true;
        }
        Camera3D camera = tree.Root.GetViewport()?.GetCamera3D()
            ?? NodeFinder.FindFirst<XRCamera3D>(tree.CurrentScene ?? tree.Root);
        if (camera == null || _parts.Count == 0 || _samples.Count == 0)
        {
            Restore();
            Done = true;
            return true;
        }
        if (_frame >= _samples.Count && _frame >= _frames)
        {
            Restore();
            Done = true;
            return true;
        }
        var target = camera.GlobalTransform * new Transform3D(Basis.Identity.Scaled(Vector3.One * WarmScale), WarmScreenPoint);
        if (_node.TopLevel)
            _node.GlobalTransform = target;
        else if (_node.GetParent() is Node3D parent)
            _node.Transform = parent.GlobalTransform.AffineInverse() * target;
        else
            _node.Transform = target;
        if (_shown != null && GodotObject.IsInstanceValid(_shown))
            _shown.Layers = 0;
        _shown = _frame < _samples.Count ? _samples[_frame] : null;
        if (_shown != null && GodotObject.IsInstanceValid(_shown))
            _shown.Layers = _parts.Find(p => p.Part == _shown).Layers;
        _frame++;
        return false;
    }

    private void Restore()
    {
        if (!GodotObject.IsInstanceValid(_node))
            return;
        foreach (var (part, layers) in _parts)
        {
            if (GodotObject.IsInstanceValid(part))
                part.Layers = layers;
        }
        _shown = null;
        _node.Transform = _originalTransform;
    }
}
