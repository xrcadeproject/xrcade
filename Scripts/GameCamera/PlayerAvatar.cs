using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Avatars;
using Xrcade.Loading;
using Xrcade.Settings;

/// <summary>
/// The player's own body. A chosen avatar is seen by the player, without its head, and by game cameras. Without
/// one there is a built-in figure that only game cameras see, and only while one is in use. It follows the headset,
/// or the desktop camera without one.
/// </summary>
public partial class PlayerAvatar : Node3D
{

    private const float JumpDistance = 1f;
    private const string AvatarGroup = "own-avatar";

    private AvatarBody _plain;
    private AvatarModel _model;
    private string _wanted = "";
    private bool _loading;
    private LoadingSign _sign;
    private readonly List<NodeDisposal> _disposals = new();
    private XRPlayerBody _player;
    private XROrigin3D _origin;
    private readonly (XRController3D Controller, Node3D Ball)[] _hands = new (XRController3D, Node3D)[2];
    private Vector3 _eyesAt;

    /// <summary>The avatar the player wears, null for the plain body.</summary>
    public AvatarModel Model => _model;
    public BodyTrackers Trackers { get; } = new();
    /// <summary>Hips, feet and so on as the trackers hold them. For other players.</summary>
    public BodyMotion Body { get; private set; }
    /// <summary>The chosen avatar is still being loaded. The body before it stays until then.</summary>
    public bool IsLoading => _loading;
    /// <summary><see cref="IsLoading"/> or <see cref="Model"/> is different now.</summary>
    public event Action Changed;
    /// <summary>Why the last avatar could not be loaded, "" when it could.</summary>
    public string LastError { get; private set; } = "";

    public override void _EnterTree()
    {
        Config.Changed += OnConfigChanged;
        AvatarStore.Changed += Wear;
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        AvatarStore.Changed -= Wear;
    }

    public override void _Ready()
    {
        TopLevel = true;
        // After the headset and the player's movement.
        ProcessPriority = 20;
        // The player would see the shadow of a body that is not there.
        AddChild(_plain = new AvatarBody(AvatarLook.Mine, GameCamera.CameraOnlyLayer, shadow: false) { Visible = false });
        AddChild(new AvatarPage(this) { Name = "AvatarPage" });
        AddChild(_sign = new LoadingSign { Name = "AvatarSign", TopLevel = true, Width = 0.2f });
        var origin = _origin = NodeFinder.FindFirst<XROrigin3D>(GetParent());
        _player = NodeFinder.FindFirst<XRPlayerBody>(origin);
        foreach (var hand in origin?.GetChildren().OfType<XRController3D>() ?? Enumerable.Empty<XRController3D>())
            _hands[hand.Tracker == "left_hand" ? 0 : 1] = (hand, hand.GetChildren().OfType<MeshInstance3D>().FirstOrDefault());
        Wear();
    }

    private void OnConfigChanged(string path)
    {
        if (!AvatarSettings.Concerns(path))
            return;
        _plain.Look = AvatarLook.Mine;
        if (_model != null)
            _model.ShowsOwnBody = AvatarSettings.OwnBody.Value;
        Wear();
    }

    /// <summary>Puts on the chosen avatar. When the choice changes meanwhile, only the last one is shown.</summary>
    private void Wear()
    {
        string hash = AvatarSettings.Selected;
        string path = hash.Length > 0 ? AvatarStore.PathOf(hash) : null;
        if (path == null)
            hash = "";
        if (hash == _wanted)
            return;
        _wanted = hash;
        LoadingQueue.CancelGroup(AvatarGroup);
        LastError = "";
        if (path == null)
        {
            _sign?.HideNow();
            _loading = false;
            AvatarModel old = _model;
            _model = null;
            if (old != null && IsInstanceValid(old))
            {
                _disposals.Add(new NodeDisposal(old));
            }
            Changed?.Invoke();
            return;
        }
        _loading = true;
        Changed?.Invoke();
        AvatarLoadJob.Start(AvatarGroup, path, AvatarView.Own, this, _sign,
            model => OnAvatarReady(hash, model),
            message => OnAvatarFailed(hash, message));
    }

    private void OnAvatarReady(string hash, AvatarModel model)
    {
        if (!IsInstanceValid(this) || !IsInsideTree() || hash != _wanted)
        {
            if (model != null && IsInstanceValid(model))
            {
                Node parent = model.GetParent();
                if (parent != null)
                    parent.RemoveChild(model);
                model.QueueFree();
            }
            return;
        }
        AvatarModel old = _model;
        _model = model;
        if (model != null)
        {
            model.ShowsOwnBody = AvatarSettings.OwnBody.Value;
            AvatarStore.Log($"wearing {AvatarStore.Find(hash)?.Name}");
        }
        if (old != null && IsInstanceValid(old))
        {
            _disposals.Add(new NodeDisposal(old));
        }
        _loading = false;
        Changed?.Invoke();
    }

    private void OnAvatarFailed(string hash, string message)
    {
        if (hash != _wanted)
            return;
        LastError = message;
        _loading = false;
        Changed?.Invoke();
    }

    public override void _Process(double delta)
    {
        StepDisposals();
        var eyes = GetViewport().GetCamera3D();
        // The spectator's camera on the desktop is not the player.
        if (_player?.Camera is { } head)
            eyes = head;
        bool plain = eyes != null && _model == null && GameCamera.OpenCount > 0;
        if (plain)
            _plain.Follow(eyes.GlobalTransform, delta, !_plain.Visible);
        _plain.Visible = plain;
        Body = default;
        if (_model == null || eyes == null)
        {
            UpdateSign(eyes);
            return;
        }
        // Whoever looks through the player's eyes sees the body without its head.
        eyes.CullMask |= AvatarModel.OwnEyesLayer;
        var at = eyes.GlobalTransform;
        Body = Trackers.Read(Origin, _model, AvatarSettings.EyeHeight);
        _model.Follow(new AvatarMotion
        {
            Eyes = at, Floor = _player?.GlobalPosition.Y ?? 0, EyeHeight = AvatarSettings.EyeHeight, Left = Hand(0), Right = Hand(1), Body = Body,
        }, delta, !_model.Visible || at.Origin.DistanceTo(_eyesAt) > JumpDistance);
        _eyesAt = at.Origin;
        _model.Visible = true;
        UpdateSign(eyes);
    }

    private void UpdateSign(Camera3D eyes)
    {
        if (_sign == null || !IsInstanceValid(_sign) || (!_sign.Running && !_sign.Showing))
            return;
        Vector3 at;
        if (_model != null && IsInstanceValid(_model))
            at = _model.HeadPosition + Vector3.Up * (_model.AboveEyes + 0.35f);
        else if (eyes != null)
            at = eyes.GlobalPosition + Vector3.Up * 0.35f;
        else
            return;
        _sign.GlobalPosition = at;
    }

    private void StepDisposals()
    {
        if (_disposals.Count == 0)
            return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        for (int i = _disposals.Count - 1; i >= 0; i--)
        {
            double budget = Math.Max(0.5, LoadingQueue.BudgetMilliseconds - clock.Elapsed.TotalMilliseconds);
            if (_disposals[i].Step(budget))
                _disposals.RemoveAt(i);
            if (i > 0 && clock.Elapsed.TotalMilliseconds >= LoadingQueue.BudgetMilliseconds)
                break;
        }
    }

    private Transform3D Origin => _origin?.GlobalTransform ?? Transform3D.Identity;

    /// <summary>The player stands upright and looks ahead now. False when no tracker is seen.</summary>
    public bool CalibrateTrackers()
    {
        var eyes = _player?.Camera ?? GetViewport().GetCamera3D();
        return eyes != null && Trackers.Calibrate(Origin, eyes.GlobalTransform, _player?.GlobalPosition.Y ?? 0);
    }

    private HandMotion Hand(int side) => _hands[side] is { Ball: { } ball } hand && hand.Controller.GetIsActive()
        ? new HandMotion { Tracked = true, Palm = ball.GlobalTransform, Trigger = hand.Controller.GetFloat("trigger"), Grip = hand.Controller.GetFloat("grip") }
        : default;
}
