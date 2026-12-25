using System;
using System.Linq;
using Godot;
using Xrcade.Avatars;
using Xrcade.Settings;

/// <summary>
/// The player's own body. A chosen avatar is seen by the player, without its head, and by game cameras. Without
/// one there is a built-in figure that only game cameras see, and only while one is in use. It follows the headset,
/// or the desktop camera without one.
/// </summary>
public partial class PlayerAvatar : Node3D
{

    private const float JumpDistance = 1f;

    private AvatarBody _plain;
    private AvatarModel _model;
    private string _wanted = "";
    private bool _loading;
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
    private async void Wear()
    {
        string hash = AvatarSettings.Selected;
        string path = hash.Length > 0 ? AvatarStore.PathOf(hash) : null;
        if (path == null)
            hash = "";
        if (hash == _wanted)
            return;
        _wanted = hash;
        AvatarModel model = null;
        if (path != null)
        {
            _loading = true;
            Changed?.Invoke();
            model = await AvatarLoader.Load(path, AvatarView.Own);
        }
        if (!IsInstanceValid(this) || !IsInsideTree() || hash != _wanted)
        {
            model?.Free();
            return;
        }
        _model?.QueueFree();
        _model = model;
        if (model != null)
        {
            model.Visible = false;
            model.ShowsOwnBody = AvatarSettings.OwnBody.Value;
            AddChild(model);
            AvatarStore.Log($"wearing {AvatarStore.Find(hash)?.Name}");
        }
        _loading = false;
        Changed?.Invoke();
    }

    public override void _Process(double delta)
    {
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
            return;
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
