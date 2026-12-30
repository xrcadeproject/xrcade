using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Xrcade.Api;
using Xrcade.Cabinets;
using Xrcade.InStore;
using Xrcade.Settings;

namespace Xrcade.Play;

/// <summary>A cabinet whose game several PCs can share. While it shows a player's game, that player needs no second cabinet.</summary>
public interface ISharedGame
{
    /// <summary>The game runs on this PC.</summary>
    bool HasGame { get; }
    /// <summary>The player whose PC runs the game that shows here, or null.</summary>
    Player Host { get; }
}

/// <summary>
/// Players who each run their own game see each other's: the cabinet of another player stands in the room as well,
/// with a small live picture on its screens. The PC with the game decides how good that picture is.
/// </summary>
public sealed partial class GameViews : Node3D
{
    public static GameViews Instance { get; private set; }

    public static readonly BoolSetting ShowOthers = new()
    {
        Path = "play.others_screens", Label = "Cabinets of other players", Default = true,
        Hint = "Shows the cabinet and the screen of players who run their own game.",
    };
    public static readonly BoolSetting ShowMine = new()
    {
        Path = "play.show_screen", Label = "Show my screen to others", Default = true,
    };
    public static readonly ChoiceSetting Size = new()
    {
        Path = "play.screen_size", Label = "Picture size", Options = new[] { "240", "360", "480", "720", "1080" }, Default = 2,
        Hint = "Longest side of your screen's picture in pixels, as others get it.",
    };
    public static readonly ChoiceSetting Frames = new()
    {
        Path = "play.screen_frames", Label = "Frames per second", Options = new[] { "5", "10", "15", "30", "60" }, Default = 2,
    };
    public static readonly ChoiceSetting Compression = new()
    {
        Path = "play.screen_quality", Label = "Compression quality", Options = new[] { "Low", "Medium", "High", "Very high" }, Default = 1,
        Hint = "A higher quality needs more upload for each player who watches.",
    };

    private static readonly double[] BitsPerPixel = { 0.06, 0.12, 0.2, 0.35 };
    private const double SilentSeconds = 3, CheckSeconds = 0.5, LeastMegabits = 0.15;

    /// <summary>The picture of this PC's games for others. The bandwidth follows from the size, for a tall 9:16 picture.</summary>
    public static PictureQuality Quality
    {
        get
        {
            int longest = int.Parse(Size.Options[Size.Value]), fps = int.Parse(Frames.Options[Frames.Value]);
            return new PictureQuality(longest, fps, Math.Max(LeastMegabits, longest * (longest * 9 / 16.0) * fps * BitsPerPixel[Compression.Value] * 1e-6));
        }
    }

    /// <summary>Where the picture lies on a screen: texture scale and offset.</summary>
    private readonly record struct Placing(string Path, int Surface, Vector2 Scale, Vector2 Offset);

    // ---- games on this PC
    private sealed class Source
    {
        public Node3D Cabinet;
        public Node Capture;
        public InternetPicture Sender;
        public Placing[] Placings = Array.Empty<Placing>();
        public double Silent = 1000;
        public bool Offered, Broken;
    }
    private readonly Dictionary<string, Source> _sources = new();

    // ---- games of others
    private sealed class View
    {
        public Player Player;
        public string Cabinet;
        public Placing[] Placings;
        public CabinetCopy Copy;
        public CabinetSpot Spot;
        public bool Failed;
    }
    private readonly List<View> _views = new();
    private PlayRoom _room;
    private CabinetLoader _loader;
    private CabinetAnchors _anchors;
    private double _sinceCheck = CheckSeconds;

    public override void _EnterTree() => Instance = this;

    public override void _Ready()
    {
        _room = PlayRoom.Instance;
        _loader = NodeFinder.FindFirst<CabinetLoader>(GetTree().Root);
        if (_room == null || _loader == null)
        {
            SetProcess(false);
            return;
        }
        _loader.CabinetsLoaded += Arrange;
        _anchors = _loader.Anchors;
        if (_anchors != null)
            _anchors.PlacesChanged += Arrange;
        _room.Received += OnReceived;
        _room.PlayerJoined += OnJoined;
        _room.PlayerLeft += OnLeft;
    }

    public override void _ExitTree()
    {
        if (Instance == this)
            Instance = null;
        if (_room == null || _loader == null)
            return;
        _loader.CabinetsLoaded -= Arrange;
        if (_anchors != null)
            _anchors.PlacesChanged -= Arrange;
        _room.Received -= OnReceived;
        _room.PlayerJoined -= OnJoined;
        _room.PlayerLeft -= OnLeft;
        foreach (var source in _sources.Values)
            source.Sender?.Close();
    }

    /// <summary>Where the player's own cabinet stands in this room, null when they stand at one that both see.</summary>
    public Transform3D? PlaceOf(int player, string cabinet) =>
        _views.Find(v => v.Player.Id == player && v.Cabinet == cabinet)?.Copy is { Visible: true } copy ? copy.GlobalTransform.Orthonormalized() : null;

    /// <summary>The cabinets of other players that stand here.</summary>
    public CabinetCopy[] Copies => _views.Where(v => v.Copy != null).Select(v => v.Copy).ToArray();

    /// <summary>What is sent of this PC's game.</summary>
    public Godot.Collections.Dictionary SentStats(string cabinet) => _sources.GetValueOrDefault(cabinet)?.Sender?.Stats ?? new();

    /// <summary>Another player is watching this cabinet's screen.</summary>
    public bool IsSeenByOthers(string cabinet) =>
        cabinet != null && _sources.TryGetValue(cabinet, out Source source) && source.Sender is { Count: > 0 };

    public override void _Process(double delta)
    {
        foreach (var source in _sources.Values)
        {
            source.Silent += delta;
            source.Sender?.Update(delta);
        }
        if ((_sinceCheck += delta) < CheckSeconds)
            return;
        _sinceCheck = 0;
        FindSources();
        foreach (var (id, source) in _sources)
            Offer(id, source);
        UpdateViews();
    }

    private void OnReceived(Player player, Topic topic, BinaryReader from)
    {
        if (topic is not (Topic.View or Topic.ViewWatch or Topic.ViewPicture or Topic.ViewSeen))
            return;
        string cabinet = from.ReadString();
        var source = _sources.GetValueOrDefault(cabinet);
        switch (topic)
        {
            case Topic.View:
                TakeOffer(player, cabinet, from);
                break;
            case Topic.ViewPicture:
                _views.Find(v => v.Player == player && v.Cabinet == cabinet)?.Copy?.Picture.Take(from);
                break;
            case Topic.ViewWatch when source is { Offered: true }:
                if (from.ReadBoolean())
                    (source.Sender ??= NewSender(cabinet)).Add(player.Id);
                else
                    source.Sender?.Remove(player.Id);
                break;
            case Topic.ViewSeen:
                source?.Sender?.Read(player.Id, from);
                break;
        }
    }

    private void OnJoined(Player player)
    {
        foreach (var (id, source) in _sources.Where(s => s.Value.Offered))
            SendOffer(id, source, player.Id);
    }

    private void OnLeft(Player player)
    {
        foreach (var source in _sources.Values)
            source.Sender?.Remove(player.Id);
        foreach (var view in _views.Where(v => v.Player == player).ToArray())
        {
            Remove(view, false);
            _views.Remove(view);
        }
    }

    // ---- sending ------------------------------------------------------------------

    private void FindSources()
    {
        var ids = XRCadeApi.Instance?.GetCabinetIds() ?? Array.Empty<string>();
        foreach (var (id, source) in _sources.ToArray())
        {
            if (ids.Contains(id) && IsInstanceValid(source.Cabinet) && IsInstanceValid(source.Capture))
                continue;
            source.Sender?.Close();
            if (source.Offered)
                SendOffer(id, null, 0);
            _sources.Remove(id);
        }
        foreach (string id in ids)
        {
            if (_sources.ContainsKey(id) || XRCadeApi.Instance.GetCabinet(id) is not Node3D cabinet || CabinetModel.FindCapture(cabinet) is not { } capture)
                continue;
            var source = _sources[id] = new Source { Cabinet = cabinet, Capture = capture };
            capture.Connect("frame_received", Callable.From(() => OnFrame(id, source)));
        }
    }

    private InternetPicture NewSender(string cabinet) => new((player, write) => _room.Send(Topic.ViewPicture, player, false, w =>
    {
        w.Write(cabinet);
        write(w);
    }));

    private void OnFrame(string id, Source source)
    {
        source.Silent = 0;
        if (source.Sender is not { Count: > 0 } sender || source.Broken)
            return;
        string wrong = sender.PushFrom(source.Capture, Quality);
        if (wrong.Length == 0)
            return;
        source.Broken = true;
        PlayRoom.Log($"the screen of '{id}' cannot be shown to others: {wrong}", true);
    }

    private void Offer(string id, Source source)
    {
        bool offer = _room.IsShared && ShowMine.Value && !source.Broken && source.Silent < SilentSeconds && !IsOneCabinet(id);
        var placings = offer ? PlacingsOf(id, source) : source.Placings;
        if (offer == source.Offered && placings.AsSpan().SequenceEqual(source.Placings))
            return;
        (source.Offered, source.Placings) = (offer, placings);
        if (!offer)
        {
            source.Sender?.Close();
            source.Sender = null;
        }
        SendOffer(id, offer ? source : null, 0);
    }

    /// <summary>An add-on makes this one cabinet for several players, like mai cross connect.</summary>
    private static bool IsOneCabinet(string id) => InStoreConnect.Instance?.IsClaimed(id) == true;

    private static Placing[] PlacingsOf(string id, Source source)
    {
        var model = CabinetRegistry.Find(id) is { } info ? CabinetModel.Of(info) : null;
        return model == null ? Array.Empty<Placing>() : model.Screens.Select(s =>
        {
            var material = source.Cabinet.GetNodeOrNull<MeshInstance3D>(s.Path)?.GetActiveMaterial(s.Surface) as BaseMaterial3D;
            Vector3 scale = material?.Uv1Scale ?? Vector3.One, offset = material?.Uv1Offset ?? Vector3.Zero;
            return new Placing(s.Path, s.Surface, new Vector2(scale.X, scale.Y), new Vector2(offset.X, offset.Y));
        }).ToArray();
    }

    /// <param name="source">Null when the game no longer shows.</param>
    private void SendOffer(string id, Source source, int to) => _room.Send(Topic.View, to, true, w =>
    {
        w.Write(id);
        w.Write(source != null);
        if (source == null)
            return;
        w.Write((byte)source.Placings.Length);
        foreach (var (path, surface, scale, offset) in source.Placings.Take(byte.MaxValue))
        {
            w.Write(path);
            w.Write((byte)surface);
            foreach (float value in new[] { scale.X, scale.Y, offset.X, offset.Y })
                w.Write(value);
        }
    });

    // ---- watching -----------------------------------------------------------------

    private void TakeOffer(Player player, string cabinet, BinaryReader from)
    {
        var view = _views.Find(v => v.Player == player && v.Cabinet == cabinet);
        if (!from.ReadBoolean())
        {
            if (view == null)
                return;
            Remove(view, false);
            _views.Remove(view);
            Arrange();
            return;
        }
        var placings = new Placing[from.ReadByte()];
        for (int i = 0; i < placings.Length; i++)
            placings[i] = new Placing(from.ReadString(), from.ReadByte(), new Vector2(from.ReadSingle(), from.ReadSingle()), new Vector2(from.ReadSingle(), from.ReadSingle()));
        if (view == null)
            _views.Add(view = new View { Player = player, Cabinet = cabinet });
        view.Placings = placings;
        ApplyPlacings(view);
    }

    private static void ApplyPlacings(View view)
    {
        foreach (var (path, surface, scale, offset) in view.Placings)
            view.Copy?.PlacePicture(path, surface, scale, offset);
    }

    private void UpdateViews()
    {
        bool changed = false;
        foreach (var view in _views)
        {
            bool wanted = !view.Failed && IsWanted(view);
            if (wanted == (view.Copy != null))
                continue;
            changed = true;
            if (wanted)
                Show(view);
            else
                Remove(view, true);
        }
        if (changed)
            Arrange();
        foreach (var view in _views)
        {
            if (view.Copy?.Picture.NewProblem() is { Length: > 0 } problem)
                PlayRoom.Log($"the screen of {view.Player.Name}: {problem}", true);
        }
    }

    private bool IsWanted(View view)
    {
        if (!ShowOthers.Value || IsOneCabinet(view.Cabinet) || CabinetRegistry.Find(view.Cabinet) is not { Available: true })
            return false;
        // A cabinet without an own game may show this player's game itself.
        var shared = XRCadeApi.Instance?.GetCabinet(view.Cabinet) is { } own ? NodeFinder.FindFirst<ISharedGame>(own) : null;
        return shared == null || shared.HasGame || (shared.Host != null && shared.Host != view.Player);
    }

    private void Show(View view)
    {
        var info = CabinetRegistry.Find(view.Cabinet);
        var copy = CabinetModel.Of(info) is { } model ? new CabinetCopy(model, info) { Name = $"{view.Cabinet}_{view.Player.Id}" } : null;
        string wrong = copy == null ? "the cabinet cannot be loaded" : copy.Picture.OpenInternet();
        if (wrong.Length > 0)
        {
            view.Failed = true;
            copy?.Free();
            PlayRoom.Log($"the screen of {view.Player.Name} cannot be shown: {wrong}", true);
            return;
        }
        copy.Picture.Report = report => _room.Send(Topic.ViewSeen, view.Player.Id, false, w =>
        {
            w.Write(view.Cabinet);
            report(w);
        });
        AddChild(view.Copy = copy);
        ApplyPlacings(view);
        SendWatch(view, true);
        PlayRoom.Log($"showing the {info.DisplayName} of {view.Player.Name}");
    }

    private void SendWatch(View view, bool on) => _room.Send(Topic.ViewWatch, view.Player.Id, true, w => { w.Write(view.Cabinet); w.Write(on); });

    private void Remove(View view, bool tell)
    {
        if (view.Copy == null)
            return;
        if (tell)
            SendWatch(view, false);
        view.Spot?.SetVisited(false);
        view.Spot = null;
        view.Copy.QueueFree();
        view.Copy = null;
    }

    /// <summary>Gives every cabinet of another player a place, as long as the room has one.</summary>
    private void Arrange()
    {
        if (_anchors == null && _loader != null)
        {
            _anchors = _loader.Anchors;
            if (_anchors != null)
                _anchors.PlacesChanged += Arrange;
        }
        foreach (var view in _views.Where(v => v.Spot != null))
        {
            if (IsInstanceValid(view.Spot))
                view.Spot.SetVisited(false);
            view.Spot = null;
        }
        var taken = new List<(Transform3D Place, float Width)>();
        AnchorBoard board = _anchors?.Board;
        // The same order after every change, so that a cabinet does not wander about.
        foreach (var view in _views.Where(v => v.Copy != null).OrderBy(v => v.Cabinet, StringComparer.Ordinal).ThenBy(v => v.Player.Id))
        {
            var info = view.Copy.Info;
            if (board != null && board.ClaimOf(view.Player.Id, view.Cabinet) is { } claim
                && board.ClaimAt(claim.Anchor) != null
                && _anchors.FindAnchor(claim.Anchor) is { } anchor)
            {
                CabinetSpot claimSpot = _anchors.FindSpot(claim.Anchor);
                Transform3D claimPlace = claimSpot != null
                    ? claimSpot.Place
                    : new Transform3D(new Basis(Vector3.Up, anchor.Pose.Yaw), new Vector3(anchor.Pose.X, 0f, anchor.Pose.Z));
                view.Copy.Visible = true;
                view.Copy.GlobalTransform = claimPlace * new Transform3D(Basis.Identity, info.SpawnOffset);
                taken.Add((claimPlace, info.Width));
                view.Spot = claimSpot;
                claimSpot?.SetVisited(true);
                continue;
            }
            var free = _loader.PlaceForVisitor(info, taken, _views.Select(v => v.Spot));
            view.Copy.Visible = free != null;
            if (free is not var (place, spot))
                continue;
            view.Copy.GlobalTransform = place * new Transform3D(Basis.Identity, info.SpawnOffset);
            taken.Add((place, info.Width));
            view.Spot = spot;
            spot?.SetVisited(true);
        }
    }
}

/// <summary>The cabinet of another player: only what it looks like, and the picture of its game.</summary>
public sealed partial class CabinetCopy : Node3D
{
    private readonly Dictionary<(string, int), StandardMaterial3D> _screens = new();

    public CabinetInfo Info { get; }
    public RemotePicture Picture { get; }

    public CabinetCopy() { }

    public CabinetCopy(CabinetModel model, CabinetInfo info)
    {
        Info = info;
        AddChild(Picture = new RemotePicture(false) { Name = "Picture" });
        foreach (var (path, surface, mesh) in model.Build(this))
        {
            var material = _screens[(path, surface)] = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = Colors.Black, TextureRepeat = false,
            };
            mesh.MaterialOverride = null;
            mesh.SetSurfaceOverrideMaterial(surface, material);
        }
        Picture.frame_received += OnFirstFrame;
    }

    // The texture holds nothing before that.
    private void OnFirstFrame()
    {
        Picture.frame_received -= OnFirstFrame;
        foreach (var material in _screens.Values)
            (material.AlbedoTexture, material.AlbedoColor) = (Picture.texture, Colors.White);
    }

    public void PlacePicture(string path, int surface, Vector2 scale, Vector2 offset)
    {
        if (_screens.TryGetValue((path, surface), out var material))
            (material.Uv1Scale, material.Uv1Offset) = (new Vector3(scale.X, scale.Y, 1), new Vector3(offset.X, offset.Y, 0));
    }
}
