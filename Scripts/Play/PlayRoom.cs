using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using Godot;
using Xrcade.Avatars;
using Xrcade.Settings;

namespace Xrcade.Play;

/// <summary>What a message between two XRCades is about.</summary>
public enum Topic : byte
{
    /// <summary>Name of a player, whether the microphone is on, then the avatar if the player has chosen one.</summary>
    Hello = 1,
    /// <summary>Addresses of all players, from the one who opened the room.</summary>
    Addresses,
    /// <summary>Where the picture and sound of a cabinet's game can be received.</summary>
    Offer,
    /// <summary>Phase of a cabinet's game.</summary>
    Phase,
    /// <summary>Lights of a cabinet.</summary>
    Lights,
    /// <summary>Touch and buttons for a cabinet.</summary>
    Input,
    /// <summary>Head and hands.</summary>
    Pose,
    Voice,
    GameSound,
    /// <summary>A coded picture, for players on another network.</summary>
    Picture,
    /// <summary>The newest picture that arrived.</summary>
    PictureSeen,
    /// <summary>A player shows this PC's game, or stops doing so.</summary>
    Watch,
    /// <summary>For add-ons, see <see cref="PlayRoom.SendAddOn"/>.</summary>
    AddOn,
    /// <summary>This player's own game shows on a cabinet, see <see cref="GameViews"/>.</summary>
    View,
    ViewWatch,
    ViewPicture,
    ViewSeen,
    /// <summary>Which avatar a player wears.</summary>
    Avatar,
    /// <summary>A player wants the file of an avatar, and says how much of it has arrived.</summary>
    AvatarWanted,
    /// <summary>A piece of that file.</summary>
    AvatarPart,
    /// <summary>Movable cabinet places shared by the players of a room, see <see cref="SharedPlaces"/>.</summary>
    Anchors,
}

/// <summary>Another XRCade in the same room.</summary>
public sealed class Player
{
    public int Id { get; init; }
    public string Name { get; internal set; } = "";
    /// <summary>Null until known. Pictures are sent there directly.</summary>
    public IPAddress Address { get; internal set; }
    /// <summary>This player's voice stays silent here.</summary>
    public bool Muted { get; set; }
    /// <summary>How loud this player's voice is here, 1 as it comes.</summary>
    public float Volume { get; set; } = 1;
    /// <summary>The player's microphone is on.</summary>
    public bool HasMicrophone { get; internal set; }
    /// <summary>The avatar, null when the player has not chosen one.</summary>
    public AvatarLook Look { get; internal set; }
    /// <summary>The player has introduced itself.</summary>
    public bool Known { get; internal set; }
}

/// <summary>
/// Autoload "PlayRoom": the room this XRCade shares with others. On a local network it needs no setup:
/// the first XRCade opens a room, every other one finds it and joins. Over the internet, friends open and join
/// rooms by hand, see <see cref="InternetRooms"/>. Everything else is built on
/// <see cref="Send"/> and <see cref="Received"/>, and does not know which network is below.
/// </summary>
public partial class PlayRoom : Node, ISettingsPage
{
    /// <summary>Goes up when messages change. Different ones cannot play together.</summary>
    public const int Protocol = 5;

    public static PlayRoom Instance { get; private set; }

    public static readonly BoolSetting LocalOn = new()
    {
        Path = "play.local", Label = "Play together on this network", Default = true,
        Hint = "Joins other XRCades on the same network by itself, without a password.",
    };
    /// <summary>Introduces PCs that share a room code. Players can run their own, see server/rooms.</summary>
    private const string UsualService = "https://xrcade-rooms.x12.uk";
    public static readonly TextSetting ServiceAddress = new()
    {
        Path = "play.room_server", Label = "Room service", Placeholder = RoomAddress.Short(UsualService), MaxLength = 200,
        Problem = text => text.Length > 0 && RoomAddress.Read(text, out string problem) == null ? problem : "",
        Hint = "The website that makes room codes and keeps the list of open rooms. Leave it empty, or enter the address of your own.",
    };
    /// <summary>The room service for the next room.</summary>
    public static string RoomService => RoomAddress.Read(ServiceAddress.Value, out _) ?? UsualService;

    public static readonly TextSetting PlayerName = new()
    {
        Path = "play.name", Label = "Your name", Placeholder = "Player",
    };

    private enum PasswordKind { Random, Own, None }
    public static readonly ChoiceSetting PasswordOf = new()
    {
        Path = "play.room_password", Label = "Room password", Options = new[] { "Random", "My own", "None" }, Default = (int)PasswordKind.Random,
        Hint = "For rooms you open for friends. Random: six new digits for every room. You can change it while the room is open.",
    };
    public static readonly TextSetting OwnPassword = new()
    {
        Path = "play.my_password", Label = "My password", MaxLength = RoomPassword.Longest, Enabled = () => PasswordOf.Value == (int)PasswordKind.Own,
        Problem = text => text.Length == 0 ? "" : RoomPassword.ProblemOf(RoomPassword.Clean(text)),
    };

    public static readonly FloatSetting GameVolume = new()
    {
        Path = "play.game_volume", Label = "Game volume", Percent = true, Min = 0, Max = 2, Step = 0.1f, Default = 1, MinText = "Off",
        Hint = "Volume of a game that runs on another PC. Turn it off when that PC stands in the same room.",
    };
    public static readonly ChoiceSetting PictureBandwidth = new()
    {
        Path = "play.picture_bandwidth", Label = "Network speed for the picture",
        Options = new[] { "100 Mbit/s", "200 Mbit/s", "400 Mbit/s" }, Default = 1,
        Hint = "For a game that runs on this PC. Lower it when others play over Wi-Fi. It goes down by itself while the network is too slow.",
    };

    public static readonly ChoiceSetting InternetBandwidth = new()
    {
        Path = "play.internet_bandwidth", Label = "Internet speed for the picture",
        Options = new[] { "5 Mbit/s", "10 Mbit/s", "20 Mbit/s", "40 Mbit/s" }, Default = 1,
        Hint = "Upload for each friend who watches a game that runs on this PC. It goes down by itself while the connection is too slow.",
    };

    public static readonly ChoiceSetting InternetSize = new()
    {
        Path = "play.internet_size", Label = "Internet picture size", Options = new[] { "720", "1080", "1440", "1920" }, Default = 2,
        Hint = "Longest side in pixels. A smaller picture looks better when the bandwidth is low.",
    };
    public static readonly ChoiceSetting InternetFrames = new()
    {
        Path = "play.internet_frames", Label = "Internet frames per second", Options = new[] { "30", "60", "120" }, Default = 1,
    };

    /// <summary>For a game that others play along with over the internet.</summary>
    public static PictureQuality InternetQuality => new(int.Parse(InternetSize.Options[InternetSize.Value]),
        int.Parse(InternetFrames.Options[InternetFrames.Value]), double.Parse(InternetBandwidth.Options[InternetBandwidth.Value].Split(' ')[0]));

    /// <summary>The own voice.</summary>
    public VoiceChat Voice { get; private set; }

    public event Action<Player> PlayerJoined, PlayerLeft;
    /// <summary>A message arrived. Read it now, it is gone afterwards.</summary>
    public event Action<Player, Topic, BinaryReader> Received;
    /// <summary>A message of an add-on arrived: from whom, the add-on's name, the content.</summary>
    public event Action<Player, string, BinaryReader> AddOnReceived;

    private const int FirstPort = 47631, Ports = 10, MostPlayers = 8, Channels = 4;
    private const double SearchSeconds = 2.5, ConnectSeconds = 5, AvoidSeconds = 15;

    private enum State { Off, Searching, Connecting, Open, Joined }

    private readonly Dictionary<int, Player> _players = new();
    private readonly Dictionary<Guid, double> _avoid = new();
    private readonly MemoryStream _buffer = new();
    private BinaryWriter _writer;
    private RoomFinder _finder;
    private SceneMultiplayer _link;
    private MultiplayerPeer _peer;
    private State _state;
    private double _time, _stateSince, _searchFor;
    private double _sayHelloAt = double.PositiveInfinity;
    private Guid _roomId;
    private FoundRoom _target;
    private string _problem = "", _notice = "";
    private bool _withFriends;

    private double _friendSeconds, _sinceListing;

    /// <summary>Rooms over the internet.</summary>
    public InternetRooms Internet { get; private set; }
    /// <summary>In a room for friends, or on the way into one.</summary>
    public bool IsWithFriends => _withFriends;
    /// <summary>The room for friends is different now.</summary>
    public event Action FriendsChanged;
    /// <summary>All players are on this network: pictures go to their addresses directly.</summary>
    public bool IsLocal => !_withFriends;

    /// <summary>Everybody else who has introduced itself.</summary>
    public IEnumerable<Player> Players => _players.Values.Where(p => p.Known);
    public bool IsShared => _players.Values.Any(p => p.Known);
    /// <summary>This XRCade opened the room.</summary>
    public bool IsOpener => _state == State.Open;
    /// <summary>This XRCade joined the room of another player.</summary>
    public bool IsGuest => _state == State.Joined;
    /// <summary>This player's number in the room, 0 outside one. The opener is 1.</summary>
    public int MyId => _link?.GetUniqueId() ?? 0;
    public string MyName => PlayerName.Value.Trim() is { Length: > 0 } name ? name[..Math.Min(name.Length, 24)] : "Player";

    public override void _EnterTree()
    {
        Instance = this;
        ProcessMode = ProcessModeEnum.Always;
        // Before everything that reads what arrived.
        ProcessPriority = -200;
        _writer = new BinaryWriter(_buffer);
        Internet = new InternetRooms(() => RoomService, Protocol, () => MyName);
        Internet.Changed += OnFriends;
        AddToGroup(ISettingsPage.Group);
        Config.Changed += OnConfigChanged;
    }

    public override void _Ready()
    {
        AddChild(Voice = new VoiceChat { Name = "Voice" });
        Restart();
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        Close();
        _finder?.Dispose();
        Internet.Dispose();
        if (Instance == this)
            Instance = null;
    }

    private void OnConfigChanged(string path)
    {
        if (path is "play" || path == LocalOn.Path)
            Restart();
        else if (path == ServiceAddress.Path)
            CheckService();
        else if (path == PlayerName.Path || path == VoiceChat.MicrophoneOn.Path)
            SayHello(0);
        else if (path.StartsWith(AvatarLook.Section, StringComparison.Ordinal))
            // Once the player lets go of a slider, not for every step of it.
            _sayHelloAt = _time + 0.3;
    }

    private void Restart()
    {
        bool on = LocalOn.Value && !Engine.IsEditorHint();
        if (on == (_finder != null))
            return;
        if (_withFriends)
        {
            _finder?.Dispose();
            _finder = on ? new RoomFinder() : null;
            return;
        }
        Close();
        _finder?.Dispose();
        _finder = on ? new RoomFinder() : null;
        if (on)
            Search();
        else
            Enter(State.Off);
    }

    // ---- finding and keeping a room ------------------------------------------

    private void Enter(State state)
    {
        _state = state;
        _stateSince = _time;
        ShowStatus();
        FriendsChanged?.Invoke();
    }

    private void Search()
    {
        Close();
        if (_finder == null)
        {
            Enter(State.Off);
            return;
        }
        // Not the same time everywhere, so that two PCs that start together do not both open a room.
        _searchFor = SearchSeconds * (0.6 + 0.8 * Random.Shared.NextDouble());
        Enter(State.Searching);
    }

    public override void _Process(double delta)
    {
        _time += delta;
        if (_time >= _sayHelloAt)
        {
            _sayHelloAt = double.PositiveInfinity;
            SayHello(0);
        }
        Internet.Update();
        if (IsForEveryone && (_sinceListing += delta) > 1)
        {
            _sinceListing = 0;
            Internet.Listing = Listing();
        }
        _link?.Poll();
        if (_withFriends)
        {
            if (_state == State.Connecting && _time - _stateSince > _friendSeconds)
                Fail("no answer");
            return;
        }
        if (_finder == null)
            return;
        if (_finder.Problem != _problem)
        {
            _problem = _finder.Problem;
            ShowStatus();
        }
        double since = _time - _stateSince;
        switch (_state)
        {
            case State.Searching:
                if (Best() is { } found)
                    Join(found);
                else if (since > _searchFor)
                    Open();
                break;
            case State.Connecting when since > ConnectSeconds:
                Fail("no answer");
                break;
            case State.Open when _players.Count == 0 && Best() is { } other && other.Id.CompareTo(_roomId) < 0:
                // Two rooms were opened at once: everybody goes into the first one of the list.
                Join(other);
                break;
        }
    }

    private FoundRoom Best() => _finder.Rooms.FirstOrDefault(r => r.Protocol == Protocol && !(_avoid.TryGetValue(r.Id, out double until) && until > _time));

    private void Open()
    {
        var server = new ENetMultiplayerPeer();
        int port = FirstPort;
        var error = Error.CantCreate;
        for (; port < FirstPort + Ports && error != Error.Ok; port++)
            error = server.CreateServer(port, MostPlayers - 1, Channels);
        if (error != Error.Ok)
        {
            Log($"cannot open a room: {error}", true);
            Search();
            return;
        }
        port--;
        _roomId = Guid.NewGuid();
        Use(server);
        _finder.Announce(new FoundRoom(_roomId, IPAddress.Any, port, Protocol, MyName));
        Enter(State.Open);
        Log($"room opened on port {port}");
    }

    private void Join(FoundRoom room)
    {
        Close();
        _target = room with { Host = $"the room of {room.Host}" };
        var client = new ENetMultiplayerPeer();
        if (client.CreateClient(room.Address.ToString(), room.Port, Channels) != Error.Ok)
        {
            Fail("cannot connect");
            return;
        }
        Use(client);
        Enter(State.Connecting);
        Log($"joining {_target.Host}");
    }

    // ---- friends ---------------------------------------------------------------

    private void OnFriends()
    {
        ShowStatus();
        FriendsChanged?.Invoke();
    }

    public void OpenForFriends()
    {
        Close();
        _withFriends = true;
        Internet.Password = (PasswordKind)PasswordOf.Value switch
        {
            PasswordKind.None => "",
            PasswordKind.Own when RoomPassword.Clean(OwnPassword.Value) is var own && RoomPassword.ProblemOf(own).Length == 0 => own,
            _ => RoomPassword.Random(),
        };
        Use(new RoutePeer(Internet.Open()));
        Enter(State.Open);
        Log("room for friends opened");
    }

    /// <summary>Strangers find the own room in the list of open rooms. Off again with every new room.</summary>
    public bool IsForEveryone => Internet.Listing != null;

    public void ShowToEveryone(bool on)
    {
        if (on)
            Internet.Password = "";
        Internet.Listing = on && _withFriends && IsOpener ? Listing() : null;
        Log(IsForEveryone ? "the room shows in the list of open rooms" : "the room is only for friends");
        OnFriends();
    }

    private OpenRoom Listing() => new("", MyName, 1 + _players.Values.Count(p => p.Known),
        (Api.XRCadeApi.Instance?.GetCabinetIds() ?? Array.Empty<string>()).Select(id => Cabinets.CabinetRegistry.Find(id)?.DisplayName ?? id).ToArray(), Internet.Password.Length > 0);

    /// <summary>Sends a player out of the own room.</summary>
    public void SendOut(Player player)
    {
        if (!IsOpener || !_players.ContainsKey(player.Id))
            return;
        Log($"{player.Name} was sent out");
        // Not through SceneMultiplayer: that would tell neither this side nor the other players.
        _peer.DisconnectPeer(player.Id);
    }

    /// <summary>The password of the open room, "" for none. Players who are in stay in.</summary>
    public string Password
    {
        get => Internet.Password;
        set
        {
            Internet.Password = RoomPassword.Clean(value);
            OnFriends();
        }
    }

    /// <summary>Tells whether a newly entered room service works.</summary>
    private async void CheckService()
    {
        string address = RoomService, name = RoomAddress.Short(address);
        ShowService($"Looking for {name}\u2026");
        bool works = await Internet.FindRooms() != null;
        if (!IsInstanceValid(this) || address != RoomService)
            return;
        string found = works ? $"The room service {name} works" : $"No room service answers at {name}";
        Log(found, !works);
        ShowService(found);
    }

    private void ShowService(string text)
    {
        _serviceFound = text;
        if (_serviceStatus == null || !IsInstanceValid(_serviceStatus))
            return;
        _serviceStatus.Text = text;
        _serviceStatus.Visible = text.Length > 0;
    }

    private Control BuildServiceStatus()
    {
        _serviceStatus = StatusLabel();
        ShowService(_serviceFound);
        return _serviceStatus;
    }

    /// <summary>What a friend needs to join the own room. With the password, and the room service when that is not the usual one.</summary>
    public string SharedCode => RoomAddress.Share(Internet.Code, Internet.Password, Internet.Address == UsualService ? null : Internet.Address);

    /// <summary>Joins the room with this code of eight digits.</summary>
    public void JoinCode(string code) => JoinCodeAt(code, "", null);

    /// <summary>Joins with a password, or "", at a certain room service, or null for the player's own choice.</summary>
    public void JoinCodeAt(string code, string password, string address)
    {
        Close();
        JoinOverInternet(Internet.JoinCode(code, password, string.IsNullOrEmpty(address) ? null : address), $"room {InternetRooms.Pretty(code)}", InternetRooms.CodeSeconds);
    }

    /// <summary>Joins with the text a friend sent. False when it is none.</summary>
    public bool JoinInvitation(string text)
    {
        if (Internet.JoinInvitation(text, out string host) is not { } route)
        {
            _notice = Internet.Problem;
            ShowStatus();
            return false;
        }
        Close();
        JoinOverInternet(route, $"the room of {host}", InternetRooms.ReplySeconds);
        return true;
    }

    private void JoinOverInternet(IRoute route, string room, double seconds)
    {
        _withFriends = true;
        _friendSeconds = seconds;
        _target = new FoundRoom(Guid.Empty, null, 0, Protocol, room);
        Use(new RoutePeer(route));
        Enter(State.Connecting);
        Log($"joining {room}");
    }

    public void LeaveFriends()
    {
        if (_withFriends)
            Search();
    }

    private void Fail(string why)
    {
        if (_withFriends)
            _notice = Internet.Problem.Length > 0 ? Internet.Problem : "The room does not answer";
        Log($"{_target.Host} cannot be joined: {why}", true);
        _avoid[_target.Id] = _time + AvoidSeconds;
        Search();
    }

    private void Use(MultiplayerPeer peer)
    {
        _notice = "";
        _peer = peer;
        // Only plain messages are used; the root keeps calls to nodes away from the rest of the tree.
        _link = new SceneMultiplayer { RootPath = GetPath(), MultiplayerPeer = peer };
        _link.PeerPacket += OnPacket;
        _link.PeerConnected += OnConnected;
        _link.PeerDisconnected += OnDisconnected;
        _link.ServerDisconnected += () =>
        {
            Log("the room was closed");
            if (_withFriends)
                _notice = "The room was closed";
            // It is still in the list for a moment.
            _avoid[_target.Id] = _time + AvoidSeconds;
            CallDeferred(nameof(SearchAgain));
        };
        _link.ConnectionFailed += () => CallDeferred(nameof(FailAgain));
        _link.ConnectedToServer += () =>
        {
            if (_withFriends)
                Internet.Connected();
            Enter(State.Joined);
        };
    }

    private void SearchAgain()
    {
        if (_state is State.Joined or State.Connecting)
            Search();
    }

    private void FailAgain()
    {
        if (_state == State.Connecting)
            Fail("refused");
    }

    private void Close()
    {
        _finder?.StopAnnouncing();
        foreach (var player in _players.Values.ToArray())
            Forget(player);
        _players.Clear();
        _peer?.Close();
        _peer = null;
        _link?.Dispose();
        _link = null;
        _withFriends = false;
    }

    // ---- players --------------------------------------------------------------

    private void OnConnected(long id)
    {
        _players[(int)id] = new Player { Id = (int)id };
        if (_peer is ENetMultiplayerPeer net && (IsOpener || id == 1))
        {
            var connection = net.GetPeer((int)id);
            // ENet drops unreliable packets itself when the delay varies. Taps must not wait for that.
            connection?.ThrottleConfigure(5000, 32, 0);
            if (IPAddress.TryParse(connection?.GetRemoteAddress() ?? "", out var address))
                _players[(int)id].Address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        }
        if (IsOpener)
            SendAddresses();
        SayHello((int)id);
    }

    private void OnDisconnected(long id)
    {
        if (_players.Remove((int)id, out var player))
            Forget(player);
        ShowStatus();
    }

    private void Forget(Player player)
    {
        if (!player.Known)
            return;
        player.Known = false;
        Log($"{player.Name} left");
        PlayerLeft?.Invoke(player);
        FriendsChanged?.Invoke();
    }

    private void SayHello(int to) => Send(Topic.Hello, to, true, w =>
    {
        w.Write(MyName);
        w.Write(VoiceChat.MicrophoneOn.Value);
        if (AvatarLook.IsChosen)
            AvatarLook.Mine.Write(w);
    });

    private void ReadHello(Player player, BinaryReader from)
    {
        string name = from.ReadString();
        player.Name = name.Length > 24 ? name[..24] : name;
        player.HasMicrophone = from.ReadBoolean();
        player.Look = AvatarLook.Read(from);
        bool isNew = !player.Known;
        player.Known = true;
        if (isNew)
        {
            Log($"{player.Name} is here");
            PlayerJoined?.Invoke(player);
            FriendsChanged?.Invoke();
        }
        ShowStatus();
    }

    private void SendAddresses() => Send(Topic.Addresses, 0, true, w =>
    {
        var known = _players.Values.Where(p => p.Address != null).ToArray();
        w.Write((byte)known.Length);
        foreach (var player in known)
        {
            w.Write(player.Id);
            w.Write(player.Address.ToString());
        }
    });

    private void ReadAddresses(BinaryReader from)
    {
        for (int i = from.ReadByte(); i > 0; i--)
        {
            int id = from.ReadInt32();
            if (IPAddress.TryParse(from.ReadString(), out var address) && _players.TryGetValue(id, out var player) && id != 1)
                player.Address = address;
        }
    }

    // ---- messages ----------------------------------------------------------------

    /// <param name="to">A player's id, 0 for all.</param>
    /// <param name="reliable">Off for what is outdated soon: it is never sent twice and never waits.</param>
    public void Send(Topic topic, int to, bool reliable, Action<BinaryWriter> write) => Put(topic, to, reliable, reliable ? 1 : 2, write);

    /// <summary>Sends a piece of something large. It arrives for certain, and other messages do not queue behind it.</summary>
    public void SendPiece(Topic topic, int to, Action<BinaryWriter> write) => Put(topic, to, true, 3, write);

    private void Put(Topic topic, int to, bool reliable, int channel, Action<BinaryWriter> write)
    {
        if (_link == null || _players.Count == 0 || (to != 0 && !_players.ContainsKey(to)))
            return;
        _buffer.SetLength(0);
        _writer.Write((byte)topic);
        write(_writer);
        var mode = reliable ? MultiplayerPeer.TransferModeEnum.Reliable : MultiplayerPeer.TransferModeEnum.Unreliable;
        _link.SendBytes(_buffer.ToArray(), to, mode, channel);
    }

    /// <summary>Sends a message to the same add-on of other players. See <see cref="Send"/>.</summary>
    public void SendAddOn(string addOn, int to, bool reliable, Action<BinaryWriter> write) => Send(Topic.AddOn, to, reliable, w =>
    {
        w.Write(addOn);
        write(w);
    });

    private void OnPacket(long id, byte[] packet)
    {
        if (packet.Length == 0 || !_players.TryGetValue((int)id, out var player))
            return;
        using var from = new BinaryReader(new MemoryStream(packet, 1, packet.Length - 1, false));
        var topic = (Topic)packet[0];
        try
        {
            if (topic == Topic.Hello)
                ReadHello(player, from);
            else if (topic == Topic.Addresses && id == 1)
                ReadAddresses(from);
            else if (player.Known && topic == Topic.AddOn)
                AddOnReceived?.Invoke(player, from.ReadString(), from);
            else if (player.Known)
                Received?.Invoke(player, topic, from);
        }
        catch (Exception e) when (e is IOException or FormatException or ArgumentException)
        {
            Log($"a broken message ({topic}) from {player.Name}: {e.Message}", true);
        }
    }

    internal static void Log(string message, bool warning = false)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [Play] {message}";
        if (warning)
            GD.PushWarning(line);
        else
            GD.Print(line);
    }

    // ---- settings page --------------------------------------------------------------

    private Label _status, _serviceStatus;
    private string _serviceFound = "";

    public string SettingsTitle => "Play together";
    public string SettingsShortTitle => "Together";
    public string SettingsIcon => UI.Icons.People;
    public int SettingsOrder => -3;
    public string SettingsSection => "play";

    private readonly List<Func<IEnumerable<SettingDef>>> _moreSettings = new();

    /// <summary>Rows of an add-on, below the ones for the room.</summary>
    public void AddSettings(Func<IEnumerable<SettingDef>> rows)
    {
        _moreSettings.Add(rows);
        SettingsPanel.RequestRebuild();
    }

    public bool SettingsResetByTab => true;

    public IEnumerable<SettingDef> GetSettings() => new SettingDef[]
        {
            new TabBreak("Friends"), new CustomSetting { Build = BuildStatus }, new CustomSetting { Build = () => new FriendsBlock(this) },
            new TabBreak("Connection"), PasswordOf, OwnPassword, LocalOn,
        }
        .Concat(_moreSettings.SelectMany(rows => rows()))
        .Concat(new SettingDef[]
        {
            ServiceAddress, new CustomSetting { Build = BuildServiceStatus },
            new TabBreak("Shared games"), GameViews.ShowOthers, GameViews.ShowMine, GameVolume,
            new FoldSetting("Playing on one cabinet"), PictureBandwidth, InternetBandwidth, InternetSize, InternetFrames,
            new FoldSetting("Screens beside each other"), GameViews.Size, GameViews.Frames, GameViews.Compression,
        });

    private Control BuildStatus()
    {
        _status = StatusLabel();
        ShowStatus();
        return _status;
    }

    private static Label StatusLabel() => new() { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(0, 56), VerticalAlignment = VerticalAlignment.Center };

    private void ShowStatus()
    {
        if (_status == null || !IsInstanceValid(_status))
            return;
        _status.Text = StatusText;
    }

    public string StatusText => _notice.Length > 0 && !IsShared ? _notice
        : _withFriends && !IsShared ? _state == State.Connecting ? Internet.Reply.Length > 0 ? "Send the reply back to your friend" : $"Joining {_target.Host}\u2026" : "Waiting for friends"
        : _state == State.Off ? "Playing alone"
        : _problem.Length > 0 && !_withFriends ? $"No local network: {_problem}"
        : IsShared ? "With " + string.Join(", ", Players.Select(p => p.Name))
        : _state == State.Connecting ? $"Joining {_target.Host}\u2026"
        : _finder?.Rooms.Any(r => r.Protocol != Protocol) == true ? "Another PC has a different version of XRCade"
        : "Nobody else is on this network yet";
}
