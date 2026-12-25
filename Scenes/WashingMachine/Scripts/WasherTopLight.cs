using System;
using System.Numerics;
using Xrcade.GameState;

namespace Xrcade.WashingMachine;

/// <summary>
/// Colours of the light box on top, one per player, sRGB 0 to 1: what the game sent last, and white
/// while no game sends any. Has no Godot types, so tests can run it.
/// </summary>
public sealed class WasherTopLight : IDisposable
{
    public const int Players = 2;
    public const float FadeSeconds = 1f;
    public static readonly Vector3 Idle = new(0.6f);

    private readonly LedReader _reader = new();
    private readonly byte[] _rgba = new byte[Players * 4];
    private readonly Vector3[] _shown = { Idle, Idle }, _from = { Idle, Idle };
    private LedFeed _feed;
    private bool _gameDriving;
    private float _faded = FadeSeconds;

    public Vector3 this[int player] => _shown[player];

    public static bool Fits(LedLayout layout) => layout.Count == Players;

    /// <param name="feed">The running game's LEDs, null for none.</param>
    public void Update(LedFeed feed, float seconds)
    {
        if (feed != _feed)
        {
            _feed = feed;
            _reader.Dispose();
            if (_gameDriving)
            {
                _gameDriving = false;
                _shown.CopyTo(_from, 0);
                _faded = 0f;
            }
        }
        if (feed != null && Fits(feed.Layout) && _reader.TryOpen(feed.Pid) && _reader.TryRead(feed.Layout, _rgba))
        {
            _gameDriving = true;
            for (int i = 0; i < Players; i++)
                _shown[i] = new Vector3(_rgba[i * 4], _rgba[i * 4 + 1], _rgba[i * 4 + 2]) / 255f;
        }
        if (_gameDriving || _faded >= FadeSeconds)
            return;
        _faded = Math.Min(_faded + seconds, FadeSeconds);
        for (int i = 0; i < Players; i++)
            _shown[i] = _faded >= FadeSeconds ? Idle : Vector3.Lerp(_from[i], Idle, _faded / FadeSeconds);
    }

    public void Dispose() => _reader.Dispose();
}
