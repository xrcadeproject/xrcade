using System;
using System.Diagnostics;
using Xrcade.Sound;

namespace RoomSoundTests;

internal static partial class Program
{
    private static void TestDrift()
    {
        const uint outRate = 10000;
        const uint sourceRate = 10002; // +200 ppm against the output clock
        const int period = 128;
        const int block = 64;
        const int totalBlocks = 281250; // 30 minutes at 10 kHz in 64-frame blocks
        const int totalFrames = totalBlocks * block;
        const double amplitude = 0.05;

        int pid = (int)NextSharedPid();
        using SharedSoundBlock blockMap = new SharedSoundBlock(pid);
        using RoomSound sound = new RoomSound();
        sound.SetPreset(RoomPreset.Off);
        SetListener(sound);
        SetLeftSpeakerAhead(sound, 0, 1f);
        sound.StartOffline(outRate, 2, period);
        sound.SetSharedMemory(0, (uint)pid);
        blockMap.ResetStream(0, 1, sourceRate, SharedSoundBlock.StateRunning);

        const int tableFrames = 5001; // 1000 Hz at 10002 Hz repeats every 5001 frames
        float[] table = new float[tableFrames];
        for (int i = 0; i < tableFrames; i++)
            table[i] = (float)(Math.Sin(2.0 * Math.PI * 1000.0 * i / sourceRate) * amplitude);

        float[] chunk = new float[block * 2];
        double blockSource = block * (double)sourceRate / outRate;
        int prefill = (int)Math.Ceiling(2.0 * period * sourceRate / outRate) +
            (int)Math.Ceiling(blockSource) + 32;
        float[] scratch = new float[(prefill + 64) * 2];
        int sourceIndex = 0;
        for (int i = 0; i < prefill; i++)
        {
            float value = table[sourceIndex % tableFrames];
            scratch[i * 2] = value;
            scratch[i * 2 + 1] = value;
            sourceIndex++;
        }
        blockMap.Publish(0, scratch, 0, prefill, out _);

        int produced = prefill;
        double producedExact = prefill;
        float previousLast = 0f;
        float maxDelta = 0f;
        bool allFinite = true;
        TimeSpan cpuBefore = Process.GetCurrentProcess().TotalProcessorTime;
        long wallBefore = Stopwatch.GetTimestamp();
        for (int b = 0; b < totalBlocks; b++)
        {
            producedExact += blockSource;
            int wanted = (int)Math.Floor(producedExact + 1.0e-9);
            int publishCount = wanted - produced;
            if (publishCount > 0)
            {
                for (int i = 0; i < publishCount; i++)
                {
                    float value = table[sourceIndex % tableFrames];
                    scratch[i * 2] = value;
                    scratch[i * 2 + 1] = value;
                    sourceIndex++;
                }
                blockMap.Publish(0, scratch, 0, publishCount, out _);
                produced = wanted;
            }

            sound.RenderOffline(chunk, block);
            float previous = previousLast;
            for (int i = 0; i < block; i++)
            {
                float value = chunk[i * 2];
                if (!float.IsFinite(value))
                    allFinite = false;
                float delta = Math.Abs(value - previous);
                if (delta > maxDelta)
                    maxDelta = delta;
                previous = value;
            }
            previousLast = previous;
        }
        double wallSeconds = (Stopwatch.GetTimestamp() - wallBefore) / (double)Stopwatch.Frequency;
        double cpuSeconds = (Process.GetCurrentProcess().TotalProcessorTime - cpuBefore).TotalSeconds;
        RoomSoundStatus status = sound.Status;

        Check("drift-30min-no-gap",
            allFinite && status.Gaps == 0 && status.FramesRendered == (ulong)totalFrames &&
            status.ActiveStreams == 1,
            $"200 ppm, 30 min at 10 kHz (source 10002 Hz): frames={status.FramesRendered} gaps={status.Gaps} " +
            $"finite={allFinite} wall={F(wallSeconds, 2)} s cpu={F(cpuSeconds, 2)} s");
        Check("drift-target-wait",
            Math.Abs(status.TargetWaitMs - 25.6) < 0.1 && status.WaitMs > 17.0 && status.WaitMs < 32.0,
            $"wait={F(status.WaitMs, 3)} ms target={F(status.TargetWaitMs, 3)} ms (2 output periods)");
        Check("drift-smooth-resampler",
            maxDelta < 0.05f && status.Peak > 0.02f && status.Peak <= 0.8912515f,
            $"1 kHz peak={F(status.Peak, 4)} max adjacent delta={F(maxDelta, 5)}");

        const uint fastOut = 48000;
        int fastPid = (int)NextSharedPid();
        using SharedSoundBlock fastMap = new SharedSoundBlock(fastPid);
        using RoomSound fastSound = new RoomSound();
        fastSound.SetPreset(RoomPreset.Off);
        SetListener(fastSound);
        SetLeftSpeakerAhead(fastSound, 0, 1f);
        fastSound.StartOffline(fastOut, 2, 128);
        fastSound.SetSharedMemory(0, (uint)fastPid);
        fastMap.ResetStream(0, 1, fastOut, SharedSoundBlock.StateRunning);

        const int fastBlock = 256;
        const int fastFrames = (int)(fastOut * 5 / 2); // 2.5 s
        const double excess = 1.02; // untouched, the resampler would need +2 %
        float[] sine = new float[48];
        for (int i = 0; i < sine.Length; i++)
            sine[i] = (float)(Math.Sin(2.0 * Math.PI * i / 48.0) * 0.05);
        float[] fastChunk = new float[fastBlock * 2];
        float[] fastOutput = new float[fastFrames * 2];
        int fastPrefill = 2 * 128 + (int)Math.Ceiling(fastBlock * excess) + 32;
        float[] fastScratch = new float[(fastPrefill + 64) * 2];
        int fastSource = 0;
        for (int i = 0; i < fastPrefill; i++)
        {
            float value = sine[fastSource % 48];
            fastScratch[i * 2] = value;
            fastScratch[i * 2 + 1] = value;
            fastSource++;
        }
        fastMap.Publish(0, fastScratch, 0, fastPrefill, out _);
        int fastProduced = fastPrefill;
        double fastExact = fastPrefill;
        int fastRendered = 0;
        while (fastRendered < fastFrames)
        {
            int count = Math.Min(fastBlock, fastFrames - fastRendered);
            fastExact += count * excess;
            int wanted = (int)Math.Floor(fastExact + 1.0e-9);
            int publishCount = wanted - fastProduced;
            if (publishCount > 0)
            {
                for (int i = 0; i < publishCount; i++)
                {
                    float value = sine[fastSource % 48];
                    fastScratch[i * 2] = value;
                    fastScratch[i * 2 + 1] = value;
                    fastSource++;
                }
                fastMap.Publish(0, fastScratch, 0, publishCount, out _);
                fastProduced = wanted;
            }
            Array.Clear(fastChunk, 0, fastChunk.Length);
            fastSound.RenderOffline(fastChunk, count);
            Array.Copy(fastChunk, 0, fastOutput, fastRendered * 2, count * 2);
            fastRendered += count;
        }

        double[] frequencies = new double[4];
        double[] rmsValues = new double[4];
        int windows = 0;
        for (int w = 0; w < frequencies.Length; w++)
        {
            int start = (int)(fastOut * (0.6 + 0.4 * w));
            int end = Math.Min(fastFrames, start + (int)(fastOut * 0.4));
            frequencies[w] = SignalTools.EstimateFrequency(fastOutput, 2, 0, start, end, fastOut);
            rmsValues[w] = SignalTools.Rms(fastOutput, 2, start, end, 0);
            windows++;
        }
        double minFrequency = double.MaxValue;
        double maxFrequency = 0.0;
        double minRms = double.MaxValue;
        double maxRms = 0.0;
        foreach (double value in frequencies)
        {
            minFrequency = Math.Min(minFrequency, value);
            maxFrequency = Math.Max(maxFrequency, value);
        }
        foreach (double value in rmsValues)
        {
            minRms = Math.Min(minRms, value);
            maxRms = Math.Max(maxRms, value);
        }
        float fastPeakDelta = 0f;
        for (int i = 1; i < fastFrames; i++)
            fastPeakDelta = Math.Max(fastPeakDelta, Math.Abs(fastOutput[i * 2] - fastOutput[(i - 1) * 2]));
        RoomSoundStatus fastStatus = fastSound.Status;
        Check("drift-speed-cap-0.5pct",
            fastStatus.Gaps == 0 && minFrequency > 1003.5 && maxFrequency < 1006.5 &&
            maxFrequency - minFrequency < 0.5 && fastPeakDelta < 0.015f,
            $"+2% input, 2.5 s: frequency windows {F(frequencies[0], 3)}, {F(frequencies[1], 3)}, " +
            $"{F(frequencies[2], 3)}, {F(frequencies[3], 3)} Hz (cap 1005 Hz), gaps={fastStatus.Gaps}, " +
            $"max delta={F(fastPeakDelta, 5)}");
        Check("drift-speed-cap-stable-level",
            minRms > 0.030 && maxRms < 0.040 && maxRms / Math.Max(minRms, 1.0e-9) < 1.03,
            $"RMS windows {F(rmsValues[0], 4)}, {F(rmsValues[1], 4)}, {F(rmsValues[2], 4)}, " +
            $"{F(rmsValues[3], 4)} (input RMS 0.0354), {windows} windows");
    }

    private static void TestPauseAndJump()
    {
        const double amplitude = 0.05;
        const int blockFrames = 240;

        float[] Source440(int frames)
        {
            float[] source = new float[frames * 2];
            for (int i = 0; i < frames; i++)
            {
                float value = (float)(Math.Sin(2.0 * Math.PI * 440.0 * i / TestRate) * amplitude);
                source[i * 2] = value;
                source[i * 2 + 1] = value;
            }
            return source;
        }

        float[] Source1k(int frames, bool startAtPeak)
        {
            float[] source = new float[frames * 2];
            double phase = startAtPeak ? Math.PI * 0.5 : 0.0;
            for (int i = 0; i < frames; i++)
            {
                float value = (float)(Math.Sin(phase + 2.0 * Math.PI * 1000.0 * i / TestRate) * amplitude);
                source[i * 2] = value;
                source[i * 2 + 1] = value;
            }
            return source;
        }

        int pid = (int)NextSharedPid();
        using SharedSoundBlock block = new SharedSoundBlock(pid);
        using RoomSound sound = new RoomSound();
        sound.SetPreset(RoomPreset.Off);
        SetListener(sound);
        SetLeftSpeakerAhead(sound, 0, 1f);
        sound.StartOffline(TestRate, 2, 128);
        sound.SetSharedMemory(0, (uint)pid);
        block.ResetStream(0, 1, TestRate, SharedSoundBlock.StateRunning);

        int prefill = 2 * 128 + blockFrames + 32;
        float[] tone440 = Source440(prefill + 48000 + blockFrames * 4);
        block.Publish(0, tone440, 0, prefill, out _);
        int produced = prefill;
        float[] chunk = new float[blockFrames * 2];
        float[] steady = new float[38400 * 2];
        for (int rendered = 0; rendered < 38400; rendered += blockFrames)
        {
            block.Publish(0, tone440, produced, blockFrames, out _);
            produced += blockFrames;
            sound.RenderOffline(chunk, blockFrames);
            Array.Copy(chunk, 0, steady, rendered * 2, blockFrames * 2);
        }
        double steadyAmp = SignalTools.DftAmplitude(steady, 2, 0, 14400, 38400, TestRate, 440.0);
        Check("pause-before-steady",
            Math.Abs(steadyAmp - amplitude) < 0.003 && sound.Status.Gaps == 0,
            $"440 Hz steady amplitude={F(steadyAmp, 4)} (input {F(amplitude, 3)}) gaps={sound.Status.Gaps}");

        float[] paused = new float[24000 * 2];
        for (int rendered = 0; rendered < 24000; rendered += blockFrames)
        {
            Array.Clear(chunk, 0, chunk.Length);
            sound.RenderOffline(chunk, blockFrames);
            Array.Copy(chunk, 0, paused, rendered * 2, blockFrames * 2);
        }
        float pausedTailPeak = SignalTools.Peak(paused, 2, 19200, 24000);
        float pauseMaxDelta = 0f;
        for (int i = 1; i < 24000; i++)
            pauseMaxDelta = Math.Max(pauseMaxDelta, Math.Abs(paused[i * 2] - paused[(i - 1) * 2]));
        Check("pause-fades-to-silence",
            pausedTailPeak < 1.0e-7f && sound.Status.Gaps == 1 && pauseMaxDelta < 0.01f,
            $"tail peak={pausedTailPeak:E2} gaps={sound.Status.Gaps} fade max delta={F(pauseMaxDelta, 5)}");

        float[] resume1k = Source1k(blockFrames * 300 + blockFrames, startAtPeak: true);
        int resumeProduced = 0;
        float[] resumed = new float[72000 * 2];
        for (int rendered = 0; rendered < 72000; rendered += blockFrames)
        {
            block.Publish(0, resume1k, resumeProduced, blockFrames, out _);
            resumeProduced += blockFrames;
            Array.Clear(chunk, 0, chunk.Length);
            sound.RenderOffline(chunk, blockFrames);
            Array.Copy(chunk, 0, resumed, rendered * 2, blockFrames * 2);
        }
        double resumeOld = SignalTools.DftAmplitude(resumed, 2, 0, 9600, 57600, TestRate, 440.0);
        double resumeNew = SignalTools.DftAmplitude(resumed, 2, 0, 9600, 57600, TestRate, 1000.0);
        float resumeOnsetPeak = 0f;
        for (int i = 0; i < 12; i++)
            resumeOnsetPeak = Math.Max(resumeOnsetPeak, Math.Abs(resumed[i * 2]));
        float resumeMaxDelta = 0f;
        for (int i = 1; i < 72000; i++)
        {
            float delta = Math.Abs(resumed[i * 2] - resumed[(i - 1) * 2]);
            if (delta > resumeMaxDelta)
                resumeMaxDelta = delta;
        }
        Check("pause-resume-jump-ramp",
            resumeNew > amplitude - 0.003 && resumeNew < amplitude + 0.003 && resumeOld < 0.001 &&
            resumeOnsetPeak < 0.01f && resumeMaxDelta < 0.01f,
            $"1 kHz={F(resumeNew, 4)} old 440 Hz={resumeOld:E2} first-12-frame peak={F(resumeOnsetPeak, 5)} " +
            $"max delta={F(resumeMaxDelta, 5)} gaps={sound.Status.Gaps}");

        int jumpPid = (int)NextSharedPid();
        using SharedSoundBlock jumpBlock = new SharedSoundBlock(jumpPid);
        using RoomSound jumpSound = new RoomSound();
        jumpSound.SetPreset(RoomPreset.Off);
        SetListener(jumpSound);
        SetLeftSpeakerAhead(jumpSound, 0, 1f);
        jumpSound.StartOffline(TestRate, 2, 128);
        jumpSound.SetSharedMemory(0, (uint)jumpPid);
        jumpBlock.ResetStream(0, 1, TestRate, SharedSoundBlock.StateRunning);

        float[] start440 = Source440(prefill + 4800);
        jumpBlock.Publish(0, start440, 0, prefill, out _);
        int jumpProduced = prefill;
        float lastSteadySample = 0f;
        for (int rendered = 0; rendered < 2400; rendered += blockFrames)
        {
            jumpBlock.Publish(0, start440, jumpProduced, blockFrames, out _);
            jumpProduced += blockFrames;
            Array.Clear(chunk, 0, chunk.Length);
            jumpSound.RenderOffline(chunk, blockFrames);
            lastSteadySample = chunk[(blockFrames - 1) * 2];
        }
        int gapsBeforeJump = (int)jumpSound.Status.Gaps;
        float[] burst = new float[6000 * 2];
        for (int i = 0; i < 4800; i++)
        {
            float value = (float)(Math.Sin(2.0 * Math.PI * 440.0 * i / TestRate) * amplitude);
            burst[i * 2] = value;
            burst[i * 2 + 1] = value;
        }
        for (int i = 0; i < 1200; i++)
        {
            float value = (float)(Math.Cos(2.0 * Math.PI * 1000.0 * i / TestRate) * amplitude);
            burst[(4800 + i) * 2] = value;
            burst[(4800 + i) * 2 + 1] = value;
        }
        jumpBlock.Publish(0, burst, 0, 6000, out _);
        float[] jump1k = Source1k(blockFrames * 200 + blockFrames, startAtPeak: true);
        int jump1kProduced = 0;
        float[] jumped = new float[48000 * 2];
        for (int rendered = 0; rendered < 48000; rendered += blockFrames)
        {
            if (rendered > 0)
            {
                jumpBlock.Publish(0, jump1k, jump1kProduced, blockFrames, out _);
                jump1kProduced += blockFrames;
            }
            Array.Clear(chunk, 0, chunk.Length);
            jumpSound.RenderOffline(chunk, blockFrames);
            Array.Copy(chunk, 0, jumped, rendered * 2, blockFrames * 2);
        }
        double jumpOld = SignalTools.DftAmplitude(jumped, 2, 0, 240, 4800, TestRate, 440.0);
        double jumpNew = SignalTools.DftAmplitude(jumped, 2, 0, 240, 4800, TestRate, 1000.0);
        float jumpBoundaryDelta = Math.Abs(jumped[0] - lastSteadySample);
        float jumpMaxDelta = 0f;
        for (int i = 1; i < 48000; i++)
            jumpMaxDelta = Math.Max(jumpMaxDelta, Math.Abs(jumped[i * 2] - jumped[(i - 1) * 2]));
        Check("shared-backlog-jump-100ms",
            jumpNew > amplitude - 0.003 && jumpNew < amplitude + 0.003 && jumpOld < 0.003 &&
            jumpBoundaryDelta < 0.015f && jumpMaxDelta < 0.015f &&
            jumpSound.Status.Gaps == (ulong)gapsBeforeJump,
            $"6000-frame burst (125 ms) after steady 440 Hz: first 0.1 s 1 kHz={F(jumpNew, 4)} " +
            $"old 440 Hz={F(jumpOld, 5)} boundary delta={F(jumpBoundaryDelta, 5)} " +
            $"max delta={F(jumpMaxDelta, 5)} " +
            $"gaps before/after={gapsBeforeJump}/{jumpSound.Status.Gaps}");

        using (RoomSound pushSound = new RoomSound())
        {
            pushSound.SetPreset(RoomPreset.Off);
            SetListener(pushSound);
            SetLeftSpeakerAhead(pushSound, 0, 1f);
            pushSound.StartOffline(TestRate, 2, 128);
            float[] initial440 = Source440(prefill + 4800);
            int pushed = pushSound.PushStereo(0, initial440, prefill, TestRate);
            if (pushed != prefill)
                throw new InvalidOperationException($"push accepted {pushed} of {prefill} prefill frames");
            int pushProduced = prefill;
            for (int rendered = 0; rendered < 2400; rendered += blockFrames)
            {
                FillFeed(chunk, pushProduced, blockFrames, initial440);
                if (pushSound.PushStereo(0, chunk, blockFrames, TestRate) != blockFrames)
                    throw new InvalidOperationException("push prefill rejected");
                pushProduced += blockFrames;
                Array.Clear(chunk, 0, chunk.Length);
                pushSound.RenderOffline(chunk, blockFrames);
            }
            int pushedBurst = pushSound.PushStereo(0, burst, 6000, TestRate);
            if (pushedBurst != 6000)
                throw new InvalidOperationException($"push accepted {pushedBurst} of 6000 frames");
            float[] pushContinue = Source1k(blockFrames * 200 + blockFrames, startAtPeak: false);
            int continueProduced = 0;
            float[] output = new float[48000 * 2];
            for (int rendered = 0; rendered < 48000; rendered += blockFrames)
            {
                if (rendered > 0)
                {
                    FillFeed(chunk, continueProduced, blockFrames, pushContinue);
                    if (pushSound.PushStereo(0, chunk, blockFrames, TestRate) != blockFrames)
                        throw new InvalidOperationException("push continuation rejected");
                    continueProduced += blockFrames;
                }
                Array.Clear(chunk, 0, chunk.Length);
                pushSound.RenderOffline(chunk, blockFrames);
                Array.Copy(chunk, 0, output, rendered * 2, blockFrames * 2);
            }
            double pushOld = SignalTools.DftAmplitude(output, 2, 0, 240, 4800, TestRate, 440.0);
            double pushNew = SignalTools.DftAmplitude(output, 2, 0, 240, 4800, TestRate, 1000.0);
            float pushOnsetPeak = 0f;
            for (int i = 0; i < 12; i++)
                pushOnsetPeak = Math.Max(pushOnsetPeak, Math.Abs(output[i * 2]));
            Check("push-backlog-jump-100ms",
                pushNew > amplitude - 0.003 && pushNew < amplitude + 0.003 && pushOld < 0.003 &&
                pushOnsetPeak < 0.01f,
                $"6000-frame push burst: first 0.1 s 1 kHz={F(pushNew, 4)} old 440 Hz={F(pushOld, 5)} " +
                $"onset peak={F(pushOnsetPeak, 5)}");
        }
    }
}
