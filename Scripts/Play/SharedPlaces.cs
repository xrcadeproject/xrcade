using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Xrcade.Api;
using Xrcade.Cabinets;
using Xrcade.Settings;
using AnchorAnswer = Xrcade.Cabinets.AnchorShare.Answer;
using AnchorRequestKind = Xrcade.Cabinets.AnchorShare.Kind;

namespace Xrcade.Play;

/// <summary>
/// The thin node part between <see cref="PlayRoom"/> and <see cref="CabinetAnchors"/>: the opener
/// answers requests with its whole board, a guest sends requests and applies the boards it gets back.
/// The rules themselves are Godot-free in <see cref="AnchorShare"/>.
/// </summary>
public sealed partial class SharedPlaces : Node
{
    public enum Mode
    {
        Alone,
        Opener,
        Guest,
    }

    private sealed class GuestAction
    {
        public AnchorRequestKind Kind { get; init; }
        public string Cabinet { get; init; } = "";
        public AnchorPose Pose { get; init; }
        public Action<string> Done { get; init; }
        public Action<string, string> DoneAdd { get; init; }
    }

    /// <summary>A refused join changes the board's revision, which would let two refused guests wake each other for ever.</summary>
    private const double JoinAgainSeconds = 5;

    private PlayRoom _play;
    private CabinetAnchors _anchors;
    private CabinetLoader _loader;
    private AnchorShare.Host _host;
    private AnchorShare.Guest _guest;
    private Mode _mode = Mode.Alone;
    private double _time;
    private int _myNumber;
    private AnchorBoard _lastWireBoard;
    private int _lastWireRevision = -1;
    private string _hostRoomSeen = "";
    private int _hostRevisionSeen = -1;
    private string _joinAttemptedRoom = "";
    private int _joinAttemptedRevision = -2;
    private bool _joinInFlight;
    private double _joinAgainAt;
    private int _nextRequest = 1;
    private double _sharedGameCheck;
    private readonly HashSet<string> _releasingClaims = new(StringComparer.OrdinalIgnoreCase);

    public Mode CurrentMode => _mode;
    public bool Participating => _mode != Mode.Alone;
    public bool IsGuestMode => _mode == Mode.Guest;
    public bool IsOpenerMode => _mode == Mode.Opener;
    public int MyNumber => _myNumber;
    public bool PlayRoomShared => _play != null && _play.IsShared;

    internal void Bind(PlayRoom play, CabinetAnchors anchors, CabinetLoader loader)
    {
        _play = play;
        _anchors = anchors;
        _loader = loader;
        _anchors.BindShared(this);
        _play.Received += OnReceived;
        _play.PlayerLeft += OnPlayerLeft;
    }

    public override void _ExitTree()
    {
        if (_play == null)
            return;
        _play.Received -= OnReceived;
        _play.PlayerLeft -= OnPlayerLeft;
    }

    public override void _Process(double delta)
    {
        if (_play == null || _anchors == null)
            return;
        _time += delta;
        if (_play.MyId > 0)
            _myNumber = _play.MyId;

        if (_play.IsOpener)
        {
            SyncHost();
            if (_mode == Mode.Opener && _host != null && _host.JoinedCount == 0)
                RevertOpener();
            if (_anchors.ArrangedForRoom && _play.IsShared && _anchors.Board != null
                && (!ReferenceEquals(_lastWireBoard, _anchors.Board) || _lastWireRevision != _anchors.Board.Revision))
            {
                _lastWireBoard = _anchors.Board;
                _lastWireRevision = _anchors.Board.Revision;
                SendAnswer(new AnchorAnswer { Number = 0, To = 0, Reason = "", Board = _anchors.Board }, 0);
            }
            return;
        }

        if (_play.IsGuest)
        {
            if (!_play.IsShared)
            {
                if (_mode == Mode.Guest || _guest != null)
                    LeaveSharedGuest();
                return;
            }
            TickGuest();
            if (_mode == Mode.Guest)
            {
                if ((_sharedGameCheck += delta) >= 0.25)
                {
                    _sharedGameCheck = 0;
                    _anchors.SharedGameTick(ReleaseSharedGameClaim);
                }
                return;
            }
            TryJoin();
            return;
        }

        // Outside a play room.
        if (_mode == Mode.Guest || _guest != null)
            LeaveSharedGuest();
        else if (_mode == Mode.Opener)
        {
            _mode = Mode.Alone;
            _anchors.ReclaimOwn(_myNumber > 0 ? _myNumber : 1);
        }
        _host = null;
        _joinAgainAt = 0;
        _joinInFlight = false;
        _hostRoomSeen = "";
        _hostRevisionSeen = -1;
        _joinAttemptedRoom = "";
        _joinAttemptedRevision = -2;
    }

    // ---- messages ---------------------------------------------------------

    private void OnReceived(Player player, Topic topic, BinaryReader from)
    {
        if (topic != Topic.Anchors || player == null)
            return;
        try
        {
            if (_play.IsOpener)
            {
                if (!AnchorShare.Request.TryRead(from, out AnchorShare.Request request))
                {
                    PlayRoom.Log($"a broken places request from {player.Name}", true);
                    return;
                }
                HandleRequest(player, request);
            }
            else if (_play.IsGuest && player.Id == 1)
            {
                if (!AnchorShare.Answer.TryRead(from, out AnchorShare.Answer answer))
                {
                    PlayRoom.Log($"a broken places answer from {player.Name}", true);
                    return;
                }
                HandleAnswer(answer);
            }
        }
        catch (Exception e)
        {
            PlayRoom.Log($"a broken places message from {player.Name}: {e.Message}", true);
        }
    }

    private void OnPlayerLeft(Player player)
    {
        if (_play == null || _anchors == null || !_play.IsOpener || player == null)
            return;
        SyncHost();
        if (_host == null)
            return;
        AnchorShare.Host.Reply reply = _host.PlayerLeft(player.Id);
        bool changed = false;
        if (reply != null && reply.BoardChanged)
        {
            _anchors.ApplyHostBoard(reply.Board, true);
            _anchors.SaveSharedBoard();
            changed = true;
        }
        if (_mode == Mode.Opener && _host.JoinedCount == 0)
        {
            RevertOpener();
            changed = true;
        }
        if (changed && _play.IsShared)
        {
            var update = new AnchorAnswer { Number = 0, To = 0, Reason = "", Board = _anchors.Board };
            SendAnswer(update, 0);
            _lastWireBoard = _anchors.Board;
            _lastWireRevision = _anchors.Board.Revision;
        }
    }

    private void SendAnswer(AnchorAnswer answer, int to)
    {
        if (_play == null || answer == null || answer.Board == null)
            return;
        _play.Send(Topic.Anchors, to, true, w => answer.Write(w));
    }

    // ---- opener -----------------------------------------------------------

    private void SyncHost()
    {
        AnchorBoard board = _anchors?.Board;
        if (board == null || _play == null)
            return;
        if (_host == null)
            _host = new AnchorShare.Host(board);
        else if (!ReferenceEquals(_host.Board, board) || !Same(_host.Room, board.Room))
        {
            if (!Same(_host.Room, board.Room))
            {
                _host.Reset(board);
                if (_mode == Mode.Opener)
                {
                    int previous = _myNumber > 0 ? _myNumber : 1;
                    _mode = Mode.Alone;
                    _anchors.ReclaimOwn(previous);
                }
            }
            else
                _host.Sync(board);
        }
    }

    private void HandleRequest(Player player, AnchorShare.Request request)
    {
        SyncHost();
        if (_host == null)
            return;
        int my = _play.MyId > 0 ? _play.MyId : 1;
        _myNumber = my;
        if (request.Kind == AnchorRequestKind.Join && Same(request.Room, _anchors.RoomId) && _mode == Mode.Alone)
        {
            _mode = Mode.Opener;
            _anchors.ReclaimOwn(CabinetAnchors.LocalOwner);
        }

        AnchorShare.Host.Reply reply = _host.Receive(player.Id, request, _time);
        if (reply == null || reply.Dropped)
        {
            if (_mode == Mode.Opener && _host.JoinedCount == 0)
                RevertOpener();
            return;
        }

        if (reply.BoardChanged || !ReferenceEquals(reply.Board, _anchors.Board))
        {
            _anchors.ApplyHostBoard(reply.Board, reply.BoardChanged);
            if (reply.BoardChanged)
                _anchors.SaveSharedBoard();
        }
        bool reverted = false;
        if (_mode == Mode.Opener && _host.JoinedCount == 0)
        {
            RevertOpener();
            reverted = true;
        }

        AnchorAnswer answer = reply.Answer;
        if (reverted && !ReferenceEquals(answer.Board, _anchors.Board))
            answer = new AnchorAnswer { Number = answer.Number, To = answer.To, Reason = answer.Reason, Board = _anchors.Board };
        bool broadcast = reply.BoardChanged || reverted || answer.Reason.Length == 0;
        SendAnswer(answer, broadcast ? 0 : answer.To);
        if (broadcast)
        {
            _lastWireBoard = _anchors.Board;
            _lastWireRevision = _anchors.Board.Revision;
        }
    }

    private void RevertOpener()
    {
        int previous = _myNumber > 0 ? _myNumber : 1;
        _mode = Mode.Alone;
        _anchors.ReclaimOwn(previous);
    }

    // ---- guest ------------------------------------------------------------

    private void TickGuest()
    {
        if (_guest == null)
            return;
        foreach (AnchorShare.Guest.TimedOut timed in _guest.Tick(_time))
        {
            GuestAction action = timed.Pending.State as GuestAction;
            if (timed.Pending.Kind == AnchorRequestKind.Join)
            {
                _joinInFlight = false;
                if (_mode == Mode.Guest)
                {
                    LeaveSharedGuest();
                    action?.Done?.Invoke(timed.Reason);
                }
                else
                {
                    _joinAttemptedRoom = _anchors.RoomId;
                    _joinAttemptedRevision = _hostRevisionSeen;
                    action?.Done?.Invoke(timed.Reason);
                }
                continue;
            }
            CompleteAction(action, timed.Reason, null, null);
        }
    }

    private void HandleAnswer(AnchorAnswer answer)
    {
        AnchorBoard received = answer.Board;
        if (received != null)
        {
            if (!Same(received.Room, _hostRoomSeen))
            {
                _hostRoomSeen = received.Room;
                _hostRevisionSeen = received.Revision;
                _joinAttemptedRoom = "";
                _joinAttemptedRevision = -2;
            }
            if (received.Revision > _hostRevisionSeen)
                _hostRevisionSeen = received.Revision;
        }
        if (_guest == null)
            return;
        AnchorShare.Guest.Outcome outcome = _guest.Receive(answer, _time);
        if (outcome == null)
            return;

        GuestAction action = outcome.Completed?.State as GuestAction;
        if (outcome.LeftRoom)
        {
            string reason = outcome.Reason.Length > 0 ? outcome.Reason : AnchorShare.NoAnswer;
            LeaveSharedGuest();
            CompleteAction(action, reason, null, null);
            return;
        }

        if (outcome.Completed != null && outcome.Completed.Kind == AnchorRequestKind.Join)
        {
            _joinInFlight = false;
            string reason = outcome.Reason ?? "";
            if (outcome.JoinSucceeded && outcome.Applied != null)
            {
                _mode = Mode.Guest;
                _loader?.ShowSharedProblem("");
                _anchors.ApplySharedBoard(outcome.Applied, AnchorRequestKind.Join, "", action?.Done);
                return;
            }
            if (_mode == Mode.Guest)
            {
                string hostRoom = _hostRoomSeen;
                int hostRevision = _hostRevisionSeen;
                LeaveSharedGuest();
                _hostRoomSeen = hostRoom;
                _hostRevisionSeen = hostRevision;
            }
            if (reason == AnchorShare.NoRoom)
                _loader?.ShowSharedProblem(AnchorShare.NoRoom);
            _joinAgainAt = _time + JoinAgainSeconds;
            _joinAttemptedRoom = _anchors.RoomId;
            _joinAttemptedRevision = _hostRevisionSeen;
            action?.Done?.Invoke(reason);
            return;
        }

        if (_mode != Mode.Guest)
            return;
        bool hasPending = outcome.Completed != null;
        if (outcome.Applied != null)
        {
            AnchorRequestKind? kind = hasPending ? action?.Kind : null;
            string leftCabinet = action?.Kind == AnchorRequestKind.Leave ? action.Cabinet : "";
            Action<string> after = hasPending
                ? error => CompleteAction(action, error, outcome.Before, outcome.Applied)
                : null;
            _anchors.ApplySharedBoard(outcome.Applied, kind, leftCabinet, after);
        }
        else if (hasPending)
        {
            _anchors.RefreshSharedHandles();
            CompleteAction(action, outcome.Reason ?? "", outcome.Before, _anchors.Board);
        }
    }

    private void CompleteAction(GuestAction action, string error, AnchorBoard before, AnchorBoard after)
    {
        if (action == null)
            return;
        error ??= "";
        if (action.Kind == AnchorRequestKind.Add)
        {
            string newAnchor = error.Length == 0 ? NewAnchorId(before, after, action.Pose) : "";
            action.DoneAdd?.Invoke(error, newAnchor);
        }
        else
            action.Done?.Invoke(error);
    }

    private static string NewAnchorId(AnchorBoard before, AnchorBoard after, AnchorPose pose)
    {
        if (after == null)
            return "";
        var old = new HashSet<string>(before?.Anchors.Select(a => a.Id) ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        string first = "";
        foreach (Anchor anchor in after.Anchors)
        {
            if (anchor.Added && !old.Contains(anchor.Id))
            {
                if (first.Length == 0)
                    first = anchor.Id;
                if (MathF.Abs(anchor.Pose.X - pose.X) < 1e-3f && MathF.Abs(anchor.Pose.Z - pose.Z) < 1e-3f)
                    return anchor.Id;
            }
        }
        return first;
    }

    private void TryJoin()
    {
        if (_mode != Mode.Alone || _play == null || !_play.IsGuest || !_play.IsShared)
            return;
        if (_anchors == null || !_anchors.ArrangedForRoom)
            return;
        if (_joinInFlight || _time < _joinAgainAt)
            return;
        string room = _anchors.RoomId;
        if (room.Length == 0)
            return;
        if (_hostRoomSeen.Length > 0 && !Same(_hostRoomSeen, room))
            return;
        if (_joinAttemptedRoom == room && _joinAttemptedRevision >= _hostRevisionSeen)
            return;
        if (_myNumber <= 0)
            return;
        if (_guest == null || _guest.MyNumber != _myNumber)
            _guest = new AnchorShare.Guest(_myNumber, _nextRequest);
        _joinAttemptedRoom = room;
        _joinAttemptedRevision = _hostRevisionSeen;
        _joinInFlight = true;
        AnchorShare.Request request = _guest.BeginJoin(room, JoinCabinets(), null, _time);
        _play.Send(Topic.Anchors, 1, true, w => request.Write(w));
    }

    private AnchorShare.SharedCabinet[] JoinCabinets()
    {
        if (_loader == null)
            return Array.Empty<AnchorShare.SharedCabinet>();
        var list = new List<AnchorShare.SharedCabinet>();
        AnchorBoard board = _anchors.Board;
        foreach (string id in _loader.LoadedIds)
        {
            if (SharedHostOf(id) > 0)
                continue;
            float width = CabinetRegistry.Find(id)?.Width ?? 0f;
            string wished = board?.ClaimOf(_anchors.OwnerNumber, id)?.Anchor ?? "";
            list.Add(new AnchorShare.SharedCabinet(id, width, wished));
        }
        return list.ToArray();
    }

    private void LeaveSharedGuest()
    {
        bool wasGuest = _mode == Mode.Guest;
        _mode = Mode.Alone;
        if (_guest != null)
        {
            foreach (AnchorShare.Guest.TimedOut timed in _guest.Cancel(AnchorShare.NoAnswer))
                CompleteAction(timed.Pending.State as GuestAction, timed.Reason, null, null);
            _nextRequest = _guest.NextRequest;
            _guest = null;
        }
        _loader?.ShowSharedProblem("");
        _joinInFlight = false;
        _releasingClaims.Clear();
        _sharedGameCheck = 0;
        if (wasGuest)
            _anchors.LeaveSharedLayout();
    }

    private void ReleaseSharedGameClaim(string cabinet)
    {
        if (_mode != Mode.Guest || _guest == null || !_guest.Joined)
            return;
        if (!_releasingClaims.Add(cabinet))
            return;
        SendGuestLeave(cabinet, _ => _releasingClaims.Remove(cabinet));
    }

    // ---- calls from CabinetAnchors as a guest ----------------------------

    private bool EnsureGuest(Action<string> done)
    {
        if (_mode == Mode.Guest && _guest != null && _guest.Joined)
            return true;
        done?.Invoke(AnchorShare.NotJoined);
        return false;
    }

    internal void GuestMove(string anchor, AnchorPose pose, Action<string> done)
    {
        if (!EnsureGuest(done))
            return;
        var action = new GuestAction { Kind = AnchorRequestKind.Move, Done = done };
        AnchorShare.Request request = _guest.BeginMove(_anchors.RoomId, anchor, pose, action, _time);
        _play.Send(Topic.Anchors, 1, true, w => request.Write(w));
    }

    internal void GuestTake(string anchor, string cabinet, float width, Action<string> done)
    {
        if (!EnsureGuest(done))
            return;
        SendGuestClaim(anchor, cabinet, width, done);
    }

    private void SendGuestClaim(string anchor, string cabinet, float width, Action<string> done)
    {
        if (_mode != Mode.Guest || _guest == null)
        {
            done?.Invoke(AnchorShare.NotJoined);
            return;
        }
        var action = new GuestAction { Kind = AnchorRequestKind.Claim, Done = done };
        AnchorShare.Request request = _guest.BeginClaim(_anchors.RoomId, anchor, cabinet, width, action, _time);
        _play.Send(Topic.Anchors, 1, true, w => request.Write(w));
    }

    internal void GuestLeave(string cabinet, Action<string> done)
    {
        if (!EnsureGuest(done))
            return;
        SendGuestLeave(cabinet, done);
    }

    private void SendGuestLeave(string cabinet, Action<string> done)
    {
        if (_mode != Mode.Guest || _guest == null)
        {
            done?.Invoke(AnchorShare.NotJoined);
            return;
        }
        var action = new GuestAction { Kind = AnchorRequestKind.Leave, Cabinet = cabinet, Done = done };
        AnchorShare.Request request = _guest.BeginLeave(_anchors.RoomId, cabinet, action, _time);
        _play.Send(Topic.Anchors, 1, true, w => request.Write(w));
    }

    internal void GuestAdd(AnchorPose pose, Action<string, string> done)
    {
        if (_mode != Mode.Guest || _guest == null || !_guest.Joined)
        {
            done?.Invoke(AnchorShare.NotJoined, "");
            return;
        }
        var action = new GuestAction { Kind = AnchorRequestKind.Add, Pose = pose, DoneAdd = done };
        AnchorShare.Request request = _guest.BeginAdd(_anchors.RoomId, pose, action, _time);
        _play.Send(Topic.Anchors, 1, true, w => request.Write(w));
    }

    internal void GuestRemove(string anchor, Action<string> done)
    {
        if (!EnsureGuest(done))
            return;
        var action = new GuestAction { Kind = AnchorRequestKind.Remove, Done = done };
        AnchorShare.Request request = _guest.BeginRemove(_anchors.RoomId, anchor, action, _time);
        _play.Send(Topic.Anchors, 1, true, w => request.Write(w));
    }

    internal void GuestApplyChooser(IReadOnlyDictionary<string, string> wanted, Action<string> done)
    {
        if (!EnsureGuest(done))
            return;
        AnchorBoard board = _anchors.Board;
        if (board == null)
        {
            done?.Invoke("This place is gone");
            return;
        }
        var target = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (anchor, cabinet) in wanted)
            target[anchor] = cabinet;
        var wantedCabinets = new HashSet<string>(target.Values, StringComparer.OrdinalIgnoreCase);
        var ops = new List<(AnchorRequestKind Kind, string Anchor, string Cabinet, float Width)>();
        string firstError = "";
        foreach (Claim claim in board.Claims.Where(c => c.Owner == _myNumber).ToList())
        {
            if (wantedCabinets.Contains(claim.Cabinet))
                continue;
            ops.Add((AnchorRequestKind.Leave, "", claim.Cabinet, 0));
        }
        foreach (var (anchor, cabinet) in target)
        {
            if (_anchors.FindAnchor(anchor) == null)
            {
                if (firstError.Length == 0)
                    firstError = "This place is gone";
                continue;
            }
            CabinetInfo info = CabinetRegistry.Find(cabinet);
            if (info == null || !info.Available)
            {
                if (firstError.Length == 0)
                    firstError = "That cabinet is not here";
                continue;
            }
            Claim? current = board.ClaimAt(anchor);
            if (current is { } here && here.Owner == _myNumber && Same(here.Cabinet, cabinet))
                continue;
            ops.Add((AnchorRequestKind.Claim, anchor, cabinet, info.Width));
        }
        if (ops.Count == 0)
        {
            done?.Invoke(firstError);
            return;
        }
        void Next(int index)
        {
            if (index >= ops.Count)
            {
                done?.Invoke(firstError);
                return;
            }
            var op = ops[index];
            Action<string> step = error =>
            {
                if (firstError.Length == 0 && error.Length > 0)
                    firstError = error;
                Next(index + 1);
            };
            if (op.Kind == AnchorRequestKind.Leave)
                SendGuestLeave(op.Cabinet, step);
            else
                SendGuestClaim(op.Anchor, op.Cabinet, op.Width, step);
        }
        Next(0);
    }

    internal void GuestApplySelection(IEnumerable<string> ids, Action<string> done)
    {
        if (_mode != Mode.Guest || _guest == null)
        {
            done?.Invoke(AnchorShare.NotJoined);
            return;
        }
        if (_joinInFlight || _guest.JoinPending)
        {
            done?.Invoke("Busy");
            return;
        }
        string[] wanted = CabinetLoader.KnownIds(ids);
        _loader.ApplySelectionFromAnchors(wanted, error =>
        {
            if (error.Length > 0)
            {
                done?.Invoke(error);
                return;
            }
            if (_mode != Mode.Guest || _guest == null)
            {
                done?.Invoke("");
                return;
            }
            var action = new GuestAction { Kind = AnchorRequestKind.Join, Done = done };
            AnchorShare.Request request = _guest.BeginJoin(_anchors.RoomId, JoinCabinets(), action, _time);
            _joinInFlight = true;
            _play.Send(Topic.Anchors, 1, true, w => request.Write(w));
        }, save: false);
    }

    // ---- hooks from CabinetAnchors ---------------------------------------

    internal void OnRoomChanging(string room)
    {
        if (_mode == Mode.Opener)
        {
            _mode = Mode.Alone;
            _host?.Reset(null);
        }
        if (_mode == Mode.Guest)
            _mode = Mode.Alone;
        if (_guest != null)
        {
            foreach (AnchorShare.Guest.TimedOut timed in _guest.Cancel(AnchorShare.NoAnswer))
                CompleteAction(timed.Pending.State as GuestAction, timed.Reason, null, null);
            _nextRequest = _guest.NextRequest;
            _guest = null;
            _loader?.ShowSharedProblem("");
            _joinInFlight = false;
            _releasingClaims.Clear();
        }
        _joinAgainAt = 0;
        _joinAttemptedRoom = "";
        _joinAttemptedRevision = -2;
        _hostRoomSeen = "";
        _hostRevisionSeen = -1;
    }

    internal void OnBoardReplaced(AnchorBoard board)
    {
        _host?.Sync(board);
    }

    internal void OnAnchorRemoved(string anchor) => _host?.RemoveGuestAnchor(anchor);

    internal bool IsGuestAnchor(string anchor) => _host != null && _host.IsGuestAnchor(anchor);

    private static int SharedHostOf(string id)
    {
        if (id.Length > 0 && XRCadeApi.Instance?.GetCabinet(id) is { } node
            && NodeFinder.FindFirst<ISharedGame>(node) is { HasGame: false, Host: not null } shared)
            return shared.Host.Id;
        return 0;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
