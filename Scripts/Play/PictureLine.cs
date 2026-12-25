using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Xrcade.Play;

/// <summary>What both ends of a picture line know about how a picture is cut into packets.</summary>
internal static class PicturePieces
{
    /// <summary>With all headers below what every way over the internet carries in one packet.</summary>
    public const int Bytes = 1080;
    public const int MostInBlock = 100, MostRepair = 50, LongestPicture = 1 << 20;
    public const ushort Whole = ushort.MaxValue;

    public static int Count(int length) => (length + Bytes - 1) / Bytes;
    public static int Blocks(int pieces) => (pieces + MostInBlock - 1) / MostInBlock;
    public static int InBlock(int pieces, int blocks, int block) => pieces / blocks + (block < pieces % blocks ? 1 : 0);

    /// <summary>Times wrap around, so only differences count.</summary>
    public static uint Stamp(double seconds) => (uint)(long)(seconds * 1000);
}

/// <summary>
/// Sends coded pictures to one player as packets that may get lost: with repair packets for what is lost usually,
/// and again what is lost beyond that. It measures how much the way carries. <see cref="PictureReader"/> is the
/// other end.
/// </summary>
public sealed class PictureWriter
{
    private const int History = 90, LossSample = 200;
    private const double LeastScale = 0.1, MostRepairShare = 0.4, LeastRepairShare = 0.05;
    private const double SlowQueueMs = 50, FreeQueueMs = 20, HeavyLoss = 0.12, LightLoss = 0.08, UpPerSecond = 0.06, HoldSeconds = 0.4;

    private sealed record Sent(int Length, bool Key, byte[][] Pieces);

    private readonly PictureFlow _flow = new();
    private readonly SortedDictionary<uint, Sent> _history = new();
    private readonly Queue<(uint Picture, int Index, byte Repairs)> _waiting = new();
    private uint _packets, _heardPackets, _heardArrived;
    private double _allowed, _hold, _loss;

    /// <summary>Share of the wanted bandwidth that the way carries.</summary>
    public double Scale { get; private set; } = 1;
    /// <summary>Packets that did not arrive the first time, 0 to 1.</summary>
    public double Loss => _loss;
    /// <summary>There and back in milliseconds.</summary>
    public double RoundTripMs { get; private set; }
    /// <summary>How long packets wait in a queue on the way, in milliseconds.</summary>
    public double QueueMs { get; private set; }
    public long Resent { get; private set; }
    public bool WantsKey => _flow.WantsKey;
    public int OnTheWay => _flow.OnTheWay;
    public void Lost() => _flow.Lost();

    public void Add(byte[] picture, bool key)
    {
        if (picture.Length is 0 or > PicturePieces.LongestPicture)
        {
            _flow.Lost();
            return;
        }
        int pauses = _flow.Pauses;
        if (!_flow.Next(key, out uint number))
        {
            if (_flow.Pauses > pauses)
                Slower(0.7);
            return;
        }
        int count = PicturePieces.Count(picture.Length), blocks = PicturePieces.Blocks(count);
        var pieces = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            pieces[i] = new byte[PicturePieces.Bytes];
            int at = i * PicturePieces.Bytes;
            picture.AsSpan(at, Math.Min(PicturePieces.Bytes, picture.Length - at)).CopyTo(pieces[i]);
        }
        _history[number] = new Sent(picture.Length, key, pieces);
        while (_history.Count > History)
            _history.Remove(_history.Keys.First());
        double share = Math.Clamp(_loss * 2, LeastRepairShare, MostRepairShare);
        byte repairs = (byte)Math.Clamp((int)Math.Ceiling(share * count / blocks), 1, PicturePieces.MostRepair);
        for (int i = 0; i < count + repairs * blocks; i++)
            _waiting.Enqueue((number, i, repairs));
    }

    /// <summary>Hands out the packets that may go now. A big picture is spread out, or it overruns a buffer on the way.</summary>
    public void Update(double now, double seconds, double megabits, Action<Action<BinaryWriter>> send)
    {
        const int leastAtOnce = 12;
        const double headroom = 2.5;
        _hold -= seconds;
        double budget = Math.Max(leastAtOnce, headroom * megabits * Scale * 1e6 / 8 / PicturePieces.Bytes * seconds);
        _allowed = Math.Min(_allowed + budget, 2 * budget);
        for (; _allowed >= 1 && _waiting.TryDequeue(out var next); _allowed--)
        {
            if (!_history.TryGetValue(next.Picture, out var picture))
                continue;
            byte[] piece = next.Index < picture.Pieces.Length ? picture.Pieces[next.Index] : MakeRepair(picture, next.Index);
            uint packet = ++_packets;
            send(w =>
            {
                w.Write(packet);
                w.Write(PicturePieces.Stamp(now));
                w.Write(next.Picture);
                w.Write(picture.Length);
                w.Write((ushort)next.Index);
                w.Write(next.Repairs);
                w.Write(picture.Key);
                w.Write(piece);
            });
        }
        if (_hold <= 0 && _loss < LightLoss && QueueMs < FreeQueueMs)
            Scale = Math.Min(1, Scale + UpPerSecond * seconds);
    }

    private static byte[] MakeRepair(Sent picture, int index)
    {
        int blocks = PicturePieces.Blocks(picture.Pieces.Length);
        int number = index - picture.Pieces.Length, block = number % blocks;
        return RepairCode.Repair(picture.Pieces.Where((_, i) => i % blocks == block).ToArray(), number / blocks);
    }

    /// <summary>A report of the other end.</summary>
    public void Read(BinaryReader from, double now)
    {
        uint seen = from.ReadUInt32();
        bool wantsKey = from.ReadBoolean();
        uint packets = from.ReadUInt32(), arrived = from.ReadUInt32(), echo = from.ReadUInt32();
        double queue = from.ReadUInt16();
        _flow.Seen(seen);
        if (wantsKey)
            _flow.Lost();
        double trip = PicturePieces.Stamp(now) - echo;
        if (trip is >= 0 and < 5000)
            RoundTripMs = RoundTripMs == 0 ? trip : RoundTripMs + (trip - RoundTripMs) * 0.1;
        QueueMs = queue;
        int more = (int)(packets - _heardPackets);
        if (more >= LossSample)
        {
            double loss = Math.Clamp(1 - (arrived - _heardArrived) / (double)more, 0, 1);
            _loss += (loss - _loss) * (loss > _loss ? 0.5 : 0.1);
            (_heardPackets, _heardArrived) = (packets, arrived);
            if (_loss > HeavyLoss)
                Slower(1 - _loss / 2);
        }
        if (queue > SlowQueueMs)
            Slower(0.8);
        for (int left = from.ReadByte(); left > 0; left--)
        {
            uint picture = from.ReadUInt32();
            int index = from.ReadUInt16();
            if (!_history.TryGetValue(picture, out var sent) || _waiting.Count > 1000)
                continue;
            int first = index == PicturePieces.Whole ? 0 : index, last = index == PicturePieces.Whole ? sent.Pieces.Length - 1 : index;
            for (int i = first; i <= last && i < sent.Pieces.Length; i++, Resent++)
                _waiting.Enqueue((picture, i, 0));
        }
    }

    private void Slower(double factor)
    {
        // What is on the way already was sent at the old speed.
        if (_hold > 0)
            return;
        _hold = HoldSeconds + RoundTripMs / 1000;
        Scale = Math.Max(LeastScale, Scale * factor);
    }
}

/// <summary>Puts the packets of a <see cref="PictureWriter"/> together again and hands out the pictures in order.</summary>
public sealed class PictureReader
{
    private const double ReportSeconds = 0.03, LateSeconds = 0.012, AskAgainSeconds = 0.08, GiveUpSeconds = 0.4, BaseSeconds = 10;
    private const int MostOpen = 60, MostAsked = 100;

    private sealed class Open
    {
        public int Length, Blocks;
        public bool Key;
        public byte[][] Pieces;
        public readonly Dictionary<int, byte[]> Repairs = new();
        public int[] Missing; // per block
        public double Asked, Heard;
        public byte[] Done;
    }

    private readonly SortedDictionary<uint, Open> _open = new();
    private readonly Dictionary<uint, double> _unknown = new();
    private uint _next = 1, _newest, _packets, _arrived, _echo;
    private bool _wantsKey, _started;
    private double _sinceReport, _echoAt, _waitsSince = double.MaxValue, _queue;
    private double _leastWay = double.MaxValue, _leastWayNew = double.MaxValue, _leastSince;

    /// <summary>Pictures that were given up.</summary>
    public int Skipped { get; private set; }
    public int Repaired { get; private set; }

    /// <summary>A packet arrived.</summary>
    public void Take(BinaryReader from, double now)
    {
        uint packet = from.ReadUInt32(), stamp = from.ReadUInt32(), number = from.ReadUInt32();
        int length = from.ReadInt32(), index = from.ReadUInt16();
        byte repairs = from.ReadByte();
        bool key = from.ReadBoolean();
        byte[] piece = from.ReadBytes(PicturePieces.Bytes);
        if (length is <= 0 or > PicturePieces.LongestPicture || piece.Length != PicturePieces.Bytes)
            throw new FormatException("a wrong picture packet");
        _arrived++;
        if ((int)(packet - _packets) > 0)
            _packets = packet;
        (_echo, _echoAt) = (stamp, now);
        MeasureQueue(stamp, now);

        if (!_started)
            (_started, _next) = (true, number);
        if ((int)(number - _next) < 0 || number - _next > 1000)
            return;
        if ((int)(number - _newest) > 0)
            _newest = number;
        if (!_open.TryGetValue(number, out var picture))
        {
            if (_open.Count >= MostOpen)
                return;
            int count = PicturePieces.Count(length), blocks = PicturePieces.Blocks(count);
            picture = _open[number] = new Open { Length = length, Key = key, Pieces = new byte[count][], Blocks = blocks, Missing = new int[blocks] };
            for (int b = 0; b < blocks; b++)
                picture.Missing[b] = PicturePieces.InBlock(count, blocks, b);
            _unknown.Remove(number);
        }
        if (picture.Length != length || picture.Done != null)
            return;
        picture.Heard = now;
        Put(picture, index, piece);
    }

    private void Put(Open picture, int index, byte[] piece)
    {
        int count = picture.Pieces.Length, block;
        if (index < count)
        {
            if (picture.Pieces[index] != null)
                return;
            picture.Pieces[index] = piece;
            block = index % picture.Blocks;
            picture.Missing[block]--;
        }
        else
        {
            if (index - count >= PicturePieces.MostRepair * picture.Blocks)
                return;
            block = (index - count) % picture.Blocks;
            picture.Repairs[index - count] = piece;
        }
        if (picture.Missing[block] > 0)
        {
            var repairs = picture.Repairs.Where(r => r.Key % picture.Blocks == block).ToArray();
            if (repairs.Length < picture.Missing[block])
                return;
            var pieces = new byte[PicturePieces.InBlock(count, picture.Blocks, block)][];
            for (int i = 0; i < pieces.Length; i++)
                pieces[i] = picture.Pieces[block + i * picture.Blocks];
            var known = new byte[repairs.Max(r => r.Key / picture.Blocks) + 1][];
            foreach (var (number, repair) in repairs)
                known[number / picture.Blocks] = repair;
            if (!RepairCode.Fill(pieces, known))
                return;
            for (int i = 0; i < pieces.Length; i++)
                picture.Pieces[block + i * picture.Blocks] = pieces[i];
            Repaired += picture.Missing[block];
            picture.Missing[block] = 0;
        }
        if (picture.Missing.Any(m => m > 0))
            return;
        picture.Done = new byte[picture.Length];
        for (int i = 0; i < count; i++)
            picture.Pieces[i].AsSpan(0, Math.Min(PicturePieces.Bytes, picture.Length - i * PicturePieces.Bytes)).CopyTo(picture.Done.AsSpan(i * PicturePieces.Bytes));
        picture.Pieces = null;
    }

    // The clocks of the two PCs differ, so only how much longer a packet takes than the fastest one counts.
    private void MeasureQueue(uint stamp, double now)
    {
        double way = now * 1000 - stamp;
        if (now - _leastSince > BaseSeconds)
            (_leastWay, _leastWayNew, _leastSince) = (_leastWayNew, double.MaxValue, now);
        _leastWay = Math.Min(_leastWay, way);
        _leastWayNew = Math.Min(_leastWayNew, way);
        _queue += (Math.Clamp(way - _leastWay, 0, 5000) - _queue) * 0.1;
    }

    /// <summary>The next picture, null when it is not there yet.</summary>
    public byte[] Next(double now)
    {
        if (_open.TryGetValue(_next, out var picture) && picture.Done != null)
            return Give(picture);
        if (!_started || (int)(_newest - _next) < 0)
        {
            _waitsSince = double.MaxValue;
            return null;
        }
        if (_waitsSince == double.MaxValue)
            _waitsSince = now;
        if (now - _waitsSince < GiveUpSeconds)
            return null;
        // Too late. Only a picture that starts anew helps now.
        _wantsKey = true;
        uint fresh = _open.FirstOrDefault(p => p.Value.Key && p.Value.Done != null && p.Key != _next).Key;
        uint to = fresh != 0 ? fresh : _newest + 1;
        Skipped += (int)(to - _next);
        foreach (uint old in _open.Keys.Where(k => (int)(k - to) < 0).ToArray())
            _open.Remove(old);
        _unknown.Clear();
        (_next, _waitsSince) = (to, double.MaxValue);
        return fresh != 0 ? Give(_open[fresh]) : null;
    }

    private byte[] Give(Open picture)
    {
        _open.Remove(_next++);
        _waitsSince = double.MaxValue;
        if (_wantsKey && !picture.Key)
        {
            Skipped++;
            return null;
        }
        _wantsKey = false;
        return picture.Done;
    }

    /// <summary>True when it is time to tell the other end what arrived and what is missing.</summary>
    public bool Update(double now, double seconds, out Action<BinaryWriter> report)
    {
        report = null;
        _sinceReport += seconds;
        if (!_started || _sinceReport < ReportSeconds)
            return false;
        _sinceReport = 0;
        var missing = new List<(uint, ushort)>();
        for (uint number = _next; (int)(_newest - number) >= 0 && missing.Count < MostAsked; number++)
        {
            if (!_open.TryGetValue(number, out var picture))
            {
                if (!_unknown.TryGetValue(number, out double asked))
                    _unknown[number] = now - AskAgainSeconds + LateSeconds;
                else if (now - asked > AskAgainSeconds)
                {
                    missing.Add((number, PicturePieces.Whole));
                    _unknown[number] = now;
                }
                continue;
            }
            // The newest one may simply be on its way still.
            if (picture.Done != null || now - picture.Heard < LateSeconds || now - picture.Asked < AskAgainSeconds)
                continue;
            picture.Asked = now;
            for (int i = 0; i < picture.Pieces.Length && missing.Count < MostAsked; i++)
            {
                if (picture.Pieces[i] == null)
                    missing.Add((number, (ushort)i));
            }
        }
        uint echo = _echo + PicturePieces.Stamp(now - _echoAt);
        report = w =>
        {
            w.Write(_next - 1);
            w.Write(_wantsKey);
            w.Write(_packets);
            w.Write(_arrived);
            w.Write(echo);
            w.Write((ushort)Math.Min(_queue, 60_000));
            w.Write((byte)missing.Count);
            foreach (var (number, index) in missing)
            {
                w.Write(number);
                w.Write(index);
            }
        };
        return true;
    }
}
