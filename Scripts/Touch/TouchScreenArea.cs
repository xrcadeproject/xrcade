using System.Collections.Generic;
using Godot;
using Xrcade.UI;

namespace Xrcade.Touch;

/// <summary>
/// A cabinet's screen that can be touched. Put it on the glass: its XY plane is the picture, +Y is up and
/// +Z points at the player. Every hand (or finger) that touches it becomes a finger of <see cref="Touch"/>.
/// </summary>
[GlobalClass]
public partial class TouchScreenArea : Area3D
{
    /// <summary>Areas in this group touch the screen too, not only the hands. A sphere shape gives their size.</summary>
    public const string FingerGroup = "touch_finger";

    private Vector2 _size = new(0.5f, 0.3f);

    /// <summary>Where the touches go. Empty: the <see cref="GameTouch"/> next to, above or below this node.</summary>
    [Export] public GameTouch Touch { get; set; }

    /// <summary>Size of the picture in metres.</summary>
    [Export] public Vector2 Size
    {
        get => _size;
        set
        {
            _size = value;
            UpdateShape();
        }
    }

    /// <summary>Only the ellipse inside <see cref="Size"/> can be touched, for round screens.</summary>
    [Export] public bool Round { get; set; }

    /// <summary>A finger touches when its front is this close to the glass (metres). Solid glass holds a hand back a little before 0.</summary>
    [Export] public float PressDistance { get; set; } = 0.003f;

    /// <summary>It lifts again when it is this far away (metres). More than <see cref="PressDistance"/>, so a resting finger does not flicker.</summary>
    [Export] public float ReleaseDistance { get; set; } = 0.012f;

    /// <summary>Vibrates the controller when its hand touches.</summary>
    [Export] public bool Haptics { get; set; } = true;

    private sealed class Finger
    {
        public int Id;
        public XRController3D Controller;
        public SphereShape3D Sphere;
        public CollisionShape3D SphereNode;
        public bool FromFront, Down;
    }

    // Fingers are followed from here on, and still when they push through the glass.
    private const float DepthFront = 0.10f, DepthBehind = 0.05f;
    // A pressed finger may slide this far over the edge.
    private const float EdgeMargin = 0.005f;

    private static int _nextId = 10000; // away from the small ids a script would choose for itself

    private readonly Dictionary<Area3D, Finger> _fingers = new();
    private readonly List<Area3D> _gone = new();
    private readonly BoxShape3D _box = new();
    private CollisionShape3D _shape;

    public override void _Ready()
    {
        Monitorable = false; // does not press buttons itself
        InputRayPickable = false;
        // After SolidHand has put the hands back in front of the glass.
        ProcessPhysicsPriority = 20;
        CollisionLayer = 0;
        _shape = new CollisionShape3D { Shape = _box };
        AddChild(_shape);
        UpdateShape();
        Touch ??= FindTouch();
        if (Touch == null)
            GD.PushWarning($"{Name}: no GameTouch found, the screen does not react");
        AreaEntered += OnEntered;
        AreaExited += Remove;
    }

    public override void _ExitTree()
    {
        foreach (var finger in _fingers.Values)
            Lift(finger);
        _fingers.Clear();
    }

    private GameTouch FindTouch()
    {
        for (Node node = this; node != null; node = node.GetParent())
        {
            foreach (Node child in node.GetChildren())
            {
                if (child is GameTouch touch)
                    return touch;
            }
            if (node is GameTouch above)
                return above;
        }
        return null;
    }

    private void UpdateShape()
    {
        if (_shape == null)
            return;
        _box.Size = new Vector3(_size.X + 2 * EdgeMargin, _size.Y + 2 * EdgeMargin, DepthFront + DepthBehind);
        _shape.Position = new Vector3(0, 0, (DepthFront - DepthBehind) / 2);
    }

    private void OnEntered(Area3D area)
    {
        var controller = XRHands.ControllerOf(area);
        if (controller == null && !area.IsInGroup(FingerGroup))
            return;
        var finger = new Finger { Id = _nextId++, Controller = controller };
        foreach (Node child in area.GetChildren())
        {
            if (child is CollisionShape3D { Shape: SphereShape3D sphere } shape)
                (finger.Sphere, finger.SphereNode) = (sphere, shape);
        }
        _fingers[area] = finger;
    }

    private void Remove(Area3D area)
    {
        if (_fingers.Remove(area, out var finger))
            Lift(finger);
    }

    private void Lift(Finger finger)
    {
        if (!finger.Down)
            return;
        finger.Down = false;
        if (IsInstanceValid(Touch))
            Touch.Up(finger.Id);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_fingers.Count == 0 || !IsInstanceValid(Touch))
            return;
        foreach (var (area, finger) in _fingers)
        {
            if (IsInstanceValid(area) && area.IsInsideTree())
                Follow(area, finger);
            else
                _gone.Add(area);
        }
        foreach (var area in _gone)
            Remove(area);
        _gone.Clear();
    }

    private void Follow(Area3D area, Finger finger)
    {
        Vector3 at = ToLocal(area.GlobalPosition);
        // Someone reaching through the cabinet from behind does not touch.
        finger.FromFront |= at.Z > 0;
        float radius = finger.Sphere == null ? 0 : finger.Sphere.Radius * finger.SphereNode.GlobalBasis.Scale.X;
        float distance = at.Z - radius;
        bool touches = finger.FromFront && distance <= (finger.Down ? ReleaseDistance : PressDistance)
            && Inside(new Vector2(at.X, at.Y), finger.Down ? EdgeMargin : 0);
        if (!touches)
        {
            Lift(finger);
            return;
        }
        var position = new Vector2(at.X / _size.X + 0.5f, 0.5f - at.Y / _size.Y).Clamp(Vector2.Zero, Vector2.One);
        if (finger.Down)
        {
            Touch.Move(finger.Id, position);
            return;
        }
        finger.Down = true;
        Touch.Down(finger.Id, position);
        if (Haptics)
            XRHands.Pulse(finger.Controller, XRHaptic.HapticType.Touch);
    }

    private bool Inside(Vector2 at, float margin)
    {
        Vector2 half = _size / 2 + new Vector2(margin, margin);
        return Round ? (at / half).LengthSquared() <= 1 : Mathf.Abs(at.X) <= half.X && Mathf.Abs(at.Y) <= half.Y;
    }
}
