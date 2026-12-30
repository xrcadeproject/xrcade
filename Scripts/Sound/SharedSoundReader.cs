using System;
using System.Diagnostics;

namespace Xrcade.Sound;

/// <summary>
/// Reads a game's hook shared memory and mixes its running streams to 48 kHz stereo PCM16 for
/// GameSoundShare while Room mode keeps the game's Windows output silent.
/// </summary>
public sealed class SharedSoundReader : IDisposable
{
    private const int OutputRate = 48000;
    private const int MaxOutputFrames = 4800;
    /// <summary>The game writes in pieces of about 10 ms, and this side reads once per picture.</summary>
    private const double BehindSeconds = 0.03, MostBehindSeconds = 0.15;

    private struct StreamState
    {
        public uint Serial;
        public uint Rate;
        public double Cursor;
        public double Ratio;
    }

    private readonly int _pid;
    private SoundBlock _block;
    private readonly StreamState[] _streams = new StreamState[SoundBlock.MaxStreams];
    private float[] _mix = Array.Empty<float>();
    private float[] _source = Array.Empty<float>();
    private long _lastQpc;
    private double _fractionalFrames;
    private long _nextReopenMs;
    private bool _disposed;

    public SharedSoundReader(int processId)
    {
        _pid = processId;
        _block = SoundBlock.Open(processId);
        _lastQpc = Stopwatch.GetTimestamp();
    }

    public int Pid => _pid;
    public bool IsOpen => _block != null && _block.Valid;

    /// <summary>New audio since the previous call, resampled to 48 kHz stereo PCM16.</summary>
    public short[] ReadPcm16()
    {
        if (_disposed) return Array.Empty<short>();
        if (_block == null || !_block.Valid)
        {
            long now = Environment.TickCount64;
            if (now < _nextReopenMs) return Array.Empty<short>();
            _nextReopenMs = now + 100;
            _block?.Dispose();
            _block = SoundBlock.Open(_pid);
            if (_block == null || !_block.Valid)
                return Array.Empty<short>();
            ResetStreams();
        }

        long qpc = Stopwatch.GetTimestamp();
        double elapsed = (qpc - _lastQpc) / (double)Stopwatch.Frequency;
        _lastQpc = qpc;
        double exact = elapsed * OutputRate + _fractionalFrames;
        int frames = (int)Math.Floor(exact);
        _fractionalFrames = exact - frames;
        if (frames <= 0) return Array.Empty<short>();
        if (frames > MaxOutputFrames)
        {
            frames = MaxOutputFrames;
            _fractionalFrames = 0.0;
        }
        int samples = frames * 2;
        if (_mix.Length < samples)
            _mix = new float[samples];
        else
            Array.Clear(_mix, 0, samples);

        bool anyStream = false;
        for (int slot = 0; slot < SoundBlock.MaxStreams; slot++)
        {
            if (!_block.TryReadStream(slot, out SoundStreamInfo info))
                continue;
            bool running = info.IsRunning && info.Serial != 0
                && info.Rate >= 8000 && info.Rate <= 384000
                && info.Channels >= 1 && info.Channels <= 8;
            if (!running)
            {
                _streams[slot] = default;
                continue;
            }
            anyStream = true;
            ref StreamState state = ref _streams[slot];
            if (state.Serial != info.Serial || state.Rate != info.Rate)
            {
                state.Serial = info.Serial;
                state.Rate = info.Rate;
                state.Ratio = info.Rate / (double)OutputRate;
                state.Cursor = StartCursor(info);
            }
            if (info.Written < state.Cursor || info.Written - state.Cursor > info.Rate * MostBehindSeconds)
                state.Cursor = StartCursor(info);
            MixStream(slot, info, ref state, frames, _mix, samples);
        }
        if (!anyStream)
            return Array.Empty<short>();

        var pcm = new short[samples];
        for (int i = 0; i < samples; i++)
        {
            float value = _mix[i];
            if (!float.IsFinite(value)) value = 0f;
            pcm[i] = (short)Math.Clamp(MathF.Round(value * 32767f), -32768f, 32767f);
        }
        return pcm;
    }

    private static double StartCursor(in SoundStreamInfo info) =>
        Math.Max(0.0, info.Written - info.Rate * BehindSeconds);

    private void MixStream(int slot, SoundStreamInfo info, ref StreamState state, int outputFrames,
        float[] mix, int mixSamples)
    {
        long written = (long)info.Written;
        long oldest = Math.Max(0, written - SoundBlock.RingFrames);
        if (state.Cursor < oldest)
            state.Cursor = oldest;
        long start = (long)Math.Floor(state.Cursor);
        int needed = (int)Math.Ceiling((state.Cursor - start) + outputFrames * state.Ratio) + 3;
        if (needed <= 0) return;
        int sourceSamples = needed * 2;
        if (_source.Length < sourceSamples)
            _source = new float[sourceSamples];

        int available = written > start
            ? (int)Math.Min(needed, written - start)
            : 0;
        if (available <= 0) return;
        int got = _block.ReadFrames(slot, start, _source.AsSpan(0, available * 2));
        if (got <= 1) return;
        long actualStart = written > start && start < oldest ? oldest : start;
        if (actualStart != start)
        {
            state.Cursor += actualStart - start;
            start = actualStart;
        }

        for (int i = 0; i < outputFrames; i++)
        {
            double position = state.Cursor - start;
            int index = (int)Math.Floor(position);
            if (index < 0 || index + 1 >= got)
                break;
            float fraction = (float)(position - index);
            int at = index * 2;
            float left = _source[at] + (_source[at + 2] - _source[at]) * fraction;
            float right = _source[at + 1] + (_source[at + 3] - _source[at + 1]) * fraction;
            int target = i * 2;
            if (target + 1 < mixSamples)
            {
                mix[target] += left;
                mix[target + 1] += right;
            }
            state.Cursor += state.Ratio;
        }
    }

    private void ResetStreams()
    {
        Array.Clear(_streams, 0, _streams.Length);
        _lastQpc = Stopwatch.GetTimestamp();
        _fractionalFrames = 0.0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _block?.Dispose();
        _block = null;
        GC.SuppressFinalize(this);
    }
}
