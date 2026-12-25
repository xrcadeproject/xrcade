using System;
using System.Runtime.InteropServices;

namespace Xrcade.Play;

/// <summary>Takes fans, keys and hum out of a voice, with the RNNoise library. Works in place on 48 kHz mono.</summary>
public sealed class NoiseFilter : IDisposable
{
    private const int Piece = 480;
    // The library counts in 16-bit samples.
    private const float Scale = 32768;

    private readonly float[] _in = new float[Piece], _out = new float[Piece];
    private IntPtr _state;

    public NoiseFilter() => _state = rnnoise_create(IntPtr.Zero);

    /// <param name="samples">A multiple of 480.</param>
    public void Clean(Span<float> samples)
    {
        if (samples.Length % Piece != 0)
            throw new ArgumentException($"{samples.Length} samples");
        for (; samples.Length > 0; samples = samples[Piece..])
        {
            for (int i = 0; i < Piece; i++)
                _in[i] = samples[i] * Scale;
            rnnoise_process_frame(_state, _out, _in);
            for (int i = 0; i < Piece; i++)
                samples[i] = _out[i] / Scale;
        }
    }

    public void Dispose()
    {
        if (_state != IntPtr.Zero)
            rnnoise_destroy(_state);
        _state = IntPtr.Zero;
    }

    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr rnnoise_create(IntPtr model);
    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)]
    private static extern void rnnoise_destroy(IntPtr state);
    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)]
    private static extern float rnnoise_process_frame(IntPtr state, float[] to, float[] from);
}
