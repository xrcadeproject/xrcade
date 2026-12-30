using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xrcade.Sound;

namespace RoomSoundTests;

internal static partial class Program
{
    private static int _passed;
    private static int _failed;
    private static int _skipped;
    private static readonly List<string> Failures = new();
    private static readonly object PrintLock = new();
    private static int _sharedPidSeed = 0x70000000;

    private static int Main()
    {
        string root = FindRepoRoot();
        Console.WriteLine($"INFO root={root} version={RoomSound.Version} cores={Environment.ProcessorCount}");
        Console.WriteLine($"INFO layout block={RoomSoundLayout.BlockSize} stream={RoomSoundLayout.StreamSize} " +
            $"stream_header={RoomSoundLayout.StreamHeaderSize} ring_frames={RoomSoundLayout.RingFrames}");

        Task[] parallel =
        {
            Task.Run(() => RunGroup("reach-distance", TestReachAndDistance)),
            Task.Run(() => RunGroup("spatial", TestSpatial)),
            Task.Run(() => RunGroup("room-presets", TestRoomAndPresets)),
            Task.Run(() => RunGroup("limiter-volume-smoothing", TestLimiterVolumesAndSmoothing)),
            Task.Run(() => RunGroup("shared-push", TestSharedMemoryAndPush)),
            Task.Run(() => RunGroup("pause-jump", TestPauseAndJump)),
            Task.Run(() => RunGroup("drift", TestDrift)),
            Task.Run(() => RunGroup("delay-load", () => TestDelayAndLoadSteps(root))),
            Task.Run(() => RunGroup("wav", () => TestWavs(root))),
        };
        Task.WaitAll(parallel);

        RunGroup("cpu", TestCpu);
        RunGroup("real-device", () => TestRealDevice(root));

        lock (PrintLock)
        {
            Console.WriteLine($"SUMMARY passed={_passed} failed={_failed} skipped={_skipped}");
            foreach (string failure in Failures)
                Console.WriteLine($"FAILED {failure}");
        }
        return _failed == 0 ? 0 : 1;
    }

    private static void RunGroup(string name, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            lock (PrintLock)
            {
                _failed++;
                Failures.Add($"{name} threw {exception.GetType().Name}: {exception.Message}");
                Console.WriteLine($"FAIL group {name}: {exception.GetType().Name}: {exception.Message}");
            }
        }
    }

    private static void Check(string name, bool condition, string detail)
    {
        lock (PrintLock)
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine($"PASS {name}: {detail}");
            }
            else
            {
                _failed++;
                Failures.Add($"{name}: {detail}");
                Console.WriteLine($"FAIL {name}: {detail}");
            }
        }
    }

    private static void Skip(string name, string detail)
    {
        lock (PrintLock)
        {
            _skipped++;
            Console.WriteLine($"SKIP {name}: {detail}");
        }
    }

    private static void Info(string detail)
    {
        lock (PrintLock)
            Console.WriteLine($"INFO {detail}");
    }

    private static string F(double value, int digits = 3) =>
        value.ToString("F" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static string FindRepoRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            DirectoryInfo directory = new DirectoryInfo(start);
            for (int depth = 0; directory != null && depth < 10; depth++, directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "XRCade.csproj")) &&
                    Directory.Exists(Path.Combine(directory.FullName, "native", "room_sound")))
                    return directory.FullName;
            }
        }
        throw new DirectoryNotFoundException("cannot find the XRCade repository root");
    }

    private static RoomSound CreateOffline(uint rate = 48000, uint channels = 2, uint period = 128,
        RoomPreset? preset = null)
    {
        RoomSound sound = new RoomSound();
        if (preset.HasValue)
            sound.SetPreset(preset.Value);
        sound.StartOffline(rate, channels, period);
        return sound;
    }

    private static void SetListener(RoomSound sound)
    {
        sound.SetListener(new RoomVec3(0f, 1.6f, 0f), new RoomVec3(0f, 0f, -1f), new RoomVec3(0f, 1f, 0f));
    }

    private static void SetLeftSpeakerAhead(RoomSound sound, uint game, float distance)
    {
        sound.SetReach(game, 20f);
        sound.SetSpeakers(game,
            new RoomSpeaker
            {
                Position = new RoomVec3(0f, 1.6f, -distance),
                Direction = new RoomVec3(0f, 0f, 1f),
            },
            new RoomSpeaker
            {
                Position = new RoomVec3(1000f, 1000f, 1000f),
                Direction = new RoomVec3(0f, 0f, 1f),
            });
        sound.SetGameVolume(game, 1f);
        sound.SetDistanceDelay(false);
    }

    private static void SetStereoCabinet(RoomSound sound, uint game, float distance)
    {
        sound.SetReach(game, 20f);
        sound.SetSpeakers(game,
            new RoomSpeaker
            {
                Position = new RoomVec3(-0.35f, 1.2f, -distance),
                Direction = new RoomVec3(0f, 0f, 1f),
            },
            new RoomSpeaker
            {
                Position = new RoomVec3(0.35f, 1.2f, -distance),
                Direction = new RoomVec3(0f, 0f, 1f),
            });
        sound.SetGameVolume(game, 1f);
        sound.SetDistanceDelay(false);
    }

    private static void ConfigureDefault(RoomSound sound, RoomPreset? preset = null)
    {
        if (preset.HasValue)
            sound.SetPreset(preset.Value);
        SetListener(sound);
        SetStereoCabinet(sound, 0, 2f);
        sound.SetMasterVolume(1f);
    }

    private static float[] RenderPushed(RoomSound sound, float[] source, int outputFrames, uint rate,
        int channels = 2, int block = 256, int prefill = -1)
    {
        return RenderPushed(sound, new[] { (0u, source) }, outputFrames, rate, channels, block, prefill);
    }

    private static float[] RenderPushed(RoomSound sound, (uint Game, float[] Source)[] sources,
        int outputFrames, uint rate, int channels = 2, int block = 256, int prefill = -1)
    {
        block = Math.Clamp(block, 1, 2400);
        if (prefill < 0)
            prefill = Math.Max(2 * block, (int)(rate / 50));
        prefill = Math.Clamp(prefill, block, 2400);

        float[] output = new float[(long)outputFrames * channels];
        float[] chunkBuffer = new float[(long)block * channels];
        float[] feed = new float[(long)Math.Max(prefill, block) * 2];

        for (int g = 0; g < sources.Length; g++)
        {
            uint game = sources[g].Game;
            float[] source = sources[g].Source;
            FillFeed(feed, 0, prefill, source);
            int accepted = sound.PushStereo(game, feed, prefill, rate);
            if (accepted != prefill)
                throw new InvalidOperationException($"push accepted {accepted} of {prefill} prefill frames");
        }

        int produced = prefill;
        int rendered = 0;
        while (rendered < outputFrames)
        {
            int chunk = Math.Min(block, outputFrames - rendered);
            Array.Clear(chunkBuffer, 0, chunk * channels);
            sound.RenderOffline(chunkBuffer, chunk);
            Array.Copy(chunkBuffer, 0, output, (long)rendered * channels, (long)chunk * channels);
            rendered += chunk;

            for (int g = 0; g < sources.Length; g++)
            {
                uint game = sources[g].Game;
                float[] source = sources[g].Source;
                FillFeed(feed, produced, chunk, source);
                int accepted = sound.PushStereo(game, feed, chunk, rate);
                if (accepted != chunk)
                    throw new InvalidOperationException($"push accepted {accepted} of {chunk} frames");
            }
            produced += chunk;
        }
        return output;
    }

    private static void FillFeed(float[] feed, int sourceFrame, int frames, float[] source)
    {
        int sourceFrames = source?.Length / 2 ?? 0;
        for (int i = 0; i < frames; i++)
        {
            int index = sourceFrame + i;
            if (source != null && index < sourceFrames)
            {
                feed[i * 2] = source[index * 2];
                feed[i * 2 + 1] = source[index * 2 + 1];
            }
            else
            {
                feed[i * 2] = 0f;
                feed[i * 2 + 1] = 0f;
            }
        }
    }

    private static void ConfigureDefaultRoomForTests(RoomSound sound)
    {
        ConfigureDefault(sound);
        sound.SetSharedMemory(0, 0);
    }

    private static uint NextSharedPid()
    {
        return unchecked((uint)System.Threading.Interlocked.Increment(ref _sharedPidSeed));
    }

    private static RoomVec3 NormalizeVec(RoomVec3 value)
    {
        float length = MathF.Sqrt(value.X * value.X + value.Y * value.Y + value.Z * value.Z);
        return length > 1.0e-8f ? new RoomVec3(value.X / length, value.Y / length, value.Z / length)
            : new RoomVec3(0f, 0f, 0f);
    }

    private static float[] SubtractDry(float[] wet, float[] dry) => SignalTools.SubtractDry(wet, dry);

    private static double DbRatio(double numerator, double denominator)
    {
        if (denominator <= 0.0)
            return numerator <= 0.0 ? 0.0 : 1000.0;
        return 20.0 * Math.Log10(Math.Max(numerator, 1.0e-20) / denominator);
    }
}
