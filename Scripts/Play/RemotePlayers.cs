using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Xrcade.Api;
using Xrcade.GameState;

namespace Xrcade.Play;

/// <summary>
/// Shows the other players and tells them where this one is. Places are relative to the nearest cabinet,
/// so players stand at the same machine even when their rooms differ.
/// </summary>
public partial class RemotePlayers : Node3D
{
    [Export] public XROrigin3D Origin;

    private const double SecondsPerPose = 1 / 30.0, SecondsPerPoseWhilePlaying = 1 / 15.0;

    private readonly Dictionary<int, RemotePlayer> _shown = new();
    private readonly List<(Node3D Ball, bool Left)> _hands = new();
    private XRPlayerBody _body;
    private PlayerAvatar _avatar;
    private PlayRoom _room;
    private double _sinceSent;
    private uint _number;

    /// <summary>Somebody plays a song: everything that is not the game takes less of the network.</summary>
    internal static bool SomebodyPlays => GameStates.Instance is { } states
        && states.GetCabinetIds().Any(id => states.GetPhase(id) == GamePhase.Playing);

    public override void _Ready()
    {
        _room = PlayRoom.Instance;
        if (_room == null)
        {
            SetProcess(false);
            return;
        }
        // After the player's movement and the hands of this frame.
        ProcessPriority = 30;
        foreach (var hand in Origin?.GetChildren().OfType<XRController3D>() ?? Enumerable.Empty<XRController3D>())
        {
            if (hand.GetChildren().OfType<MeshInstance3D>().FirstOrDefault() is { } ball)
                _hands.Add((ball, hand.Tracker == "left_hand"));
        }
        _avatar = Settings.NodeFinder.FindFirst<PlayerAvatar>(GetParent());
        _body = Origin?.GetChildren().OfType<XRPlayerBody>().FirstOrDefault();
        Origin?.GetChildren().OfType<XRCamera3D>().FirstOrDefault()?.AddChild(new MicrophoneIcon { Name = "MicrophoneIcon", Visible = false });
        _room.PlayerLeft += OnLeft;
        _room.Received += OnReceived;
    }

    public override void _ExitTree()
    {
        if (_room == null)
            return;
        _room.PlayerLeft -= OnLeft;
        _room.Received -= OnReceived;
    }

    public RemotePlayer Find(int id) => _shown.GetValueOrDefault(id);

    private void OnLeft(Player player)
    {
        if (_shown.Remove(player.Id, out var shown))
            shown.QueueFree();
    }

    private void OnReceived(Player player, Topic topic, BinaryReader from)
    {
        if (topic is not (Topic.Pose or Topic.Voice))
            return;
        if (!_shown.TryGetValue(player.Id, out var shown))
        {
            _shown[player.Id] = shown = new RemotePlayer(player);
            AddChild(shown);
        }
        if (topic == Topic.Voice)
        {
            if (!player.Muted)
                shown.Voice.Take(from);
        }
        else
            shown.Take(from);
    }

    public override void _Process(double delta)
    {
        _sinceSent += delta;
        if (!_room.IsShared || _sinceSent < (SomebodyPlays ? SecondsPerPoseWhilePlaying : SecondsPerPose)
            || GetViewport().GetCamera3D() is not { } eyes)
            return;
        _sinceSent = 0;
        string cabinet = "";
        float nearest = float.MaxValue;
        foreach (string id in XRCadeApi.Instance?.GetCabinetIds() ?? Array.Empty<string>())
        {
            if (XRCadeApi.Instance.GetCabinet(id) is Node3D node && node.GlobalPosition.DistanceSquaredTo(eyes.GlobalPosition) is var distance && distance < nearest)
                (cabinet, nearest) = (id, distance);
        }
        Transform3D place = RemotePlayer.PlaceOf(cabinet).AffineInverse();
        _number++;
        _room.Send(Topic.Pose, 0, false, w =>
        {
            w.Write(_number);
            w.Write(cabinet);
            RemotePlayer.WritePart(w, place * eyes.GlobalTransform, 1);
            w.Write((byte)_hands.Count);
            foreach (var (ball, left) in _hands)
            {
                w.Write(left);
                bool tracked = ball.GetParent<XRController3D>().GetIsActive();
                RemotePlayer.WritePart(w, place * ball.GlobalTransform, tracked ? ((SphereMesh)((MeshInstance3D)ball).Mesh).Radius * ball.GlobalTransform.Basis.Scale.X : 0);
            }
            // For avatars. Older versions stop reading before this.
            w.Write((place * (eyes.GlobalPosition with { Y = _body?.GlobalPosition.Y ?? 0 })).Y);
            foreach (var (ball, _) in _hands)
            {
                var controller = ball.GetParent<XRController3D>();
                w.Write((byte)(255 * Math.Clamp(controller.GetFloat("trigger"), 0, 1)));
                w.Write((byte)(255 * Math.Clamp(controller.GetFloat("grip"), 0, 1)));
            }
            var body = _avatar?.Body ?? default;
            w.Write(body.Held);
            for (var part = Avatars.BodyPart.Hips; (int)part < Avatars.BodyMotion.Parts; part++)
            {
                if (body.Has(part))
                    RemotePlayer.WritePart(w, place * body[part], 1);
            }
        });
    }
}
