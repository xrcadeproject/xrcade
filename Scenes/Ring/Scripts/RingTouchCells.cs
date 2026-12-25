using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Xrcade.Cabinets.Ring;

/// <summary>
/// Turns the 240 touch hitbox meshes of the model (TouchHitbox/Touch_001..Touch_240)
/// into Area3D touch cells. A hand area entering a cell presses it; the cell is released when the last
/// area leaves. Changes go to <see cref="TouchSerial"/> and <see cref="Lights"/>.
/// </summary>
public partial class RingTouchCells : Node
{
    [Export] public Node3D ModelRoot;
    [Export] public RingTouchSerial TouchSerial;
    [Export] public RingLights Lights;

    /// <summary>Show the hitbox meshes (debug).</summary>
    [Export] public bool ShowHitboxes = false;

    /// <summary>Raised on the main thread when a cell (1..240) is pressed or released.</summary>
    public event Action<int, bool> CellChanged;

    private readonly int[] _inside = new int[RingTouchSerial.CellCount + 1];

    public int CellsBuilt { get; private set; }

    // RestTransform: the hitbox mesh transform from the model, before any size / height adjustment.
    private readonly List<(MeshInstance3D Mesh, Transform3D RestTransform, Vector3 Centroid)> _cells = new();

    public override void _Ready()
    {
        var root = ModelRoot?.FindChild("TouchHitbox", true, false);
        if (root == null)
        {
            GD.PushWarning("Ring touch ring: TouchHitbox not found in the model, touch is disabled");
            return;
        }

        foreach (var child in root.GetChildren())
        {
            if (child is not MeshInstance3D mesh || !TryParseCell(mesh.Name, "Touch_", out int cell) || mesh.Mesh == null)
                continue;
            var area = new Area3D { Name = $"Cell{cell:000}", Monitorable = false, Monitoring = true };
            var shape = mesh.Mesh.CreateConvexShape(true, false);
            area.AddChild(new CollisionShape3D { Shape = shape });
            mesh.AddChild(area);
            mesh.Visible = ShowHitboxes;
            area.AreaEntered += other => OnEntered(cell, other);
            area.AreaExited += other => OnExited(cell, other);
            _cells.Add((mesh, mesh.Transform, Centroid(shape)));
            CellsBuilt++;
        }
        if (CellsBuilt != RingTouchSerial.CellCount)
            GD.PushWarning($"Ring touch ring: built {CellsBuilt} of {RingTouchSerial.CellCount} cells");
    }

    /// <summary>Shows or hides the hitbox meshes at runtime (settings panel).</summary>
    public void SetHitboxesVisible(bool visible)
    {
        ShowHitboxes = visible;
        foreach (var (mesh, _, _) in _cells)
            mesh.Visible = visible;
    }

    /// <summary>
    /// Resizes every touch cell (hitbox mesh and its area) around its own centre and moves it
    /// towards the ring's axis (settings panel). <paramref name="sizeScale"/> 1 and
    /// <paramref name="inwardOffset"/> 0 restore the model's hitboxes. A positive offset (metres)
    /// makes touches register before the hand reaches the ring surface.
    /// </summary>
    public void SetHitboxAdjust(float sizeScale, float inwardOffset)
    {
        if (_cells.Count == 0 || !IsInsideTree())
            return;
        Transform3D[] rest = _cells.Select(c => ParentGlobal(c.Mesh) * c.RestTransform).ToArray();
        var centres = _cells.Select((c, i) => rest[i] * c.Centroid).ToArray();
        Vector3 center = centres.Aggregate(Vector3.Zero, (a, b) => a + b) / centres.Length;

        // Ring axis: normal of the plane spanned by two cells far apart on the ring.
        Vector3 a0 = centres[0] - center;
        Vector3 axis = Vector3.Zero;
        foreach (var c in centres)
        {
            Vector3 cross = a0.Cross(c - center);
            if (cross.LengthSquared() > axis.LengthSquared())
                axis = cross;
        }
        axis = axis.LengthSquared() > 1e-8f ? axis.Normalized() : Vector3.Forward;

        for (int i = 0; i < _cells.Count; i++)
        {
            var mesh = _cells[i].Mesh;
            Vector3 radial = centres[i] - center;
            radial -= axis * radial.Dot(axis);
            Vector3 inward = radial.LengthSquared() > 1e-8f ? -radial.Normalized() : Vector3.Zero;

            var toCentre = new Transform3D(Basis.Identity, -centres[i]);
            var scaleAndMove = new Transform3D(Basis.Identity.Scaled(Vector3.One * sizeScale), centres[i] + inward * inwardOffset);
            Transform3D global = scaleAndMove * toCentre * rest[i];
            mesh.Transform = ParentGlobal(mesh).AffineInverse() * global;
        }
    }

    private static Transform3D ParentGlobal(Node3D node) =>
        node.GetParent() is Node3D parent ? parent.GlobalTransform : Transform3D.Identity;

    private static Vector3 Centroid(Shape3D shape)
    {
        if (shape is not ConvexPolygonShape3D convex || convex.Points.Length == 0)
            return Vector3.Zero;
        Vector3 sum = Vector3.Zero;
        foreach (var p in convex.Points)
            sum += p;
        return sum / convex.Points.Length;
    }

    internal static bool TryParseCell(string name, string prefix, out int cell)
    {
        cell = 0;
        return name.StartsWith(prefix, StringComparison.Ordinal)
            && int.TryParse(name.AsSpan(prefix.Length), out cell)
            && cell >= 1 && cell <= RingTouchSerial.CellCount;
    }

    /// <summary>Presses or releases a cell as if a hand touched it (tests, debug input).</summary>
    public void SetCell(int cell, bool pressed)
    {
        TouchSerial?.SetCell(cell, pressed);
        Lights?.OnTouch(cell, pressed);
        CellChanged?.Invoke(cell, pressed);
    }

    private void OnEntered(int cell, Area3D other)
    {
        if (++_inside[cell] == 1)
            SetCell(cell, true);
        Haptic(other, XRHaptic.HapticType.Touch);
    }

    private void OnExited(int cell, Area3D other)
    {
        if (_inside[cell] > 0 && --_inside[cell] == 0)
            SetCell(cell, false);
    }

    private static void Haptic(Area3D hand, XRHaptic.HapticType type)
    {
        if (XRHaptic.instance == null)
            return;
        string name = hand.Name;
        if (name.StartsWith('L'))
            XRHaptic.instance.SendHapticPulse(XRHaptic.Hand.Left, type);
        else if (name.StartsWith('R'))
            XRHaptic.instance.SendHapticPulse(XRHaptic.Hand.Right, type);
    }
}
