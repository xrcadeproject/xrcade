using System;
using System.IO;
namespace RoomSoundTests;

internal static class SignalTools
{
    public static float[] MakeStereo(int frames, double frequency, double rate, double amplitude,
        double phase = 0.0)
    {
        float[] data = new float[frames * 2];
        double step = 2.0 * Math.PI * frequency / rate;
        for (int i = 0; i < frames; i++)
        {
            float sample = (float)(Math.Sin(phase + i * step) * amplitude);
            data[i * 2] = sample;
            data[i * 2 + 1] = sample;
        }
        return data;
    }

    public static float[] AddImpulse(float[] stereo, int frame, float amplitude = 1.0f)
    {
        stereo[frame * 2] += amplitude;
        stereo[frame * 2 + 1] += amplitude;
        return stereo;
    }

    public static float[] MakeImpulseResponse(int frames, int impulseFrame, float amplitude = 1.0f)
    {
        float[] data = new float[frames * 2];
        return AddImpulse(data, impulseFrame, amplitude);
    }

    public static float Peak(float[] interleaved, int channels = 2, int startFrame = 0, int endFrame = -1)
    {
        if (endFrame < 0 || endFrame > interleaved.Length / channels)
            endFrame = interleaved.Length / channels;
        float peak = 0.0f;
        for (int frame = startFrame; frame < endFrame; frame++)
        {
            int baseIndex = frame * channels;
            for (int c = 0; c < channels; c++)
            {
                float value = Math.Abs(interleaved[baseIndex + c]);
                if (float.IsNaN(value) || float.IsInfinity(value))
                    return float.PositiveInfinity;
                if (value > peak)
                    peak = value;
            }
        }
        return peak;
    }

    public static bool AllFinite(float[] interleaved)
    {
        for (int i = 0; i < interleaved.Length; i++)
        {
            if (!float.IsFinite(interleaved[i]))
                return false;
        }
        return true;
    }

    public static double Rms(float[] interleaved, int channels, int startFrame, int endFrame, int channel = 0)
    {
        if (endFrame > interleaved.Length / channels)
            endFrame = interleaved.Length / channels;
        double sum = 0.0;
        int count = 0;
        for (int frame = startFrame; frame < endFrame; frame++)
        {
            double value = interleaved[frame * channels + channel];
            sum += value * value;
            count++;
        }
        return count == 0 ? 0.0 : Math.Sqrt(sum / count);
    }

    public static double RmsBoth(float[] interleaved, int channels, int startFrame, int endFrame)
    {
        if (endFrame > interleaved.Length / channels)
            endFrame = interleaved.Length / channels;
        double sum = 0.0;
        int count = 0;
        for (int frame = startFrame; frame < endFrame; frame++)
        {
            for (int c = 0; c < channels; c++)
            {
                double value = interleaved[frame * channels + c];
                sum += value * value;
                count++;
            }
        }
        return count == 0 ? 0.0 : Math.Sqrt(sum / count);
    }

    public static double DftAmplitude(float[] interleaved, int channels, int channel, int startFrame,
        int endFrame, double rate, double frequency)
    {
        int count = endFrame - startFrame;
        if (count <= 1)
            return 0.0;
        double step = 2.0 * Math.PI * frequency / rate;
        double re = 0.0;
        double im = 0.0;
        double weightSum = 0.0;
        for (int i = 0; i < count; i++)
        {
            double window = 0.5 - 0.5 * Math.Cos(2.0 * Math.PI * i / (count - 1));
            double value = interleaved[(startFrame + i) * channels + channel] * window;
            double phase = step * i;
            re += value * Math.Cos(phase);
            im -= value * Math.Sin(phase);
            weightSum += window;
        }
        return weightSum > 0.0 ? 2.0 * Math.Sqrt(re * re + im * im) / weightSum : 0.0;
    }

    public static double EstimateFrequency(float[] interleaved, int channels, int channel, int startFrame,
        int endFrame, double rate)
    {
        double mean = 0.0;
        int count = endFrame - startFrame;
        for (int i = startFrame; i < endFrame; i++)
            mean += interleaved[i * channels + channel];
        mean /= count;

        double previous = interleaved[startFrame * channels + channel] - mean;
        double firstCrossing = double.NaN;
        double lastCrossing = double.NaN;
        int crossings = 0;
        for (int i = startFrame + 1; i < endFrame; i++)
        {
            double current = interleaved[i * channels + channel] - mean;
            if (previous <= 0.0 && current > 0.0)
            {
                double crossing = (i - 1) + (-previous) / (current - previous);
                if (double.IsNaN(firstCrossing))
                    firstCrossing = crossing;
                lastCrossing = crossing;
                crossings++;
            }
            previous = current;
        }
        if (crossings < 2 || lastCrossing <= firstCrossing)
            return 0.0;
        return (crossings - 1) * rate / (lastCrossing - firstCrossing);
    }

    public static int FindOnset(float[] interleaved, int channels, int startFrame = 0)
    {
        float peak = Peak(interleaved, channels);
        if (peak <= 0.0f)
            return -1;
        float threshold = Math.Max(peak * 0.005f, 1.0e-7f);
        for (int frame = startFrame; frame < interleaved.Length / channels; frame++)
        {
            for (int c = 0; c < channels; c++)
            {
                if (Math.Abs(interleaved[frame * channels + c]) >= threshold)
                    return frame;
            }
        }
        return -1;
    }

    public static int FindOnsetChannel(float[] interleaved, int channels, int channel, int startFrame = 0)
    {
        int frames = interleaved.Length / channels;
        float peak = 0.0f;
        for (int frame = startFrame; frame < frames; frame++)
        {
            float value = Math.Abs(interleaved[frame * channels + channel]);
            if (value > peak)
                peak = value;
        }
        if (peak <= 0.0f)
            return -1;
        float threshold = Math.Max(peak * 0.005f, 1.0e-7f);
        for (int frame = startFrame; frame < frames; frame++)
        {
            if (Math.Abs(interleaved[frame * channels + channel]) >= threshold)
                return frame;
        }
        return -1;
    }

    public static int FindPeakIndex(float[] interleaved, int channels, int startFrame = 0, int endFrame = -1)
    {
        if (endFrame < 0 || endFrame > interleaved.Length / channels)
            endFrame = interleaved.Length / channels;
        float peak = -1.0f;
        int index = -1;
        for (int frame = startFrame; frame < endFrame; frame++)
        {
            for (int c = 0; c < channels; c++)
            {
                float value = Math.Abs(interleaved[frame * channels + c]);
                if (value > peak)
                {
                    peak = value;
                    index = frame;
                }
            }
        }
        return index;
    }

    public static double MeasureT60(float[] interleaved, int channels, int startFrame, int endFrame,
        double rate, out double rSquared)
    {
        rSquared = 0.0;
        int frames = endFrame - startFrame;
        if (frames < 64)
            return 0.0;
        double[] energy = new double[frames];
        for (int i = 0; i < frames; i++)
        {
            double sum = 0.0;
            for (int c = 0; c < channels; c++)
            {
                double value = interleaved[(startFrame + i) * channels + c];
                sum += value * value;
            }
            energy[i] = sum;
        }
        double[] schroeder = new double[frames];
        double running = 0.0;
        for (int i = frames - 1; i >= 0; i--)
        {
            running += energy[i];
            schroeder[i] = running;
        }
        double total = schroeder[0];
        if (total <= 1.0e-20)
            return 0.0;

        double sx = 0.0, sy = 0.0, sxx = 0.0, sxy = 0.0, syy = 0.0;
        int used = 0;
        for (int i = 0; i < frames; i++)
        {
            if (schroeder[i] <= 0.0)
                break;
            double db = 10.0 * Math.Log10(schroeder[i] / total);
            if (db > -5.0)
                continue;
            if (db < -40.0)
                break;
            double t = i / rate;
            sx += t;
            sy += db;
            sxx += t * t;
            sxy += t * db;
            syy += db * db;
            used++;
        }
        if (used < 16)
            return 0.0;
        double denominator = used * sxx - sx * sx;
        if (Math.Abs(denominator) < 1.0e-18)
            return 0.0;
        double slope = (used * sxy - sx * sy) / denominator;
        double intercept = (sy - slope * sx) / used;
        double meanY = sy / used;
        double ssTot = 0.0;
        double ssRes = 0.0;
        for (int i = 0; i < frames; i++)
        {
            if (schroeder[i] <= 0.0)
                break;
            double db = 10.0 * Math.Log10(schroeder[i] / total);
            if (db > -5.0)
                continue;
            if (db < -40.0)
                break;
            double t = i / rate;
            double fit = intercept + slope * t;
            ssTot += (db - meanY) * (db - meanY);
            ssRes += (db - fit) * (db - fit);
        }
        rSquared = ssTot > 0.0 ? 1.0 - ssRes / ssTot : 1.0;
        return slope < -1.0e-9 ? -60.0 / slope : 0.0;
    }

    public static float[] FilterBiquad(float[] interleaved, int channels, int channel, double rate,
        double cutoffHz, bool highpass)
    {
        int frames = interleaved.Length / channels;
        float[] output = new float[frames];
        double w0 = 2.0 * Math.PI * cutoffHz / rate;
        double cos = Math.Cos(w0);
        double alpha = Math.Sin(w0) / (2.0 * 0.7071067811865476);
        double b0, b1, b2;
        if (highpass)
        {
            b0 = (1.0 + cos) * 0.5;
            b1 = -(1.0 + cos);
            b2 = (1.0 + cos) * 0.5;
        }
        else
        {
            b0 = (1.0 - cos) * 0.5;
            b1 = 1.0 - cos;
            b2 = (1.0 - cos) * 0.5;
        }
        double a0 = 1.0 + alpha;
        double a1 = -2.0 * cos;
        double a2 = 1.0 - alpha;
        b0 /= a0;
        b1 /= a0;
        b2 /= a0;
        a1 /= a0;
        a2 /= a0;
        double z1 = 0.0;
        double z2 = 0.0;
        for (int i = 0; i < frames; i++)
        {
            double x = interleaved[i * channels + channel];
            double y = b0 * x + z1;
            z1 = b1 * x - a1 * y + z2;
            z2 = b2 * x - a2 * y;
            output[i] = (float)y;
        }
        return output;
    }

    public static double MeasureMonoT60(float[] mono, double rate, out double rSquared)
    {
        float[] stereo = new float[mono.Length * 2];
        for (int i = 0; i < mono.Length; i++)
        {
            stereo[i * 2] = mono[i];
            stereo[i * 2 + 1] = 0.0f;
        }
        return MeasureT60(stereo, 2, 0, mono.Length, rate, out rSquared);
    }

    public static float[] SubtractDry(float[] wet, float[] dry)
    {
        int length = Math.Min(wet.Length, dry.Length);
        float[] result = new float[length];
        for (int i = 0; i < length; i++)
            result[i] = wet[i] - dry[i];
        return result;
    }

    public static float[] GenerateBeat(int frames, uint rate)
    {
        float[] data = new float[frames * 2];
        uint noiseStateL = 0x12345678u;
        uint noiseStateR = 0x87654321u;
        int beatFrames = (int)(rate / 2.0);
        int halfBeatFrames = (int)(rate / 4.0);

        for (int beat = 0; beat * beatFrames < frames; beat++)
        {
            int start = beat * beatFrames;
            int kickFrames = Math.Min((int)(rate * 0.32), frames - start);
            double kickPhase = 0.0;
            for (int i = 0; i < kickFrames; i++)
            {
                double time = i / (double)rate;
                double frequency = 45.0 + 95.0 * Math.Exp(-time / 0.045);
                kickPhase += 2.0 * Math.PI * frequency / rate;
                float envelope = (float)Math.Exp(-time / 0.16);
                float value = (float)(Math.Sin(kickPhase) * envelope * 0.50);
                data[(start + i) * 2] += value;
                data[(start + i) * 2 + 1] += value;
            }

            if (beat % 4 == 2)
            {
                int snareFrames = Math.Min((int)(rate * 0.24), frames - start);
                for (int i = 0; i < snareFrames; i++)
                {
                    double time = i / (double)rate;
                    float envelope = (float)Math.Exp(-time / 0.075);
                    noiseStateL = noiseStateL * 1664525u + 1013904223u;
                    noiseStateR = noiseStateR * 1664525u + 1013904223u;
                    float noiseL = ((int)(noiseStateL >> 8) / 8388608.0f - 1.0f);
                    float noiseR = ((int)(noiseStateR >> 8) / 8388608.0f - 1.0f);
                    float body = (float)(Math.Sin(2.0 * Math.PI * 185.0 * time) * 0.12);
                    data[(start + i) * 2] += (noiseL * 0.17f + body) * envelope;
                    data[(start + i) * 2 + 1] += (noiseR * 0.17f + body) * envelope;
                }
            }

            for (int half = 0; half < 2; half++)
            {
                int hatStart = start + half * halfBeatFrames;
                if (hatStart >= frames)
                    break;
                int hatFrames = Math.Min((int)(rate * 0.07), frames - hatStart);
                float previous = 0.0f;
                for (int i = 0; i < hatFrames; i++)
                {
                    double time = i / (double)rate;
                    noiseStateL = noiseStateL * 1664525u + 1013904223u;
                    float noise = ((int)(noiseStateL >> 8) / 8388608.0f - 1.0f);
                    float high = noise - previous;
                    previous = noise;
                    float envelope = (float)Math.Exp(-time / 0.018);
                    float value = high * envelope * 0.10f;
                    bool left = ((beat * 2 + half) & 1) == 0;
                    data[(hatStart + i) * 2] += left ? value : value * 0.25f;
                    data[(hatStart + i) * 2 + 1] += left ? value * 0.25f : value;
                }
            }

            double[] notes = { 55.0, 65.41, 73.42, 49.0 };
            double note = notes[beat % notes.Length];
            int bassFrames = Math.Min((int)(rate * 0.42), frames - start);
            for (int i = 0; i < bassFrames; i++)
            {
                double time = i / (double)rate;
                float envelope = (float)(Math.Exp(-time / 0.18) * (1.0 - Math.Exp(-time / 0.005)));
                float value = (float)(Math.Sin(2.0 * Math.PI * note * time) * envelope * 0.16);
                data[(start + i) * 2] += value;
                data[(start + i) * 2 + 1] += value;
            }
        }

        float peak = Peak(data);
        if (peak > 0.35f)
        {
            float scale = 0.35f / peak;
            for (int i = 0; i < data.Length; i++)
                data[i] *= scale;
        }
        return data;
    }

    public static void WriteWav(string path, float[] interleavedStereo, int frames, uint rate)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        int dataBytes = frames * 2 * sizeof(short);
        using FileStream stream = File.Create(path);
        using BinaryWriter writer = new BinaryWriter(stream);
        writer.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' });
        writer.Write(36 + dataBytes);
        writer.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E' });
        writer.Write(new[] { (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)2);
        writer.Write(rate);
        writer.Write(rate * 4u);
        writer.Write((short)4);
        writer.Write((short)16);
        writer.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' });
        writer.Write(dataBytes);
        for (int i = 0; i < frames * 2; i++)
        {
            float sample = Math.Clamp(interleavedStereo[i], -1.0f, 1.0f);
            short value = (short)Math.Round(sample * 32767.0f);
            writer.Write(value);
        }
    }
}
