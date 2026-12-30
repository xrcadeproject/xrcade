using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Xrcade.Api;
using Xrcade.GameState;
using Xrcade.Packages;
using Xrcade.Play;
using Xrcade.Settings;
using Xrcade.UI;
using Xrcade.Worlds;

namespace Xrcade.Cabinets;

/// <summary>
/// Instances the selected cabinets (see <see cref="CabinetSelection"/>) as children of this node.
///
/// A room with <see cref="CabinetSpot"/> nodes says where cabinets can stand; the player chooses which
/// one stands in which spot, and <see cref="SpotPlan"/> finds a place for the others. In a room without
/// spots they stand side by side along X, centred on this node, in registry order. A cabinet that fails
/// to load is skipped with a warning; the others still load.
///
/// It is also the "Cabinets" page of the settings panel, where the player changes the selection while
/// XRCade runs. Cabinets that stay in the room are moved, not reloaded, so a running game keeps its
/// connection, also when the room changes.
///
/// Afterwards <see cref="SidePanel"/> (e.g. the shared settings panel) is moved next to a cabinet.
/// </summary>
public partial class CabinetLoader : Node3D, ISettingsPage
{
    /// <summary>Space between two cabinets, in metres.</summary>
    [Export(PropertyHint.Range, "0,3,0.05,suffix:m")] public float Gap = 0.6f;

    /// <summary>Load these ids instead of the saved selection (comma separated, for test scenes).</summary>
    [Export] public string OverrideIds = "";

    /// <summary>Node placed beside a cabinet once the cabinets are loaded. Its rotation is kept.</summary>
    [Export] public Node3D SidePanel;

    /// <summary>Position of <see cref="SidePanel"/> relative to the left edge of the cabinet, in the cabinet's space.</summary>
    [Export] public Vector3 SidePanelOffset = new(-0.5f, 1.35f, 0.35f);

    /// <summary>A player closer than this to a cabinet is moved along with it when the row or the room changes.</summary>
    [Export] public float CarryDistance = 2.5f;

    /// <summary>Emitted after all cabinets were instanced, at start and after every change.</summary>
    [Signal] public delegate void CabinetsLoadedEventHandler();

    /// <param name="Spot">Null in a room without spots.</param>
    /// <param name="Place">Where the player finds the cabinet, without its own spawn offset. In the world.</param>
    private sealed record Placement(CabinetInfo Info, CabinetSpot Spot, Transform3D Place);

    private readonly List<(CabinetInfo Info, Node3D Node, Transform3D Place)> _loaded = new();
    private List<CabinetSpot> _spots = new();
    private WorldLoader _world;
    private CabinetAnchors _anchors;
    private Action<string> _afterChange;
    private Basis _panelTurn = Basis.Identity;
    private bool _busy;
    private bool _roomChanged;
    private Dictionary<string, string> _planSpots;
    private string _sharedProblem = "";
    /// <summary>Cabinets chosen as a guest. Not saved, but their games run, so they stay after the sharing ends.</summary>
    private string[] _unsavedIds;

    public static readonly BoolSetting AskAtPlaces = new()
    {
        Path = "cabinets.ask_at_places", Label = "Ask at empty places", Default = true,
    };

    public IReadOnlyList<Node3D> Cabinets => _loaded.Select(c => c.Node).ToArray();
    /// <summary>Ids of the cabinets in the room, in registry order.</summary>
    public IReadOnlyList<string> LoadedIds => _loaded.Select(c => c.Info.Id).ToArray();
    public CabinetAnchors Anchors => _anchors;
    public bool IsBusy => _busy;
    internal IReadOnlyList<(CabinetInfo Info, Transform3D Place)> LoadedPlaces =>
        _loaded.Select(c => (c.Info, c.Place)).ToList();

    private string RoomId => _world?.Current?.Id ?? "";
    /// <summary>Which cabinet stands in which spot of the room, by spot id.</summary>
    private Dictionary<string, string> SpotsNow => _spots.Where(s => s.CabinetId.Length > 0 && _anchors?.IsForeignClaim(s.GetId()) != true)
        .ToDictionary(s => s.GetId(), s => s.CabinetId, StringComparer.OrdinalIgnoreCase);

    public override void _EnterTree()
    {
        AddToGroup(ISettingsPage.Group);
        CabinetRegistry.Changed += OnRegistryChanged;
    }

    public override void _ExitTree()
    {
        CabinetRegistry.Changed -= OnRegistryChanged;
        if (IsInstanceValid(_world))
            _world.WorldLoaded -= OnWorldLoaded;
        foreach (string id in LoadedIds)
            XRCadeApi.Instance?.CabinetLeft(id);
    }

    /// <summary>An imported cabinet was removed: take it out of the room.</summary>
    private void OnRegistryChanged()
    {
        _pending?.RemoveWhere(id => CabinetRegistry.Find(id) is not { Available: true });
        _pendingSpots = null;
        var left = _loaded.Where(c => CabinetRegistry.All.Contains(c.Info)).Select(c => c.Info.Id).ToArray();
        if (left.Length < _loaded.Count)
        {
            var next = left.Length > 0 ? left : CabinetSelection.Default;
            // The last one is gone: the room is empty until another one is installed.
            if (next.Count == 0 && !_busy)
                Change(() => Array.Empty<string>(), false);
            else
                Load(next);
        }
        else if (_loaded.Count == 0 && !_busy && CabinetRegistry.All.Any(c => c.Available))
        {
            Change(StartIds, false);
        }
    }

    public override void _Ready()
    {
        if (SidePanel != null)
            _panelTurn = GlobalBasis.Orthonormalized().Inverse() * SidePanel.GlobalBasis.Orthonormalized();
        if (SidePanel is SettingsPanel3D panel)
            panel.Resized += PlaceSidePanel;
        _world = NodeFinder.FindFirst<WorldLoader>(GetTree().Root);
        if (_world != null)
            _world.WorldLoaded += OnWorldLoaded;
        _anchors = new CabinetAnchors { Name = "CabinetAnchors" };
        AddChild(_anchors);
        _anchors.Bind(this, _world);
        if (PlayRoom.Instance is { } play)
        {
            var shared = new SharedPlaces { Name = "SharedPlaces" };
            AddChild(shared);
            shared.Bind(play, _anchors, this);
        }
        _anchors.RoomChanged(RoomId);
        _anchors.ApplyBeforeSpots();
        _spots = CabinetSpot.In(GetTree());
        Arrange(Plan(StartIds()));
        PlaceSidePanel();
        EmitSignal(SignalName.CabinetsLoaded);
    }

    private void SaveChoice(string[] ids)
    {
        _unsavedIds = null;
        CabinetSelection.Save(ids);
    }

    private IEnumerable<string> StartIds() => _unsavedIds != null ? _unsavedIds
        : string.IsNullOrWhiteSpace(OverrideIds)
        ? CabinetSelection.Load()
        : OverrideIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The cabinets stay with their games; only their places change with the room.</summary>
    private void OnWorldLoaded(string id)
    {
        _pending = null;
        _pendingSpots = null;
        _anchors?.RoomChanged(id);
        if (_busy)
            _roomChanged = true;
        else
            Change(StartIds, true);
    }

    /// <summary>
    /// Changes the cabinets in the room while running, and saves the selection. In a room with spots
    /// they go to the places the player gave them there, or to a free one.
    /// </summary>
    public void Load(IEnumerable<string> ids)
    {
        var wanted = Known(ids).Select(c => c.Id).ToArray();
        if (_busy || wanted.Length == 0)
            return;
        SaveChoice(wanted);
        Change(() => wanted, false);
    }

    /// <summary>Changes which cabinet stands in which spot of the room (cabinet id by spot id), and saves it.</summary>
    public void LoadSpots(IReadOnlyDictionary<string, string> cabinetBySpot)
    {
        var wanted = Known(cabinetBySpot.Values).Select(c => c.Id).ToArray();
        if (_busy || _spots.Count == 0 || wanted.Length == 0)
            return;
        CabinetSelection.SaveSpots(RoomId, cabinetBySpot);
        SaveChoice(wanted);
        Change(() => wanted, false);
    }

    /// <summary>Re-applies the places of the room to the cabinets already here, without loading them again.</summary>
    internal void RefreshSpots(Action<string> done)
    {
        if (_busy)
        {
            done?.Invoke("Busy");
            return;
        }
        _pending = null;
        _pendingSpots = null;
        _planSpots = null;
        _anchors?.ApplyBeforeSpots();
        _spots = CabinetSpot.In(GetTree());
        FillChooser();
        _afterChange = done;
        Change(() => LoadedIds, false);
    }

    /// <summary>A free place moved: the list of places changed, the cabinets stay where they are.</summary>
    internal void NotifySpotsChanged()
    {
        if (_busy)
            return;
        _pending = null;
        _pendingSpots = null;
        _planSpots = null;
        _anchors?.ApplyBeforeSpots();
        _spots = CabinetSpot.In(GetTree());
        FillChooser();
    }

    /// <summary>Applies the cabinets of an anchor board, saving them like <see cref="LoadSpots"/>.</summary>
    internal void ApplySpotsFromAnchors(IReadOnlyDictionary<string, string> cabinetBySpot, Action<string> done)
    {
        if (_busy)
        {
            done?.Invoke("Busy");
            return;
        }
        _pending = null;
        _pendingSpots = null;
        _planSpots = null;
        _anchors?.ApplyBeforeSpots();
        _spots = CabinetSpot.In(GetTree());
        FillChooser();
        if (_spots.Count == 0)
        {
            ApplySelectionFromAnchors(cabinetBySpot.Values, done);
            return;
        }
        var wantedMap = new Dictionary<string, string>(cabinetBySpot, StringComparer.OrdinalIgnoreCase);
        var wanted = Known(wantedMap.Values).Select(c => c.Id).ToArray();
        CabinetSelection.SaveSpots(RoomId, wantedMap);
        if (wanted.Length > 0)
            SaveChoice(wanted);
        _afterChange = done;
        Change(() => wanted, false);
    }

    /// <summary>Applies a plain selection to a room without places, with a callback when the change is done.</summary>
    internal void ApplySelectionFromAnchors(IEnumerable<string> ids, Action<string> done, bool save = true)
    {
        if (_busy)
        {
            done?.Invoke("Busy");
            return;
        }
        _pending = null;
        _pendingSpots = null;
        _planSpots = null;
        var wanted = Known(ids).Select(c => c.Id).ToArray();
        if (wanted.Length > 0)
        {
            if (save)
                SaveChoice(wanted);
            else
                _unsavedIds = wanted;
        }
        _afterChange = done;
        Change(() => wanted, false);
    }

    internal static string[] KnownIds(IEnumerable<string> ids) => Known(ids).Select(c => c.Id).ToArray();

    /// <summary>Applies the cabinets of a shared board without touching the player's settings.</summary>
    internal void ApplySharedSpots(IReadOnlyDictionary<string, string> claims, IEnumerable<string> ids, Action<string> done)
    {
        if (_busy)
        {
            done?.Invoke("Busy");
            return;
        }
        _pending = null;
        _pendingSpots = null;
        _planSpots = new Dictionary<string, string>(claims ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        _anchors?.ApplyBeforeSpots();
        _spots = CabinetSpot.In(GetTree());
        FillChooser();
        var wanted = Known(ids).Select(c => c.Id).ToArray();
        var before = StartIds().ToArray();
        var removed = LoadedIds.Except(wanted, StringComparer.OrdinalIgnoreCase);
        var chosen = before.Except(removed, StringComparer.OrdinalIgnoreCase).Union(wanted, StringComparer.OrdinalIgnoreCase).ToArray();
        if (!chosen.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(before))
            _unsavedIds = chosen;
        _afterChange = e =>
        {
            _planSpots = null;
            done?.Invoke(e);
        };
        Change(() => wanted, false);
    }

    /// <summary>The opener left: put the guest's own saved places and cabinets back, carrying the player.</summary>
    internal void ReturnToOwnLayout()
    {
        _planSpots = null;
        _pending = null;
        _pendingSpots = null;
        _anchors?.RoomChanged(RoomId);
        if (_busy)
        {
            _roomChanged = true;
            return;
        }
        _spots = CabinetSpot.In(GetTree());
        FillChooser();
        Change(StartIds, true);
    }

    private static List<CabinetInfo> Known(IEnumerable<string> ids)
    {
        var wanted = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return CabinetRegistry.All.Where(c => c.Available && wanted.Contains(c.Id)).ToList();
    }

    // New scenes load in the background, so the headset view does not freeze meanwhile. With nothing
    // to load or remove, everything happens in the frame of the call.
    private async void Change(Func<IEnumerable<string>> ids, bool roomChanged)
    {
        _busy = true;
        UpdateChooser();
        string failure = "";
        try
        {
            _anchors?.ApplyBeforeSpots();
            _spots = CabinetSpot.In(GetTree());
            var plan = Plan(ids());
            var scenes = await LoadScenes(plan.Select(p => p.Info).Where(c => !_loaded.Any(l => l.Info == c)));
            if (!IsInsideTree())
                return;
            if (_roomChanged)
            {
                // The room was changed while a cabinet loaded.
                _roomChanged = false;
                roomChanged = true;
                _anchors?.ApplyBeforeSpots();
                _spots = CabinetSpot.In(GetTree());
                plan = Plan(ids());
            }

            var before = _loaded.ToList();
            var gone = _loaded.Where(c => !plan.Any(p => p.Info == c.Info)).ToArray();
            foreach (var old in gone)
            {
                _loaded.Remove(old);
                old.Node.QueueFree();
                XRCadeApi.Instance?.CabinetLeft(old.Info.Id);
                GD.Print($"[{DateTime.Now:HH:mm:ss}] Cabinet '{old.Info.DisplayName}' removed");
            }
            if (gone.Length > 0)
            {
                // Let the removed cabinets close their ports before new ones open theirs.
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (!IsInsideTree())
                    return;
            }

            if (!_roomChanged)
            {
                Arrange(plan);
                CarryPlayer(before, roomChanged);
                PlaceSidePanel();
                EmitSignal(SignalName.CabinetsLoaded);
            }
            GC.KeepAlive(scenes);
        }
        catch (Exception e)
        {
            failure = $"Cabinets could not be changed: {e.Message}";
            GD.PushWarning(failure);
        }
        finally
        {
            _busy = false;
            _pending = null;
            _pendingSpots = null;
            if (IsInsideTree() && _roomChanged)
            {
                _roomChanged = false;
                Change(StartIds, true);
            }
            else
            {
                if (IsInsideTree())
                    FillChooser();
                var after = _afterChange;
                _afterChange = null;
                after?.Invoke(failure);
            }
        }
    }

    /// <summary>Where each cabinet goes, in registry order. One without a free spot is left out.</summary>
    private List<Placement> Plan(IEnumerable<string> ids)
    {
        var cabinets = Known(ids);
        if (_spots.Count > 0)
        {
            var saved = new Dictionary<string, string>(CabinetSelection.LoadSpots(RoomId), StringComparer.OrdinalIgnoreCase);
            if (_planSpots != null)
            {
                foreach (var (anchor, cabinet) in _planSpots)
                {
                    foreach (string stale in saved.Where(p => Same(p.Value, cabinet) && !Same(p.Key, anchor)).Select(p => p.Key).ToArray())
                        saved.Remove(stale);
                    saved[anchor] = cabinet;
                }
            }
            var foreign = _anchors?.ForeignClaimIds();
            var usable = _spots.Where(s => _planSpots?.ContainsKey(s.GetId()) == true || foreign == null || !foreign.Contains(s.GetId())).ToList();
            var plan = SpotPlan.Fill(usable.Select(Describe).ToList(), cabinets.Select(Describe).ToList(), saved);
            var placed = new List<Placement>();
            foreach (var cabinet in cabinets)
            {
                var spot = _spots.Find(s => plan.TryGetValue(s.GetId(), out string id) && id == cabinet.Id);
                if (spot != null)
                    placed.Add(new Placement(cabinet, spot, spot.Place));
                else
                    GD.Print($"[{DateTime.Now:HH:mm:ss}] Cabinet '{cabinet.DisplayName}' has no free spot in this room");
            }
            return placed;
        }

        var row = new List<Placement>();
        float x = -(cabinets.Sum(c => c.Width) + Gap * Math.Max(0, cabinets.Count - 1)) / 2;
        foreach (var cabinet in cabinets)
        {
            row.Add(new Placement(cabinet, null, GlobalTransform * new Transform3D(Basis.Identity, new Vector3(x + cabinet.Width / 2, 0, 0))));
            x += cabinet.Width + Gap;
        }
        return row;
    }

    private static SpotPlan.Spot Describe(CabinetSpot spot) => new(spot.GetId(), spot.MaxWidth);
    private static SpotPlan.Cabinet Describe(CabinetInfo cabinet) => new(cabinet.Id, cabinet.Width);

    // Loads into the resource cache; the returned scenes keep them there until they are instanced.
    private async Task<List<Resource>> LoadScenes(IEnumerable<CabinetInfo> cabinets)
    {
        var paths = cabinets.Select(c => c.ScenePath).Where(p => ResourceLoader.Exists(p)).ToList();
        foreach (string path in paths)
            ResourceLoader.LoadThreadedRequest(path);
        var scenes = new List<Resource>();
        foreach (string path in paths)
        {
            while (IsInsideTree() && ResourceLoader.LoadThreadedGetStatus(path) == ResourceLoader.ThreadLoadStatus.InProgress)
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (ResourceLoader.LoadThreadedGetStatus(path) == ResourceLoader.ThreadLoadStatus.Loaded)
                scenes.Add(ResourceLoader.LoadThreadedGet(path));
        }
        return scenes;
    }

    /// <summary>Moves the cabinets to their places; instances the ones that are not there yet.</summary>
    private void Arrange(IReadOnlyList<Placement> plan)
    {
        var placed = new List<(CabinetInfo Info, Node3D Node, Transform3D Place)>();
        var added = new List<string>();
        foreach (var (cabinet, spot, place) in plan)
        {
            var transform = place * new Transform3D(Basis.Identity, cabinet.SpawnOffset);
            var node = _loaded.Find(c => c.Info == cabinet).Node;
            if (node != null)
            {
                if (!node.GlobalTransform.IsEqualApprox(transform))
                    node.GlobalTransform = transform;
                placed.Add((cabinet, node, place));
                continue;
            }
            var scene = ResourceLoader.Exists(cabinet.ScenePath) ? GD.Load<PackedScene>(cabinet.ScenePath) : null;
            if (scene?.Instantiate() is not Node3D instance)
            {
                GD.PushWarning($"Cabinet '{cabinet.DisplayName}' could not be loaded from {cabinet.ScenePath}");
                if (cabinet.FromPackage)
                    PackageStore.ReportFailure(cabinet.Id, "The scene cannot be loaded");
                continue;
            }
            CabinetContext.Mark(instance, cabinet.Id);
            if (cabinet.FromPackage)
                AddMissingParts(instance, cabinet.Id);
            instance.Transform = GlobalTransform.AffineInverse() * transform;
            AddChild(instance);
            placed.Add((cabinet, instance, place));
            added.Add(cabinet.Id);
            string where = spot == null ? $"at {place.Origin}" : $"in spot '{spot.GetId()}'";
            GD.Print($"[{DateTime.Now:HH:mm:ss}] Cabinet '{cabinet.DisplayName}' placed {where}");
        }
        _loaded.Clear();
        _loaded.AddRange(placed);
        foreach (string id in added)
            XRCadeApi.Instance?.CabinetEntered(id, _loaded.Find(c => c.Info.Id == id).Node);
        foreach (var spot in _spots)
        {
            var info = plan.FirstOrDefault(p => p.Spot == spot)?.Info;
            var node = info == null ? null : _loaded.Find(c => c.Info == info).Node;
            spot.SetCabinet(node == null ? "" : info.Id, node);
        }
        _anchors?.AfterArrange(_spots);
    }

    /// <summary>
    /// What every cabinet needs and a creator can leave out: the page where the player chooses the
    /// game, and the state of that game for rooms and effects.
    /// </summary>
    private static void AddMissingParts(Node3D cabinet, string id)
    {
        if (NodeFinder.FindFirst<ISettingsPage>(cabinet) == null)
            cabinet.AddChild(new CabinetSettings { Name = "CabinetSettings" });
        var state = cabinet.GetChildren().OfType<GameStateSource>().FirstOrDefault();
        if (state == null)
            cabinet.AddChild(state = new GameStateSource { Name = "GameState" });
        state.CabinetId = id;
    }

    /// <summary>
    /// Keeps a player at a cabinet in front of it when the row slides or the room changes. When only
    /// the spots of a room change the player stays where they are, unless a cabinet now stands there.
    /// </summary>
    private void CarryPlayer(List<(CabinetInfo Info, Node3D Node, Transform3D Place)> before, bool roomChanged)
    {
        var origin = NodeFinder.FindFirst<XROrigin3D>(GetTree().CurrentScene ?? GetTree().Root);
        var head = NodeFinder.FindFirst<XRCamera3D>(origin);
        if (head == null || _loaded.Count == 0)
            return;

        static float Flat(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();
        void Move(Transform3D move)
        {
            origin.GlobalTransform = move * origin.GlobalTransform;
            (SidePanel as SettingsPanel3D)?.CarryWithPlayer(move);
        }

        if (before.Count > 0 && (roomChanged || _spots.Count == 0))
        {
            var from = before.MinBy(c => Flat(c.Place.Origin, head.GlobalPosition));
            if (Flat(from.Place.Origin, head.GlobalPosition) <= CarryDistance)
            {
                var to = _loaded.Find(c => c.Info == from.Info);
                if (to.Node == null)
                    to = _loaded.MinBy(c => Flat(c.Place.Origin, from.Place.Origin));
                if (!to.Place.IsEqualApprox(from.Place))
                    Move(to.Place * from.Place.AffineInverse());
            }
        }

        const float Front = 0.55f, Back = 1f, StandAt = 1.3f;
        foreach (var (info, _, place) in _loaded)
        {
            Vector3 at = place.AffineInverse() * head.GlobalPosition;
            if (Mathf.Abs(at.X) > info.Width / 2 || at.Z > Front || at.Z < -Back)
                continue;
            Move(new Transform3D(Basis.Identity, place * new Vector3(0, at.Y, StandAt) - head.GlobalPosition));
            break;
        }
    }

    /// <summary>
    /// Where the cabinet of another player can stand: in a free spot, else in one row with the own one of that kind (or
    /// the first), else in a row opposite of it. Null when the room is full.
    /// </summary>
    internal (Transform3D Place, CabinetSpot Spot)? PlaceForVisitor(CabinetInfo cabinet, IReadOnlyList<(Transform3D Place, float Width)> taken, IEnumerable<CabinetSpot> takenSpots)
    {
        const float panelWidth = 0.9f, clear = 0.1f, opposite = 4.2f;
        const int most = 4;
        static float Flat(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Z - b.Z).Length();
        var anchor = _loaded.Find(c => c.Info == cabinet);
        if (anchor.Node == null)
            anchor = _loaded.FirstOrDefault();
        if (anchor.Node == null)
            return null;
        var spot = _spots.Where(s => IsInstanceValid(s) && s.CabinetId.Length == 0
                && (_anchors == null || _anchors.FindClaim(s.GetId()) == null)
                && Describe(s).Fits(cabinet.Width) && !takenSpots.Contains(s))
            .MinBy(s => Flat(s.Place.Origin, anchor.Place.Origin));
        if (spot != null)
            return (spot.Place, spot);

        var others = _loaded.Select(c => (c.Place, c.Info.Width)).Concat(taken).ToList();
        if (SidePanel != null && IsInstanceValid(SidePanel))
            others.Add((SidePanel.GlobalTransform, panelWidth));
        var beside = Enumerable.Range(0, most).SelectMany(step => new[] { 1f, -1f }.Select(side =>
            new Transform3D(Basis.Identity, new Vector3(side * ((anchor.Info.Width + cabinet.Width) / 2 + Gap + step * (cabinet.Width + Gap)), 0, 0))));
        var across = Enumerable.Range(0, most).SelectMany(step => new[] { 1f, -1f }.Select(side =>
            new Transform3D(new Basis(Vector3.Up, Mathf.Pi), new Vector3(side * step * (cabinet.Width + Gap), 0, opposite))));
        var places = beside.Concat(across).Select(p => anchor.Place * p)
            .Where(p => others.All(o => Flat(o.Place.Origin, p.Origin) > (o.Width + cabinet.Width) / 2 + clear));
        float Outside(Transform3D place)
        {
            if (_world?.Current is not { } room)
                return 0;
            var at = new Vector2(place.Origin.X, place.Origin.Z);
            return at.DistanceTo(at.Clamp(room.WalkArea.Position, room.WalkArea.End));
        }
        float allowed = Outside(anchor.Place) + clear;
        foreach (var place in places)
        {
            float half = cabinet.Width / 2;
            if (new[] { -half, half }.All(x => Outside(place * new Transform3D(Basis.Identity, new Vector3(x, 0, 0))) <= allowed))
                return (place, null);
        }
        return null;
    }

    /// <summary>Puts the panel to the left of a cabinet, or to the right when another one stands there.</summary>
    private void PlaceSidePanel()
    {
        if (SidePanel == null || !IsInstanceValid(SidePanel) || _loaded.Count == 0)
            return;
        const float Clear = 0.35f;
        float extra = (SidePanel as SettingsPanel3D)?.ExtraHalfWidth ?? 0;
        var places = _loaded.SelectMany(c => new[] { 1f, -1f }.Select(side => (Cabinet: c, Side: side))).Select(p =>
        {
            var offset = SidePanelOffset;
            var local = new Vector3(p.Side * (offset.X - extra - p.Cabinet.Info.Width / 2), offset.Y, offset.Z);
            // Mirrored on the right side, so that it still faces the player.
            var turn = p.Side > 0 ? _panelTurn : new Basis(Vector3.Up, -2 * _panelTurn.GetEuler().Y) * _panelTurn;
            return (p.Cabinet, Transform: p.Cabinet.Place * new Transform3D(turn, local));
        }).ToList();
        int free = places.FindIndex(p => !_loaded.Any(c =>
        {
            Vector3 at = c.Place.AffineInverse() * p.Transform.Origin;
            return c.Node != p.Cabinet.Node && Mathf.Abs(at.X) < c.Info.Width / 2 + Clear && at.Z > -1.2f && at.Z < 1.5f;
        }));
        var place = places[Math.Max(0, free)].Transform;
        if (SidePanel is SettingsPanel3D panel)
            panel.SetHome(place);
        else
            SidePanel.GlobalTransform = place;
    }

    /// <summary>
    /// World-space boxes around the parts of the cabinets, e.g. to keep menus out of them.
    /// Low parts such as the platform the player stands on are left out.
    /// </summary>
    public List<Aabb> GetObstacles()
    {
        const float StepHeight = 0.6f;
        var boxes = new List<Aabb>();
        foreach (var (_, node, place) in _loaded)
        {
            float floor = place.Origin.Y;
            foreach (var child in node.FindChildren("*", nameof(MeshInstance3D), true, false))
            {
                if (child is not MeshInstance3D mesh || mesh.Mesh == null || !mesh.IsVisibleInTree())
                    continue;
                Aabb box = mesh.GlobalTransform * mesh.GetAabb();
                if (box.End.Y - floor > StepHeight)
                    boxes.Add(box);
            }
        }
        return boxes;
    }

    // ---- "Cabinets" settings page ------------------------------------------

    public string SettingsTitle => "Cabinets";
    public string SettingsIcon => Icons.Gamepad;
    public int SettingsOrder => -10;
    public string SettingsSection => "";

    public IEnumerable<SettingDef> GetSettings() => new SettingDef[]
    {
        new CustomSetting { Build = BuildChooser },
        new FoldSetting("Places"),
        new CustomSetting { Build = BuildMoveRow },
        new ActionSetting
        {
            Label = "New place", ButtonText = "Add place", DoneText = "",
            Enabled = () => !PlayerSettings.Locked.Value,
            Run = () => _anchors?.AddInFrontOfHead((error, _) => Report("Add place", error)),
        },
        new ActionSetting
        {
            Label = "Room layout", ButtonText = "Reset places", DoneText = "",
            Enabled = () => !PlayerSettings.Locked.Value,
            Run = () => _anchors?.ResetPlaces(error => Report("Reset places", error)),
        },
        AskAtPlaces,
        new FoldSetting("Updates"),
        UpdateChecker.Setting,
        UpdateChecker.ChannelSetting,
    };

    private void Report(string what, string error)
    {
        if (error.Length > 0)
            GD.PushWarning($"[{DateTime.Now:HH:mm:ss}] {what}: {error}");
        if (_problem != null && IsInstanceValid(_problem))
            _problem.Text = error;
    }

    private Control BuildMoveRow()
    {
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", 12);
        var nameLabel = new Label
        {
            Text = "Move cabinets",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
        };
        row.AddChild(nameLabel);
        var controls = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        controls.CustomMinimumSize = new Vector2(440, 60);
        controls.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        controls.Alignment = BoxContainer.AlignmentMode.End;
        controls.AddThemeConstantOverride("separation", 0);
        var state = new Label
        {
            Text = _anchors?.MoveMode == true ? "On" : "Off",
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        controls.AddChild(state);
        var toggle = new ToggleSwitch
        {
            AccessibilityName = "Move cabinets",
            CustomMinimumSize = new Vector2(120, 60),
        };
        toggle.SetOn(_anchors?.MoveMode == true);
        toggle.Toggled += on =>
        {
            if (PlayerSettings.Locked.Value)
            {
                toggle.SetOn(_anchors?.MoveMode == true);
                return;
            }
            _anchors?.SetMoveMode(on);
            if (IsInstanceValid(state))
                state.Text = on ? "On" : "Off";
        };
        controls.AddChild(toggle);
        row.AddChild(controls);
        void ApplyLock()
        {
            bool locked = PlayerSettings.Locked.Value;
            toggle.Disabled = locked;
            nameLabel.AddThemeColorOverride("font_color", locked ? VrTheme.TextDisabled : VrTheme.Text);
            if (IsInstanceValid(state))
                state.Text = _anchors?.MoveMode == true ? "On" : "Off";
        }
        ApplyLock();
        Config.Changed += PathChanged;
        void PathChanged(string path)
        {
            if (path == PlayerSettings.LockedPath || path == "player")
                ApplyLock();
        }
        var inset = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        inset.AddThemeConstantOverride("margin_top", 9);
        inset.AddThemeConstantOverride("margin_bottom", 9);
        inset.AddChild(row);
        inset.TreeExited += () => Config.Changed -= PathChanged;
        return inset;
    }

    // Ticked in the chooser but not loaded yet; null: same as the room.
    private HashSet<string> _pending;
    // The same for a room with spots.
    private Dictionary<string, string> _pendingSpots;
    private string _spot = "";
    private VBoxContainer _chooser;
    private readonly Dictionary<string, ChoiceCard> _cards = new();
    private readonly Dictionary<string, Button> _spotButtons = new();
    private Button _empty;
    private Button _apply;
    private Label _problem;

    private void ShowProblem(string error)
    {
        if (error.Length > 0)
            GD.PushWarning($"[{DateTime.Now:HH:mm:ss}] Cabinets: {error}");
        if (_problem != null && IsInstanceValid(_problem))
            _problem.Text = error;
    }

    private Control BuildChooser()
    {
        _chooser = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        _chooser.AddThemeConstantOverride("separation", 24);
        FillChooser();
        return _chooser;
    }

    private static GridContainer Grid(int columns, int gap)
    {
        var grid = new GridContainer { Columns = columns, MouseFilter = Control.MouseFilterEnum.Pass };
        grid.AddThemeConstantOverride("h_separation", gap);
        grid.AddThemeConstantOverride("v_separation", gap);
        return grid;
    }

    private void FillChooser()
    {
        if (_chooser == null || !IsInstanceValid(_chooser))
            return;
        foreach (Node old in _chooser.GetChildren())
        {
            _chooser.RemoveChild(old);
            old.QueueFree();
        }
        _cards.Clear();
        _spotButtons.Clear();
        bool spots = _spots.Count > 0;
        if (spots)
            AddSpotButtons();

        // More than two rows of two would need a lot of scrolling.
        bool many = CabinetRegistry.All.Count > 4;
        int pictureHeight = many ? 200 : spots ? 240 : 300;
        var grid = Grid(many ? 3 : 2, 16);
        _chooser.AddChild(grid);
        foreach (var cabinet in CabinetRegistry.All)
        {
            var card = new ChoiceCard(cabinet.DisplayName, cabinet.Thumbnail, new Vector2(0, pictureHeight), !spots)
            {
                CustomMinimumSize = new Vector2(0, pictureHeight + 108),
            };
            string id = cabinet.Id;
            card.Toggled += on =>
            {
                if (_spots.Count > 0)
                    PutInSpot(id);
                else
                    Tick(id, on);
            };
            _cards[id] = card;
            grid.AddChild(card);
            PackageDialogs.FinishCard(card, id);
        }

        var actions = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        actions.AddThemeConstantOverride("separation", 16);
        _chooser.AddChild(actions);
        _empty = null;
        if (spots)
        {
            _empty = new Button { Text = "Empty spot", CustomMinimumSize = new Vector2(160, 64), FocusMode = Control.FocusModeEnum.None }.Smooth();
            _empty.Pressed += () =>
            {
                _pendingSpots ??= SpotsNow;
                _pendingSpots.Remove(_spot);
                UpdateChooser();
            };
            actions.AddChild(_empty);
        }
        _problem = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, HorizontalAlignment = HorizontalAlignment.Right };
        actions.AddChild(_problem);
        _apply = new Button
        {
            CustomMinimumSize = new Vector2(220, 64),
            ThemeTypeVariation = VrTheme.AccentButton,
            FocusMode = Control.FocusModeEnum.None,
        }.Smooth();
        _apply.Pressed += () =>
        {
            if (_anchors == null)
            {
                if (_spots.Count > 0)
                    LoadSpots(_pendingSpots ?? SpotsNow);
                else
                    Load((_pending ?? new HashSet<string>(LoadedIds)).ToArray());
                return;
            }
            if (_spots.Count > 0)
                _anchors.ApplyChooser(_pendingSpots ?? SpotsNow, ShowProblem);
            else
                _anchors.ApplySelection((_pending ?? new HashSet<string>(LoadedIds)).ToArray(), ShowProblem);
        };
        actions.AddChild(_apply);
        var more = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        more.AddThemeConstantOverride("separation", 16);
        more.AddChild(PackageDialogs.BrowseButton("cabinet"));
        more.AddChild(PackageDialogs.ImportButton());
        more.AddChild(PackageSourceDialogs.AddButton());
        var inset = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        inset.AddThemeConstantOverride("margin_bottom", 12);
        inset.AddChild(more);
        _chooser.AddChild(inset);
        UpdateChooser();
    }

    /// <summary>One button per spot with the cabinet that stands there.</summary>
    private void AddSpotButtons()
    {
        if (!_spots.Any(s => s.GetId() == _spot))
            _spot = _spots[0].GetId();
        var grid = Grid(Math.Min(_spots.Count, 4), 12);
        _chooser.AddChild(grid);
        // Left to right, as the player sees the room when they enter it.
        foreach (var spot in _spots.OrderBy(s => s.GlobalPosition.X))
        {
            string id = spot.GetId();
            var button = new Button
            {
                ToggleMode = true, ThemeTypeVariation = VrTheme.OptionButton, FocusMode = Control.FocusModeEnum.None,
                CustomMinimumSize = new Vector2(0, 88), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, ClipText = true,
            }.Smooth();
            button.Pressed += () => { _spot = id; UpdateChooser(); };
            _spotButtons[id] = button;
            grid.AddChild(button);
        }
    }

    private void Tick(string id, bool on)
    {
        _pending ??= new HashSet<string>(LoadedIds);
        if (on)
            _pending.Add(id);
        else
            _pending.Remove(id);
        UpdateChooser();
    }

    private void PutInSpot(string id)
    {
        if (_anchors?.ForeignClaim(_spot) != null)
            return;
        var spot = _spots.Find(s => s.GetId() == _spot);
        if (spot != null && CabinetRegistry.Find(id) is { } cabinet)
        {
            _pendingSpots = SpotPlan.Put(_pendingSpots ?? SpotsNow, Describe(spot), Describe(cabinet),
                _spots.Select(Describe).ToList(), CabinetRegistry.All.Select(Describe).ToList());
        }
        UpdateChooser();
    }

    private void UpdateChooser()
    {
        if (_apply == null || !IsInstanceValid(_apply))
            return;
        bool changed, none;
        if (_spots.Count > 0)
        {
            if (_anchors?.ForeignClaim(_spot) != null)
            {
                CabinetSpot free = _spots.FirstOrDefault(s => _anchors.ForeignClaim(s.GetId()) == null);
                if (free != null)
                    _spot = free.GetId();
            }
            var now = SpotsNow;
            var wanted = _pendingSpots ?? now;
            changed = now.Count != wanted.Count || now.Any(p => wanted.GetValueOrDefault(p.Key) != p.Value);
            none = wanted.Count == 0;
            UpdateSpots(wanted);
        }
        else
        {
            var room = LoadedIds;
            var ticked = _pending ?? new HashSet<string>(room);
            changed = !ticked.SetEquals(room);
            none = ticked.Count == 0;
            foreach (var (id, card) in _cards)
            {
                bool here = room.Contains(id), wanted = ticked.Contains(id);
                card.SetChosen(wanted);
                ShowState(card, id, here ? (wanted ? "In the room" : "Will be removed") : (wanted ? "Will be added" : "Not in the room"));
            }
        }
        _problem.Text = _sharedProblem.Length > 0 ? _sharedProblem
            : !_busy && none ? CabinetRegistry.All.Count == 0 ? "No cabinets installed" : "Choose at least one cabinet" : "";
        _apply.Text = _busy ? "Updating\u2026" : "Update room";
        _apply.Disabled = _busy || !changed || none;
    }

    internal void ShowSharedProblem(string error)
    {
        _sharedProblem = error ?? "";
        if (_problem != null && IsInstanceValid(_problem))
            _problem.Text = _sharedProblem;
        UpdateChooser();
    }

    private void UpdateSpots(IReadOnlyDictionary<string, string> wanted)
    {
        foreach (var spot in _spots.Where(s => IsInstanceValid(s) && _spotButtons.ContainsKey(s.GetId())))
        {
            string id = spot.GetId();
            var button = _spotButtons[id];
            string cabinet = wanted.TryGetValue(id, out string there) ? CabinetRegistry.Find(there)?.DisplayName ?? there : "Empty";
            Claim? foreign = _anchors?.ForeignClaim(id);
            if (foreign is { } taken)
                cabinet = PlayerNameOf(taken.Owner);
            button.Text = $"{spot.GetLabel()}\n{cabinet}";
            button.SetPressedNoSignal(id == _spot);
            button.Disabled = _busy || foreign != null;
        }
        var chosen = _spots.Find(s => s.GetId() == _spot);
        foreach (var (id, card) in _cards)
        {
            string at = wanted.FirstOrDefault(p => p.Value == id).Key;
            bool fits = CabinetRegistry.Find(id) is { } info && (chosen == null || Describe(chosen).Fits(info.Width));
            card.SetChosen(at == _spot);
            ShowState(card, id, !fits ? "Too wide for this spot" : at == null ? "Not in the room"
                : at == _spot ? "In this spot" : _spots.Find(s => s.GetId() == at)?.GetLabel() ?? at, fits);
        }
        if (_empty != null && IsInstanceValid(_empty))
            _empty.Disabled = _busy || !wanted.ContainsKey(_spot);
    }

    private void ShowState(ChoiceCard card, string id, string note, bool usable = true)
    {
        bool available = CabinetRegistry.Find(id) is { Available: true };
        card.SetBusy(_busy || !available || !usable);
        card.Note = PackageDialogs.NoteOf(id) is { Length: > 0 } news ? news : !available ? "Cannot be loaded" : note;
    }

    private static string PlayerNameOf(int owner)
    {
        if (PlayRoom.Instance is { } play)
        {
            foreach (Player player in play.Players)
            {
                if (player.Id == owner && player.Name.Length > 0)
                    return player.Name;
            }
            if (play.MyId == owner && play.MyName.Length > 0)
                return play.MyName;
        }
        return $"Player {owner}";
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
