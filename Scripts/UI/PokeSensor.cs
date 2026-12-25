using System;
using System.Collections.Generic;
using Godot;

namespace Xrcade.UI;

/// <summary>
/// Turns hand balls touching a flat face into clean presses. The face is the node's XY plane,
/// +Z points at the player. Distances are measured from the front of the ball, so they stay
/// right for every hand size.
///
/// A press needs a real poke: the ball must come from in front of the face and move towards it
/// more than along it. A hand that brushes past, slides in from the side or reaches through from
/// behind does nothing until it has been pulled back. Once pressed, the ball has to leave by
/// <see cref="ReleaseDistance"/> before it can press again, so one poke never clicks twice.
/// </summary>
public partial class PokeSensor : Area3D
{
    public Vector2 FaceSize = new(0.1f, 0.1f);
    /// <summary>The ball must be this far into the face (negative = behind it) to press.</summary>
    public float PressDistance = -0.004f;
    /// <summary>The ball must be this far in front of the face to release and re-arm.</summary>
    public float ReleaseDistance = 0.012f;
    /// <summary>Hands closer than this are tracked and shown.</summary>
    public float HoverDistance = 0.10f;
    /// <summary>Minimum time between two presses.</summary>
    public float PressInterval = 0.15f;
    /// <summary>Inward speed needed, relative to the speed along the face.</summary>
    public float InwardRatio = 0.6f;

    /// <summary>Hand hovering or pressing: controller, position on the face (metres), distance of the ball's front.</summary>
    public event Action<XRController3D, Vector2, float> Moved;
    public event Action<XRController3D, Vector2> Pressed;
    public event Action<XRController3D, Vector2> Released;
    /// <summary>The tracked hand went away.</summary>
    public event Action<XRController3D> Left;

    private sealed class Hand
    {
        public XRController3D Controller;
        public bool Armed;
        public bool HasLast;
        public Vector3 Last;
        public Vector3 Velocity;
        public Vector2 Face;
        public float Distance;
        public bool InFace;
    }

    // Deep enough to notice a hand of the largest size (7.5 cm radius) coming from the front.
    private const float DepthBehind = 0.03f;

    private readonly Dictionary<Area3D, Hand> _hands = new();
    private Hand _active;
    private bool _pressed;
    private double _sincePress = 10;
    private bool _enabled = true;

    public bool IsPressed => _pressed;

    /// <summary>Disabled sensors forget every hand; a hand already touching must pull back first.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value)
                return;
            _enabled = value;
            SetDeferred(PropertyName.Monitoring, value);
            if (!value)
                Clear();
        }
    }

    public override void _Ready()
    {
        Monitorable = false; // don't trigger cabinet buttons or touch sensors
        InputRayPickable = false;
        CollisionLayer = 0;
        float depth = HoverDistance + DepthBehind;
        AddChild(new CollisionShape3D
        {
            Shape = new BoxShape3D { Size = new Vector3(FaceSize.X, FaceSize.Y, depth) },
            Position = new Vector3(0, 0, depth / 2 - DepthBehind),
        });
        AreaEntered += area =>
        {
            if (_enabled && XRHands.ControllerOf(area) is XRController3D controller)
                _hands[area] = new Hand { Controller = controller };
        };
        AreaExited += Remove;
    }

    /// <summary>Whether this controller's hand is at the face.</summary>
    public bool Tracks(XRController3D controller)
    {
        foreach (var hand in _hands.Values)
        {
            if (hand.Controller == controller)
                return true;
        }
        return false;
    }

    public IEnumerable<XRController3D> Controllers
    {
        get
        {
            foreach (var hand in _hands.Values)
                yield return hand.Controller;
        }
    }

    private void Clear()
    {
        Deactivate();
        _hands.Clear();
    }

    private void Remove(Area3D area)
    {
        if (!_hands.Remove(area, out var hand))
            return;
        if (hand == _active)
            Deactivate();
    }

    private void Deactivate()
    {
        if (_active == null)
            return;
        var hand = _active;
        if (_pressed)
        {
            _pressed = false;
            Released?.Invoke(hand.Controller, hand.Face);
        }
        _active = null;
        Left?.Invoke(hand.Controller);
    }

    public override void _PhysicsProcess(double delta)
    {
        _sincePress += delta;
        if (!_enabled || _hands.Count == 0)
            return;

        Hand nearest = null;
        List<Area3D> gone = null;
        foreach (var (area, hand) in _hands)
        {
            if (!IsInstanceValid(area) || !area.IsInsideTree())
            {
                (gone ??= new()).Add(area);
                continue;
            }
            Track(area, hand, (float)delta);
            if (hand.InFace && (nearest == null || hand.Distance < nearest.Distance))
                nearest = hand;
        }
        if (gone != null)
            foreach (var area in gone)
                Remove(area);

        // A pressing hand keeps the face to itself until it lets go.
        if (!_pressed && nearest != _active)
        {
            Deactivate();
            _active = nearest;
        }
        if (_active == null)
            return;

        var h = _active;
        Moved?.Invoke(h.Controller, h.Face, h.Distance);

        if (_pressed)
        {
            if (h.Distance > ReleaseDistance)
            {
                _pressed = false;
                h.Armed = true;
                Released?.Invoke(h.Controller, h.Face);
            }
        }
        else if (h.Armed && h.Distance < PressDistance)
        {
            // One chance per approach: a sideways brush is ignored until the hand pulls back.
            h.Armed = false;
            float along = new Vector2(h.Velocity.X, h.Velocity.Y).Length();
            if (-h.Velocity.Z < along * InwardRatio || _sincePress < PressInterval)
                return;
            _pressed = true;
            _sincePress = 0;
            Pressed?.Invoke(h.Controller, h.Face);
        }
    }

    private void Track(Area3D area, Hand hand, float delta)
    {
        Vector3 local = ToLocal(area.GlobalPosition);
        if (hand.HasLast && delta > 0f)
        {
            // Average over about 40 ms, so tracking jitter does not decide.
            float blend = 1f - Mathf.Exp(-delta / 0.04f);
            hand.Velocity = hand.Velocity.Lerp((local - hand.Last) / delta, blend);
        }
        hand.Last = local;
        hand.HasLast = true;
        hand.Distance = local.Z - Radius(area);
        hand.Face = new Vector2(local.X, local.Y);
        hand.InFace = Mathf.Abs(local.X) <= FaceSize.X / 2 && Mathf.Abs(local.Y) <= FaceSize.Y / 2;
        if (hand.Distance > ReleaseDistance && hand.InFace)
            hand.Armed = true;
        else if (!hand.InFace)
            hand.Armed = false;
    }

    private static float Radius(Area3D area)
    {
        foreach (Node child in area.GetChildren())
        {
            if (child is CollisionShape3D { Shape: SphereShape3D sphere } shape)
                return sphere.Radius * shape.GlobalBasis.Scale.X;
        }
        return 0f;
    }
}
