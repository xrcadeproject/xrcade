using System;
using Xrcade.Sound;

namespace RoomSoundTests;

internal static partial class Program
{
    private static float[] RenderSharedPaced(RoomSound sound, SharedSoundBlock block,
        (int Slot, float[] Source)[] streams, uint sourceRate, int outputFrames, uint outputRate = TestRate,
        int outputChannels = 2, int period = 128, int blockFrames = 128)
    {
        double targetFrames = 2.0 * period * sourceRate / outputRate;
        double blockSource = blockFrames * (double)sourceRate / outputRate;
        int prefill = (int)Math.Ceiling(targetFrames) + (int)Math.Ceiling(blockSource) + 32;
        foreach ((int _, float[] source) in streams)
        {
            if ((long)(prefill + outputFrames * (sourceRate / (double)outputRate) + blockSource + 64) >
                source.Length / 2)
                throw new ArgumentException("the source buffer is too short for the paced shared render");
        }

        double producedExact = prefill;
        int produced = prefill;
        foreach ((int slot, float[] source) in streams)
            block.Publish(slot, source, 0, prefill, out _);

        float[] output = new float[(long)outputFrames * outputChannels];
        float[] chunk = new float[(long)blockFrames * outputChannels];
        int rendered = 0;
        while (rendered < outputFrames)
        {
            int count = Math.Min(blockFrames, outputFrames - rendered);
            producedExact += count * (double)sourceRate / outputRate;
            int wanted = (int)Math.Floor(producedExact + 1.0e-9);
            int publishCount = wanted - produced;
            if (publishCount > 0)
            {
                foreach ((int slot, float[] source) in streams)
                    block.Publish(slot, source, produced, publishCount, out _);
                produced = wanted;
            }
            Array.Clear(chunk, 0, chunk.Length);
            sound.RenderOffline(chunk, count);
            Array.Copy(chunk, 0, output, (long)rendered * outputChannels, (long)count * outputChannels);
            rendered += count;
        }
        return output;
    }

    private static float[] RenderPushScaled(RoomSound sound, float[] source, uint sourceRate, int outputFrames,
        uint outputRate = TestRate, int outputChannels = 2, int period = 128, int blockFrames = 128)
    {
        double blockSource = blockFrames * (double)sourceRate / outputRate;
        int prefill = (int)Math.Ceiling(2.0 * period * sourceRate / outputRate) +
            (int)Math.Ceiling(blockSource) + 32;
        if ((long)(prefill + outputFrames * (sourceRate / (double)outputRate) + blockSource + 64) >
            source.Length / 2)
            throw new ArgumentException("the source buffer is too short for the paced push render");

        int pushed = sound.PushStereo(0, source, prefill, sourceRate);
        if (pushed != prefill)
            throw new InvalidOperationException($"push accepted {pushed} of {prefill} prefill frames");
        int maxPushedPerBlock = (int)Math.Ceiling(blockFrames * (double)sourceRate / outputRate) + 8;
        float[] feed = new float[maxPushedPerBlock * 2];
        float[] output = new float[(long)outputFrames * outputChannels];
        float[] chunk = new float[(long)blockFrames * outputChannels];
        double pushedExact = prefill;
        int produced = prefill;
        int rendered = 0;
        while (rendered < outputFrames)
        {
            int count = Math.Min(blockFrames, outputFrames - rendered);
            pushedExact += count * (double)sourceRate / outputRate;
            int wanted = (int)Math.Floor(pushedExact + 1.0e-9);
            int pushCount = wanted - produced;
            if (pushCount > 0)
            {
                FillFeed(feed, produced, pushCount, source);
                int got = sound.PushStereo(0, feed, pushCount, sourceRate);
                if (got != pushCount)
                    throw new InvalidOperationException($"push accepted {got} of {pushCount} frames");
                produced = wanted;
            }
            Array.Clear(chunk, 0, chunk.Length);
            sound.RenderOffline(chunk, count);
            Array.Copy(chunk, 0, output, (long)rendered * outputChannels, (long)count * outputChannels);
            rendered += count;
        }
        return output;
    }

    private static float[] RenderSharedCase(Action<SharedSoundBlock> configure, int outputFrames = 4800)
    {
        int pid = (int)NextSharedPid();
        using SharedSoundBlock block = new SharedSoundBlock(pid);
        using RoomSound sound = new RoomSound();
        sound.SetPreset(RoomPreset.Off);
        SetListener(sound);
        SetLeftSpeakerAhead(sound, 0, 1f);
        sound.StartOffline(TestRate, 2, 128);
        sound.SetSharedMemory(0, (uint)pid);
        configure(block);
        float[] source = SignalTools.MakeStereo(outputFrames + 8192, 440.0, TestRate, 0.1);
        return RenderSharedPaced(sound, block, new[] { (0, source) }, TestRate, outputFrames);
    }

    private static void TestSharedMemoryAndPush()
    {
        float[] valid = RenderSharedCase(block => block.ResetStream(0, 1, TestRate));
        float validPeak = SignalTools.Peak(valid);
        Check("shared-valid-plays", validPeak > 0.08f && validPeak < 0.12f,
            $"valid shared stream peak={F(validPeak, 5)}");

        float[] decoys = RenderSharedCase(block =>
        {
            block.ResetStream(0, 1, TestRate, flags: 7, paddingFrames: 123);
        });
        float decoyPeak = SignalTools.Peak(decoys);
        Check("shared-flags-padding-ignored", decoyPeak > 0.08f && decoyPeak < 0.12f,
            $"flags=7 padding=123 peak={F(decoyPeak, 5)}");

        (string Name, Action<SharedSoundBlock> Configure)[] invalidCases =
        {
            ("magic", b => { b.ResetStream(0, 1, TestRate); b.SetHeaderMagic(0x444E5359u); }),
            ("version", b => { b.ResetStream(0, 1, TestRate); b.SetHeaderVersion(2u); }),
            ("size", b => { b.ResetStream(0, 1, TestRate); b.SetHeaderSize((uint)(RoomSoundLayout.BlockSize - 8)); }),
            ("closed", b => b.ResetStream(0, 1, TestRate, SharedSoundBlock.StateClosed)),
            ("stopped", b => b.ResetStream(0, 1, TestRate, SharedSoundBlock.StateStopped)),
            ("serial-zero", b => b.ResetStream(0, 0, TestRate, SharedSoundBlock.StateRunning)),
            ("rate-low", b => b.ResetStream(0, 1, 4000, SharedSoundBlock.StateRunning)),
            ("rate-high", b => b.ResetStream(0, 1, 500000, SharedSoundBlock.StateRunning)),
            ("channels-zero", b =>
            {
                b.ResetStream(0, 1, TestRate);
                b.SetStreamChannels(0, 0);
            }),
        };
        string invalidDetail = "";
        bool allSilent = true;
        foreach ((string name, Action<SharedSoundBlock> configure) in invalidCases)
        {
            float[] output = RenderSharedCase(configure);
            float peak = SignalTools.Peak(output);
            allSilent &= peak == 0f;
            invalidDetail += $"{name}={peak:E1}; ";
        }
        Check("shared-invalid-ignored", allSilent, invalidDetail);

        using (RoomSound unmapped = new RoomSound())
        {
            unmapped.SetPreset(RoomPreset.Off);
            SetListener(unmapped);
            SetLeftSpeakerAhead(unmapped, 0, 1f);
            unmapped.StartOffline(TestRate, 2, 128);
            unmapped.SetSharedMemory(0, (uint)NextSharedPid());
            float[] silence = new float[4800 * 2];
            unmapped.RenderOffline(silence, 2400);
            float peak = SignalTools.Peak(silence);
            Check("shared-missing-pid-ignored", peak == 0f, $"peak={peak:E1}");
        }

        int mixPid = (int)NextSharedPid();
        using (SharedSoundBlock block = new SharedSoundBlock(mixPid))
        using (RoomSound sound = new RoomSound())
        {
            sound.SetPreset(RoomPreset.Off);
            SetListener(sound);
            SetLeftSpeakerAhead(sound, 0, 1f);
            sound.StartOffline(TestRate, 2, 128);
            sound.SetSharedMemory(0, (uint)mixPid);
            block.ResetStream(0, 1, TestRate);
            block.ResetStream(1, 2, TestRate);
            int frames = (int)(TestRate * 1.2);
            float[] tone1k = SignalTools.MakeStereo(frames + 4096, 1000.0, TestRate, 0.1);
            float[] tone2k = SignalTools.MakeStereo(frames + 4096, 2000.0, TestRate, 0.1);
            float[] tone3k = SignalTools.MakeStereo(frames + 4096, 3000.0, TestRate, 0.1);

            const int mixBlock = 128;
            int prefill = 2 * 128 + mixBlock + 32 + mixBlock;
            block.Publish(0, tone1k, 0, prefill, out _);
            block.Publish(1, tone2k, 0, prefill, out _);
            int pushDone = sound.PushStereo(0, tone3k, 2048, TestRate);
            if (pushDone != 2048)
                throw new InvalidOperationException($"push accepted {pushDone} of 2048 prefill frames");
            int pushProduced = 2048;

            float[] output = new float[frames * 2];
            float[] chunk = new float[mixBlock * 2];
            float[] pushFeed = new float[mixBlock * 2];
            int produced = prefill;
            int rendered = 0;
            while (rendered < frames)
            {
                int count = Math.Min(mixBlock, frames - rendered);
                block.Publish(0, tone1k, produced, count, out _);
                block.Publish(1, tone2k, produced, count, out _);
                FillFeed(pushFeed, pushProduced, count, tone3k);
                int pushed = sound.PushStereo(0, pushFeed, count, TestRate);
                if (pushed != count)
                    throw new InvalidOperationException($"push accepted {pushed} of {count} frames");
                pushProduced += count;
                produced += count;
                Array.Clear(chunk, 0, chunk.Length);
                sound.RenderOffline(chunk, count);
                Array.Copy(chunk, 0, output, rendered * 2, count * 2);
                rendered += count;
            }
            ulong checksumBefore = block.Checksum();
            float[] idle = new float[2048 * 2];
            sound.RenderOffline(idle, 2048);
            ulong checksumAfter = block.Checksum();

            int start = (int)(0.4 * TestRate);
            double amp1 = SignalTools.DftAmplitude(output, 2, 0, start, frames, TestRate, 1000.0);
            double amp2 = SignalTools.DftAmplitude(output, 2, 0, start, frames, TestRate, 2000.0);
            double amp3 = SignalTools.DftAmplitude(output, 2, 0, start, frames, TestRate, 3000.0);
            Check("shared-mixes-streams",
                Math.Abs(amp1 - 0.1) < 0.004 && Math.Abs(amp2 - 0.1) < 0.004 && Math.Abs(amp3 - 0.1) < 0.004,
                $"1 kHz={F(amp1, 4)} 2 kHz={F(amp2, 4)} push 3 kHz={F(amp3, 4)} (input 0.1000)");

            float maxChannelDiff = 0f;
            for (int i = start; i < frames; i++)
                maxChannelDiff = Math.Max(maxChannelDiff, Math.Abs(output[i * 2] - output[i * 2 + 1]));
            Check("shared-read-only", checksumBefore == checksumAfter,
                $"mapping checksum before={checksumBefore:X16} after={checksumAfter:X16}");
            Check("shared-front-equal-ears", maxChannelDiff < 1.0e-6f,
                $"max |L-R| = {maxChannelDiff:E3}");
        }

        using (RoomSound pushOnly = new RoomSound())
        {
            pushOnly.SetPreset(RoomPreset.Off);
            SetListener(pushOnly);
            SetLeftSpeakerAhead(pushOnly, 0, 1f);
            pushOnly.StartOffline(TestRate, 2, 128);
            int frames = (int)(TestRate * 1.2);
            float[] tone = SignalTools.MakeStereo(frames + 4096, 1000.0, TestRate, 0.1);
            float[] output = RenderPushed(pushOnly, tone, frames, TestRate, block: 256);
            int start = (int)(0.4 * TestRate);
            double pushAmp = SignalTools.DftAmplitude(output, 2, 0, start, frames, TestRate, 1000.0);
            using RoomSound sharedOnly = new RoomSound();
            int pid = (int)NextSharedPid();
            using SharedSoundBlock block = new SharedSoundBlock(pid);
            sharedOnly.SetPreset(RoomPreset.Off);
            SetListener(sharedOnly);
            SetLeftSpeakerAhead(sharedOnly, 0, 1f);
            sharedOnly.StartOffline(TestRate, 2, 128);
            sharedOnly.SetSharedMemory(0, (uint)pid);
            block.ResetStream(0, 1, TestRate);
            float[] sharedOut = RenderSharedPaced(sharedOnly, block, new[] { (0, tone) }, TestRate, frames);
            double sharedAmp = SignalTools.DftAmplitude(sharedOut, 2, 0, start, frames, TestRate, 1000.0);
            Check("push-matches-shared",
                Math.Abs(pushAmp - sharedAmp) / Math.Max(sharedAmp, 1.0e-9) < 0.01,
                $"push 1 kHz={F(pushAmp, 5)} shared 1 kHz={F(sharedAmp, 5)}");
        }

        {
            int pid = (int)NextSharedPid();
            using SharedSoundBlock block = new SharedSoundBlock(pid);
            using RoomSound sound = new RoomSound();
            sound.SetPreset(RoomPreset.Off);
            SetListener(sound);
            SetLeftSpeakerAhead(sound, 0, 1f);
            sound.StartOffline(TestRate, 2, 128);
            sound.SetSharedMemory(0, (uint)pid);
            block.ResetStream(0, 1, TestRate);

            int framesA = (int)(TestRate * 0.8);
            float[] tone440 = SignalTools.MakeStereo(framesA + 8192, 440.0, TestRate, 0.1);
            float[] first = RenderSharedPaced(sound, block, new[] { (0, tone440) }, TestRate, framesA);
            double firstAmp = SignalTools.DftAmplitude(first, 2, 0, (int)(0.3 * TestRate), framesA, TestRate, 440.0);

            block.ResetStream(0, 2, TestRate);
            int framesB = (int)(TestRate * 1.4);
            float[] tone1k = SignalTools.MakeStereo(framesB + 8192, 1000.0, TestRate, 0.1);
            float[] second = RenderSharedPaced(sound, block, new[] { (0, tone1k) }, TestRate, framesB);
            int start = (int)(0.4 * TestRate);
            double oldAmp = SignalTools.DftAmplitude(second, 2, 0, start, framesB, TestRate, 440.0);
            double newAmp = SignalTools.DftAmplitude(second, 2, 0, start, framesB, TestRate, 1000.0);
            float maxDelta = 0f;
            for (int i = 1; i < framesB; i++)
                maxDelta = Math.Max(maxDelta, Math.Abs(second[i * 2] - second[(i - 1) * 2]));
            Check("shared-serial-reset",
                firstAmp > 0.08 && Math.Abs(newAmp - 0.1) < 0.005 && oldAmp < 0.001 && maxDelta < 0.025f,
                $"before 440 Hz={F(firstAmp, 4)}; after 440 Hz={oldAmp:E2} 1 kHz={F(newAmp, 4)} max delta={F(maxDelta, 5)}");
        }

        (uint Rate, uint Channels, uint Period)[] configs =
        {
            (44100u, 2u, 128u),
            (44100u, 1u, 128u),
            (48000u, 6u, 128u),
            (96000u, 2u, 64u),
            (192000u, 2u, 128u),
            (192000u, 6u, 256u),
        };
        foreach ((uint rate, uint channels, uint period) in configs)
        {
            using RoomSound sound = new RoomSound();
            sound.SetPreset(RoomPreset.Off);
            SetListener(sound);
            SetLeftSpeakerAhead(sound, 0, 1f);
            sound.StartOffline(rate, channels, period);
            RoomSoundStatus initial = sound.Status;
            bool statusOk = initial.SampleRate == rate && initial.Channels == channels &&
                initial.PeriodFrames == period && initial.Running == 1 && initial.Offline == 1 &&
                Math.Abs(initial.OutputPeriodMs - period * 1000.0 / rate) < 1.0e-6 &&
                sound.DeviceName == "offline" && sound.Problem.Length == 0;
            Check($"output-format-{rate}-{channels}-status", statusOk,
                $"rate={initial.SampleRate} channels={initial.Channels} period={initial.PeriodFrames} " +
                $"period_ms={F(initial.OutputPeriodMs, 4)} running={initial.Running} offline={initial.Offline} " +
                $"device=\"{sound.DeviceName}\" problem=\"{sound.Problem}\"");

            int frames = (int)(0.9 * rate);
            float[] source = SignalTools.MakeStereo(frames + 8192, 1000.0, 48000, 0.1);
            float[] output = RenderPushScaled(sound, source, 48000, frames, rate, (int)channels, (int)period);
            int start = (int)(0.35 * rate);
            double ampL = SignalTools.DftAmplitude(output, (int)channels, 0, start, frames, rate, 1000.0);
            double ampR = channels >= 2
                ? SignalTools.DftAmplitude(output, (int)channels, 1, start, frames, rate, 1000.0)
                : ampL;
            float extraPeak = 0f;
            for (int i = 0; i < frames; i++)
            {
                for (uint c = 2; c < channels; c++)
                    extraPeak = Math.Max(extraPeak, Math.Abs(output[i * channels + c]));
            }
            RoomSoundStatus status = sound.Status;
            bool toneOk = Math.Abs(ampL - 0.1) < 0.004 && Math.Abs(ampR - 0.1) < 0.004;
            bool extraOk = channels <= 2 || extraPeak == 0f;
            bool renderOk = status.FramesRendered == (ulong)frames && status.Gaps == 0 &&
                float.IsFinite(status.Peak) && status.Peak > 0.05f && status.Peak <= 0.8912515f;
            Check($"output-format-{rate}-{channels}-render", toneOk && extraOk && renderOk,
                $"source 48k 1 kHz: L={F(ampL, 4)} R={F(ampR, 4)} extra_peak={extraPeak:E1} " +
                $"frames={status.FramesRendered} gaps={status.Gaps} peak={F(status.Peak, 4)}");
        }

        using (RoomSound stopper = new RoomSound())
        {
            stopper.SetPreset(RoomPreset.Off);
            SetListener(stopper);
            SetLeftSpeakerAhead(stopper, 0, 1f);
            stopper.StartOffline(TestRate, 2, 128);
            stopper.Stop();
            RoomSoundStatus stopped = stopper.Status;
            bool threw = false;
            int code = 0;
            try
            {
                stopper.RenderOffline(new float[256], 128);
            }
            catch (RoomSoundException exception)
            {
                threw = true;
                code = exception.ResultCode;
            }
            Check("offline-stop-state", stopped.Running == 0 && threw && code == -2,
                $"running={stopped.Running} render-threw={threw} result={code}");
        }
    }
}
