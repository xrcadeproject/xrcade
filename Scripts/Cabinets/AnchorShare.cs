using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Xrcade.Cabinets;

/// <summary>
/// Movable places shared by the players of one play room. No Godot types, no network:
/// the opener applies requests to its board and answers with the whole board, a guest keeps
/// its pending requests, checks revisions and times out by a clock that is passed in.
/// See tests/Anchors.Tests.
/// </summary>
public static class AnchorShare
{
    public const int MostRequestsPerSecond = 20;
    public const int MostCabinets = 64;
    public const double TimeoutSeconds = 3;
    public const string NoAnswer = "No answer from the other player";
    public const string NoRoom = "No room for your cabinets here";
    public const string OtherRoom = "Another room";
    public const string Taken = "This place is taken";
    public const string OnlyOpenerReset = "Only the player who opened the room can do this";
    public const string GuestCabinetHere = "Another player's cabinet stands here";
    public const string NotJoined = "Not in this room";

    private const int LongestText = 64, LongestTextBytes = LongestText * 4;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public enum Kind : byte
    {
        Join = 1,
        Claim = 2,
        Leave = 3,
        Move = 4,
        Add = 5,
        Remove = 6,
    }

    public readonly record struct SharedCabinet(string Id, float Width, string Wished);

    /// <summary>Guest to opener. One asking number matches the answer; the room is the world id.</summary>
    public sealed class Request
    {
        public int Number { get; set; }
        public string Room { get; set; } = "";
        public Kind Kind { get; set; }
        public string Anchor { get; set; } = "";
        public string Cabinet { get; set; } = "";
        public float Width { get; set; }
        public AnchorPose Pose { get; set; }
        public SharedCabinet[] Cabinets { get; set; } = Array.Empty<SharedCabinet>();

        public void Write(BinaryWriter to)
        {
            to.Write(Number);
            to.Write(Room ?? "");
            to.Write((byte)Kind);
            switch (Kind)
            {
                case Kind.Join:
                    var cabinets = Cabinets ?? Array.Empty<SharedCabinet>();
                    to.Write((byte)Math.Min(cabinets.Length, MostCabinets));
                    foreach (SharedCabinet cabinet in cabinets.Take(MostCabinets))
                    {
                        to.Write(cabinet.Id ?? "");
                        to.Write(cabinet.Width);
                        to.Write(cabinet.Wished ?? "");
                    }
                    break;
                case Kind.Claim:
                    to.Write(Anchor ?? "");
                    to.Write(Cabinet ?? "");
                    to.Write(Width);
                    break;
                case Kind.Leave:
                    to.Write(Cabinet ?? "");
                    break;
                case Kind.Move:
                    to.Write(Anchor ?? "");
                    to.Write(Pose.X);
                    to.Write(Pose.Z);
                    to.Write(Pose.Yaw);
                    break;
                case Kind.Add:
                    to.Write(Pose.X);
                    to.Write(Pose.Z);
                    to.Write(Pose.Yaw);
                    break;
                case Kind.Remove:
                    to.Write(Anchor ?? "");
                    break;
            }
        }

        public static bool TryRead(BinaryReader from, out Request request)
        {
            request = null;
            if (from == null)
                return false;
            try
            {
                var read = new Request
                {
                    Number = from.ReadInt32(),
                    Room = ReadText(from),
                };
                byte kind = from.ReadByte();
                if (kind < (byte)Kind.Join || kind > (byte)Kind.Remove)
                    return false;
                read.Kind = (Kind)kind;
                switch (read.Kind)
                {
                    case Kind.Join:
                        int count = from.ReadByte();
                        if (count > MostCabinets)
                            return false;
                        var cabinets = new SharedCabinet[count];
                        for (int i = 0; i < count; i++)
                        {
                            string id = ReadText(from);
                            float width = from.ReadSingle();
                            string wished = ReadText(from);
                            cabinets[i] = new SharedCabinet(id, width, wished);
                        }
                        read.Cabinets = cabinets;
                        break;
                    case Kind.Claim:
                        read.Anchor = ReadText(from);
                        read.Cabinet = ReadText(from);
                        read.Width = from.ReadSingle();
                        break;
                    case Kind.Leave:
                        read.Cabinet = ReadText(from);
                        break;
                    case Kind.Move:
                        read.Anchor = ReadText(from);
                        read.Pose = new AnchorPose(from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
                        break;
                    case Kind.Add:
                        read.Pose = new AnchorPose(from.ReadSingle(), from.ReadSingle(), from.ReadSingle());
                        break;
                    case Kind.Remove:
                        read.Anchor = ReadText(from);
                        break;
                }
                if (!AtEnd(from))
                    return false;
                request = read;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>Opener to guests: the whole board and which request it answers, for whom, and why.</summary>
    public sealed class Answer
    {
        public int Number { get; set; }
        public int To { get; set; }
        public string Reason { get; set; } = "";
        public AnchorBoard Board { get; set; }

        public void Write(BinaryWriter to)
        {
            Board.Write(to);
            to.Write(Number);
            to.Write(To);
            to.Write(Reason ?? "");
        }

        public static bool TryRead(BinaryReader from, out Answer answer)
        {
            answer = null;
            if (from == null)
                return false;
            try
            {
                var read = new Answer { Board = AnchorBoard.Read(from) };
                read.Number = from.ReadInt32();
                read.To = from.ReadInt32();
                read.Reason = ReadText(from);
                if (!AtEnd(from))
                    return false;
                answer = read;
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>The opener's side: requests in, answers out.</summary>
    public sealed class Host
    {
        private sealed class Memory
        {
            public readonly Dictionary<int, string> Reasons = new();
            public readonly Queue<int> Order = new();
        }

        private readonly Dictionary<int, Queue<double>> _times = new();
        private readonly Dictionary<int, Memory> _answered = new();
        private readonly HashSet<int> _joined = new();
        private readonly Dictionary<string, int> _guestAdded = new(StringComparer.OrdinalIgnoreCase);

        public AnchorBoard Board { get; private set; }
        public string Room => Board?.Room ?? "";
        public int JoinedCount => _joined.Count;
        public bool IsGuestAnchor(string id) => id != null && _guestAdded.ContainsKey(id);

        public sealed class Reply
        {
            public Answer Answer { get; init; }
            public AnchorBoard Board { get; init; }
            public bool BoardChanged { get; init; }
            public bool Dropped { get; init; }
        }

        private static readonly Reply Dropped = new() { Dropped = true };

        public Host(AnchorBoard board)
        {
            Board = board;
        }

        /// <summary>Keeps the same board object the node part changed locally.</summary>
        public void Sync(AnchorBoard board)
        {
            Board = board;
            if (board == null)
            {
                _guestAdded.Clear();
                return;
            }
            foreach (string id in _guestAdded.Keys.ToArray())
            {
                if (FindAnchor(board, id) == null)
                    _guestAdded.Remove(id);
            }
        }

        /// <summary>The opener changed the room or reset the places: the old room's guests are gone.</summary>
        public void Reset(AnchorBoard board)
        {
            Board = board;
            _joined.Clear();
            _guestAdded.Clear();
            _answered.Clear();
            _times.Clear();
        }

        public void RemoveGuestAnchor(string id) => _guestAdded.Remove(id);

        public bool IsJoined(int player) => _joined.Contains(player);

        public Reply Receive(int from, Request request, double now)
        {
            if (request == null || Board == null || request.Kind < Kind.Join || request.Kind > Kind.Remove)
                return Dropped;
            if (!Allowed(from, now))
                return Dropped;
            if (_answered.TryGetValue(from, out Memory memory) && memory.Reasons.TryGetValue(request.Number, out string previous))
            {
                return new Reply
                {
                    Answer = new Answer { Number = request.Number, To = from, Reason = previous, Board = Board },
                    Board = Board,
                    BoardChanged = false,
                };
            }

            if (!Same(request.Room, Board.Room))
            {
                bool released = Release(from);
                _joined.Remove(from);
                Remember(from, request.Number, OtherRoom);
                return new Reply
                {
                    Answer = new Answer { Number = request.Number, To = from, Reason = OtherRoom, Board = Board },
                    Board = Board,
                    BoardChanged = released,
                };
            }

            if (request.Kind == Kind.Join)
                return Join(from, request);

            if (!_joined.Contains(from))
            {
                Remember(from, request.Number, NotJoined);
                return new Reply
                {
                    Answer = new Answer { Number = request.Number, To = from, Reason = NotJoined, Board = Board },
                    Board = Board,
                    BoardChanged = false,
                };
            }

            int before = Board.Revision;
            string error = "";
            switch (request.Kind)
            {
                case Kind.Claim:
                    Claim? beforeClaim = Board.ClaimOf(from, request.Cabinet ?? "");
                    error = string.IsNullOrEmpty(request.Cabinet)
                        ? "That cabinet has no name"
                        : Board.Take(from, request.Cabinet, request.Width, request.Anchor ?? "");
                    if (error == "Another player has this place")
                        error = Taken;
                    if (error.Length == 0)
                        PruneFreeGuestAnchor(beforeClaim?.Anchor);
                    break;
                case Kind.Leave:
                    Claim? beforeLeave = Board.ClaimOf(from, request.Cabinet ?? "");
                    Board.Leave(from, request.Cabinet ?? "");
                    PruneFreeGuestAnchor(beforeLeave?.Anchor);
                    break;
                case Kind.Move:
                    error = Board.Move(from, request.Anchor ?? "", request.Pose);
                    if (error == "Another player has this place")
                        error = Taken;
                    break;
                case Kind.Add:
                    if (!Finite(request.Pose))
                        error = "That is not a place";
                    else if (!Inside(Board.Floor, request.Pose))
                        error = "Outside of the room";
                    else
                    {
                        error = Board.Add(request.Pose, out string added);
                        if (error.Length == 0)
                            _guestAdded[added] = from;
                    }
                    break;
                case Kind.Remove:
                    string anchor = request.Anchor ?? "";
                    error = Board.Remove(anchor);
                    if (error.Length == 0)
                        _guestAdded.Remove(anchor);
                    break;
            }
            bool changed = Board.Revision != before;
            Remember(from, request.Number, error);
            return new Reply
            {
                Answer = new Answer { Number = request.Number, To = from, Reason = error, Board = Board },
                Board = Board,
                BoardChanged = changed,
            };
        }

        public Reply PlayerLeft(int player)
        {
            _times.Remove(player);
            _answered.Remove(player);
            _joined.Remove(player);
            if (Board == null)
                return new Reply { Answer = null, Board = null, BoardChanged = false };
            bool changed = Release(player);
            return changed
                ? new Reply { Answer = new Answer { Number = 0, To = 0, Reason = "", Board = Board }, Board = Board, BoardChanged = true }
                : new Reply { Answer = null, Board = Board, BoardChanged = false };
        }

        private Reply Join(int from, Request request)
        {
            AnchorBoard trial = Clone(Board);
            var guestAdded = new Dictionary<string, int>(_guestAdded, StringComparer.OrdinalIgnoreCase);
            trial.LeaveAll(from);
            foreach (var (id, owner) in guestAdded.ToArray())
            {
                if (owner == from && trial.ClaimAt(id) == null
                    && (trial.Remove(id).Length == 0 || FindAnchor(trial, id) == null))
                    guestAdded.Remove(id);
            }

            var before = new HashSet<string>(trial.Anchors.Select(a => a.Id), StringComparer.OrdinalIgnoreCase);
            bool placed = true;
            foreach (SharedCabinet cabinet in request.Cabinets ?? Array.Empty<SharedCabinet>())
            {
                if (string.IsNullOrEmpty(cabinet.Id))
                {
                    placed = false;
                    break;
                }
                string wished = cabinet.Wished ?? "";
                bool took = false;
                if (wished.Length > 0 && FindAnchor(trial, wished) is { } target)
                    took = trial.Take(from, cabinet.Id, cabinet.Width, target.Id).Length == 0;
                if (took)
                    continue;
                Anchor nearAnchor = FindAnchor(trial, wished);
                AnchorPose near = nearAnchor != null ? nearAnchor.Pose : Center(trial.Floor);
                if (trial.Place(from, cabinet.Id, cabinet.Width, near).Length > 0)
                {
                    placed = false;
                    break;
                }
            }

            if (!placed)
            {
                _joined.Remove(from);
                bool released = Release(from);
                Remember(from, request.Number, NoRoom);
                return new Reply
                {
                    Answer = new Answer { Number = request.Number, To = from, Reason = NoRoom, Board = Board },
                    Board = Board,
                    BoardChanged = released,
                };
            }

            foreach (Anchor anchor in trial.Anchors)
            {
                if (anchor.Added && !before.Contains(anchor.Id))
                    guestAdded[anchor.Id] = from;
            }
            Board = trial;
            _guestAdded.Clear();
            foreach (var (id, owner) in guestAdded)
                _guestAdded[id] = owner;
            _joined.Add(from);
            Remember(from, request.Number, "");
            return new Reply
            {
                Answer = new Answer { Number = request.Number, To = from, Reason = "", Board = Board },
                Board = Board,
                BoardChanged = true,
            };
        }

        private bool Release(int player)
        {
            if (Board == null)
                return false;
            var claimed = new HashSet<string>(
                Board.Claims.Where(c => c.Owner == player).Select(c => c.Anchor),
                StringComparer.OrdinalIgnoreCase);
            AnchorBoard trial = Clone(Board);
            bool changed = trial.LeaveAll(player);
            foreach (var (id, owner) in _guestAdded.ToArray())
            {
                if (trial.ClaimAt(id) != null)
                    continue;
                if (owner != player && !claimed.Contains(id))
                    continue;
                if (trial.Remove(id).Length == 0 || FindAnchor(trial, id) == null)
                {
                    _guestAdded.Remove(id);
                    changed = true;
                }
            }
            if (changed)
                Board = trial;
            return changed;
        }

        private void PruneFreeGuestAnchor(string anchor)
        {
            if (string.IsNullOrEmpty(anchor) || !_guestAdded.ContainsKey(anchor))
                return;
            if (Board.ClaimAt(anchor) != null)
                return;
            if (Board.Remove(anchor).Length == 0 || FindAnchor(Board, anchor) == null)
                _guestAdded.Remove(anchor);
        }

        private bool Allowed(int player, double now)
        {
            if (!_times.TryGetValue(player, out Queue<double> times))
                _times[player] = times = new Queue<double>();
            while (times.Count > 0 && now - times.Peek() >= 1.0)
                times.Dequeue();
            if (times.Count >= MostRequestsPerSecond)
                return false;
            times.Enqueue(now);
            return true;
        }

        private void Remember(int player, int number, string reason)
        {
            if (!_answered.TryGetValue(player, out Memory memory))
                _answered[player] = memory = new Memory();
            if (memory.Reasons.ContainsKey(number))
                memory.Reasons[number] = reason;
            else
            {
                memory.Reasons[number] = reason;
                memory.Order.Enqueue(number);
                while (memory.Order.Count > 64)
                    memory.Reasons.Remove(memory.Order.Dequeue());
            }
        }

        private static AnchorBoard Clone(AnchorBoard board)
        {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, true))
                board.Write(writer);
            stream.Position = 0;
            using var reader = new BinaryReader(stream, Encoding.UTF8);
            return AnchorBoard.Read(reader);
        }

        private static Anchor FindAnchor(AnchorBoard board, string id)
        {
            if (string.IsNullOrEmpty(id))
                return null;
            foreach (Anchor anchor in board.Anchors)
            {
                if (Same(anchor.Id, id))
                    return anchor;
            }
            return null;
        }
    }

    /// <summary>The guest's side: pending requests, revision check, timeout by a passed clock.</summary>
    public sealed class Guest
    {
        public sealed class Pending
        {
            public int Number { get; init; }
            public Kind Kind { get; init; }
            public object State { get; init; }
            public double SentAt { get; init; }
        }

        public sealed class Outcome
        {
            public Pending Completed { get; init; }
            public string Reason { get; init; } = "";
            public AnchorBoard Applied { get; init; }
            public AnchorBoard Before { get; init; }
            public bool LeftRoom { get; init; }
            public bool JoinSucceeded { get; init; }
        }

        public sealed class TimedOut
        {
            public Pending Pending { get; init; }
            public string Reason { get; init; } = "";
        }

        private readonly Dictionary<int, Pending> _pending = new();
        private int _next;

        /// <summary>The number of the next request. A later guest of the same player goes on from here.</summary>
        public int NextRequest => _next;
        public int MyNumber { get; }
        public string Room { get; private set; } = "";
        public AnchorBoard Board { get; private set; }
        public int Revision { get; private set; } = -1;
        public bool Joined { get; private set; }
        public bool JoinPending { get; private set; }
        public int PendingCount => _pending.Count;

        // The opener answers a number it knows without applying the request again.
        public Guest(int myNumber, int firstRequest = 1)
        {
            MyNumber = myNumber;
            _next = Math.Max(1, firstRequest);
        }

        public Request BeginJoin(string room, IEnumerable<SharedCabinet> cabinets, object state, double now)
        {
            Room = room ?? "";
            Board = null;
            Revision = -1;
            Joined = false;
            JoinPending = true;
            return Track(new Request
            {
                Number = NextNumber(),
                Room = Room,
                Kind = Kind.Join,
                Cabinets = cabinets?.ToArray() ?? Array.Empty<SharedCabinet>(),
            }, state, now);
        }

        public Request BeginClaim(string room, string anchor, string cabinet, float width, object state, double now) =>
            Track(new Request { Number = NextNumber(), Room = room ?? "", Kind = Kind.Claim, Anchor = anchor ?? "", Cabinet = cabinet ?? "", Width = width }, state, now);

        public Request BeginLeave(string room, string cabinet, object state, double now) =>
            Track(new Request { Number = NextNumber(), Room = room ?? "", Kind = Kind.Leave, Cabinet = cabinet ?? "" }, state, now);

        public Request BeginMove(string room, string anchor, AnchorPose pose, object state, double now) =>
            Track(new Request { Number = NextNumber(), Room = room ?? "", Kind = Kind.Move, Anchor = anchor ?? "", Pose = pose }, state, now);

        public Request BeginAdd(string room, AnchorPose pose, object state, double now) =>
            Track(new Request { Number = NextNumber(), Room = room ?? "", Kind = Kind.Add, Pose = pose }, state, now);

        public Request BeginRemove(string room, string anchor, object state, double now) =>
            Track(new Request { Number = NextNumber(), Room = room ?? "", Kind = Kind.Remove, Anchor = anchor ?? "" }, state, now);

        public Outcome Receive(Answer answer, double now)
        {
            if (answer == null || answer.Board == null)
                return null;
            Outcome outcome = new();
            Pending pending = null;
            if (answer.Number != 0 && answer.To == MyNumber && _pending.TryGetValue(answer.Number, out Pending found))
                pending = found;

            if (Joined && !Same(answer.Board.Room, Room))
            {
                outcome = new Outcome { LeftRoom = true, Before = Board };
                Joined = false;
                JoinPending = false;
                Board = null;
                Revision = -1;
            }
            else if (pending != null && pending.Kind == Kind.Join)
            {
                JoinPending = false;
                if (answer.Reason.Length == 0 && Same(answer.Board.Room, Room))
                {
                    outcome = new Outcome { Before = Board, Applied = answer.Board, JoinSucceeded = true };
                    Board = answer.Board;
                    Revision = answer.Board.Revision;
                    Joined = true;
                }
            }
            else if (Joined && Same(answer.Board.Room, Room) && answer.Board.Revision > Revision)
            {
                outcome = new Outcome { Before = Board, Applied = answer.Board };
                Board = answer.Board;
                Revision = answer.Board.Revision;
            }

            if (pending != null && _pending.Remove(pending.Number))
            {
                outcome = new Outcome
                {
                    Completed = pending,
                    Reason = answer.Reason ?? "",
                    Applied = outcome.Applied,
                    Before = outcome.Before,
                    LeftRoom = outcome.LeftRoom,
                    JoinSucceeded = outcome.JoinSucceeded,
                };
            }
            return outcome.Completed != null || outcome.Applied != null || outcome.LeftRoom ? outcome : null;
        }

        public List<TimedOut> Tick(double now)
        {
            List<TimedOut> expired = null;
            foreach (Pending pending in _pending.Values.OrderBy(p => p.Number).ToArray())
            {
                if (now - pending.SentAt < TimeoutSeconds)
                    continue;
                _pending.Remove(pending.Number);
                if (pending.Kind == Kind.Join)
                    JoinPending = false;
                (expired ??= new List<TimedOut>()).Add(new TimedOut { Pending = pending, Reason = NoAnswer });
            }
            return expired ?? new List<TimedOut>();
        }

        public List<TimedOut> Cancel(string reason)
        {
            var cancelled = new List<TimedOut>();
            foreach (Pending pending in _pending.Values.OrderBy(p => p.Number).ToArray())
                cancelled.Add(new TimedOut { Pending = pending, Reason = reason });
            _pending.Clear();
            Joined = false;
            JoinPending = false;
            Board = null;
            Revision = -1;
            return cancelled;
        }

        private Request Track(Request request, object state, double now)
        {
            _pending[request.Number] = new Pending { Number = request.Number, Kind = request.Kind, State = state, SentAt = now };
            return request;
        }

        private int NextNumber()
        {
            int number = _next++;
            if (_next <= 0)
                _next = 1;
            return number;
        }
    }

    private static AnchorPose Center(Floor floor) =>
        new((floor.MinX + floor.MaxX) / 2f, (floor.MinZ + floor.MaxZ) / 2f, 0f);

    private static Anchor FindAnchor(AnchorBoard board, string id)
    {
        if (string.IsNullOrEmpty(id))
            return null;
        foreach (Anchor anchor in board.Anchors)
        {
            if (Same(anchor.Id, id))
                return anchor;
        }
        return null;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool Finite(AnchorPose pose) =>
        float.IsFinite(pose.X) && float.IsFinite(pose.Z) && float.IsFinite(pose.Yaw);

    private static bool Inside(Floor floor, AnchorPose pose) =>
        pose.X >= floor.MinX - 0.00001f && pose.X <= floor.MaxX + 0.00001f &&
        pose.Z >= floor.MinZ - 0.00001f && pose.Z <= floor.MaxZ + 0.00001f;

    private static bool AtEnd(BinaryReader from) =>
        from.BaseStream is not { CanSeek: true } stream || stream.Position == stream.Length;

    private static string ReadText(BinaryReader from)
    {
        int count = 0, shift = 0;
        bool done = false;
        for (int i = 0; i < 5; i++)
        {
            int value = from.ReadByte();
            if (value < 0)
                throw new EndOfStreamException("the data ends in a text");
            count |= (value & 0x7F) << shift;
            if ((value & 0x80) == 0)
            {
                done = true;
                break;
            }
            shift += 7;
        }
        if (!done || count < 0 || count > LongestTextBytes)
            throw new IOException("the text length is wrong");
        byte[] bytes = from.ReadBytes(count);
        if (bytes.Length != count)
            throw new EndOfStreamException("the data ends in a text");
        string text;
        try
        {
            text = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException e)
        {
            throw new IOException("the text is not UTF-8", e);
        }
        if (text.Length > LongestText)
            throw new IOException("the text is too long");
        return text;
    }
}
