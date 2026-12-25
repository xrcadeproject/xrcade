using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Settings;
using Xrcade.UI;

namespace Xrcade.Cards;

/// <summary>
/// Shows the player's cards below the place of the settings panel, also while that is closed, and lets them be
/// taken: squeeze grip or trigger with a hand at a card, point the laser at one and hold the trigger, or drag
/// it with the mouse. A card that is let go returns to the rack, so none gets lost.
/// </summary>
public partial class CardRack : Node3D
{
    private const int PerRow = 6;
    private const float GapX = 0.018f, GapY = 0.016f, Inset = 0.014f;
    /// <summary>Space between the panel's edge and the rack, for the bar that moves the panel.</summary>
    private const float BelowPanel = 0.09f;
    private const float PlateRadius = 0.01f, PlateDepth = 0.008f, CardLift = 0.004f;
    /// <summary>How close the surface of a hand ball has to be to a card.</summary>
    private const float GrabReach = 0.025f;
    private const float MouseDistance = 0.7f, MouseReach = 3f, MouseLift = 0.01f;

    private sealed class Hand
    {
        public XRController3D Controller;
        public MeshInstance3D Ball;
        public bool Squeezed;
        public CardBody Card;
        public float Radius => ((SphereMesh)Ball.Mesh).Radius * Ball.GlobalBasis.Scale.X;
    }

    private readonly List<CardBody> _cards = new();
    private readonly List<Hand> _hands = new();
    private SettingsPanel3D _panel;
    private RoundedPlate _plate;
    private CardBody _mouseCard;
    private bool _rebuildScheduled;

    public override void _Ready()
    {
        Config.Changed += OnChanged;
        // After the balls stopped at solid surfaces (SolidHand).
        ProcessPhysicsPriority = 20;
        Rebuild();
        Callable.From(FindParts).CallDeferred();
    }

    public override void _ExitTree() => Config.Changed -= OnChanged;

    private void FindParts()
    {
        if (!IsInsideTree())
            return;
        _panel = GetTree().GetFirstNodeInGroup(SettingsPanel3D.Group) as SettingsPanel3D;
        var origin = NodeFinder.FindFirst<XROrigin3D>(GetTree().CurrentScene ?? GetTree().Root);
        foreach (var controller in origin?.GetChildren().OfType<XRController3D>() ?? Enumerable.Empty<XRController3D>())
        {
            if (controller.GetChildren().OfType<MeshInstance3D>().FirstOrDefault(m => m.Mesh is SphereMesh) is { } ball)
                _hands.Add(new Hand { Controller = controller, Ball = ball });
        }
    }

    private void OnChanged(string path)
    {
        if (!CardStore.Concerns(path) || _rebuildScheduled)
            return;
        _rebuildScheduled = true;
        Callable.From(Rebuild).CallDeferred();
    }

    /// <summary>Cards that stay keep their node, so one in a hand is not lost when another one changes.</summary>
    private void Rebuild()
    {
        _rebuildScheduled = false;
        if (!IsInsideTree())
            return;
        var cards = CardStore.All.Take(CardStore.Max).ToList();
        foreach (var gone in _cards.Where(c => cards.All(card => card.Id != c.Id)).ToList())
        {
            LetGo(gone);
            _cards.Remove(gone);
            gone.QueueFree();
        }
        _plate?.QueueFree();
        _plate = null;
        if (cards.Count == 0)
            return;

        Vector2 step = CardLook.Size3D + new Vector2(GapX, GapY);
        int columns = Mathf.Min(cards.Count, PerRow), rows = (cards.Count + PerRow - 1) / PerRow;
        for (int i = 0; i < cards.Count; i++)
        {
            string id = cards[i].Id;
            var body = _cards.Find(c => c.Id == id);
            if (body == null)
            {
                body = new CardBody(id) { Name = id };
                body.TakenByLaser += (card, pointer) => Take(card, _hands.Find(h => h.Controller == pointer.Controller));
                body.ReleasedByLaser += LetGo;
                body.TakenByMouse += TakeWithMouse;
                AddChild(body);
                _cards.Add(body);
            }
            body.Rest = new Vector3((i % PerRow - (columns - 1) / 2f) * step.X, -Inset - CardLook.Size3D.Y / 2 - i / PerRow * step.Y, CardLift);
            body.Card = cards[i];
        }
        var size = new Vector2(columns * step.X - GapX, rows * step.Y - GapY) + Vector2.One * Inset * 2;
        _plate = new RoundedPlate(size, PlateRadius, PlateDepth, VrTheme.Raised, VrTheme.Border) { Name = "Plate", Position = new Vector3(0, -size.Y / 2, 0) };
        AddChild(_plate);
    }

    public override void _Process(double delta)
    {
        if (_panel != null && IsInstanceValid(_panel))
            GlobalTransform = _panel.Home * new Transform3D(Basis.Identity, new Vector3(0, -_panel.PanelSize.Y / 2 - BelowPanel, 0));
    }

    public override void _PhysicsProcess(double delta)
    {
        foreach (var hand in _hands)
            Follow(hand);
        if (_mouseCard != null)
            FollowMouse(_mouseCard);
        foreach (var card in _cards)
        {
            if (!card.IsHeld)
                continue;
            foreach (var reader in CardReader.All)
            {
                if (reader.Offer(card.Id, card.GlobalTransform) && card.Holder != null)
                    XRHands.Pulse(card.Holder, XRHaptic.HapticType.Heavy);
            }
        }
    }

    private void Follow(Hand hand)
    {
        if (!IsInstanceValid(hand.Controller) || !IsInstanceValid(hand.Ball))
            return;
        bool squeezed = XRHands.Squeeze(hand.Controller) > (hand.Squeezed ? XRHands.DropLevel : XRHands.GrabLevel);
        bool fresh = squeezed && !hand.Squeezed;
        hand.Squeezed = squeezed;
        if (hand.Card != null)
        {
            if (!squeezed)
                LetGo(hand.Card);
            else
                hand.Card.GlobalTransform = InHand(hand);
            return;
        }
        if (!fresh)
            return;
        var nearest = _cards.Where(c => !c.IsHeld).MinBy(c => c.DistanceTo(hand.Ball.GlobalPosition));
        if (nearest != null && nearest.DistanceTo(hand.Ball.GlobalPosition) < hand.Radius + GrabReach)
            Take(nearest, hand);
    }

    /// <summary>Held at its lower end, front up, pointing where the hand points.</summary>
    private static Transform3D InHand(Hand hand)
    {
        Basis turn = hand.Controller.GlobalBasis.Orthonormalized();
        const float gripped = 0.013f;
        return new Transform3D(new Basis(turn.X, -turn.Z, turn.Y),
            hand.Ball.GlobalPosition - turn.Z * (hand.Radius + CardLook.Size3D.Y / 2 - gripped));
    }

    private void Take(CardBody card, Hand hand)
    {
        if (hand == null || hand.Card != null || card.IsHeld)
            return;
        hand.Card = card;
        // The laser takes a card before its trigger was seen here.
        hand.Squeezed = true;
        card.Hold(hand.Controller);
        XRHands.Pulse(hand.Controller, XRHaptic.HapticType.Medium);
    }

    private void LetGo(CardBody card)
    {
        foreach (var hand in _hands.Where(h => h.Card == card))
            hand.Card = null;
        if (_mouseCard == card)
            _mouseCard = null;
        if (!card.IsHeld)
        {
            // Deleted or otherwise let go while lying: the reader forgets it.
            if (card.IsPlaced)
                card.ForgetReader();
            return;
        }
        CardReader target = null;
        foreach (var reader in CardReader.All)
        {
            if (reader.CanPlace(card.Id) && reader.Senses(card.GlobalTransform, false))
            {
                target = reader;
                break;
            }
        }
        card.Release();
        foreach (var reader in CardReader.All)
            reader.Withdraw(card.Id);
        target?.Place(card);
    }

    // ---- mouse -----------------------------------------------------------

    private void TakeWithMouse(CardBody card)
    {
        if (_mouseCard != null || card.IsHeld)
            return;
        _mouseCard = card;
        card.Hold(null);
    }

    public override void _Input(InputEvent ev)
    {
        if (_mouseCard != null && ev is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
            LetGo(_mouseCard);
    }

    /// <summary>The card lies on the cabinet under the mouse, or floats in front of the camera.</summary>
    private void FollowMouse(CardBody card)
    {
        if (GetViewport().GetCamera3D() is not { } camera)
            return;
        Vector2 mouse = GetViewport().GetMousePosition();
        Vector3 from = camera.ProjectRayOrigin(mouse), direction = camera.ProjectRayNormal(mouse);
        var hit = GetWorld3D().DirectSpaceState.IntersectRay(PhysicsRayQueryParameters3D.Create(from, from + direction * MouseReach, SolidHand.SolidLayer));
        Vector3 position = from + direction * MouseDistance, normal = -direction;
        if (hit.Count > 0)
        {
            normal = hit["normal"].AsVector3().Normalized();
            if (normal.Dot(direction) > 0)
                normal = -normal;
            position = hit["position"].AsVector3() + normal * MouseLift;
        }
        Vector3 right = (Mathf.Abs(normal.Y) > 0.99f ? camera.GlobalBasis.X : Vector3.Up.Cross(normal)).Normalized();
        card.GlobalTransform = new Transform3D(new Basis(right, normal.Cross(right).Normalized(), normal), position);
    }
}
