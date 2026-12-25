using System;
using System.Collections.Generic;

namespace Xrcade.Avatars;

/// <summary>
/// Decides which piece of an avatar goes to whom next, without Godot and without a network. Everything sent
/// shares one budget, and a receiver who is slower than that gets no more until it has caught up.
/// </summary>
public sealed class AvatarUploads
{
    public const int PieceBytes = 16 * 1024, MostOnTheWay = 256 * 1024;
    // Not more at once after a pause than this many seconds would allow.
    private const double MostSaved = 0.1;

    private sealed class Upload
    {
        public int Size, Sent, Arrived;
    }

    private readonly Dictionary<int, Upload> _to = new();
    private readonly List<int> _order = new();
    private double _budget;

    public int Count => _to.Count;

    /// <summary>A player says how much has arrived. 0 begins, a negative number or the whole size ends.</summary>
    public void Wanted(int player, int arrived, int size)
    {
        if (arrived < 0 || arrived >= size)
        {
            Stop(player);
            return;
        }
        if (arrived == 0 || !_to.TryGetValue(player, out var upload))
        {
            if (arrived != 0)
                return;
            if (!_to.ContainsKey(player))
                _order.Add(player);
            _to[player] = new Upload { Size = size };
            return;
        }
        // Nobody can have more than was sent to them.
        if (arrived <= upload.Sent)
            upload.Arrived = Math.Max(upload.Arrived, arrived);
    }

    public void Stop(int player)
    {
        if (_to.Remove(player))
            _order.Remove(player);
    }

    public void Clear()
    {
        _to.Clear();
        _order.Clear();
    }

    /// <summary>Call once per frame, then <see cref="Next"/> until it returns false.</summary>
    public void Allow(double seconds, double bytesPerSecond) =>
        _budget = Math.Min(_budget + seconds * bytesPerSecond, Math.Max(PieceBytes, MostSaved * bytesPerSecond));

    public bool Next(out int player, out int offset, out int length)
    {
        (player, offset, length) = (0, 0, 0);
        for (int i = 0; i < _order.Count; i++)
        {
            var upload = _to[_order[i]];
            int size = Math.Min(PieceBytes, upload.Size - upload.Sent);
            if (size <= 0 || upload.Sent + size - upload.Arrived > MostOnTheWay)
                continue;
            if (_budget < size)
                return false;
            _budget -= size;
            (player, offset, length) = (_order[i], upload.Sent, size);
            upload.Sent += size;
            // Everybody in turn.
            _order.RemoveAt(i);
            _order.Add(player);
            return true;
        }
        return false;
    }
}
