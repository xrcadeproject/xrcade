using System;
using System.Collections.Generic;
using System.IO;
using Godot;
using Xrcade.Api;
using Xrcade.Avatars;
using Xrcade.Loading;

namespace Xrcade.Play;

/// <summary>Another player in the room: body, hands, name and voice.</summary>
public partial class RemotePlayer : Node3D
{
    /// <summary>Movement is shown this much later, so that it stays smooth when packets come unevenly.</summary>
    private const double DelaySeconds = 0.1;
    private const float VoiceReserveSeconds = 0.06f, NameHeight = 0.24f, IconAboveName = 0.045f, SpeakingLevel = 0.01f, JumpDistance = 1f;
    private const float NameAboveModel = 0.12f, MouthPerLevel = 5f;
    private static readonly Color[] Accents =
    {
        new(0.13f, 0.62f, 0.58f), new(0.86f, 0.28f, 0.35f), new(0.93f, 0.74f, 0.2f), new(0.36f, 0.66f, 0.27f),
        new(0.25f, 0.55f, 0.85f), new(0.85f, 0.45f, 0.65f), new(0.6f, 0.6f, 0.62f),
    };

    private sealed record Moment(double At, string Cabinet, Transform3D Eyes, Transform3D[] Hands, float[] Sizes)
    {
        /// <summary>Height of the floor in the same place as the eyes.</summary>
        public float Floor { get; init; }
        /// <summary>How far trigger and grip of each hand are pressed.</summary>
        public Vector2[] Pressed { get; init; } = new Vector2[2];
        public BodyMotion Body { get; init; }
    }

    private readonly List<Moment> _moments = new();
    private readonly MeshInstance3D[] _hands = new MeshInstance3D[2];
    private readonly Player _player;
    private AvatarBody _body;
    private AvatarLook _plain;
    private StandardMaterial3D _handMaterial;
    private AvatarModel _model;
    private string _modelHash = "";
    private LoadingSign _sign;
    private readonly List<NodeDisposal> _disposals = new();
    private Label3D _name, _state;
    private AudioStreamPlayer3D _speaker;
    private double _time, _voiceUntil;
    private uint _number;
    private Vector3 _eyesAt;

    public VoiceDecoder Voice { get; private set; }
    public Player Player => _player;
    public Vector3 EyesPosition => _eyesAt;
    /// <summary>The player's own avatar, null while the plain body is shown.</summary>
    public AvatarModel Model => _model;
    /// <summary>Pieces of voice heard so far, and how loud the last one was.</summary>
    public long VoiceFrames => Voice.Frames;
    public float VoiceLevel => Voice.Level;

    public RemotePlayer() { }
    public RemotePlayer(Player player) { _player = player; Name = "Player" + player.Id; }

    /// <summary>Where a cabinet stands in this room. Without it, or for "", the world.</summary>
    public static Transform3D PlaceOf(string cabinet) =>
        cabinet.Length > 0 && XRCadeApi.Instance?.GetCabinet(cabinet) is Node3D node && IsInstanceValid(node)
            ? node.GlobalTransform.Orthonormalized() : Transform3D.Identity;

    /// <summary>The same for a player whose own cabinet stands in this room beside the own one.</summary>
    private Transform3D OwnPlaceOf(string cabinet) => GameViews.Instance?.PlaceOf(_player.Id, cabinet) ?? PlaceOf(cabinet);

    public static void WritePart(BinaryWriter to, Transform3D part, float size)
    {
        to.Write(part.Origin.X);
        to.Write(part.Origin.Y);
        to.Write(part.Origin.Z);
        var turn = part.Basis.Orthonormalized().GetRotationQuaternion();
        foreach (float value in stackalloc[] { turn.X, turn.Y, turn.Z, turn.W })
            to.Write((short)Mathf.RoundToInt(value * short.MaxValue));
        to.Write((Half)size);
    }

    private static Transform3D ReadPart(BinaryReader from, out float size)
    {
        var origin = new Vector3(from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
        var turn = new Quaternion(from.ReadInt16(), from.ReadInt16(), from.ReadInt16(), from.ReadInt16());
        size = (float)from.ReadHalf();
        if (!origin.IsFinite() || !float.IsFinite(size) || turn.LengthSquared() < 1)
            throw new IOException("not a place");
        return new Transform3D(new Basis(turn.Normalized()), origin);
    }

    public override void _Ready()
    {
        TopLevel = true;
        Visible = false;
        var accent = Accents[(_player.Id & 0x7FFFFFFF) % Accents.Length];
        _plain = AvatarLook.Plain(accent);
        AddChild(_body = new AvatarBody(_player.Look ?? _plain, 1, shadow: true));
        var mesh = new SphereMesh { Radius = 1, Height = 2, RadialSegments = 24, Rings = 12 };
        _handMaterial = new StandardMaterial3D { AlbedoColor = _body.Look.Hands, Roughness = 0.5f };
        for (int i = 0; i < _hands.Length; i++)
            AddChild(_hands[i] = new MeshInstance3D { Mesh = mesh, MaterialOverride = _handMaterial, TopLevel = true, Visible = false });
        AddChild(_name = new Label3D
        {
            TopLevel = true, Billboard = BaseMaterial3D.BillboardModeEnum.FixedY, PixelSize = 0.0011f, FontSize = 56, OutlineSize = 14,
        });
        // Beside the name: whether the player can be heard.
        AddChild(_state = new Label3D
        {
            TopLevel = true, Billboard = BaseMaterial3D.BillboardModeEnum.FixedY, PixelSize = 0.0011f, FontSize = 56, OutlineSize = 14, Font = UI.VrTheme.IconFont,
            VerticalAlignment = VerticalAlignment.Bottom,
        });
        AddChild(_speaker = new AudioStreamPlayer3D { TopLevel = true, UnitSize = 2.5f, MaxDistance = VoiceChat.Range.Value, AttenuationFilterCutoffHz = 20500 });
        AddChild(_sign = new LoadingSign { Name = "AvatarSign", TopLevel = true, Width = 0.2f });
        Voice = new VoiceDecoder(new SoundOut(_speaker, VoiceReserveSeconds));
        if (AvatarShare.Instance is { } share)
        {
            share.Changed += OnAvatar;
            OnAvatar(_player.Id);
        }
    }

    public override void _ExitTree()
    {
        if (_player != null)
            LoadingQueue.CancelGroup(AvatarGroup);
        if (AvatarShare.Instance is { } share)
            share.Changed -= OnAvatar;
    }

    /// <summary>The player wears another avatar, or its file has arrived. The old body stays until the new one is ready.</summary>
    private void OnAvatar(int id)
    {
        if (id != _player.Id)
            return;
        string hash = AvatarShare.Instance?.ReadyFor(id) ?? "";
        if (hash == _modelHash)
            return;
        _modelHash = hash;
        string group = AvatarGroup;
        LoadingQueue.CancelGroup(group);
        string path = hash.Length > 0 ? AvatarStore.PathOf(hash) : null;
        if (path == null)
        {
            _sign?.HideNow();
            ReplaceModel(null);
            return;
        }
        AvatarLoadJob.Start(group, path, AvatarView.Other, this, _sign,
            model => OnRemoteAvatarReady(hash, model));
    }

    private string AvatarGroup => $"remote-avatar-{_player?.Id ?? -1}";

    private void OnRemoteAvatarReady(string hash, AvatarModel model)
    {
        if (!IsInstanceValid(this) || !IsInsideTree() || hash != _modelHash)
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
        ReplaceModel(model);
    }

    private void ReplaceModel(AvatarModel model)
    {
        AvatarModel old = _model;
        _model = model;
        if (old != null && IsInstanceValid(old))
        {
            _disposals.Add(new NodeDisposal(old));
        }
        _body.Visible = model == null;
    }

    public void Take(BinaryReader from)
    {
        uint number = from.ReadUInt32();
        string cabinet = from.ReadString();
        var eyes = ReadPart(from, out _);
        var hands = new Transform3D[_hands.Length];
        var sizes = new float[_hands.Length];
        var sides = new List<int>();
        for (int i = Math.Min((int)from.ReadByte(), _hands.Length); i > 0; i--)
        {
            int side = from.ReadBoolean() ? 0 : 1;
            hands[side] = ReadPart(from, out sizes[side]);
            sides.Add(side);
        }
        if (_number != 0 && (int)(number - _number) <= 0)
            return;
        _number = number;
        _moments.Add(ReadMore(from, new Moment(_time, cabinet, eyes, hands, sizes), sides));
    }

    private static Moment ReadMore(BinaryReader from, Moment moment, List<int> sides)
    {
        if (from.BaseStream.Position >= from.BaseStream.Length)
            return moment;
        float floor = from.ReadSingle();
        var pressed = new Vector2[2];
        foreach (int side in sides)
            pressed[side] = new Vector2(from.ReadByte(), from.ReadByte()) / 255;
        var body = new BodyMotion();
        int held = from.BaseStream.Position < from.BaseStream.Length ? from.ReadByte() : 0;
        for (int i = 0; i < BodyMotion.Parts; i++)
        {
            if ((held & (1 << i)) != 0)
                body.Set((BodyPart)i, ReadPart(from, out _));
        }
        // A floor above the head or far below is no floor.
        return float.IsFinite(floor) && floor < moment.Eyes.Origin.Y && floor > moment.Eyes.Origin.Y - 10 ? moment with { Floor = floor, Pressed = pressed, Body = body } : moment;
    }

    public override void _Process(double delta)
    {
        StepDisposals();
        _time += delta;
        _speaker.VolumeDb = Mathf.LinearToDb(VoiceChat.Volume.Value * _player.Volume);
        _speaker.MaxDistance = VoiceChat.Range.Value;
        var look = _player.Look ?? _plain;
        if (look != _body.Look)
        {
            _body.Look = look;
            _handMaterial.AlbedoColor = look.Hands;
        }
        if (_moments.Count == 0)
        {
            UpdateSign();
            return;
        }
        double shown = _time - DelaySeconds;
        while (_moments.Count > 1 && _moments[1].At <= shown)
            _moments.RemoveAt(0);
        var a = _moments[0];
        var b = _moments.Count > 1 ? _moments[1] : a;
        Transform3D placeA = OwnPlaceOf(a.Cabinet), placeB = a.Cabinet == b.Cabinet ? placeA : OwnPlaceOf(b.Cabinet);
        float t = b.At > a.At ? (float)Math.Clamp((shown - a.At) / (b.At - a.At), 0, 1) : 0;

        var eyes = Between(a.Eyes, b.Eyes);
        bool jump = !Visible || eyes.Origin.DistanceTo(_eyesAt) > JumpDistance;
        if (_model == null)
            _body.Follow(eyes, delta, jump);
        _eyesAt = eyes.Origin;
        var palms = new Transform3D[_hands.Length];
        for (int i = 0; i < _hands.Length; i++)
        {
            float size = Math.Min(b.Sizes[i], 0.1f);
            _hands[i].Visible = size > 0.001f && _model == null;
            if (size > 0.001f)
                palms[i] = a.Sizes[i] > 0.001f ? Between(a.Hands[i], b.Hands[i]) : placeB * b.Hands[i];
            if (_hands[i].Visible)
                _hands[i].GlobalTransform = palms[i].ScaledLocal(Vector3.One * size);
        }
        if (_model != null)
        {
            _model.Follow(new AvatarMotion
            {
                Eyes = eyes, Floor = Mathf.Lerp((placeA * (a.Eyes.Origin with { Y = a.Floor })).Y, (placeB * (b.Eyes.Origin with { Y = b.Floor })).Y, t),
                EyeHeight = AvatarShare.Instance?.EyeHeightOf(_player.Id) ?? 0,
                Left = Hand(0), Right = Hand(1), Body = Body(), MouthOpen = _time < _voiceUntil ? Voice.Level * MouthPerLevel : 0,
            }, delta, jump || !_model.Visible);
            _model.Visible = true;
        }
        if (Voice.Level > SpeakingLevel)
            _voiceUntil = _time + 0.25;
        bool speaks = _time < _voiceUntil;
        _name.Text = _player.Name;
        _name.Modulate = speaks ? new Color(0.45f, 1, 0.55f) : Colors.White;
        _name.GlobalPosition = _model != null ? _model.HeadPosition + Vector3.Up * (_model.AboveEyes + NameAboveModel) : _body.HeadPosition + Vector3.Up * NameHeight;
        _state.Text = _player.Muted || !_player.HasMicrophone ? UI.Icons.MicrophoneOff : speaks ? UI.Icons.Microphone : "";
        _state.Modulate = _name.Modulate;
        _state.GlobalPosition = _name.GlobalPosition + Vector3.Up * IconAboveName;
        _speaker.GlobalPosition = eyes.Origin;
        Visible = true;
        UpdateSign();

        BodyMotion Body()
        {
            var body = new BodyMotion();
            for (var part = BodyPart.Hips; (int)part < BodyMotion.Parts; part++)
            {
                if (b.Body.Has(part))
                    body.Set(part, a.Body.Has(part) ? Between(a.Body[part], b.Body[part]) : placeB * b.Body[part]);
            }
            return body;
        }
        HandMotion Hand(int side) => new() { Tracked = b.Sizes[side] > 0.001f, Palm = palms[side], Trigger = b.Pressed[side].X, Grip = b.Pressed[side].Y };
        Transform3D Between(Transform3D from, Transform3D to) => (placeA * from).InterpolateWith(placeB * to, t);
    }

    private void UpdateSign()
    {
        if (_sign == null || !IsInstanceValid(_sign) || (!_sign.Running && !_sign.Showing))
            return;
        Vector3 at;
        if (_model != null && IsInstanceValid(_model))
            at = _model.HeadPosition + Vector3.Up * (_model.AboveEyes + 0.35f);
        else if (_name != null && _name.Visible && _name.GlobalPosition != Vector3.Zero)
            at = _name.GlobalPosition + Vector3.Up * 0.25f;
        else
            at = _eyesAt + Vector3.Up * 0.35f;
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
}
