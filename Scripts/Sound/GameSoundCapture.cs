using System;
using System.Runtime.InteropServices;

namespace Xrcade.Sound;

/// <summary>Undoes the Windows session attenuation on the float capture and keeps the 16-bit network format.</summary>
public static class GameSoundCapture
{
    public const float MinimumVolume = 0.001f;

    public static short[] ToPcm16(ReadOnlySpan<float> samples, float appliedVolume)
    {
        float divisor = float.IsFinite(appliedVolume) ? Math.Clamp(appliedVolume, MinimumVolume, 1f) : 1f;
        var pcm = new short[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            float value = samples[i] / divisor;
            pcm[i] = (short)Math.Clamp(MathF.Round(value * 32767f), -32768f, 32767f);
        }
        return pcm;
    }

    public static short[] ToPcm16(byte[] floatBytes, float appliedVolume)
    {
        int frames = floatBytes.Length / 8;
        int samples = frames * 2;
        return ToPcm16(MemoryMarshal.Cast<byte, float>(floatBytes.AsSpan(0, frames * 8)), appliedVolume);
    }
}
