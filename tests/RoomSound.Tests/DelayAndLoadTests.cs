using System;
using System.Diagnostics;
using System.IO;
using Xrcade.Sound;

namespace RoomSoundTests;

internal static partial class Program
{
    private static void TestDelayAndLoadSteps(string root)
    {
        const int outputFrames = 20000;
        const int period = 128;
        const int blockFrames = 16;
        const int prefill = 16;
        float[] source = SignalTools.MakeStereo(outputFrames + 8192, 440.0, TestRate, 0.1);

        (float[] Output, RoomSoundStatus Status) RenderShared(int delayMs)
        {
            int pid = (int)NextSharedPid();
            using SharedSoundBlock block = new SharedSoundBlock(pid);
            using RoomSound sound = new RoomSound();
            sound.SetPreset(RoomPreset.Off);
            SetListener(sound);
            SetLeftSpeakerAhead(sound, 0, 1f);
            sound.StartOffline(TestRate, 2, period);
            sound.SetSharedMemory(0, (uint)pid);
            sound.SetDelay(0, delayMs);
            block.ResetStream(0, 1, TestRate, SharedSoundBlock.StateRunning);

            block.Publish(0, source, 0, prefill, out _);
            int produced = prefill;
            float[] output = new float[outputFrames * 2];
            float[] chunk = new float[blockFrames * 2];
            int rendered = 0;
            while (rendered < outputFrames)
            {
                block.Publish(0, source, produced, blockFrames, out _);
                produced += blockFrames;
                Array.Clear(chunk, 0, chunk.Length);
                sound.RenderOffline(chunk, blockFrames);
                Array.Copy(chunk, 0, output, rendered * 2, blockFrames * 2);
                rendered += blockFrames;
            }
            return (output, sound.Status);
        }

        (float[] Output, RoomSoundStatus Status) RenderPush(int delayMs)
        {
            using RoomSound sound = new RoomSound();
            sound.SetPreset(RoomPreset.Off);
            SetListener(sound);
            SetLeftSpeakerAhead(sound, 0, 1f);
            sound.StartOffline(TestRate, 2, period);
            sound.SetDelay(0, delayMs);

            int pushed = sound.PushStereo(0, source, prefill, TestRate);
            if (pushed != prefill)
                throw new InvalidOperationException($"push accepted {pushed} of {prefill} prefill frames");
            int produced = prefill;
            float[] output = new float[outputFrames * 2];
            float[] chunk = new float[blockFrames * 2];
            int rendered = 0;
            while (rendered < outputFrames)
            {
                float[] feed = new float[blockFrames * 2];
                Array.Copy(source, produced * 2, feed, 0, blockFrames * 2);
                int got = sound.PushStereo(0, feed, blockFrames, TestRate);
                if (got != blockFrames)
                    throw new InvalidOperationException($"push accepted {got} of {blockFrames} frames");
                produced += blockFrames;
                Array.Clear(chunk, 0, chunk.Length);
                sound.RenderOffline(chunk, blockFrames);
                Array.Copy(chunk, 0, output, rendered * 2, blockFrames * 2);
                rendered += blockFrames;
            }
            return (output, sound.Status);
        }

        (float[] zero, RoomSoundStatus zeroStatus) = RenderShared(0);
        (float[] delayed, RoomSoundStatus delayedStatus) = RenderShared(100);
        int onsetZero = SignalTools.FindOnset(zero, 2);
        int onsetDelayed = SignalTools.FindOnset(delayed, 2);
        double expectedTargetMs = (2.0 * period + 100.0 * TestRate / 1000.0) / TestRate * 1000.0;
        Check("delay-shared-onset",
            onsetZero >= 0 && onsetDelayed >= 0 &&
            Math.Abs((onsetDelayed - onsetZero) - 100.0 * TestRate / 1000.0) <= 40.0 &&
            delayedStatus.Gaps == 0 && Math.Abs(delayedStatus.TargetWaitMs - expectedTargetMs) < 0.5,
            $"0 ms onset={onsetZero}, 100 ms onset={onsetDelayed}, shift={onsetDelayed - onsetZero} " +
            $"target={F(delayedStatus.TargetWaitMs, 3)} ms expected={F(expectedTargetMs, 3)} ms " +
            $"gaps={delayedStatus.Gaps}");
        Check("delay-shared-wait",
            zeroStatus.Gaps == 0 && Math.Abs(zeroStatus.TargetWaitMs - 2.0 * period * 1000.0 / TestRate) < 0.5 &&
            delayedStatus.WaitMs > zeroStatus.WaitMs + 90.0,
            $"0 ms wait={F(zeroStatus.WaitMs, 3)} ms target={F(zeroStatus.TargetWaitMs, 3)} ms; " +
            $"100 ms wait={F(delayedStatus.WaitMs, 3)} ms");

        (float[] pushZero, _) = RenderPush(0);
        (float[] pushDelayed, _) = RenderPush(100);
        int pushOnsetZero = SignalTools.FindOnset(pushZero, 2);
        int pushOnsetDelayed = SignalTools.FindOnset(pushDelayed, 2);
        Check("delay-push-onset",
            pushOnsetZero >= 0 && pushOnsetDelayed >= 0 &&
            Math.Abs((pushOnsetDelayed - pushOnsetZero) - 100.0 * TestRate / 1000.0) <= 40.0,
            $"0 ms onset={pushOnsetZero}, 100 ms onset={pushOnsetDelayed}, " +
            $"shift={pushOnsetDelayed - pushOnsetZero}");

        string fillTest = Path.Combine(root, "native", "room_sound", "build", "Release",
            "room_sound_fill_test.exe");
        if (!File.Exists(fillTest))
        {
            Skip("load-steps-unit", $"no {fillTest}, native/room_sound/build.ps1 builds it");
            return;
        }
        ProcessStartInfo info = new(fillTest)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        using Process process = Process.Start(info);
        if (process == null)
        {
            Check("load-steps-unit-run", false, "process did not start");
            return;
        }
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        bool exited = process.WaitForExit(5000);
        int passCount = 0;
        bool anyFail = false;
        foreach (string line in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith("PASS", StringComparison.Ordinal)) passCount++;
            if (line.StartsWith("FAIL", StringComparison.Ordinal)) anyFail = true;
        }
        Check("load-steps-unit-run",
            exited && process.ExitCode == 0 && !anyFail && passCount >= 12,
            $"exited={exited} code={(exited ? process.ExitCode : -1)} pass={passCount} fail={anyFail} " +
            $"stderr={stderr.Trim()}");
    }
}
