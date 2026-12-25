using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Cards;
using Xrcade.GameState;
using Xrcade.Play;

namespace Xrcade.Api;

/// <summary>A button of a cabinet that players on other PCs can press as well.</summary>
internal interface ISharedButton
{
    /// <summary>A hand is on the button.</summary>
    bool IsTouched { get; }
    /// <summary>The game runs on another PC: nothing is pressed on this one.</summary>
    bool GameIsElsewhere { get; set; }
    /// <summary>Another player presses the button, on their PC.</summary>
    bool HeldByOther { get; set; }
}

/// <summary>
/// Lets players on several PCs stand at this cabinet while one of them runs the game. The PC with the
/// game sends picture, sound, lights and phase and presses what the others press. The others show it and send
/// their touches. Which PC that is follows from where the game runs, nobody has to choose.
/// The buttons (<see cref="PressArea"/>, Area3DToKeyPress), the card reader and the phase are taken care of. The cabinet's
/// scripts bring its picture, touch cells and lights, see docs/api.md.
/// </summary>
[GlobalClass]
public partial class SharedGame : Node, ISharedGame
{
    /// <summary>The game of another PC shows here from now on. The picture has texture, get_frame_size() and the
    /// signals frame_received and frame_size_changed, like a ProcessCapture.</summary>
    [Signal] public delegate void visit_startedEventHandler(Node picture);
    /// <summary>It does no longer.</summary>
    [Signal] public delegate void visit_endedEventHandler();
    /// <summary>Lights of the game on the other PC, as its <see cref="LightsSource"/> made them.</summary>
    [Signal] public delegate void lights_receivedEventHandler(byte[] lights);
    /// <summary>What the other players touch together, one bit per cell. Sent when it changes.</summary>
    [Signal] public delegate void touches_receivedEventHandler(long player1, long player2);

    /// <summary>The cabinet's ProcessCapture.</summary>
    [Export] public Node Capture { get; set; }
    /// <summary>Optional: finds the play field, which gets the best picture.</summary>
    [Export] public GameCircleFit CircleFit { get; set; }
    /// <summary>The picture shows two players next to each other.</summary>
    [Export] public bool TwoPlayers { get; set; }

    /// <summary>Returns the lights the cabinet shows now, in any form of at most <see cref="MostLights"/> bytes. Asked every frame while others watch, sent when it changes.</summary>
    public Callable LightsSource { get; set; }

    public const int MostLights = 1024;

    private static readonly double[] Megabits = { 100, 200, 400 };

    /// <summary>The picture source of a game on another PC is given up after this long without a frame.</summary>
    private const double SilentSeconds = 4;
    private const double LightSeconds = 1 / 60.0, FullLightSeconds = 1, PlanSeconds = 0.25, WatchSeconds = 1;

    private readonly List<ISharedButton> _buttons = new();
    private string _cabinet = "";
    private PlayRoom _room;
    private GameStateSource _state;
    private GameSoundShare _sound;

    /// <summary>The game's sound on its way to or from another PC.</summary>
    public GameSoundShare Sound => _sound;

    // ---- this PC runs the game
    private sealed class Guest
    {
        public long Token;
        public int Sides;
        /// <summary>It shows this game. A player who runs an own one does not.</summary>
        public bool Watches;
        public readonly InputReceiver Input = new();
    }
    private readonly Dictionary<int, Guest> _guests = new();
    private readonly BandwidthControl _control = new();
    private readonly PicturePart?[] _parts = new PicturePart?[PicturePlan.Parts];
    private RefCounted _sender;
    private InternetPicture _internet;
    private bool _hosting;
    private int _port;
    private double _sincePlan, _sinceWatch, _sinceLights, _sinceFullLights;
    private byte[] _sentLights = Array.Empty<byte>();
    private bool _playedByOthers;
    private ulong _othersP1, _othersP2;
    private double _ownSilent = 1000;

    // ---- another PC runs it
    private sealed record Offered(int Port, long Token)
    {
        /// <summary>The phase may arrive before the picture is opened.</summary>
        public (GamePhase Phase, string Detail) State;
    }
    private readonly Dictionary<int, Offered> _offers = new();
    private readonly InputSender _input = new();
    private RemotePicture _picture;
    private Player _host;
    private int _side = 1;
    private ulong _touchP1, _touchP2;

    /// <summary>The player whose PC runs the game that shows here, null when it is this PC or none.</summary>
    public Player Host => _host;
    /// <summary>Name of that player, "" for none.</summary>
    public string HostName => _host?.Name ?? "";
    /// <summary>Players that show this PC's game.</summary>
    public int GuestCount => _guests.Values.Count(g => g.Watches);
    /// <summary>A game's picture arrives on this PC.</summary>
    public bool HasGame => _ownSilent < 2;
    public Godot.Collections.Dictionary PictureStats => _picture?.Stats ?? _internet?.Stats ?? _sender?.Call("get_stats").AsGodotDictionary() ?? new();
    public double BandwidthScale => _internet?.Scale ?? _control.Scale;

    /// <summary>What the player at this PC touches, one bit per cell for each side of the cabinet.</summary>
    public void SetTouches(long player1, long player2) => (_touchP1, _touchP2) = ((ulong)player1, (ulong)player2);

    public override void _Ready()
    {
        // After the cabinet's own nodes have taken the touches of this frame.
        ProcessPriority = 50;
        _room = PlayRoom.Instance;
        var root = CabinetContext.RootOf(this);
        _cabinet = CabinetContext.IdOf(this);
        if (_room == null || root == null || Capture == null || !Capture.HasSignal("frame_received"))
        {
            _room = null;
            SetProcess(false);
            return;
        }
        // The same scene everywhere, so the same order everywhere.
        _buttons.AddRange(root.FindChildren("*", nameof(Area3D), true, true).OfType<ISharedButton>());
        _state = root.GetChildren().OfType<GameStateSource>().FirstOrDefault();
        Capture.Connect("frame_received", Callable.From(OnOwnFrame));
        if (_state != null)
        {
            _state.phase_changed += OnPhase;
            _state.detail_changed += OnDetail;
        }
        AddChild(_sound = new GameSoundShare(_cabinet) { Name = "Sound" });
        _room.Received += OnReceived;
        _room.PlayerJoined += OnJoined;
        _room.PlayerLeft += OnLeft;
    }
    public override void _ExitTree()
    {
        if (_room == null)
            return;
        _room.Received -= OnReceived;
        _room.PlayerJoined -= OnJoined;
        _room.PlayerLeft -= OnLeft;
        StopHosting();
    }

    public override void _Process(double delta)
    {
        _ownSilent += delta;
        if (HasGame)
        {
            if (_host != null)
                Leave();
            if (!_hosting && _room.IsShared)
                StartHosting();
        }
        else if (_hosting && _ownSilent > SilentSeconds)
        {
            StopHosting();
        }
        // A room on this network and one for friends send the picture in different ways.
        if (_hosting && _room.IsLocal != (_internet == null))
            StopHosting();
        if (_hosting)
            UpdateHosting(delta);
        else
            UpdateVisit(delta);
    }

    private void OnReceived(Player player, Topic topic, BinaryReader from)
    {
        if (topic is not (Topic.Offer or Topic.Phase or Topic.Lights or Topic.Input or Topic.GameSound or Topic.Picture or Topic.PictureSeen or Topic.Watch) || from.ReadString() != _cabinet)
            return;
        switch (topic)
        {
            case Topic.Offer:
                TakeOffer(player, from.ReadBoolean(), from.ReadUInt16(), from.ReadInt64());
                break;
            case Topic.Phase when _offers.TryGetValue(player.Id, out var offer):
                offer.State = ((GamePhase)from.ReadByte(), from.ReadString());
                if (player == _host)
                    ShowPhase(offer);
                break;
            case Topic.Picture when player == _host:
                _picture.Take(from);
                break;
            case Topic.Watch when _guests.TryGetValue(player.Id, out var watcher):
                watcher.Watches = from.ReadBoolean();
                if (watcher.Watches)
                    _internet?.Add(player.Id);
                else
                    _internet?.Remove(player.Id);
                _sentLights = Array.Empty<byte>();
                break;
            case Topic.PictureSeen:
                _internet?.Read(player.Id, from);
                break;
            case Topic.GameSound when player == _host:
                _sound.Play(from);
                break;
            case Topic.Lights when player == _host:
                TakeLights(from);
                break;
            case Topic.Input when _guests.TryGetValue(player.Id, out var guest):
                guest.Sides = from.ReadByte();
                guest.Input.Read(from);
                break;
        }
    }

    // ---- hosting ----------------------------------------------------------------

    private void StartHosting()
    {
        if (_room.IsLocal)
        {
            _sender = ClassDB.Instantiate("StreamSender").As<RefCounted>();
            string wrong = _sender?.Call("open", 0).AsString() ?? "the stream module is missing";
            if (wrong.Length > 0)
            {
                _sender = null;
                GiveUp(wrong);
                return;
            }
            _port = _sender.Call("get_port").AsInt32();
            Array.Clear(_parts);
        }
        else
        {
            _internet = new InternetPicture((player, write) => _room.Send(Topic.Picture, player, false, w =>
            {
                w.Write(_cabinet);
                write(w);
            }));
            _port = 0;
        }
        _hosting = true;
        foreach (var player in _room.Players)
            Invite(player);
        PlayRoom.Log("this PC runs the game, others can play along");
    }

    private void GiveUp(string wrong)
    {
        PlayRoom.Log($"the picture cannot be shared: {wrong}", true);
        SetProcess(false);
    }

    private void Invite(Player player)
    {
        var guest = _guests[player.Id] = new Guest { Token = Random.Shared.NextInt64() };
        _sender?.Call("allow", guest.Token);
        SendOffer(player.Id, true, _port, guest.Token);
        SendPhase(player.Id);
        _sentLights = Array.Empty<byte>();
    }

    private void SendOffer(int to, bool running, int port, long token) => _room.Send(Topic.Offer, to, true, w =>
    {
        w.Write(_cabinet);
        w.Write(running);
        w.Write((ushort)port);
        w.Write(token);
    });

    private void StopHosting()
    {
        if (!_hosting)
            return;
        _hosting = false;
        SendOffer(0, false, 0, 0);
        _sound.Record(0);
        _sender?.Call("close");
        _sender = null;
        _internet?.Close();
        _internet = null;
        _guests.Clear();
        PressForOthers();
    }

    private void OnJoined(Player player)
    {
        if (_hosting && _room.IsLocal == (_internet == null))
            Invite(player);
    }

    private void OnLeft(Player player)
    {
        _offers.Remove(player.Id);
        if (player == _host)
            Leave();
        if (_guests.Remove(player.Id, out var guest))
        {
            _sender?.Call("disallow", guest.Token);
            _internet?.Remove(player.Id);
        }
    }

    private void OnOwnFrame()
    {
        _ownSilent = 0;
        if (GuestCount == 0)
            return;
        _sender?.Call("push", Capture.Get("texture"), InternetPicture.FrameOf(Capture));
        if (_internet == null)
            return;
        string wrong = _internet.PushFrom(Capture, PlayRoom.InternetQuality);
        if (wrong.Length > 0)
        {
            StopHosting();
            GiveUp(wrong);
        }
    }

    private void UpdateHosting(double delta)
    {
        foreach (var guest in _guests.Values)
            guest.Input.Next(delta);
        PressForOthers();
        _sound.Record(GuestCount == 0 ? 0 : Capture.Get("pid").AsInt32());
        if (GuestCount == 0)
            return;
        _internet?.Update(delta);
        if (_sender != null && (_sinceWatch += delta) >= WatchSeconds)
        {
            using var stats = _sender.Call("get_stats").AsGodotDictionary();
            _control.Update(stats["received"].AsInt64(), stats["lost"].AsInt64(), _sinceWatch);
            _sinceWatch = 0;
        }
        if (_sender != null && (_sincePlan += delta) >= PlanSeconds)
        {
            _sincePlan = 0;
            PlanPicture();
        }
        SendLights(delta);
    }

    private void PressForOthers()
    {
        CabinetInput all = default;
        foreach (var guest in _guests.Values)
        {
            var now = guest.Input.Now;
            all = new CabinetInput(all.TouchP1 | now.TouchP1, all.TouchP2 | now.TouchP2, all.Buttons | now.Buttons);
        }
        if (all == default && !_playedByOthers)
            return;
        _playedByOthers = all != default;
        if (all.TouchP1 != _othersP1 || all.TouchP2 != _othersP2)
        {
            (_othersP1, _othersP2) = (all.TouchP1, all.TouchP2);
            EmitSignal(SignalName.touches_received, (long)_othersP1, (long)_othersP2);
        }
        for (int i = 0; i < _buttons.Count; i++)
        {
            bool held = (all.Buttons >> i & 1) != 0;
            if (_buttons[i].HeldByOther != held)
                _buttons[i].HeldByOther = held;
        }
    }

    private void PlanPicture()
    {
        Vector2 size = Capture.Call("get_frame_size").AsVector2();
        var fit = CircleFit;
        double top = 0.4375; // of a picture with the usual shape, until the circle is found
        if (fit?.Found is { } circle)
            top = Math.Max(0, (circle.Y - circle.Radius * 1.01) / fit.RegionAspect);
        int sides = _guests.Values.Where(g => g.Watches).Aggregate(0, (all, guest) => all | guest.Sides);
        var plan = PicturePlan.For((int)size.X, (int)size.Y, TwoPlayers, top, _state?.Phase == GamePhase.Playing,
            sides, Megabits[PlayRoom.PictureBandwidth.Value] * _control.Scale);
        for (int i = 0; i < _parts.Length; i++)
        {
            if (_parts[i] == plan[i])
                continue;
            if (plan[i] is { } part)
                _sender.Call("set_region", i, new Rect2((float)part.X, (float)part.Y, (float)part.W, (float)part.H),
                    new Vector2I(part.Width, part.Height), part.Fps, part.Megabits, part.FullColour);
            else
                _sender.Call("remove_region", i);
            _parts[i] = plan[i];
        }
    }

    private void SendLights(double delta)
    {
        _sinceLights += delta;
        _sinceFullLights += delta;
        if (_sinceLights < LightSeconds)
            return;
        if (LightsSource.Target == null && LightsSource.Delegate == null)
            return;
        byte[] lights = LightsSource.Call().AsByteArray();
        if (lights.Length > MostLights)
        {
            XRCadeApi.Write(this, $"{Name}: {lights.Length} bytes of lights are too many, {MostLights} can be sent", true);
            LightsSource = default;
            return;
        }
        if (_sinceFullLights < FullLightSeconds && lights.AsSpan().SequenceEqual(_sentLights))
            return;
        (_sinceLights, _sinceFullLights) = (0, 0);
        _sentLights = lights;
        _room.Send(Topic.Lights, 0, false, w => { w.Write(_cabinet); w.Write(lights); });
    }

    private void OnPhase(GamePhase old, GamePhase now)
    {
        if (_hosting)
            SendPhase(0);
        _sincePlan = PlanSeconds;
    }

    private void OnDetail(Godot.Collections.Dictionary detail)
    {
        if (_hosting)
            SendPhase(0);
    }

    private void SendPhase(int to) => _room.Send(Topic.Phase, to, true, w =>
    {
        w.Write(_cabinet);
        w.Write((byte)(_state?.Phase ?? GamePhase.Unknown));
        w.Write(Json.Stringify(_state?.Detail ?? new()));
    });

    // ---- visiting -----------------------------------------------------------------

    private void TakeOffer(Player player, bool running, int port, long token)
    {
        if (!running)
        {
            _offers.Remove(player.Id);
            if (player == _host)
                Leave();
            return;
        }
        _offers[player.Id] = new Offered(port, token);
        if (player == _host)
            Leave();
    }

    private void UpdateVisit(double delta)
    {
        if (_host == null)
        {
            if (HasGame)
                return;
            foreach (var player in _room.Players)
            {
                if ((player.Address != null || !_room.IsLocal) && _offers.TryGetValue(player.Id, out var offer))
                {
                    Visit(player, offer);
                    break;
                }
            }
            return;
        }
        if (_picture.NewProblem() is { Length: > 0 } problem)
            PlayRoom.Log($"the picture of {_host.Name}'s game: {problem}", true);

        UpdateSide();
        ulong held = 0;
        for (int i = 0; i < _buttons.Count; i++)
            held |= _buttons[i].IsTouched ? 1ul << i : 0;
        var now = new CabinetInput(_touchP1, _touchP2, held);
        if (_input.Update(now, delta))
        {
            _room.Send(Topic.Input, _host.Id, false, w =>
            {
                w.Write(_cabinet);
                w.Write((byte)_side);
                _input.Write(w);
            });
        }
    }

    /// <summary>The side of the cabinet the player stands at gets the best picture: bit 0 player 1, bit 1 player 2.</summary>
    private void UpdateSide()
    {
        const float Middle = 0.1f;
        if (GetViewport().GetCamera3D() is not { } eyes || CabinetContext.RootOf(this) is not Node3D cabinet)
            return;
        float x = cabinet.ToLocal(eyes.GlobalPosition).X;
        _side = x < -Middle ? 1 : x > Middle ? 2 : _side;
    }

    private void Visit(Player host, Offered offer)
    {
        bool local = _room.IsLocal;
        var picture = new RemotePicture(local) { Name = "RemotePicture" };
        if (!local)
            picture.Report = report => _room.Send(Topic.PictureSeen, host.Id, false, w =>
            {
                w.Write(_cabinet);
                report(w);
            });
        AddChild(picture);
        string wrong = local ? picture.Open(host.Address.ToString(), offer.Port, offer.Token) : picture.OpenInternet();
        if (wrong.Length > 0)
        {
            PlayRoom.Log($"{host.Name}'s game cannot be shown: {wrong}", true);
            _offers.Remove(host.Id);
            picture.QueueFree();
            return;
        }
        (_host, _picture) = (host, picture);
        foreach (var button in _buttons)
            button.GameIsElsewhere = true;
        SetCardsElsewhere(true);
        EmitSignal(SignalName.visit_started, picture);
        SendWatch(true);
        ShowPhase(offer);
        PlayRoom.Log($"showing the game of {host.Name} {(local ? $"at {host.Address}:{offer.Port}" : "over the internet")}");
    }

    private void SendWatch(bool on) => _room.Send(Topic.Watch, _host.Id, true, w => { w.Write(_cabinet); w.Write(on); });

    private void Leave()
    {
        if (_host == null)
            return;
        SendWatch(false);
        PlayRoom.Log($"no longer showing the game of {_host.Name}");
        _host = null;
        EmitSignal(SignalName.visit_ended);
        _picture.QueueFree();
        _picture = null;
        foreach (var button in _buttons)
            button.GameIsElsewhere = false;
        SetCardsElsewhere(false);
        _state?.Report(GamePhase.NotRunning);
    }

    private void SetCardsElsewhere(bool elsewhere)
    {
        if (CabinetContext.RootOf(this) is { } root && Settings.NodeFinder.FindFirst<CardReader>(root) is { } reader)
            reader.GameIsElsewhere = elsewhere;
    }

    private void ShowPhase(Offered offer)
    {
        var (phase, text) = offer.State;
        if (!Enum.IsDefined(phase))
            return;
        var detail = Json.ParseString(text ?? "");
        _state?.Report(phase, detail.VariantType == Variant.Type.Dictionary ? detail.AsGodotDictionary() : null);
    }

    private void TakeLights(BinaryReader from)
    {
        byte[] lights = from.ReadBytes(MostLights);
        if (lights.Length > 0)
            EmitSignal(SignalName.lights_received, lights);
    }
}
