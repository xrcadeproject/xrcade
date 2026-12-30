using System;
using Xrcade.Sound;

namespace SoundHookTests;

internal enum SampleKind
{
    Pcm16,
    Pcm24,
    Pcm24In32,
    Pcm32,
    Float32,
}

internal readonly record struct RampAnalysis(
    float MaxDelta,
    float SilentPeak,
    float RampDownMs,
    float RampUpMs,
    bool AudibleStart,
    bool SilentMiddle,
    bool AudibleEnd,
    bool Gradual);

/// <summary>The test signal of sound_test_app.cpp and the downmix rules of the hook.</summary>
internal static class Audio
{
    public const double Pi = Math.PI;
    public const double TonePeak = 0.02;
    public const float Half = 0.7071f;

    public static SampleKind? KindFromName(string name) => name switch
    {
        "pcm16" => SampleKind.Pcm16,
        "pcm24" => SampleKind.Pcm24,
        "pcm24in32" => SampleKind.Pcm24In32,
        "pcm32" => SampleKind.Pcm32,
        "float32" => SampleKind.Float32,
        _ => null,
    };

    public static string Name(SampleKind kind) => kind switch
    {
        SampleKind.Pcm16 => "pcm16",
        SampleKind.Pcm24 => "pcm24",
        SampleKind.Pcm24In32 => "pcm24in32",
        SampleKind.Pcm32 => "pcm32",
        SampleKind.Float32 => "float32",
        _ => "unknown",
    };

    public static float Raw(long frame, int channel, int rate, double toneBase) =>
        (float)(TonePeak * Math.Sin(2.0 * Pi * (toneBase + 100.0 * channel) * frame / rate));

    private static long ClampRound(double v, long lo, long hi)
    {
        if (v <= lo) return lo;
        if (v >= hi) return hi;
        return (long)(v >= 0 ? v + 0.5 : v - 0.5);
    }

    /// <summary>The sample after the test app encoded it and the hook decoded it.</summary>
    public static float Quantize(float value, SampleKind kind)
    {
        switch (kind)
        {
            case SampleKind.Pcm16:
                return (float)(ClampRound((double)value * 32768.0, -32768, 32767) / 32768.0);
            case SampleKind.Pcm24:
            case SampleKind.Pcm24In32:
                return (float)(ClampRound((double)value * 8388608.0, -8388608, 8388607) / 8388608.0);
            case SampleKind.Pcm32:
                return (float)((double)ClampRound((double)value * 2147483648.0, int.MinValue, int.MaxValue)
                    / 2147483648.0);
            default:
                return value;
        }
    }

    public static uint ChannelMask(int channels) => channels switch
    {
        1 => 0x4,
        2 => 0x3,
        3 => 0x7,
        4 => 0x33,
        5 => 0x37,
        6 => 0x3F,
        7 => 0x13F,
        8 => 0x63F,
        _ => 0x3,
    };

    public static (float L, float R) GainForBit(int bit) => bit switch
    {
        0 => (1f, 0f),
        1 => (0f, 1f),
        2 => (Half, Half),
        3 => (Half, Half),
        4 => (Half, 0f),
        5 => (0f, Half),
        6 => (Half, 0f),
        7 => (0f, Half),
        8 => (Half, Half),
        9 => (Half, 0f),
        10 => (0f, Half),
        _ => (0f, 0f),
    };

    public static (float L, float R) ExpectedFrame(long frame, int channels, int rate, SampleKind kind,
        double toneBase)
    {
        uint mask = ChannelMask(channels);
        float left = 0f, right = 0f;
        int channel = 0;
        for (int bit = 0; bit < 32 && channel < channels; bit++)
        {
            if ((mask & (1u << bit)) == 0) continue;
            float value = Quantize(Raw(frame, channel, rate, toneBase), kind);
            var (gainL, gainR) = GainForBit(bit);
            left += value * gainL;
            right += value * gainR;
            channel++;
        }
        return (left, right);
    }

    public static float Tolerance(SampleKind kind, int channels) => kind == SampleKind.Pcm16
        ? 3e-5f * channels + 2e-5f
        : 4e-6f * channels + 2e-6f;

    /// <summary>Loose tolerance when the sample format of a stream is not known (e.g. waveOut, DSound).</summary>
    public static float LooseTolerance(int channels) => 4e-5f * channels + 2e-5f;

    /// <summary>Compares a recent ring window against the signal at the same absolute frame numbers.</summary>
    public static (float MaxError, int Frames) CompareAligned(SoundBlock block, int slot, int rate, int channels,
        SampleKind kind, double toneBase, int windowFrames = 1024)
    {
        long end = (long)block.Written(slot);
        if (end < 64) return (float.PositiveInfinity, 0);
        int want = (int)Math.Min(windowFrames, end);
        long start = end - want;
        var buffer = new float[want * 2];
        int got = block.ReadFrames(slot, start, buffer);
        if (got < want) return (float.PositiveInfinity, got);
        float maxError = 0f;
        for (int i = 0; i < want; i++)
        {
            var (expectedL, expectedR) = ExpectedFrame(start + i, channels, rate, kind, toneBase);
            float errorL = Math.Abs(buffer[i * 2] - expectedL);
            float errorR = Math.Abs(buffer[i * 2 + 1] - expectedR);
            if (errorL > maxError) maxError = errorL;
            if (errorR > maxError) maxError = errorR;
        }
        return (maxError, want);
    }

    /// <summary>
    /// Compares a recent ring window with the signal where the stream started before the hook was
    /// loaded, so the absolute frame offset is unknown. The tones repeat every 100 Hz, so only one
    /// period of rate/100 frames has to be searched.
    /// </summary>
    public static (float MaxError, int Offset, int Frames) CompareWithOffset(SoundBlock block, int slot,
        int rate, int channels, SampleKind kind, double toneBase, int verifyFrames = 1024)
    {
        long end = (long)block.Written(slot);
        if (end < 2048) return (float.PositiveInfinity, 0, 0);
        int want = (int)Math.Min(verifyFrames, end);
        long start = end - want;
        var buffer = new float[want * 2];
        int got = block.ReadFrames(slot, start, buffer);
        if (got < want) return (float.PositiveInfinity, 0, got);
        int period = Math.Max(1, rate / 100);
        int search = Math.Min(128, want);
        int bestOffset = 0;
        float bestError = float.PositiveInfinity;
        for (int offset = 0; offset < period; offset++)
        {
            float error = 0f;
            for (int i = 0; i < search; i++)
            {
                var (expectedL, expectedR) = ExpectedFrame(start + i + offset, channels, rate, kind, toneBase);
                float e = Math.Max(Math.Abs(buffer[i * 2] - expectedL), Math.Abs(buffer[i * 2 + 1] - expectedR));
                if (e > error) error = e;
                if (error >= bestError) break;
            }
            if (error < bestError)
            {
                bestError = error;
                bestOffset = offset;
            }
        }
        float maxError = 0f;
        for (int i = 0; i < want; i++)
        {
            var (expectedL, expectedR) = ExpectedFrame(start + i + bestOffset, channels, rate, kind, toneBase);
            maxError = Math.Max(maxError, Math.Abs(buffer[i * 2] - expectedL));
            maxError = Math.Max(maxError, Math.Abs(buffer[i * 2 + 1] - expectedR));
        }
        return (maxError, bestOffset, got);
    }

    public static RampAnalysis AnalyzeRamp(short[] samples, int rate)
    {
        int frames = samples.Length / 2;
        if (frames < rate / 4)
            return new RampAnalysis(0, 0, 0, 0, false, false, false, false);

        var peak = new float[frames];
        float maxDelta = 0f;
        for (int i = 0; i < frames; i++)
        {
            float l = samples[i * 2] / 32768f;
            float r = samples[i * 2 + 1] / 32768f;
            peak[i] = Math.Max(Math.Abs(l), Math.Abs(r));
            if (i > 0)
            {
                float dl = Math.Abs(l - samples[(i - 1) * 2] / 32768f);
                float dr = Math.Abs(r - samples[(i - 1) * 2 + 1] / 32768f);
                if (dl > maxDelta) maxDelta = dl;
                if (dr > maxDelta) maxDelta = dr;
            }
        }

        int half = Math.Max(1, rate / 1200);
        var envelope = new float[frames];
        for (int i = 0; i < frames; i++)
        {
            float highest = 0f;
            int from = Math.Max(0, i - half);
            int to = Math.Min(frames - 1, i + half);
            for (int j = from; j <= to; j++)
                if (peak[j] > highest) highest = peak[j];
            envelope[i] = highest;
        }

        // Longest silent run in the middle half.
        int bestStart = -1, bestLength = 0;
        for (int i = frames / 4; i < frames * 3 / 4;)
        {
            if (envelope[i] >= 0.001f)
            {
                i++;
                continue;
            }
            int start = i;
            while (i < frames * 3 / 4 && envelope[i] < 0.001f) i++;
            if (i - start > bestLength)
            {
                bestLength = i - start;
                bestStart = start;
            }
        }
        if (bestStart < 0 || bestLength < rate * 50 / 1000)
            return new RampAnalysis(maxDelta, 0, 0, 0, false, false, false, false);

        int silentStart = bestStart;
        int silentEnd = bestStart + bestLength;
        float silentPeak = 0f;
        for (int i = silentStart; i < silentEnd; i++)
            if (peak[i] > silentPeak) silentPeak = peak[i];

        bool before = false, after = false, gradual = false;
        for (int i = 0; i < frames / 8; i++)
            if (envelope[i] > 0.015f) before = true;
        for (int i = frames - frames / 8; i < frames; i++)
            if (envelope[i] > 0.015f) after = true;
        for (int i = Math.Max(0, silentStart - rate / 50); i < silentStart; i++)
            if (envelope[i] > 0.002f && envelope[i] < 0.012f) gradual = true;
        for (int i = silentEnd; i < Math.Min(frames, silentEnd + rate / 50); i++)
            if (envelope[i] > 0.002f && envelope[i] < 0.012f) gradual = true;

        int downFrom = silentStart;
        while (downFrom > 0 && envelope[downFrom - 1] < 0.015f) downFrom--;
        int upTo = silentEnd;
        while (upTo < frames - 1 && envelope[upTo + 1] < 0.015f) upTo++;
        float downMs = (silentStart - downFrom) * 1000f / rate;
        float upMs = (upTo - silentEnd) * 1000f / rate;
        return new RampAnalysis(maxDelta, silentPeak, downMs, upMs, before, true, after, gradual);
    }
}
