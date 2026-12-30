using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Xrcade.Api;
using Xrcade.Play;
using Xrcade.Settings;
using Xrcade.Worlds;

namespace Xrcade.Cabinets;

/// <summary>
/// Owns the anchor board of the current room, applies saved places and is the one way every
/// change the player makes goes through. Local player is owner 0; the callbacks leave room for a
/// network later.
/// </summary>
public partial class CabinetAnchors : Node3D
{
    public const int LocalOwner = 0;
    public const string AnchorsPrefix = "cabinets.anchors.";
    public const float FloorMargin = 1f;

    private readonly List<CabinetSpot> _ownOrder = new();
    private readonly Dictionary<string, CabinetSpot> _own = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CabinetSpot> _added = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AnchorHandle> _handles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<CabinetSpot> _arranged = new();
    private readonly List<string> _batchErrors = new();
    private AnchorBoard _board;
    private CabinetLoader _loader;
    private WorldLoader _world;
    private AnchorPrompt _prompt;
    private XROrigin3D _origin;
    private XRCamera3D _head;
    private string _roomId = "";
    private Floor _floor;
    private bool _moveMode;
    private bool _batch;
    private string _warnedText = "";
    private int _savedTextWarnings;
    private SharedPlaces _places;
    private bool _arrangedOnce;
    private string _arrangedRoom = "";
    private readonly Dictionary<string, string> _guestMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, AnchorPose> _guestPoses = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _sharedClaimReleaseSent = new(StringComparer.OrdinalIgnoreCase);

    public bool MoveMode
    {
        get => _moveMode;
        set => SetMoveMode(value);
    }
    public string RoomId => _roomId;
    public int SavedTextWarnings => _savedTextWarnings;
    public AnchorPrompt Prompt => _prompt;

    internal AnchorBoard Board => _board;
    internal IReadOnlyList<Anchor> BoardAnchors => _board != null ? _board.Anchors : Array.Empty<Anchor>();
    internal SharedPlaces Places => _places;
    internal bool IsSharedGuest => _places != null && _places.IsGuestMode;
    internal bool IsSharedOpener => _places != null && _places.IsOpenerMode;
    internal bool ArrangedForRoom => _arrangedOnce && _arrangedRoom == _roomId && _board != null;
    internal int OwnerNumber => OwnerId;
    private int OwnerId => _places != null && _places.Participating ? _places.MyNumber : LocalOwner;
    internal event Action PlacesChanged;

    public override void _EnterTree()
    {
        TopLevel = true;
        Transform = Transform3D.Identity;
        GlobalTransform = Transform3D.Identity;
        Config.Changed += OnConfigChanged;
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
    }

    private void OnConfigChanged(string path)
    {
        if (path != PlayerSettings.LockedPath && path != "player")
            return;
        if (PlayerSettings.Locked.Value)
        {
            _prompt?.Dismiss();
            foreach (AnchorHandle handle in _handles.Values)
            {
                if (!IsInstanceValid(handle))
                    continue;
                handle.CancelDrag();
                handle.RefreshLook();
            }
        }
        else
        {
            RefreshHandles();
        }
    }

    internal void Bind(CabinetLoader loader, WorldLoader world)
    {
        _loader = loader;
        _world = world;
        EnsurePrompt();
    }

    internal void BindShared(SharedPlaces places)
    {
        _places = places;
    }

    private void EnsurePrompt()
    {
        if (_prompt != null && IsInstanceValid(_prompt))
            return;
        _prompt = new AnchorPrompt { Name = "AnchorPrompt" };
        AddChild(_prompt);
        _prompt.Bind(this);
    }

    // ---- room and saved places -------------------------------------------

    /// <summary>Prepares the places of a room before the loader lists its spots.</summary>
    internal void RoomChanged(string roomId)
    {
        _places?.OnRoomChanging(roomId ?? "");
        BuildRoom(roomId);
        _places?.OnBoardReplaced(_board);
        PlacesChanged?.Invoke();
    }

    private void BuildRoom(string roomId)
    {
        _batch = false;
        _batchErrors.Clear();
        foreach (AnchorHandle handle in _handles.Values)
        {
            if (IsInstanceValid(handle))
                handle.CancelDrag();
        }
        _prompt?.RoomReset();
        DestroyAllAdded();
        DestroyHandles();
        _own.Clear();
        _ownOrder.Clear();
        _arranged.Clear();
        _arrangedOnce = false;
        _arrangedRoom = "";
        _guestMap.Clear();
        _guestPoses.Clear();
        _sharedClaimReleaseSent.Clear();
        _roomId = roomId ?? "";

        foreach (CabinetSpot spot in GetTree().GetNodesInGroup(CabinetSpot.Group).OfType<CabinetSpot>())
        {
            if (!IsInstanceValid(spot) || IsAncestorOf(spot))
                continue;
            string id = spot.GetId();
            if (id.Length == 0 || _own.ContainsKey(id))
                continue;
            spot.CaptureFirstPose();
            spot.ApplyAnchorPose(spot.FirstPose);
            _own[id] = spot;
            _ownOrder.Add(spot);
        }

        BuildFloor();
        IReadOnlyList<Anchor> saved = ReadSaved(_roomId);
        var savedOwn = new Dictionary<string, Anchor>(StringComparer.OrdinalIgnoreCase);
        if (saved != null)
        {
            foreach (Anchor old in saved)
            {
                if (!old.Added)
                    savedOwn[old.Id] = old;
            }
        }
        var anchors = new List<Anchor>(_ownOrder.Count + (saved?.Count ?? 0));
        foreach (CabinetSpot spot in _ownOrder)
        {
            string id = spot.GetId();
            AnchorPose pose = spot.FirstPose;
            bool moved = false;
            if (savedOwn.TryGetValue(id, out Anchor old))
            {
                pose = old.Pose;
                moved = true;
                spot.ApplyAnchorPose(pose);
            }
            anchors.Add(new Anchor(id, SafeLabel(spot.GetLabel()), pose, Mathf.Clamp(spot.MaxWidth, 0f, 5f), false, moved));
        }
        if (saved != null)
        {
            foreach (Anchor old in saved)
            {
                if (!old.Added || anchors.Count >= AnchorBoard.MaxRead)
                    continue;
                if (anchors.Any(a => Same(a.Id, old.Id)))
                    continue;
                string id = SafeLabel(old.Id, 64, false);
                if (id.Length == 0)
                    continue;
                string label = SafeLabel(old.Label);
                if (label.Length == 0)
                    label = SafeLabel(id);
                var anchor = new Anchor(id, label, new AnchorPose(old.Pose.X, old.Pose.Z, old.Pose.Yaw), 0f, true, old.Moved);
                anchors.Add(anchor);
            }
        }
        _board = OwnBoardReplacement(new AnchorBoard(_roomId, _floor, anchors));
        foreach (Anchor anchor in _board.Anchors)
        {
            if (anchor.Added)
                CreateAddedSpot(anchor);
        }
        EnsurePrompt();
        RefreshHandles();
    }

    private AnchorBoard OwnBoardReplacement(AnchorBoard next)
    {
        if (_places != null && _places.PlayRoomShared && _board != null && _board.Revision >= next.Revision)
            next.RaiseRevision(_board.Revision + 1);
        return next;
    }

    /// <summary>Applied before every <see cref="CabinetSpot.In"/> call of the loader.</summary>
    internal void ApplyBeforeSpots()
    {
        string room = _world?.Current?.Id ?? "";
        if (_board == null || !Same(room, _roomId) || !AddedNodesMatch())
        {
            RoomChanged(room);
            return;
        }
        foreach (Anchor anchor in _board.Anchors)
        {
            CabinetSpot spot = FindSpot(anchor.Id);
            if (spot == null)
            {
                if (anchor.Added)
                    CreateAddedSpot(anchor);
                else
                {
                    RoomChanged(room);
                    return;
                }
                continue;
            }
            if (!SamePose(spot.GetAnchorPose(), anchor.Pose))
                spot.ApplyAnchorPose(anchor.Pose);
        }
    }

    private bool AddedNodesMatch()
    {
        int count = 0;
        foreach (Anchor anchor in _board.Anchors)
        {
            if (!anchor.Added)
                continue;
            count++;
            if (!_added.TryGetValue(anchor.Id, out CabinetSpot spot) || !IsInstanceValid(spot) || spot.GetParent() != this)
                return false;
        }
        return _added.Count == count;
    }

    // ---- shared places ----------------------------------------------------

    internal void ApplyHostBoard(AnchorBoard board, bool boardChanged)
    {
        if (board == null)
            return;
        _board = board;
        SyncAddedSpots();
        ApplyBoardPoses();
        RefreshHandles();
        _prompt?.OnPlacesChanged();
        _loader?.NotifySpotsChanged();
        PlacesChanged?.Invoke();
    }

    internal void ReclaimOwn(int previousOwner)
    {
        if (_board == null)
            return;
        _board.LeaveAll(previousOwner);
        SyncClaimsFromArranged();
        RefreshHandles();
        _prompt?.OnPlacesChanged();
        PlacesChanged?.Invoke();
    }

    internal void RebuildOwnBoard()
    {
        BuildRoom(_roomId);
        _places?.OnBoardReplaced(_board);
        _loader?.NotifySpotsChanged();
        PlacesChanged?.Invoke();
    }

    internal void LeaveSharedLayout()
    {
        if (_loader != null)
        {
            _loader.ReturnToOwnLayout();
            return;
        }
        BuildRoom(_roomId);
        _places?.OnBoardReplaced(_board);
        PlacesChanged?.Invoke();
    }

    internal void SaveSharedBoard()
    {
        if (IsSharedGuest)
            return;
        SaveAnchors();
    }

    internal void RefreshSharedHandles()
    {
        RefreshHandles();
        _prompt?.OnPlacesChanged();
        PlacesChanged?.Invoke();
    }

    internal void ApplySharedBoard(AnchorBoard board, AnchorShare.Kind? kind, string leftCabinet, Action<string> after)
    {
        if (board == null || !Same(board.Room, _roomId))
        {
            after?.Invoke("");
            return;
        }
        _board = board;
        SyncAddedSpots();
        ApplyBoardPoses();
        RefreshHandles();
        _prompt?.OnPlacesChanged();
        PlacesChanged?.Invoke();

        var wanted = new List<string>(_loader != null ? _loader.LoadedIds : Array.Empty<string>());
        if (board != null)
        {
            foreach (Claim claim in board.Claims)
            {
                if (claim.Owner == OwnerId && !wanted.Contains(claim.Cabinet, StringComparer.OrdinalIgnoreCase))
                    wanted.Add(claim.Cabinet);
            }
        }
        if (kind == AnchorShare.Kind.Leave && !string.IsNullOrEmpty(leftCabinet))
        {
            int sharedHost = SharedHostOf(leftCabinet);
            bool staysWithHost = sharedHost > 0 && board.ClaimOf(sharedHost, leftCabinet) != null;
            if (!staysWithHost)
                wanted.RemoveAll(id => Same(id, leftCabinet));
        }
        var map = GuestPlacementMap(board, wanted, out Dictionary<string, AnchorPose> poses);
        bool mapChanged = !SameMap(map, _guestMap) || !SamePoses(poses, _guestPoses);
        bool arrange = mapChanged || kind is AnchorShare.Kind.Join or AnchorShare.Kind.Claim or AnchorShare.Kind.Leave or AnchorShare.Kind.Remove;
        _guestMap.Clear();
        foreach (var (anchor, cabinet) in map)
            _guestMap[anchor] = cabinet;
        _guestPoses.Clear();
        foreach (var (anchor, pose) in poses)
            _guestPoses[anchor] = pose;
        if (arrange && _loader != null)
            _loader.ApplySharedSpots(map, wanted, after);
        else
        {
            _loader?.NotifySpotsChanged();
            after?.Invoke("");
        }
    }

    internal void SharedGameTick(Action<string> releaseClaim)
    {
        if (_board == null || _loader == null || !IsSharedGuest)
            return;
        var wanted = _loader.LoadedIds;
        var map = GuestPlacementMap(_board, wanted, out Dictionary<string, AnchorPose> poses);
        bool changed = !SameMap(map, _guestMap) || !SamePoses(poses, _guestPoses);
        int me = OwnerId;
        foreach (string id in wanted)
        {
            int host = SharedHostOf(id);
            if (host <= 0 || host == me)
                continue;
            if (_board.ClaimOf(host, id) != null && _board.ClaimOf(me, id) != null && _sharedClaimReleaseSent.Add(id))
                releaseClaim?.Invoke(id);
        }
        if (changed)
            ApplySharedBoard(_board, null, "", null);
    }

    private Dictionary<string, string> GuestPlacementMap(AnchorBoard board, IEnumerable<string> ids, out Dictionary<string, AnchorPose> poses)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        poses = new Dictionary<string, AnchorPose>(StringComparer.OrdinalIgnoreCase);
        if (board == null)
            return map;
        int me = OwnerId;
        foreach (string id in ids)
        {
            int owner = me;
            int host = SharedHostOf(id);
            if (host > 0 && host != me)
                owner = host;
            Claim? claim = board.ClaimOf(owner, id);
            if (claim == null && owner != me)
                claim = board.ClaimOf(me, id);
            if (claim is { } found && FindAnchorIn(board, found.Anchor) is { } anchor)
            {
                map[found.Anchor] = id;
                poses[found.Anchor] = anchor.Pose;
            }
        }
        return map;
    }

    private static int SharedHostOf(string id)
    {
        if (id.Length == 0 || XRCadeApi.Instance?.GetCabinet(id) is not { } node)
            return 0;
        if (NodeFinder.FindFirst<ISharedGame>(node) is { } shared && !shared.HasGame && shared.Host != null)
            return shared.Host.Id;
        return 0;
    }

    private void SyncAddedSpots()
    {
        var wanted = new Dictionary<string, Anchor>(StringComparer.OrdinalIgnoreCase);
        if (_board != null)
        {
            foreach (Anchor anchor in _board.Anchors)
            {
                if (anchor.Added)
                    wanted[anchor.Id] = anchor;
            }
        }
        foreach (string id in _added.Keys.ToArray())
        {
            if (!wanted.ContainsKey(id))
                DestroyAdded(id);
        }
        foreach (var (id, anchor) in wanted)
        {
            if (!_added.TryGetValue(id, out CabinetSpot spot) || !IsInstanceValid(spot))
                CreateAddedSpot(anchor);
        }
    }

    private void ApplyBoardPoses()
    {
        if (_board == null)
            return;
        foreach (Anchor anchor in _board.Anchors)
        {
            CabinetSpot spot = FindSpot(anchor.Id);
            if (spot == null && anchor.Added)
            {
                CreateAddedSpot(anchor);
                spot = FindSpot(anchor.Id);
            }
            if (spot == null)
                continue;
            if (!SamePose(spot.GetAnchorPose(), anchor.Pose))
                spot.ApplyAnchorPose(anchor.Pose);
        }
    }

    internal bool IsForeignClaim(string id) => ForeignClaim(id) != null;

    internal Claim? ForeignClaim(string id)
    {
        if (_board == null)
            return null;
        Claim? claim = _board.ClaimAt(id);
        return claim is { } here && here.Owner != OwnerId ? here : null;
    }

    internal HashSet<string> ForeignClaimIds()
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (_board == null)
            return ids;
        foreach (Claim claim in _board.Claims)
        {
            if (claim.Owner != OwnerId)
                ids.Add(claim.Anchor);
        }
        return ids;
    }

    private static Anchor FindAnchorIn(AnchorBoard board, string id)
    {
        foreach (Anchor anchor in board.Anchors)
        {
            if (Same(anchor.Id, id))
                return anchor;
        }
        return null;
    }

    private static bool SameMap(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        if (a.Count != b.Count)
            return false;
        foreach (var (anchor, cabinet) in a)
        {
            if (!b.TryGetValue(anchor, out string other) || !Same(cabinet, other))
                return false;
        }
        return true;
    }

    private static bool SamePoses(Dictionary<string, AnchorPose> a, Dictionary<string, AnchorPose> b)
    {
        if (a.Count != b.Count)
            return false;
        foreach (var (anchor, pose) in a)
        {
            if (!b.TryGetValue(anchor, out AnchorPose other) || !SamePose(pose, other))
                return false;
        }
        return true;
    }

    private void BuildFloor()
    {
        float minX, minZ, maxX, maxZ;
        if (_world?.Current is { } room)
        {
            Rect2 grown = room.WalkArea.Grow(FloorMargin);
            minX = grown.Position.X;
            minZ = grown.Position.Y;
            maxX = grown.End.X;
            maxZ = grown.End.Y;
        }
        else if (_ownOrder.Count > 0)
        {
            minX = _ownOrder.Min(s => s.FirstPose.X) - FloorMargin;
            maxX = _ownOrder.Max(s => s.FirstPose.X) + FloorMargin;
            minZ = _ownOrder.Min(s => s.FirstPose.Z) - FloorMargin;
            maxZ = _ownOrder.Max(s => s.FirstPose.Z) + FloorMargin;
        }
        else
        {
            minX = minZ = -5f;
            maxX = maxZ = 5f;
        }
        foreach (CabinetSpot spot in _ownOrder)
        {
            AnchorPose pose = spot.FirstPose;
            minX = Mathf.Min(minX, pose.X);
            maxX = Mathf.Max(maxX, pose.X);
            minZ = Mathf.Min(minZ, pose.Z);
            maxZ = Mathf.Max(maxZ, pose.Z);
        }
        _floor = new Floor(minX, minZ, maxX, maxZ);
    }

    private IReadOnlyList<Anchor> ReadSaved(string roomId)
    {
        string text = Config.GetString(AnchorsPrefix + roomId, "");
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            return AnchorText.Read(text, _own.Keys);
        }
        catch (Exception e) when (e is IOException or ArgumentException)
        {
            string warned = roomId + "\n" + text;
            if (_warnedText != warned)
            {
                _warnedText = warned;
                _savedTextWarnings++;
                GD.PushWarning($"[{DateTime.Now:HH:mm:ss}] Saved places of room '{roomId}' are damaged, using the room's own places: {e.Message}");
            }
            return null;
        }
    }

    private string WriteSavedText()
    {
        if (_board == null)
            return "";
        var anchors = new List<Anchor>();
        foreach (Anchor anchor in _board.Anchors)
        {
            if (anchor.Added)
            {
                if (_places != null && _places.IsGuestAnchor(anchor.Id))
                    continue;
                anchors.Add(new Anchor(anchor.Id, SafeLabel(anchor.Label), anchor.Pose, 0f, true));
                continue;
            }
            bool changed = anchor.Moved;
            if (_own.TryGetValue(anchor.Id, out CabinetSpot spot) && IsInstanceValid(spot) && spot.HasFirstPose && !SamePose(anchor.Pose, spot.FirstPose))
                changed = true;
            if (changed)
                anchors.Add(new Anchor(anchor.Id, SafeLabel(anchor.Label), anchor.Pose, Mathf.Clamp(anchor.MaxWidth, 0f, 5f), false, true));
        }
        if (anchors.Count == 0)
            return "";
        return AnchorText.Write(anchors);
    }

    private void SaveAnchors()
    {
        if (IsSharedGuest)
            return;
        string key = AnchorsPrefix + _roomId;
        string text = WriteSavedText();
        if (text.Length == 0)
            Config.Remove(key);
        else
            Config.Set(key, text);
        Config.Flush();
    }

    // ---- loader callback and claims --------------------------------------

    /// <summary>After every arrange: the actual spots say where the cabinets stand.</summary>
    internal void AfterArrange(IReadOnlyList<CabinetSpot> spots)
    {
        _arranged.Clear();
        if (spots != null)
        {
            foreach (CabinetSpot spot in spots)
            {
                if (IsInstanceValid(spot))
                    _arranged.Add(spot);
            }
        }
        _arrangedRoom = _roomId;
        _arrangedOnce = true;
        if (!IsSharedGuest)
            SyncClaimsFromArranged();
        RefreshHandles();
        _prompt?.OnPlacesChanged();
        PlacesChanged?.Invoke();
    }

    private void SyncClaimsFromArranged()
    {
        if (_board == null || IsSharedGuest)
            return;
        int owner = OwnerId;
        _board.LeaveAll(owner);
        foreach (CabinetSpot spot in _arranged)
        {
            if (!IsInstanceValid(spot) || spot.CabinetId.Length == 0)
                continue;
            CabinetInfo info = CabinetRegistry.Find(spot.CabinetId);
            if (info == null)
                continue;
            string error = _board.Take(owner, spot.CabinetId, info.Width, spot.GetId());
            if (error.Length > 0)
                GD.PushWarning($"[{DateTime.Now:HH:mm:ss}] Could not claim place '{spot.GetId()}': {error}");
        }
    }

    // ---- player changes: all answer by callback --------------------------

    /// <summary>Moves a place. The callback gets "" or the reason it was refused.</summary>
    public void Move(string id, AnchorPose pose, Action<string> done)
    {
        if (_board == null || _loader == null)
        {
            done?.Invoke("This place is gone");
            return;
        }
        if (_loader.IsBusy)
        {
            done?.Invoke("Busy");
            return;
        }
        if (IsSharedGuest)
        {
            _places.GuestMove(id, pose, done);
            return;
        }
        string error = _board.Move(OwnerId, id, pose);
        if (error.Length > 0)
        {
            done?.Invoke(error);
            return;
        }
        Anchor anchor = FindAnchor(id);
        if (anchor == null)
        {
            done?.Invoke("This place is gone");
            return;
        }
        if (FindSpot(id) is { } spot)
            spot.ApplyAnchorPose(anchor.Pose);
        SaveAnchors();
        RefreshHandles();
        _prompt?.OnPlacesChanged();
        if (_board.ClaimAt(id) != null)
        {
            _loader.RefreshSpots(e =>
            {
                RefreshHandles();
                _prompt?.OnPlacesChanged();
                done?.Invoke(e);
            });
        }
        else
        {
            _loader.NotifySpotsChanged();
            done?.Invoke("");
        }
        PlacesChanged?.Invoke();
    }

    /// <summary>Puts a cabinet on a place. The callback gets "" or the reason it was refused.</summary>
    public void Take(string id, string cabinet, Action<string> done)
    {
        if (_board == null || _loader == null)
        {
            done?.Invoke("This place is gone");
            return;
        }
        if (!_batch && _loader.IsBusy)
        {
            done?.Invoke("Busy");
            return;
        }
        CabinetInfo info = CabinetRegistry.Find(cabinet);
        if (info == null || !info.Available)
        {
            string reason = "That cabinet is not here";
            if (_batch)
                _batchErrors.Add(reason);
            done?.Invoke(reason);
            return;
        }
        if (IsSharedGuest)
        {
            _places.GuestTake(id, cabinet, info.Width, done);
            return;
        }
        string error = _board.Take(OwnerId, cabinet, info.Width, id);
        if (error.Length > 0)
        {
            if (_batch)
                _batchErrors.Add(error);
            done?.Invoke(error);
            return;
        }
        if (_batch)
        {
            done?.Invoke("");
            return;
        }
        _loader.ApplySpotsFromAnchors(ClaimMap(), e =>
        {
            RefreshHandles();
            _prompt?.OnPlacesChanged();
            PlacesChanged?.Invoke();
            done?.Invoke(e);
        });
    }

    /// <summary>Takes the player's cabinet off its place. The callback gets "" or an error.</summary>
    public void Leave(string cabinet, Action<string> done)
    {
        if (_loader == null || _board == null)
        {
            done?.Invoke("");
            return;
        }
        if (!_batch && _loader.IsBusy)
        {
            done?.Invoke("Busy");
            return;
        }
        if (IsSharedGuest)
        {
            _places.GuestLeave(cabinet, done);
            return;
        }
        _board?.Leave(OwnerId, cabinet);
        if (_batch)
        {
            done?.Invoke("");
            return;
        }
        bool places = _ownOrder.Count > 0 || _board.Anchors.Any(a => a.Added);
        if (places)
        {
            _loader.ApplySpotsFromAnchors(ClaimMap(), e =>
            {
                RefreshHandles();
                _prompt?.OnPlacesChanged();
                PlacesChanged?.Invoke();
                done?.Invoke(e);
            });
        }
        else
        {
            string[] left = _loader.LoadedIds.Where(id => !Same(id, cabinet)).ToArray();
            _loader.ApplySelectionFromAnchors(left, e =>
            {
                _prompt?.OnPlacesChanged();
                done?.Invoke(e);
            });
        }
    }

    /// <summary>
    /// Adds a place; in a room without spots one is made for each row cabinet first. The callback
    /// gets (error, new id): error is "" when done, else a sentence for the player.
    /// </summary>
    public void Add(AnchorPose pose, Action<string, string> done)
    {
        if (_board == null || _loader == null)
        {
            done?.Invoke("This place is gone", "");
            return;
        }
        if (_loader.IsBusy)
        {
            done?.Invoke("Busy", "");
            return;
        }
        if (!float.IsFinite(pose.X) || !float.IsFinite(pose.Z) || !float.IsFinite(pose.Yaw))
        {
            done?.Invoke("That is not a place", "");
            return;
        }
        if (IsSharedGuest)
        {
            _places.GuestAdd(AllowedPose(pose), done);
            return;
        }
        bool row = _ownOrder.Count == 0 && _board.Anchors.Count == 0 && _loader.LoadedIds.Count > 0;
        int extra = row ? _loader.LoadedPlaces.Count : 0;
        if (_board.Anchors.Count + extra + 1 > AnchorBoard.Most)
        {
            done?.Invoke("No more places in this room", "");
            return;
        }
        bool addedRowPlaces = false;
        if (row)
        {
            foreach (var (info, place) in _loader.LoadedPlaces)
            {
                AnchorPose at = PoseOf(place);
                string error = _board.Add(at, out string rowId);
                if (error.Length > 0)
                    continue;
                Anchor created = _board.Anchors[^1];
                CreateAddedSpot(created);
                _board.Take(OwnerId, info.Id, info.Width, rowId);
                addedRowPlaces = true;
            }
        }
        string problem = _board.Add(AllowedPose(pose), out string id);
        if (problem.Length > 0)
        {
            done?.Invoke(problem, "");
            return;
        }
        Anchor anchor = _board.Anchors[^1];
        CreateAddedSpot(anchor);
        SaveAnchors();
        RefreshHandles();
        void Finish(string error)
        {
            RefreshHandles();
            _prompt?.OnPlacesChanged();
            PlacesChanged?.Invoke();
            done?.Invoke(error, error.Length == 0 ? id : "");
        }
        if (addedRowPlaces)
            _loader.ApplySpotsFromAnchors(ClaimMap(), Finish);
        else
            _loader.RefreshSpots(Finish);
    }

    /// <summary>Removes a free added place; the callback gets "" or the reason it was refused.</summary>
    public void Remove(string id, Action<string> done)
    {
        if (_board == null || _loader == null)
        {
            done?.Invoke("This place is gone");
            return;
        }
        if (_loader.IsBusy)
        {
            done?.Invoke("Busy");
            return;
        }
        if (IsSharedGuest)
        {
            _places.GuestRemove(id, done);
            return;
        }
        string error = _board.Remove(id);
        if (error.Length > 0)
        {
            done?.Invoke(error);
            return;
        }
        DestroyAdded(id);
        _places?.OnAnchorRemoved(id);
        SaveAnchors();
        RefreshHandles();
        _loader.RefreshSpots(e =>
        {
            RefreshHandles();
            _prompt?.OnPlacesChanged();
            PlacesChanged?.Invoke();
            done?.Invoke(e);
        });
    }

    /// <summary>Puts the room's own places back and removes the added ones.</summary>
    public void ResetPlaces(Action<string> done)
    {
        if (_loader == null)
        {
            done?.Invoke("");
            return;
        }
        if (_loader.IsBusy)
        {
            done?.Invoke("Busy");
            return;
        }
        if (IsSharedGuest)
        {
            done?.Invoke(AnchorShare.OnlyOpenerReset);
            return;
        }
        if (_board != null && _board.Claims.Any(c => c.Owner != OwnerId))
        {
            done?.Invoke(AnchorShare.GuestCabinetHere);
            return;
        }
        Config.Remove(AnchorsPrefix + _roomId);
        Config.Flush();
        foreach (AnchorHandle handle in _handles.Values)
        {
            if (IsInstanceValid(handle))
                handle.CancelDrag();
        }
        DestroyAllAdded();
        DestroyHandles();
        foreach (CabinetSpot spot in _ownOrder)
        {
            if (IsInstanceValid(spot))
                spot.ApplyAnchorPose(spot.FirstPose);
        }
        _board = OwnBoardReplacement(BuildOwnBoard());
        _places?.OnBoardReplaced(_board);
        var saved = CabinetSelection.LoadSpots(_roomId);
        bool changed = false;
        foreach (string key in saved.Keys.ToArray())
        {
            if (_own.ContainsKey(key))
                continue;
            saved.Remove(key);
            changed = true;
        }
        if (changed)
            CabinetSelection.SaveSpots(_roomId, saved);
        RefreshHandles();
        _prompt?.OnPlacesChanged();
        _loader.RefreshSpots(e =>
        {
            RefreshHandles();
            _prompt?.OnPlacesChanged();
            PlacesChanged?.Invoke();
            done?.Invoke(e);
        });
    }

    /// <summary>Adds a place 1.6 m in front of the head, facing the head, on the floor.</summary>
    public void AddInFrontOfHead(Action<string, string> done)
    {
        if (Head() is not { } head)
        {
            done?.Invoke("The player cannot be found", "");
            return;
        }
        Vector3 forward = -head.GlobalBasis.Z;
        forward.Y = 0f;
        forward = forward.LengthSquared() > 1e-4f ? forward.Normalized() : Vector3.Forward;
        Vector3 headAt = head.GlobalPosition;
        Vector3 at = headAt + forward * 1.6f;
        float yaw = Mathf.Atan2(headAt.X - at.X, headAt.Z - at.Z);
        Add(new AnchorPose(at.X, at.Z, yaw), done);
    }

    /// <summary>The Cabinets page's "Update room": every changed place goes through Take and Leave.</summary>
    public void ApplyChooser(IReadOnlyDictionary<string, string> wanted, Action<string> done)
    {
        if (_board == null || _loader == null)
        {
            done?.Invoke("");
            return;
        }
        if (_loader.IsBusy)
        {
            done?.Invoke("Busy");
            return;
        }
        if (IsSharedGuest)
        {
            _places.GuestApplyChooser(wanted, done);
            return;
        }
        _batch = true;
        _batchErrors.Clear();
        var target = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (anchor, cabinet) in wanted)
            target[anchor] = cabinet;
        try
        {
            foreach (Claim claim in _board.Claims.Where(c => c.Owner == OwnerId).ToList())
            {
                if (target.TryGetValue(claim.Anchor, out string cabinet) && Same(cabinet, claim.Cabinet))
                    continue;
                Leave(claim.Cabinet, _ => { });
            }
            foreach (var (anchor, cabinet) in target)
            {
                if (!_own.ContainsKey(anchor) && !_added.ContainsKey(anchor))
                {
                    _batchErrors.Add("This place is gone");
                    continue;
                }
                Claim? claim = _board.ClaimAt(anchor);
                if (claim is { } here && Same(here.Cabinet, cabinet))
                    continue;
                Take(anchor, cabinet, _ => { });
            }
        }
        finally
        {
            _batch = false;
        }
        if (_batchErrors.Count > 0)
        {
            SyncClaimsFromArranged();
            RefreshHandles();
            done?.Invoke(_batchErrors[0]);
            return;
        }
        _loader.ApplySpotsFromAnchors(ClaimMap(), e =>
        {
            RefreshHandles();
            _prompt?.OnPlacesChanged();
            PlacesChanged?.Invoke();
            done?.Invoke(e);
        });
    }

    /// <summary>The Cabinets page's "Update room" in a room without places.</summary>
    public void ApplySelection(IEnumerable<string> ids, Action<string> done)
    {
        if (_loader == null)
        {
            done?.Invoke("");
            return;
        }
        if (_loader.IsBusy)
        {
            done?.Invoke("Busy");
            return;
        }
        if (IsSharedGuest)
        {
            _places.GuestApplySelection(ids, done);
            return;
        }
        _loader.ApplySelectionFromAnchors(ids, e =>
        {
            _prompt?.OnPlacesChanged();
            PlacesChanged?.Invoke();
            done?.Invoke(e);
        });
    }

    public void SetMoveMode(bool on)
    {
        if (_moveMode == on)
            return;
        _moveMode = on;
        if (on)
            _prompt?.Dismiss();
        else
        {
            foreach (AnchorHandle handle in _handles.Values)
            {
                if (IsInstanceValid(handle))
                    handle.CancelDrag();
            }
        }
        foreach (AnchorHandle handle in _handles.Values)
        {
            if (IsInstanceValid(handle))
                handle.RefreshLook();
        }
    }

    // ---- helpers used by the handles and the prompt ----------------------

    internal Anchor FindAnchor(string id)
    {
        if (_board == null)
            return null;
        foreach (Anchor anchor in _board.Anchors)
        {
            if (Same(anchor.Id, id))
                return anchor;
        }
        return null;
    }

    internal Claim? FindClaim(string id) => _board?.ClaimAt(id);

    internal Claim? FindClaimOf(string cabinet)
    {
        if (_board == null)
            return null;
        foreach (Claim claim in _board.Claims)
        {
            if (claim.Owner == OwnerId && Same(claim.Cabinet, cabinet))
                return claim;
        }
        return null;
    }

    internal bool IsTakenElsewhere(string cabinet, string placeId)
    {
        Claim? claim = FindClaimOf(cabinet);
        if (claim is { } here)
            return !Same(here.Anchor, placeId);
        return _loader != null && _loader.LoadedIds.Any(id => Same(id, cabinet));
    }

    internal float AnchorHeight(string id)
    {
        if (_own.TryGetValue(id, out CabinetSpot own) && IsInstanceValid(own))
            return own.GlobalPosition.Y;
        if (_added.TryGetValue(id, out CabinetSpot added) && IsInstanceValid(added))
            return added.GlobalPosition.Y;
        return 0f;
    }

    internal IReadOnlyList<string> LoadedCabinetIds() => _loader?.LoadedIds ?? Array.Empty<string>();

    internal string CheckMove(string id, AnchorPose pose)
    {
        if (_board == null)
            return "This place is gone";
        var trial = new AnchorBoard(_board.Room, _board.Floor, _board.Anchors);
        foreach (Claim claim in _board.Claims)
            trial.Take(claim.Owner, claim.Cabinet, claim.Width, claim.Anchor);
        return trial.Move(OwnerId, id, pose);
    }

    public void SetSavedText(string room, string text)
    {
        string key = AnchorsPrefix + room;
        if (string.IsNullOrEmpty(text))
            Config.Remove(key);
        else
            Config.Set(key, text);
        Config.Flush();
    }

    public string GetSavedText(string room) => Config.GetString(AnchorsPrefix + room, "");

    /// <summary>For tables and tests: reload the current room's saved places.</summary>
    public void ReloadPlaces()
    {
        RoomChanged(_roomId);
        _loader?.RefreshSpots(_ => { });
    }

    public string[] GetAnchorIds() => _board == null ? Array.Empty<string>() : _board.Anchors.Select(a => a.Id).ToArray();

    public AnchorHandle GetHandle(string id) => _handles.GetValueOrDefault(id);

    public Vector3 GetAnchorPosition(string id)
    {
        Anchor anchor = FindAnchor(id);
        return anchor == null ? Vector3.Zero : new Vector3(anchor.Pose.X, AnchorHeight(id), anchor.Pose.Z);
    }

    public float GetAnchorYaw(string id) => FindAnchor(id)?.Pose.Yaw ?? 0f;

    public bool IsTaken(string id) => FindClaim(id) != null;

    // ---- internals -------------------------------------------------------

    private AnchorBoard BuildOwnBoard()
    {
        var anchors = new List<Anchor>(_ownOrder.Count);
        foreach (CabinetSpot spot in _ownOrder)
        {
            if (!IsInstanceValid(spot))
                continue;
            spot.CaptureFirstPose();
            anchors.Add(new Anchor(spot.GetId(), SafeLabel(spot.GetLabel()), spot.FirstPose, Mathf.Clamp(spot.MaxWidth, 0f, 5f), false));
        }
        return new AnchorBoard(_roomId, _floor, anchors);
    }

    private void CreateAddedSpot(Anchor anchor)
    {
        if (_added.TryGetValue(anchor.Id, out CabinetSpot existing) && IsInstanceValid(existing))
            return;
        var spot = new CabinetSpot
        {
            Name = anchor.Id,
            SpotId = anchor.Id,
            Label = anchor.Label,
            MaxWidth = 0f,
            Position = new Vector3(anchor.Pose.X, 0f, anchor.Pose.Z),
            Rotation = new Vector3(0f, anchor.Pose.Yaw, 0f),
        };
        AddChild(spot);
        _added[anchor.Id] = spot;
    }

    private void DestroyAdded(string id)
    {
        if (!_added.Remove(id, out CabinetSpot spot) || !IsInstanceValid(spot))
            return;
        if (spot.GetParent() == this)
            RemoveChild(spot);
        spot.QueueFree();
    }

    private void DestroyAllAdded()
    {
        foreach (string id in _added.Keys.ToArray())
            DestroyAdded(id);
    }

    private void DestroyHandles()
    {
        foreach (AnchorHandle handle in _handles.Values)
        {
            if (!IsInstanceValid(handle))
                continue;
            if (handle.GetParent() == this)
                RemoveChild(handle);
            handle.QueueFree();
        }
        _handles.Clear();
    }

    private void RefreshHandles()
    {
        if (_board == null)
            return;
        var wanted = _board.Anchors.ToDictionary(a => a.Id, a => a, StringComparer.OrdinalIgnoreCase);
        foreach (string id in _handles.Keys.ToArray())
        {
            if (wanted.ContainsKey(id))
                continue;
            AnchorHandle old = _handles[id];
            if (IsInstanceValid(old))
            {
                if (old.GetParent() == this)
                    RemoveChild(old);
                old.QueueFree();
            }
            _handles.Remove(id);
        }
        foreach (Anchor anchor in _board.Anchors)
        {
            if (!_handles.TryGetValue(anchor.Id, out AnchorHandle handle) || !IsInstanceValid(handle))
            {
                handle = new AnchorHandle();
                handle.Bind(this, anchor.Id);
                AddChild(handle);
                _handles[anchor.Id] = handle;
            }
            handle.RefreshLook();
        }
    }

    internal CabinetSpot FindSpot(string id)
    {
        if (_own.TryGetValue(id, out CabinetSpot own) && IsInstanceValid(own))
            return own;
        if (_added.TryGetValue(id, out CabinetSpot added) && IsInstanceValid(added))
            return added;
        return null;
    }

    private Dictionary<string, string> ClaimMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (_board == null)
            return map;
        foreach (Claim claim in _board.Claims)
        {
            if (claim.Owner == OwnerId)
                map[claim.Anchor] = claim.Cabinet;
        }
        return map;
    }

    private AnchorPose AllowedPose(AnchorPose pose)
    {
        AnchorPose snapped = AnchorBoard.Snap(pose);
        float x = Mathf.Clamp(snapped.X, _floor.MinX, _floor.MaxX);
        float z = Mathf.Clamp(snapped.Z, _floor.MinZ, _floor.MaxZ);
        AnchorPose again = AnchorBoard.Snap(new AnchorPose(x, z, snapped.Yaw));
        return new AnchorPose(
            Mathf.Clamp(again.X, _floor.MinX, _floor.MaxX),
            Mathf.Clamp(again.Z, _floor.MinZ, _floor.MaxZ),
            again.Yaw);
    }

    private static AnchorPose PoseOf(Transform3D place)
    {
        Vector3 front = place.Basis.Z;
        front.Y = 0f;
        float yaw = front.LengthSquared() > 1e-6f ? Mathf.Atan2(front.X, front.Z) : 0f;
        return new AnchorPose(place.Origin.X, place.Origin.Z, yaw);
    }

    private XRCamera3D Head()
    {
        if (_head != null && IsInstanceValid(_head) && _head.IsInsideTree())
            return _head;
        _origin = NodeFinder.FindFirst<XROrigin3D>(GetTree().CurrentScene ?? GetTree().Root);
        _head = _origin == null ? null : NodeFinder.FindFirst<XRCamera3D>(_origin);
        return _head;
    }

    private static string SafeLabel(string value, int max = 64, bool trim = true)
    {
        value ??= "";
        if (trim)
            value = value.Trim();
        return value.Length <= max ? value : value[..max];
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool SamePose(AnchorPose a, AnchorPose b) =>
        Mathf.Abs(a.X - b.X) < 1e-4f && Mathf.Abs(a.Z - b.Z) < 1e-4f && Mathf.Abs(a.Yaw - b.Yaw) < 1e-4f;
}
