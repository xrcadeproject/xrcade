using System;
using Godot;

namespace Xrcade.Play;

/// <summary>
/// Plays sound that arrives in small pieces over the network. It keeps a short reserve and plays a trace
/// faster or slower to hold it, because the clocks of two PCs never run at the same speed.
/// </summary>
public sealed class SoundOut
{
    public const int Rate = 48000;
    private const float BufferSeconds = 0.5f, MostSpeedChange = 0.01f;

    private readonly Node _player;
    private readonly int _capacity, _reserve;
    private AudioStreamGeneratorPlayback _playback;
    private bool _started;
    private double _fill;

    /// <param name="player">An AudioStreamPlayer or AudioStreamPlayer3D that is in the tree.</param>
    /// <param name="reserveSeconds">Kept ready against packets that arrive late.</param>
    public SoundOut(Node player, float reserveSeconds)
    {
        _player = player;
        _reserve = (int)(reserveSeconds * Rate);
        player.Set("stream", new AudioStreamGenerator { MixRateMode = AudioStreamGenerator.AudioStreamGeneratorMixRate.Custom, MixRate = Rate, BufferLength = BufferSeconds });
        player.Call("play");
        _playback = player.Call("get_stream_playback").As<AudioStreamGeneratorPlayback>();
        _capacity = _playback?.GetFramesAvailable() ?? 0;
    }

    /// <summary>Sound that is waiting, in seconds.</summary>
    public double Waiting => _playback == null ? 0 : (_capacity - _playback.GetFramesAvailable()) / (double)Rate;

    public int Gaps => _playback?.GetSkips() ?? 0;

    public void Add(Vector2[] frames)
    {
        if (_playback == null || frames.Length == 0)
            return;
        int waiting = _capacity - _playback.GetFramesAvailable();
        if (waiting == 0)
            _started = false;
        if (!_started)
        {
            // The reserve is silence, so that the first piece is not followed by a gap.
            _started = true;
            _fill = _reserve;
            _playback.PushBuffer(new Vector2[_reserve]);
        }
        else if (waiting > _reserve * 3 + frames.Length)
        {
            // Far behind, for example after a hitch: leave this piece out rather than stay late.
            return;
        }
        if (_playback.CanPushBuffer(frames.Length))
            _playback.PushBuffer(frames);
        _fill += (waiting - _fill) * 0.02;
        float speed = 1 + Mathf.Clamp((float)(_fill - _reserve) / _reserve * 0.01f, -MostSpeedChange, MostSpeedChange);
        _player.Set("pitch_scale", speed);
    }
}
