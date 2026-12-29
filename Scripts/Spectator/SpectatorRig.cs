using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Avatars;
using Xrcade.Settings;
using Xrcade.UI;

namespace Xrcade.Spectator;

/// <summary>
/// Keeps the third-person camera models in the room. Grabbing works like the cards: a fresh squeeze
/// with the hand ball at the model, holding the trigger on it with the laser (stick up and down
/// pushes and pulls), or dragging with the left mouse button. A camera keeps its offset to the
/// controller while held and is saved when let go. A short press selects it.
/// </summary>
public partial class SpectatorRig : Node3D
{
    private const float GrabReach = 0.03f;
    private const float PushSpeed = 1.15f;
    private const double PressSeconds = 0.3;
    private const float PressMove = 0.02f;

    private sealed class Hand
    {
        public XRController3D Controller;
        public MeshInstance3D Ball;
        public bool Squeezed;
        public CameraBody Body;
        public Transform3D Offset;
        public Vector3 StartPosition;
        public double StartTime;
        public float Radius => ((SphereMesh)Ball.Mesh).Radius * Ball.GlobalBasis.Scale.X;
    }

    public SpectatorCamera Spectator { get; set; }
    public int ModelCount => _bodies.Count;
    public CameraBody ModelAt(int index) => index >= 0 && index < _bodies.Count ? _bodies[index] : null;

    private readonly List<CameraBody> _bodies = new();
    private readonly List<Hand> _hands = new();
    private CameraBody _laserBody, _mouseBody;
    private XRController3D _laserController;
    private UiPointer _laserPointer;
    private Transform3D _laserOffset;
    private Vector3 _laserStart;
    private double _laserTime;
    private Node _mouseCamera;
    private Vector3 _mouseStartBody, _mouseLastHit;
    private Basis _mouseStartBasis;
    private double _mouseTime;
    private double _clock;
    private int _nextPreview;
    private bool _lettingGo;

    private static double Now => Time.GetTicksMsec() / 1000.0;

    private bool CanInteract =>
        Visible && IsInsideTree() && Spectator != null
        && SpectatorCamera.Mode.Value == 2 && SpectatorCamera.Models.Value && !PlayerSettings.Locked.Value;

    public override void _Ready()
    {
        ProcessPhysicsPriority = 20;
        Callable.From(FindHands).CallDeferred();
    }

    private void FindHands()
    {
        if (!IsInsideTree())
            return;
        var origin = NodeFinder.FindFirst<XROrigin3D>(GetTree().CurrentScene ?? GetTree().Root);
        foreach (var controller in origin?.GetChildren().OfType<XRController3D>() ?? Enumerable.Empty<XRController3D>())
        {
            if (controller.GetChildren().OfType<MeshInstance3D>().FirstOrDefault(m => m.Mesh is SphereMesh) is { } ball)
                _hands.Add(new Hand { Controller = controller, Ball = ball });
        }
    }

    /// <summary>Updates the models to the spectator's camera list and visibility.</summary>
    public void Refresh(bool models, bool previews)
    {
        if (Spectator == null)
            return;
        CameraList cameras = Spectator.Cameras;
        while (_bodies.Count > cameras.Count)
        {
            CameraBody gone = _bodies[^1];
            _bodies.RemoveAt(_bodies.Count - 1);
            if (gone == _mouseBody)
                _mouseBody = null;
            if (gone == _laserBody)
            {
                _laserBody = null;
                _laserPointer = null;
                _laserController = null;
            }
            foreach (Hand hand in _hands)
            {
                if (hand.Body == gone)
                    hand.Body = null;
            }
            if (gone.IsHeld)
                gone.Release();
            gone.QueueFree();
        }
        while (_bodies.Count < cameras.Count)
        {
            var body = new CameraBody { Name = $"CameraBody{_bodies.Count + 1}" };
            AddChild(body);
            body.TakenByLaser += (b, pointer) => TakeByLaser(b, pointer);
            body.ReleasedByLaser += b => ReleaseLaser(b);
            body.TakenByMouse += (b, camera) => TakeByMouse(b, camera);
            body.StickPushed += PushLaser;
            _bodies.Add(body);
        }
        for (int i = 0; i < _bodies.Count; i++)
        {
            CameraBody body = _bodies[i];
            body.SetMark(i, i == cameras.Selected);
            body.SetInteractable(models);
            body.SetPreviewVisible(previews);
            if (!body.IsHeld)
                body.GlobalTransform = SpectatorCamera.PoseTransform(cameras[i]);
        }
        Visible = models;
        if (Spectator.Head != null && IsInstanceValid(Spectator.Head))
            Spectator.Head.CullMask |= AvatarModel.OwnEyesLayer;
    }

    public bool IsHeld(int index) => index >= 0 && index < _bodies.Count && _bodies[index].IsHeld;

    public bool TryGetPose(int index, out Transform3D pose)
    {
        if (index >= 0 && index < _bodies.Count && IsInstanceValid(_bodies[index]))
        {
            pose = _bodies[index].GlobalTransform;
            return true;
        }
        pose = default;
        return false;
    }

    /// <summary>Copies held poses into the camera list and lets go, without saving or selecting.</summary>
    public void SyncHeldPoses()
    {
        if (Spectator == null)
            return;
        for (int i = 0; i < _bodies.Count; i++)
        {
            if (_bodies[i].IsHeld)
                Spectator.Cameras.Set(i, SpectatorCamera.PoseOf(_bodies[i].GlobalTransform));
        }
        CancelHolds();
    }

    /// <summary>Lets go of every held camera, saving each one, before a room change.</summary>
    public void LetGoAll()
    {
        if (_lettingGo)
            return;
        _lettingGo = true;
        try
        {
            foreach (Hand hand in _hands)
            {
                if (hand.Body == null)
                    continue;
                CameraBody body = hand.Body;
                hand.Body = null;
                Finish(body, hand.StartPosition, hand.StartTime);
            }
            if (_laserBody != null)
            {
                CameraBody body = _laserBody;
                _laserBody = null;
                _laserPointer = null;
                _laserController = null;
                Finish(body, _laserStart, _laserTime);
            }
            if (_mouseBody != null)
                EndMouse();
        }
        finally
        {
            _lettingGo = false;
        }
    }

    private void CancelHolds()
    {
        foreach (Hand hand in _hands)
            hand.Body = null;
        _laserBody = null;
        _laserPointer = null;
        _laserController = null;
        _mouseBody = null;
        _mouseCamera = null;
        foreach (CameraBody body in _bodies)
        {
            if (body.IsHeld)
                body.Release();
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        if (Spectator == null)
            return;
        foreach (Hand hand in _hands)
            Follow(hand);
        if (_laserBody != null)
        {
            if (!CanInteract || !IsInstanceValid(_laserController) || !_laserBody.IsInsideTree())
                ReleaseLaser(_laserBody);
            else
                _laserBody.GlobalTransform = _laserController.GlobalTransform * _laserOffset;
        }
        if (_mouseBody != null)
        {
            if (!CanInteract)
                EndMouse();
            else
                FollowMouse(_mouseBody);
        }
    }

    public override void _Input(InputEvent ev)
    {
        if (_mouseBody != null && ev is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
            EndMouse();
    }

    private void Follow(Hand hand)
    {
        if (!IsInstanceValid(hand.Controller) || !IsInstanceValid(hand.Ball))
            return;
        bool squeezed = XRHands.Squeeze(hand.Controller) > (hand.Squeezed ? XRHands.DropLevel : XRHands.GrabLevel);
        bool fresh = squeezed && !hand.Squeezed;
        hand.Squeezed = squeezed;
        if (hand.Body != null)
        {
            if (!squeezed || !CanInteract)
            {
                CameraBody body = hand.Body;
                hand.Body = null;
                Finish(body, hand.StartPosition, hand.StartTime);
            }
            else
            {
                hand.Body.GlobalTransform = hand.Controller.GlobalTransform * hand.Offset;
            }
            return;
        }
        if (!fresh || !CanInteract)
            return;
        CameraBody nearest = null;
        float best = float.MaxValue;
        foreach (CameraBody body in _bodies)
        {
            if (body.IsHeld)
                continue;
            float distance = body.DistanceTo(hand.Ball.GlobalPosition);
            if (distance < hand.Radius + GrabReach && distance < best)
            {
                best = distance;
                nearest = body;
            }
        }
        if (nearest == null)
            return;
        hand.Body = nearest;
        hand.Offset = hand.Controller.GlobalTransform.AffineInverse() * nearest.GlobalTransform;
        hand.StartPosition = nearest.GlobalPosition;
        hand.StartTime = Now;
        nearest.Hold(hand.Controller);
        XRHands.Pulse(hand.Controller, XRHaptic.HapticType.Medium);
    }

    private void Finish(CameraBody body, Vector3 startPosition, double startTime)
    {
        int index = _bodies.IndexOf(body);
        if (index < 0 || Spectator == null)
        {
            body.Release();
            return;
        }
        bool press = Now - startTime < PressSeconds && body.GlobalPosition.DistanceTo(startPosition) < PressMove;
        CameraPose pose = SpectatorCamera.PoseOf(body.GlobalTransform);
        body.Release();
        Spectator.FinishCamera(index, pose, press);
    }

    // ---- laser -----------------------------------------------------------

    private void TakeByLaser(CameraBody body, UiPointer pointer)
    {
        if (!CanInteract || body.IsHeld || _laserBody != null || _mouseBody != null)
            return;
        XRController3D controller = pointer?.Controller;
        if (controller == null)
            return;
        _laserBody = body;
        _laserPointer = pointer;
        _laserController = controller;
        _laserOffset = controller.GlobalTransform.AffineInverse() * body.GlobalTransform;
        _laserStart = body.GlobalPosition;
        _laserTime = Now;
        body.Hold(controller);
        body.HeldByLaser = true;
        XRHands.Pulse(controller, XRHaptic.HapticType.Medium);
    }

    private void ReleaseLaser(CameraBody body)
    {
        if (_laserBody != body)
            return;
        _laserBody = null;
        _laserPointer = null;
        _laserController = null;
        Finish(body, _laserStart, _laserTime);
    }

    private void PushLaser(CameraBody body, UiPointer pointer, Vector2 stick, float delta)
    {
        if (body != _laserBody || pointer != _laserPointer)
            return;
        _laserOffset.Origin += new Vector3(0, 0, -stick.Y * PushSpeed * delta);
    }

    // ---- mouse -----------------------------------------------------------

    private void TakeByMouse(CameraBody body, Node camera)
    {
        if (!CanInteract || body.IsHeld || _laserBody != null || _mouseBody != null)
            return;
        _mouseBody = body;
        _mouseCamera = camera ?? GetViewport().GetCamera3D();
        _mouseStartBody = body.GlobalPosition;
        _mouseStartBasis = body.GlobalBasis.Orthonormalized();
        _mouseLastHit = MouseOnPlane(_mouseStartBody) ?? _mouseStartBody;
        _mouseTime = Now;
        body.Hold(null);
    }

    private void FollowMouse(CameraBody body)
    {
        if (MouseOnPlane(body.GlobalPosition) is not Vector3 hit)
            return;
        body.GlobalTransform = new Transform3D(_mouseStartBasis, body.GlobalPosition + hit - _mouseLastHit);
        _mouseLastHit = hit;
    }

    private Vector3? MouseOnPlane(Vector3 point)
    {
        Camera3D camera = _mouseCamera as Camera3D ?? GetViewport().GetCamera3D();
        if (camera == null)
            return null;
        Vector3 normal = -camera.GlobalBasis.Z.Normalized();
        Vector2 mouse = GetViewport().GetMousePosition();
        Vector3 from = camera.ProjectRayOrigin(mouse), direction = camera.ProjectRayNormal(mouse);
        return new Plane(normal, point).IntersectsRay(from, direction) is Vector3 hit ? hit : null;
    }

    private void EndMouse()
    {
        if (_mouseBody == null)
            return;
        CameraBody body = _mouseBody;
        _mouseBody = null;
        _mouseCamera = null;
        Finish(body, _mouseStartBody, _mouseTime);
    }

    // ---- previews --------------------------------------------------------

    public override void _Process(double delta)
    {
        if (Spectator == null)
            return;
        _clock += delta;
        bool allowed = Visible && IsInsideTree() && IsVisibleInTree()
            && SpectatorCamera.Mode.Value == 2 && SpectatorCamera.Models.Value && SpectatorCamera.Previews.Value
            && DisplayServer.GetName() != "headless" && Spectator.Camera != null && _bodies.Count > 0;
        if (!allowed)
            return;
        for (int tries = 0; tries < _bodies.Count; tries++)
        {
            int index = (_nextPreview + tries) % _bodies.Count;
            CameraBody body = _bodies[index];
            if (!body.CanRenderPreview(_clock))
                continue;
            body.RenderPreview(Spectator.Camera, _clock);
            _nextPreview = (index + 1) % _bodies.Count;
            return;
        }
    }
}
