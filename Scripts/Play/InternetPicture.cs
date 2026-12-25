using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;

namespace Xrcade.Play;

/// <summary>How a picture is coded: longest side in pixels, frames and megabits per second.</summary>
public readonly record struct PictureQuality(int Longest, int Fps, double Megabits);

/// <summary>Sends a picture as H.264 through the room, for players who are not on this network and for small views of a game.</summary>
public sealed class InternetPicture
{
    private const double KeySeconds = 0.5;

    private readonly Action<int, Action<BinaryWriter>> _send;
    private readonly Dictionary<int, PictureWriter> _players = new();
    private readonly RefCounted _sender;
    private Vector2I _size;
    private PictureQuality _quality;
    private double _sinceKey = KeySeconds, _sincePush, _told;
    private bool _open;

    /// <param name="send">Sends a packet that may get lost to a player.</param>
    public InternetPicture(Action<int, Action<BinaryWriter>> send)
    {
        _send = send;
        _sender = ClassDB.Instantiate("VideoSender").As<RefCounted>();
    }

    public static double Now => Time.GetTicksUsec() * 1e-6;

    public int Count => _players.Count;
    /// <summary>Share of the wanted bandwidth. All players get the same picture, so the slowest way counts.</summary>
    public double Scale => _players.Count == 0 ? 1 : _players.Values.Min(p => p.Scale);

    public Godot.Collections.Dictionary Stats
    {
        get
        {
            var stats = _sender?.Call("get_stats").AsGodotDictionary() ?? new();
            if (_players.Count == 0)
                return stats;
            stats["loss"] = _players.Values.Max(p => p.Loss);
            stats["round_trip_ms"] = _players.Values.Max(p => p.RoundTripMs);
            stats["queue_ms"] = _players.Values.Max(p => p.QueueMs);
            stats["resent"] = _players.Values.Sum(p => p.Resent);
            return stats;
        }
    }

    public void Add(int player) => _players.TryAdd(player, new PictureWriter());
    public void Remove(int player) => _players.Remove(player);

    /// <summary>A report of the player's <see cref="PictureReader"/>.</summary>
    public void Read(int player, BinaryReader report)
    {
        if (_players.TryGetValue(player, out var writer))
            writer.Read(report, Now);
    }

    /// <summary>The newest frame of a ProcessCapture (addons/gpu_capture). See <see cref="Push"/>.</summary>
    public string PushFrom(Node capture, PictureQuality quality) =>
        Push(capture.Get("texture").As<Texture2D>(), FrameOf(capture), capture.Call("get_frame_size").AsVector2I(), quality);

    /// <summary>The capture's texture object only points at the texture of the newest frame. This is that texture.</summary>
    public static Rid FrameOf(Node capture) => capture.Get("receiver").As<Node>() is { } receiver && receiver.HasMethod("get_frame_rid")
        ? receiver.Call("get_frame_rid").AsRid() : default;

    /// <summary>A new frame of the game. Returns what is wrong, or "".</summary>
    public string Push(Texture2D texture, Rid frame, Vector2I size, PictureQuality quality)
    {
        if (_players.Count == 0 || size.X < 64 || size.Y < 64)
            return "";
        // Slightly early is fine, or every second frame of a game with the same rate would be left out.
        if (_sincePush < 0.9 / quality.Fps)
            return "";
        _sincePush = 0;
        float shrink = Math.Min(1, quality.Longest / (float)Math.Max(size.X, size.Y));
        // Encoders want even sizes, some of them not below 128.
        var coded = new Vector2I(Math.Max(128, (int)(size.X * shrink) / 2 * 2), Math.Max(128, (int)(size.Y * shrink) / 2 * 2));
        if (!_open || coded != _size || quality.Fps != _quality.Fps)
        {
            _sender?.Call("close");
            _open = false;
            string wrong = _sender?.Call("open", coded, quality.Fps, _told = quality.Megabits * Scale).AsString() ?? "the stream module is missing";
            if (wrong.Length > 0)
                return wrong;
            (_open, _size) = (true, coded);
            foreach (var player in _players.Values)
                player.Lost();
        }
        _quality = quality;
        _sender.Call("push", texture, frame);
        return "";
    }

    public void Update(double seconds)
    {
        _sincePush += seconds;
        _sinceKey += seconds;
        if (!_open)
            return;
        foreach (var item in _sender.Call("read").AsGodotArray())
        {
            byte[] picture = item.AsByteArray();
            foreach (var player in _players.Values)
                player.Add(picture, picture[1] != 0);
        }
        foreach (var (id, player) in _players)
            player.Update(Now, seconds, _quality.Megabits, write => _send(id, write));
        if (_sinceKey > KeySeconds && _players.Values.Any(p => p.WantsKey))
        {
            _sinceKey = 0;
            _sender.Call("request_key");
        }
        double wanted = _quality.Megabits * Scale;
        if (Math.Abs(wanted - _told) > _quality.Megabits * 0.05 || wanted >= _quality.Megabits && _told < wanted)
            _sender.Call("set_megabits", _told = wanted);
    }

    public void Close()
    {
        _sender?.Call("close");
        _open = false;
        _players.Clear();
    }
}
