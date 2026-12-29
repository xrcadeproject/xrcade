using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Xrcade.Sound;

namespace RoomSoundTests;

internal static partial class Program
{
    private const uint TestRate = 48000;

    private static RoomParameters CustomRoom(
        float sizeX = 8f, float sizeY = 4f, float sizeZ = 8f,
        float dampingX = 0.5f, float dampingY = 0.5f, float dampingZ = 0.5f,
        float bassSeconds = 0.5f, float trebleSeconds = 0.5f,
        float earlyGain = 0f, float lateGain = 0f, float wetGain = 1f,
        float shelfGain = 1f, float shelfHz = 160f, float predelayMs = 0f)
    {
        return new RoomParameters
        {
            SizeX = sizeX,
            SizeY = sizeY,
            SizeZ = sizeZ,
            WallDampingX = dampingX,
            WallDampingY = dampingY,
            WallDampingZ = dampingZ,
            ReverbBassSeconds = bassSeconds,
            ReverbTrebleSeconds = trebleSeconds,
            EarlyGain = earlyGain,
            LateGain = lateGain,
            WetGain = wetGain,
            BassShelfGain = shelfGain,
            BassShelfHz = shelfHz,
            PredelayMs = predelayMs,
        };
    }

    private static float[] RenderImpulse(RoomSound sound, int frames, int impulseFrame, float amplitude = 1f)
    {
        float[] source = new float[frames * 2];
        source[impulseFrame * 2] = amplitude;
        return RenderPushed(sound, source, frames, TestRate);
    }

    private static (float[] Audio, int ToneStart, int ToneFrames) RenderLeftTone(
        float distance, double frequency, double amplitude, double seconds,
        RoomPreset? preset = null, RoomParameters? room = null, int preRollFrames = 4800, int tailFrames = 2400,
        uint rate = TestRate)
    {
        using RoomSound sound = new RoomSound();
        if (preset.HasValue)
            sound.SetPreset(preset.Value);
        if (room.HasValue)
            sound.SetRoom(room.Value);
        SetListener(sound);
        SetLeftSpeakerAhead(sound, 0, distance);
        sound.StartOffline(rate, 2, 128);

        int toneFrames = (int)Math.Round(seconds * rate);
        int totalFrames = preRollFrames + toneFrames + tailFrames;
        float[] source = new float[totalFrames * 2];
        double step = 2.0 * Math.PI * frequency / rate;
        for (int i = 0; i < toneFrames; i++)
            source[(preRollFrames + i) * 2] = (float)(Math.Sin(i * step) * amplitude);
        float[] output = RenderPushed(sound, source, totalFrames, rate);
        return (output, preRollFrames, toneFrames);
    }

    private static void TestReachAndDistance()
    {
        double maxFormulaError = 0.0;
        bool monotonic = true;
        bool edges = true;
        foreach (float reach in new[] { 1.5f, 5f, 20f })
        {
            float[] distances = { 0f, 0.5f, 1f, 1.00001f, 1.5f, 3f, reach - 0.001f, reach, reach + 2f };
            foreach (float distance in distances)
            {
                float expected;
                if (distance <= 1f)
                    expected = 1f;
                else
                    expected = Math.Clamp((1f / distance - 1f / reach) / (1f - 1f / reach), 0f, 1f);
                float actual = SoundReach.Level(distance, reach);
                maxFormulaError = Math.Max(maxFormulaError, Math.Abs(actual - expected));
            }
            float previous = 1f;
            for (int i = 0; i <= 1000; i++)
            {
                float distance = 1f + (reach - 1f) * i / 1000f;
                float level = SoundReach.Level(distance, reach);
                if (level > previous + 1.0e-6f)
                    monotonic = false;
                previous = level;
            }
            if (SoundReach.Level(reach, reach) != 0f || SoundReach.Level(reach + 1f, reach) != 0f)
                edges = false;
        }
        edges &= MathF.Abs(SoundReach.Level(3f, 1f) - SoundReach.Level(3f, 1.5f)) < 1.0e-6f;
        edges &= MathF.Abs(SoundReach.Level(3f, 100f) - SoundReach.Level(3f, 20f)) < 1.0e-6f;
        Check("reach.cs-formula", maxFormulaError < 1.0e-6, $"max error {maxFormulaError:E3}");
        Check("reach.monotonic-silent", monotonic && edges,
            $"monotonic={monotonic} edges={edges} level(1.5,20)={F(SoundReach.Level(1.5f, 20f), 4)}");

        double maxLevelError = 0.0;
        foreach (float distance in new[] { 0.8f, 1.5f, 3f, 6f, 12f })
        {
            (float[] audio, int toneStart, int toneFrames) = RenderLeftTone(distance, 200.0, 0.2, 0.45,
                preset: RoomPreset.Off);
            double rms = SignalTools.Rms(audio, 2, toneStart + 4800, toneStart + toneFrames, 0);
            double expected = 0.2 / Math.Sqrt(2.0) * SoundReach.Level(distance, 20f);
            double ratio = rms / expected;
            maxLevelError = Math.Max(maxLevelError, Math.Abs(ratio - 1.0));
        }
        Check("reach.native-curve", maxLevelError < 0.02,
            $"max relative error against SoundReach.Level over 0.8..12 m: {F(maxLevelError * 100, 2)}%");

        using (RoomSound silent = CreateOffline(preset: RoomPreset.Off))
        {
            SetListener(silent);
            SetLeftSpeakerAhead(silent, 0, 5f);
            silent.SetReach(0, 5f);
            silent.StartOffline(TestRate, 2, 128);
            float[] source = SignalTools.MakeStereo(24000, 200.0, TestRate, 0.2);
            for (int i = 0; i < source.Length / 2; i++)
                source[i * 2 + 1] = 0f;
            float[] output = RenderPushed(silent, source, 24000, TestRate);
            float peak = SignalTools.Peak(output);
            Check("reach.native-silent", peak < 1.0e-7f, $"peak at reach 5 m = {peak:E3}");
        }

        RoomParameters lateOnly = CustomRoom(bassSeconds: 0.8f, trebleSeconds: 0.8f, earlyGain: 0f,
            lateGain: 1f, wetGain: 1f, shelfGain: 1f, predelayMs: 0f);
        int impulseFrame = 4800;
        int impulseFrames = 48000;
        using (RoomSound dry1 = CreateOffline(preset: RoomPreset.Off))
        using (RoomSound dry3 = CreateOffline(preset: RoomPreset.Off))
        using (RoomSound wet1 = CreateOffline(preset: RoomPreset.Off))
        using (RoomSound wet3 = CreateOffline(preset: RoomPreset.Off))
        {
            foreach (RoomSound sound in new[] { dry1, dry3, wet1, wet3 })
            {
                SetListener(sound);
                sound.StartOffline(TestRate, 2, 128);
            }
            SetLeftSpeakerAhead(dry1, 0, 1f);
            SetLeftSpeakerAhead(dry3, 0, 3f);
            wet1.SetPreset(RoomPreset.Off);
            wet1.SetRoom(lateOnly);
            SetLeftSpeakerAhead(wet1, 0, 1f);
            wet3.SetPreset(RoomPreset.Off);
            wet3.SetRoom(lateOnly);
            SetLeftSpeakerAhead(wet3, 0, 3f);

            float[] dryOne = RenderImpulse(dry1, impulseFrames, impulseFrame);
            float[] dryThree = RenderImpulse(dry3, impulseFrames, impulseFrame);
            float[] wetOne = SubtractDry(RenderImpulse(wet1, impulseFrames, impulseFrame), dryOne);
            float[] wetThree = SubtractDry(RenderImpulse(wet3, impulseFrames, impulseFrame), dryThree);
            int windowStart = impulseFrame + 2400;
            int windowEnd = impulseFrame + 38400;
            double wetRatio = SignalTools.RmsBoth(wetThree, 2, windowStart, windowEnd) /
                SignalTools.RmsBoth(wetOne, 2, windowStart, windowEnd);
            double expectedRatio = Math.Sqrt(SoundReach.Level(3f, 20f));
            Check("reach.wet-sqrt", Math.Abs(wetRatio - expectedRatio) < 0.04,
                $"wet 3m/1m = {F(wetRatio, 3)} expected sqrt(level) = {F(expectedRatio, 3)}");
        }

        using (RoomSound reachWet = CreateOffline(preset: RoomPreset.Off))
        {
            SetListener(reachWet);
            reachWet.SetRoom(lateOnly);
            SetLeftSpeakerAhead(reachWet, 0, 5f);
            reachWet.SetReach(0, 5f);
            reachWet.StartOffline(TestRate, 2, 128);
            float[] output = RenderImpulse(reachWet, 24000, 2400);
            float peak = SignalTools.Peak(output);
            Check("reach.wet-silent", peak < 1.0e-7f, $"wet peak at reach 5 m = {peak:E3}");
        }

        using (RoomSound arcade = new RoomSound())
        using (RoomSound dry = new RoomSound())
        {
            foreach (RoomSound sound in new[] { arcade, dry })
            {
                SetListener(sound);
                SetStereoCabinet(sound, 0, 0.8f);
                sound.StartOffline(TestRate, 2, 128);
            }
            dry.SetPreset(RoomPreset.Off);
            int preRoll = 4800;
            int toneFrames = 38400;
            int totalFrames = preRoll + toneFrames + 4800;
            float[] source = SignalTools.MakeStereo(totalFrames, 1000.0, TestRate, 0.1);
            Array.Clear(source, 0, preRoll * 2);
            Array.Clear(source, (preRoll + toneFrames) * 2, 4800 * 2);
            float[] arcadeOut = RenderPushed(arcade, source, totalFrames, TestRate);
            float[] dryOut = RenderPushed(dry, source, totalFrames, TestRate);
            float[] wetOut = SubtractDry(arcadeOut, dryOut);
            int start = preRoll + 9600;
            int end = preRoll + 28800;
            double dryRms = SignalTools.RmsBoth(dryOut, 2, start, end);
            double wetRms = SignalTools.RmsBoth(wetOut, 2, start, end);
            double wetDb = DbRatio(wetRms, dryRms);
            Check("arcade-dry-leads-0.8m", wetDb <= -14.0,
                $"dry={F(dryRms, 5)} wet={F(wetRms, 6)} wet relative to dry={F(wetDb, 2)} dB");

            using RoomSound arcadeBurst = new RoomSound();
            arcadeBurst.SetPreset(RoomPreset.Arcade);
            SetListener(arcadeBurst);
            SetStereoCabinet(arcadeBurst, 0, 0.8f);
            arcadeBurst.StartOffline(TestRate, 2, 128);
            float[] burstSource = new float[72000 * 2];
            for (int burst = 0; burst < 2; burst++)
            {
                int burstStart = 9600 + burst * 5760;
                for (int i = 0; i < 384; i++)
                {
                    float value = (float)(Math.Sin(2.0 * Math.PI * 1000.0 * i / TestRate) * 0.1);
                    burstSource[(burstStart + i) * 2] = value;
                    burstSource[(burstStart + i) * 2 + 1] = value;
                }
            }
            float[] burstOut = RenderPushed(arcadeBurst, burstSource, 72000, TestRate);
            double burstRms = SignalTools.RmsBoth(burstOut, 2, 9600, 9984);
            double gapRms = SignalTools.RmsBoth(burstOut, 2, 9600 + 2400, 9600 + 3840);
            Check("arcade-rhythm-sharp", gapRms < burstRms * 0.25,
                $"burst RMS={F(burstRms, 5)} gap RMS={F(gapRms, 6)} ratio={F(gapRms / Math.Max(burstRms, 1e-12), 3)}");
        }

        double ratioOne = 0.0;
        double ratioTwelve = 0.0;
        foreach (float distance in new[] { 1f, 12f })
        {
            (float[] low, int lowStart, int lowFrames) = RenderLeftTone(distance, 200.0, 0.1, 0.5,
                preset: RoomPreset.Off);
            (float[] high, int highStart, int highFrames) = RenderLeftTone(distance, 6000.0, 0.1, 0.5,
                preset: RoomPreset.Off);
            double lowRms = SignalTools.Rms(low, 2, lowStart + 4800, lowStart + lowFrames, 0);
            double highRms = SignalTools.Rms(high, 2, highStart + 4800, highStart + highFrames, 0);
            double ratio = highRms / lowRms;
            if (distance <= 1f)
                ratioOne = ratio;
            else
                ratioTwelve = ratio;
        }
        Check("air-damping-distance", ratioTwelve < ratioOne * 0.9,
            $"6k/200 ratio at 1m={F(ratioOne, 4)} at 12m={F(ratioTwelve, 4)} change={F(DbRatio(ratioTwelve, ratioOne), 2)} dB");

        int impulseBase = 4800;
        int shortFrames = 9600;
        using RoomSound noDelay = CreateOffline(preset: RoomPreset.Off);
        using RoomSound withDelay = CreateOffline(preset: RoomPreset.Off);
        using RoomSound defaultDelay = CreateOffline(preset: RoomPreset.Off);
        foreach (RoomSound sound in new[] { noDelay, withDelay, defaultDelay })
        {
            SetListener(sound);
            sound.SetReach(0, 20f);
            sound.SetSpeakers(0,
                new RoomSpeaker { Position = new RoomVec3(0f, 1.6f, -3f), Direction = new RoomVec3(0f, 0f, 1f) },
                new RoomSpeaker { Position = new RoomVec3(1000f, 1000f, 1000f), Direction = new RoomVec3(0f, 0f, 1f) });
            sound.SetGameVolume(0, 1f);
            sound.StartOffline(TestRate, 2, 128);
        }
        noDelay.SetDistanceDelay(false);
        withDelay.SetDistanceDelay(true);
        int onsetNoDelay = SignalTools.FindOnset(RenderImpulse(noDelay, shortFrames, impulseBase), 2);
        int onsetDelay = SignalTools.FindOnset(RenderImpulse(withDelay, shortFrames, impulseBase), 2);
        int onsetDefault = SignalTools.FindOnset(RenderImpulse(defaultDelay, shortFrames, impulseBase), 2);
        int shift = onsetDelay - onsetNoDelay;
        Check("distance-delay-flag", Math.Abs(shift - 420) <= 3 && onsetDefault == onsetNoDelay,
            $"3 m shift={shift} frames (expected 420), default={onsetDefault - onsetNoDelay} frames");
    }

    private static void TestSpatial()
    {
        RoomVec3 listener = new RoomVec3(0f, 1.6f, 0f);
        RoomVec3 leftPos = new RoomVec3(-0.7f, 1.2f, -1.5f);
        RoomVec3 rightPos = new RoomVec3(0.7f, 1.2f, -1.5f);
        RoomVec3 leftDir = NormalizeVec(new RoomVec3(0.7f, 0.4f, 1.5f));
        RoomVec3 rightDir = NormalizeVec(new RoomVec3(-0.7f, 0.4f, 1.5f));
        int frames = 9600;
        int impulse = 4800;

        float[] leftOnly = new float[frames * 2];
        leftOnly[impulse * 2] = 1f;
        float[] rightOnly = new float[frames * 2];
        rightOnly[impulse * 2 + 1] = 1f;
        using (RoomSound leftSound = CreateOffline(preset: RoomPreset.Off))
        using (RoomSound rightSound = CreateOffline(preset: RoomPreset.Off))
        {
            foreach (RoomSound sound in new[] { leftSound, rightSound })
            {
                SetListener(sound);
                sound.SetReach(0, 20f);
                sound.SetSpeakers(0,
                    new RoomSpeaker { Position = leftPos, Direction = leftDir },
                    new RoomSpeaker { Position = rightPos, Direction = rightDir });
                sound.StartOffline(TestRate, 2, 128);
            }
            float[] fromLeft = RenderPushed(leftSound, leftOnly, frames, TestRate);
            float[] fromRight = RenderPushed(rightSound, rightOnly, frames, TestRate);
            float maxError = 0f;
            for (int i = 0; i < frames; i++)
            {
                maxError = Math.Max(maxError, Math.Abs(fromLeft[i * 2] - fromRight[i * 2 + 1]));
                maxError = Math.Max(maxError, Math.Abs(fromLeft[i * 2 + 1] - fromRight[i * 2]));
            }
            Check("spatial-left-right-mirrored", maxError < 1.0e-5f,
                $"max mirrored sample error = {maxError:E3}");
        }

        RoomVec3 sidePos = new RoomVec3(-2f, 1.6f, -0.5f);
        RoomVec3 sideDir = NormalizeVec(new RoomVec3(2f, 0f, 0.5f));
        using (RoomSound sound = CreateOffline(preset: RoomPreset.Off))
        {
            SetListener(sound);
            sound.SetReach(0, 20f);
            sound.SetSpeakers(0,
                new RoomSpeaker { Position = sidePos, Direction = sideDir },
                new RoomSpeaker { Position = new RoomVec3(1000f, 1000f, 1000f), Direction = new RoomVec3(0f, 0f, 1f) });
            sound.StartOffline(TestRate, 2, 128);
            float[] output = RenderPushed(sound, leftOnly, frames, TestRate);
            int leftOnset = SignalTools.FindOnsetChannel(output, 2, 0);
            int rightOnset = SignalTools.FindOnsetChannel(output, 2, 1);
            float leftPeak = 0f, rightPeak = 0f;
            double leftHf = 0.0, rightHf = 0.0, leftEnergy = 0.0, rightEnergy = 0.0;
            for (int i = 1; i < frames; i++)
            {
                float l = output[i * 2], r = output[i * 2 + 1];
                float lp = output[(i - 1) * 2], rp = output[(i - 1) * 2 + 1];
                leftPeak = Math.Max(leftPeak, Math.Abs(l));
                rightPeak = Math.Max(rightPeak, Math.Abs(r));
                leftEnergy += l * l;
                rightEnergy += r * r;
                leftHf += (l - lp) * (l - lp);
                rightHf += (r - rp) * (r - rp);
            }
            int itd = rightOnset - leftOnset;
            double lowRatio = Math.Sqrt(rightEnergy / Math.Max(leftEnergy, 1e-15));
            double highRatio = Math.Sqrt(rightHf / Math.Max(leftHf, 1e-15));
            Check("spatial-itd-head-shadow",
                itd >= 29 && itd <= 33 && leftPeak > rightPeak && highRatio < lowRatio * 0.9,
                $"ITD={itd} frames (~{F(itd * 1000.0 / TestRate, 2)} ms), peak L/R={F(leftPeak, 4)}/{F(rightPeak, 4)}, " +
                $"HF ratio={F(highRatio, 3)} low ratio={F(lowRatio, 3)}");
        }

        using (RoomSound front = CreateOffline(preset: RoomPreset.Off))
        using (RoomSound behind = CreateOffline(preset: RoomPreset.Off))
        {
            foreach (RoomSound sound in new[] { front, behind })
            {
                SetListener(sound);
                sound.SetReach(0, 20f);
                sound.StartOffline(TestRate, 2, 128);
            }
            front.SetSpeakers(0,
                new RoomSpeaker { Position = new RoomVec3(0f, 1.6f, -2f), Direction = new RoomVec3(0f, 0f, 1f) },
                new RoomSpeaker { Position = new RoomVec3(1000f, 1000f, 1000f), Direction = new RoomVec3(0f, 0f, 1f) });
            behind.SetSpeakers(0,
                new RoomSpeaker { Position = new RoomVec3(0f, 1.6f, 2f), Direction = new RoomVec3(0f, 0f, -1f) },
                new RoomSpeaker { Position = new RoomVec3(1000f, 1000f, 1000f), Direction = new RoomVec3(0f, 0f, 1f) });
            float[] frontOut = RenderPushed(front, leftOnly, frames, TestRate);
            float[] behindOut = RenderPushed(behind, leftOnly, frames, TestRate);
            double frontHf = 0.0, behindHf = 0.0;
            for (int i = 1; i < frames; i++)
            {
                double f = frontOut[i * 2] - frontOut[(i - 1) * 2];
                double b = behindOut[i * 2] - behindOut[(i - 1) * 2];
                frontHf += f * f;
                behindHf += b * b;
            }
            double ratio = Math.Sqrt(behindHf / Math.Max(frontHf, 1e-15));
            Check("spatial-behind-softer-treble", ratio < 0.8,
                $"high-frequency amplitude behind/front = {F(ratio, 3)} ({F(DbRatio(ratio, 1.0), 2)} dB)");
        }
    }

    private static void TestRoomAndPresets()
    {
        int impulse = 4800;
        int frames = 192000;
        using RoomSound dryReference = CreateOffline(preset: RoomPreset.Off);
        SetListener(dryReference);
        SetLeftSpeakerAhead(dryReference, 0, 2f);
        dryReference.StartOffline(TestRate, 2, 128);
        float[] dryImpulse = RenderImpulse(dryReference, frames, impulse);

        RoomParameters t60Room = CustomRoom(sizeX: 8f, sizeY: 4f, sizeZ: 8f,
            bassSeconds: 1.4f, trebleSeconds: 1.4f, earlyGain: 0f, lateGain: 1f, wetGain: 1f,
            shelfGain: 1f, predelayMs: 0f);
        using (RoomSound sound = CreateOffline(preset: RoomPreset.Off))
        {
            SetListener(sound);
            sound.SetRoom(t60Room);
            SetLeftSpeakerAhead(sound, 0, 2f);
            sound.StartOffline(TestRate, 2, 128);
            float[] wet = SubtractDry(RenderImpulse(sound, frames, impulse), dryImpulse);
            double t60 = SignalTools.MeasureT60(wet, 2, 0, frames, TestRate, out double r2);
            Check("room-decay-1.4s", Math.Abs(t60 - 1.4) <= 0.14,
                $"custom T60={F(t60, 3)} s (target 1.4 +/-10%), Schroeder r2={F(r2, 5)}");
        }

        RoomParameters bandRoom = CustomRoom(sizeX: 8f, sizeY: 4f, sizeZ: 8f,
            bassSeconds: 1.2f, trebleSeconds: 0.3f, earlyGain: 0f, lateGain: 1f, wetGain: 1f,
            shelfGain: 1f, predelayMs: 0f);
        using (RoomSound sound = CreateOffline(preset: RoomPreset.Off))
        {
            SetListener(sound);
            sound.SetRoom(bandRoom);
            SetLeftSpeakerAhead(sound, 0, 2f);
            sound.StartOffline(TestRate, 2, 128);
            float[] wet = SubtractDry(RenderImpulse(sound, frames, impulse), dryImpulse);
            float[] low = SignalTools.FilterBiquad(wet, 2, 0, TestRate, 300.0, false);
            float[] high = SignalTools.FilterBiquad(wet, 2, 0, TestRate, 2000.0, true);
            double bassT60 = SignalTools.MeasureMonoT60(low, TestRate, out _);
            double trebleT60 = SignalTools.MeasureMonoT60(high, TestRate, out _);
            Check("room-bass-treble-decay", bassT60 > trebleT60 * 1.5 && bassT60 > 0.9 && trebleT60 < 0.55,
                $"T60 low band={F(bassT60, 3)} s (target 1.2), high band={F(trebleT60, 3)} s (target 0.3)");
        }

        RoomParameters shelfBase = CustomRoom(sizeX: 8f, sizeY: 4f, sizeZ: 8f,
            bassSeconds: 0.6f, trebleSeconds: 0.6f, earlyGain: 0f, lateGain: 1f, wetGain: 1f,
            shelfGain: 1f, shelfHz: 500f, predelayMs: 0f);
        RoomParameters shelfBoost = shelfBase;
        shelfBoost.BassShelfGain = 2f;
        double lowShelfRatio = 0.0, highShelfRatio = 0.0;
        foreach (double frequency in new[] { 100.0, 6000.0 })
        {
            (float[] dryTone, int dryStart, int dryFrames) = RenderLeftTone(2f, frequency, 0.1, 1.0,
                preset: RoomPreset.Off);
            (float[] wetFlat, int flatStart, int flatFrames) = RenderLeftTone(2f, frequency, 0.1, 1.0,
                preset: RoomPreset.Off, room: shelfBase);
            (float[] wetBoost, int boostStart, int boostFrames) = RenderLeftTone(2f, frequency, 0.1, 1.0,
                preset: RoomPreset.Off, room: shelfBoost);
            int start = dryStart + 19200;
            int end = dryStart + 43200;
            double flatRms = SignalTools.RmsBoth(SubtractDry(wetFlat, dryTone), 2, start, end);
            double boostRms = SignalTools.RmsBoth(SubtractDry(wetBoost, dryTone), 2, start, end);
            double ratio = boostRms / Math.Max(flatRms, 1e-20);
            if (frequency < 1000.0)
                lowShelfRatio = ratio;
            else
                highShelfRatio = ratio;
        }
        Check("room-bass-shelf", lowShelfRatio > 1.85 && lowShelfRatio < 2.1 &&
            highShelfRatio > 0.9 && highShelfRatio < 1.1,
            $"wet gain 2/1: 100 Hz={F(lowShelfRatio, 3)}, 6 kHz={F(highShelfRatio, 3)}");

        RoomParameters smallBox = CustomRoom(sizeX: 4f, sizeY: 3f, sizeZ: 4f,
            dampingX: 0.3f, dampingY: 0.3f, dampingZ: 0.3f, bassSeconds: 0.5f, trebleSeconds: 0.5f,
            earlyGain: 1f, lateGain: 0f, wetGain: 1f, shelfGain: 1f, predelayMs: 0f);
        RoomParameters largeBox = smallBox;
        largeBox.SizeX = 14f;
        largeBox.SizeY = 9f;
        largeBox.SizeZ = 12f;
        RoomParameters lossyBox = smallBox;
        lossyBox.WallDampingX = 0.85f;
        lossyBox.WallDampingY = 0.85f;
        lossyBox.WallDampingZ = 0.85f;
        using RoomSound dryClose = CreateOffline(preset: RoomPreset.Off);
        RoomVec3 smallListener = new RoomVec3(0f, smallBox.SizeY * 0.5f, 0f);
        RoomVec3 largeListener = new RoomVec3(0f, largeBox.SizeY * 0.5f, 0f);
        dryClose.SetListener(smallListener, new RoomVec3(0f, 0f, -1f), new RoomVec3(0f, 1f, 0f));
        dryClose.SetReach(0, 20f);
        dryClose.SetSpeakers(0,
            new RoomSpeaker
            {
                Position = new RoomVec3(0f, smallListener.Y, -0.5f),
                Direction = new RoomVec3(0f, 0f, 1f),
            },
            new RoomSpeaker
            {
                Position = new RoomVec3(1000f, 1000f, 1000f),
                Direction = new RoomVec3(0f, 0f, 1f),
            });
        dryClose.SetGameVolume(0, 1f);
        dryClose.SetDistanceDelay(false);
        dryClose.StartOffline(TestRate, 2, 128);
        int boxFrames = 48000;
        float[] dryBox = RenderImpulse(dryClose, boxFrames, 2400);
        int boxOnsetSmall = 0, boxOnsetLarge = 0;
        double boxRmsLossy = 0.0, boxRmsOpen = 0.0;
        foreach ((RoomParameters room, int kind) in new[] { (smallBox, 0), (largeBox, 1), (lossyBox, 2) })
        {
            using RoomSound sound = CreateOffline(preset: RoomPreset.Off);
            RoomVec3 listener = kind == 1 ? largeListener : smallListener;
            sound.SetListener(listener, new RoomVec3(0f, 0f, -1f), new RoomVec3(0f, 1f, 0f));
            sound.SetRoom(room);
            sound.SetReach(0, 20f);
            sound.SetSpeakers(0,
                new RoomSpeaker
                {
                    Position = new RoomVec3(0f, listener.Y, -0.5f),
                    Direction = new RoomVec3(0f, 0f, 1f),
                },
                new RoomSpeaker
                {
                    Position = new RoomVec3(1000f, 1000f, 1000f),
                    Direction = new RoomVec3(0f, 0f, 1f),
                });
            sound.SetGameVolume(0, 1f);
            sound.SetDistanceDelay(false);
            sound.StartOffline(TestRate, 2, 128);
            float[] wet = SubtractDry(RenderImpulse(sound, boxFrames, 2400), dryBox);
            if (kind == 0)
            {
                boxOnsetSmall = SignalTools.FindOnset(wet, 2);
                boxRmsOpen = SignalTools.RmsBoth(wet, 2, 0, boxFrames);
            }
            else if (kind == 1)
                boxOnsetLarge = SignalTools.FindOnset(wet, 2);
            else
                boxRmsLossy = SignalTools.RmsBoth(wet, 2, 0, boxFrames);
        }
        Check("room-box-size", boxOnsetLarge > boxOnsetSmall + 100,
            $"first wet arrival small box={boxOnsetSmall} frames, large box={boxOnsetLarge} frames");
        Check("room-wall-damping", boxRmsLossy < boxRmsOpen * 0.8,
            $"early RMS damping 0.85={F(boxRmsLossy, 5)} vs damping 0.3={F(boxRmsOpen, 5)}");

        float[] smallWet, arcadeWet, hallWet;
        using (RoomSound small = CreateOffline(preset: RoomPreset.SmallRoom))
        using (RoomSound arcade = CreateOffline(preset: RoomPreset.Arcade))
        using (RoomSound hall = CreateOffline(preset: RoomPreset.LargeHall))
        {
            foreach (RoomSound sound in new[] { small, arcade, hall })
            {
                SetListener(sound);
                SetLeftSpeakerAhead(sound, 0, 2f);
                sound.StartOffline(TestRate, 2, 128);
            }
            smallWet = SubtractDry(RenderImpulse(small, frames, impulse), dryImpulse);
            arcadeWet = SubtractDry(RenderImpulse(arcade, frames, impulse), dryImpulse);
            hallWet = SubtractDry(RenderImpulse(hall, frames, impulse), dryImpulse);
        }
        double smallT60 = SignalTools.MeasureT60(smallWet, 2, 0, frames, TestRate, out _);
        double arcadeT60 = SignalTools.MeasureT60(arcadeWet, 2, 0, frames, TestRate, out _);
        double hallT60 = SignalTools.MeasureT60(hallWet, 2, 0, frames, TestRate, out _);
        Check("presets-decay-order", smallT60 < arcadeT60 && arcadeT60 < hallT60,
            $"T60 small={F(smallT60, 3)} s arcade={F(arcadeT60, 3)} s hall={F(hallT60, 3)} s");
        Check("preset-arcade-0.5s", Math.Abs(arcadeT60 - 0.5) <= 0.05,
            $"Arcade T60={F(arcadeT60, 3)} s (target 0.5 +/-10%)");
        Check("preset-hall-1.4s", Math.Abs(hallT60 - 1.4) <= 0.14,
            $"Large hall T60={F(hallT60, 3)} s (target 1.4 +/-10%)");

        using (RoomSound off = CreateOffline(preset: RoomPreset.Off))
        {
            SetListener(off);
            SetLeftSpeakerAhead(off, 0, 2f);
            off.StartOffline(TestRate, 2, 128);
            float[] offOut = RenderImpulse(off, 24000, 2400);
            int onset = SignalTools.FindOnset(offOut, 2);
            float tailPeak = 0f;
            for (int i = onset + 200; i < 24000; i++)
            {
                tailPeak = Math.Max(tailPeak, Math.Abs(offOut[i * 2]));
                tailPeak = Math.Max(tailPeak, Math.Abs(offOut[i * 2 + 1]));
            }
            Check("preset-off-dry", tailPeak < 1.0e-6f, $"tail peak after 4 ms = {tailPeak:E3}");
        }

        using (RoomSound defaultSound = new RoomSound())
        using (RoomSound explicitArcade = CreateOffline(preset: RoomPreset.Arcade))
        {
            foreach (RoomSound sound in new[] { defaultSound, explicitArcade })
            {
                SetListener(sound);
                SetLeftSpeakerAhead(sound, 0, 2f);
                sound.StartOffline(TestRate, 2, 128);
            }
            float[] a = RenderImpulse(defaultSound, 24000, 2400);
            float[] b = RenderImpulse(explicitArcade, 24000, 2400);
            float diff = 0f;
            for (int i = 0; i < a.Length; i++)
                diff = Math.Max(diff, Math.Abs(a[i] - b[i]));
            Check("preset-default-arcade", diff < 1.0e-6f, $"default vs explicit Arcade max diff = {diff:E3}");
        }
    }

    private static void TestLimiterVolumesAndSmoothing()
    {
        (float[] half, int halfStart, int halfFrames) = RenderLeftTone(1f, 1000.0, 0.5, 0.5,
            preset: RoomPreset.Off);
        (float[] quarter, int quarterStart, int quarterFrames) = RenderLeftTone(1f, 1000.0, 0.25, 0.5,
            preset: RoomPreset.Off);
        double halfRms = SignalTools.Rms(half, 2, halfStart + 4800, halfStart + halfFrames, 0);
        double quarterRms = SignalTools.Rms(quarter, 2, quarterStart + 4800, quarterStart + quarterFrames, 0);
        double ratio = halfRms / quarterRms;
        Check("limiter-below-threshold", Math.Abs(ratio - 2.0) < 0.02,
            $"RMS ratio 0.5/0.25 input = {F(ratio, 4)} (expected 2.0)");

        (float[] untouched, _, _) = RenderLeftTone(1f, 1000.0, 0.8, 0.4, preset: RoomPreset.Off);
        float untouchedPeak = SignalTools.Peak(untouched);
        (float[] hot, _, _) = RenderLeftTone(1f, 1000.0, 4.0, 0.4, preset: RoomPreset.Off);
        float hotPeak = SignalTools.Peak(hot);
        bool hotFinite = SignalTools.AllFinite(hot);
        Check("limiter-ceiling-1db",
            hotFinite && hotPeak <= 0.8912515f && hotPeak >= 0.89f && Math.Abs(untouchedPeak - 0.8f) < 0.002f,
            $"0.8 input peak={F(untouchedPeak, 5)}, 4.0 input peak={F(hotPeak, 6)} (limit -1 dBFS = 0.891251)");

        using (RoomSound extreme = new RoomSound())
        {
            SetListener(extreme);
            SetStereoCabinet(extreme, 0, 1.5f);
            extreme.StartOffline(TestRate, 2, 128);
            int extremeFrames = 24000;
            float[] source = new float[extremeFrames * 2];
            float[] bad = { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1.0e30f, -1.0e30f, 0.5f, -0.5f };
            for (int i = 0; i < extremeFrames; i++)
            {
                source[i * 2] = bad[i % bad.Length];
                source[i * 2 + 1] = bad[(i + 3) % bad.Length];
            }
            float[] extremeOutput = RenderPushed(extreme, source, extremeFrames, TestRate);
            float peak = SignalTools.Peak(extremeOutput);
            Check("extreme-input-finite-not-clipped",
                SignalTools.AllFinite(extremeOutput) && peak <= 0.8912515f,
                $"finite={SignalTools.AllFinite(extremeOutput)} peak={F(peak, 6)}");
        }

        double base1 = 0.0, base2 = 0.0;
        (double[] ampA, double[] ampB, _) = RenderTwoGameVolumes(1f, 1f, 1f);
        base1 = ampA[0];
        base2 = ampB[0];
        Check("volumes-multigame-baseline", base1 > 0.05 && base2 > 0.05,
            $"1 kHz={F(base1, 5)} 2 kHz={F(base2, 5)}");

        (double[] mute1, double[] amp2, _) = RenderTwoGameVolumes(0f, 1f, 1f);
        Check("volumes-game-mute", mute1[0] < 1.0e-4 && Math.Abs(amp2[0] - base2) / base2 < 0.02,
            $"game 0 muted: 1 kHz={mute1[0]:E3} 2 kHz={F(amp2[0], 5)} vs base {F(base2, 5)}");

        (double[] masterMuteA, double[] masterMuteB, _) = RenderTwoGameVolumes(1f, 1f, 0f);
        Check("volumes-master-mute", masterMuteA[0] < 1.0e-4 && masterMuteB[0] < 1.0e-4,
            $"master 0: 1 kHz={masterMuteA[0]:E3} 2 kHz={masterMuteB[0]:E3}");

        (double[] halfGameA, double[] halfGameB, _) = RenderTwoGameVolumes(0.5f, 1f, 1f);
        Check("volumes-game-half", Math.Abs(halfGameA[0] / base1 - 0.5) < 0.02 &&
            Math.Abs(halfGameB[0] / base2 - 1.0) < 0.02,
            $"game0 0.5: 1 kHz ratio={F(halfGameA[0] / base1, 4)}, 2 kHz ratio={F(halfGameB[0] / base2, 4)}");

        (double[] halfMasterA, double[] halfMasterB, _) = RenderTwoGameVolumes(1f, 1f, 0.5f);
        Check("volumes-master-half", Math.Abs(halfMasterA[0] / base1 - 0.5) < 0.02 &&
            Math.Abs(halfMasterB[0] / base2 - 0.5) < 0.02,
            $"master 0.5: 1 kHz ratio={F(halfMasterA[0] / base1, 4)}, 2 kHz ratio={F(halfMasterB[0] / base2, 4)}");

        double gameTau = MeasureVolumeTau(false, out double gameDelta);
        double masterTau = MeasureVolumeTau(true, out double masterDelta);
        Check("smooth-game-volume", gameTau >= 20.0 && gameTau <= 50.0 && gameDelta < 0.002,
            $"game volume tau={F(gameTau, 2)} ms, max adjacent delta={F(gameDelta, 6)}");
        Check("smooth-master-volume", masterTau >= 20.0 && masterTau <= 50.0 && masterDelta < 0.002,
            $"master volume tau={F(masterTau, 2)} ms, max adjacent delta={F(masterDelta, 6)}");

        double zipperDelta = MeasureSpeakerMoveZipper();
        Check("smooth-speaker-position", zipperDelta < 0.015,
            $"100 Hz tone, speaker swings -1.5..+1.5 m per block: max adjacent delta={F(zipperDelta, 5)}");

        double presetDelta = MeasurePresetSwitchDelta();
        Check("smooth-preset-switch", presetDelta < 0.02,
            $"Off -> Arcade on 100 Hz tone: max adjacent delta={F(presetDelta, 5)}");
    }

    private static (double[] AmpsA, double[] AmpsB, float[] Output) RenderTwoGameVolumes(
        float game0, float game1, float master)
    {
        int frames = 33600;
        int preRoll = 4800;
        float[] tone0 = new float[frames * 2];
        float[] tone1 = new float[frames * 2];
        for (int i = preRoll; i < frames; i++)
        {
            double t = (i - preRoll) / (double)TestRate;
            tone0[i * 2] = (float)(Math.Sin(2.0 * Math.PI * 1000.0 * t) * 0.1);
            tone1[i * 2] = (float)(Math.Sin(2.0 * Math.PI * 2000.0 * t) * 0.1);
        }
        using RoomSound sound = CreateOffline(preset: RoomPreset.Off);
        SetListener(sound);
        SetLeftSpeakerAhead(sound, 0, 1f);
        SetLeftSpeakerAhead(sound, 1, 1f);
        sound.SetGameVolume(0, game0);
        sound.SetGameVolume(1, game1);
        sound.SetMasterVolume(master);
        sound.StartOffline(TestRate, 2, 128);
        float[] output = RenderPushed(sound, new[] { (0u, tone0), (1u, tone1) }, frames, TestRate);
        int start = preRoll + 4800;
        int end = frames - 2400;
        double amp1 = SignalTools.DftAmplitude(output, 2, 0, start, end, TestRate, 1000.0);
        double amp2 = SignalTools.DftAmplitude(output, 2, 0, start, end, TestRate, 2000.0);
        return (new[] { amp1 }, new[] { amp2 }, output);
    }

    private static double MeasureVolumeTau(bool master, out double maxDelta)
    {
        using RoomSound sound = CreateOffline(preset: RoomPreset.Off);
        SetListener(sound);
        SetLeftSpeakerAhead(sound, 0, 1f);
        sound.StartOffline(TestRate, 2, 128);
        const int block = 48;
        float[] constant = new float[960 * 2];
        for (int i = 0; i < 960; i++)
            constant[i * 2] = 0.2f;
        sound.PushStereo(0, constant, 960, TestRate);
        float[] chunk = new float[block * 2];
        for (int rendered = 0; rendered < 9600; rendered += block)
        {
            sound.RenderOffline(chunk, block);
            sound.PushStereo(0, constant, block, TestRate);
        }
        float initial = 0.2f;
        if (master)
            sound.SetMasterVolume(0f);
        else
            sound.SetGameVolume(0, 0f);
        double[] envelope = new double[150];
        float[] transition = new float[150 * block * 2];
        for (int b = 0; b < envelope.Length; b++)
        {
            sound.RenderOffline(chunk, block);
            Array.Copy(chunk, 0, transition, b * block * 2, block * 2);
            double sum = 0.0;
            for (int i = 0; i < block; i++)
                sum += chunk[i * 2] * chunk[i * 2];
            envelope[b] = Math.Sqrt(sum / block);
            sound.PushStereo(0, constant, block, TestRate);
        }
        double threshold = initial * Math.Exp(-1.0);
        int index = Array.FindIndex(envelope, value => value <= threshold);
        maxDelta = 0f;
        for (int i = 1; i < transition.Length / 2; i++)
            maxDelta = Math.Max(maxDelta, Math.Abs(transition[i * 2] - transition[(i - 1) * 2]));
        return index < 0 ? 999.0 : index * block * 1000.0 / TestRate;
    }

    private static double MeasureSpeakerMoveZipper()
    {
        int frames = 28800;
        int preRoll = 4800;
        float[] source = new float[frames * 2];
        for (int i = preRoll; i < frames; i++)
            source[i * 2] = (float)(Math.Sin(2.0 * Math.PI * 100.0 * (i - preRoll) / TestRate) * 0.2);
        using RoomSound sound = CreateOffline(preset: RoomPreset.Off);
        SetListener(sound);
        SetLeftSpeakerAhead(sound, 0, 1f);
        sound.StartOffline(TestRate, 2, 128);
        float[] feed = new float[960 * 2];
        Array.Copy(source, feed, feed.Length);
        sound.PushStereo(0, feed, 960, TestRate);
        int produced = 960;
        float[] output = new float[frames * 2];
        float[] chunk = new float[128 * 2];
        for (int rendered = 0; rendered < frames; rendered += 128)
        {
            float progress = rendered / (float)frames;
            float x = -1.5f + 3.0f * progress;
            RoomVec3 position = new RoomVec3(x, 1.6f, -1f);
            RoomVec3 direction = NormalizeVec(new RoomVec3(-x, 0f, 1f));
            sound.SetSpeakers(0,
                new RoomSpeaker { Position = position, Direction = direction },
                new RoomSpeaker { Position = new RoomVec3(1000f, 1000f, 1000f), Direction = new RoomVec3(0f, 0f, 1f) });
            sound.RenderOffline(chunk, 128);
            Array.Copy(chunk, 0, output, rendered * 2, 128 * 2);
            FillFeed(feed, produced, 128, source);
            sound.PushStereo(0, feed, 128, TestRate);
            produced += 128;
        }
        double maxDelta = 0.0;
        for (int i = 1; i < frames; i++)
            maxDelta = Math.Max(maxDelta, Math.Abs(output[i * 2] - output[(i - 1) * 2]));
        return maxDelta;
    }

    private static double MeasurePresetSwitchDelta()
    {
        int frames = 19200;
        int preRoll = 4800;
        float[] source = new float[frames * 2];
        for (int i = preRoll; i < frames; i++)
            source[i * 2] = (float)(Math.Sin(2.0 * Math.PI * 100.0 * (i - preRoll) / TestRate) * 0.2);
        using RoomSound sound = CreateOffline(preset: RoomPreset.Off);
        SetListener(sound);
        SetLeftSpeakerAhead(sound, 0, 1f);
        sound.StartOffline(TestRate, 2, 128);
        float[] feed = new float[960 * 2];
        Array.Copy(source, feed, feed.Length);
        sound.PushStereo(0, feed, 960, TestRate);
        int produced = 960;
        float[] output = new float[frames * 2];
        float[] chunk = new float[128 * 2];
        for (int rendered = 0; rendered < frames; rendered += 128)
        {
            if (rendered == 9600)
                sound.SetPreset(RoomPreset.Arcade);
            sound.RenderOffline(chunk, 128);
            Array.Copy(chunk, 0, output, rendered * 2, 128 * 2);
            FillFeed(feed, produced, 128, source);
            sound.PushStereo(0, feed, 128, TestRate);
            produced += 128;
        }
        double maxDelta = 0.0;
        for (int i = 1; i < frames; i++)
            maxDelta = Math.Max(maxDelta, Math.Abs(output[i * 2] - output[(i - 1) * 2]));
        return maxDelta;
    }

    private static void TestWavs(string root)
    {
        const int frames = 480000;
        float[] beat = SignalTools.GenerateBeat(frames, TestRate);
        string directory = Path.Combine(root, "build", "room-sound");
        Directory.CreateDirectory(directory);
        (string FileName, RoomPreset Preset, float Distance)[] cases =
        {
            ("beat-dry.wav", RoomPreset.Off, 1f),
            ("beat-arcade-0.8m.wav", RoomPreset.Arcade, 0.8f),
            ("beat-arcade-3m.wav", RoomPreset.Arcade, 3f),
            ("beat-arcade-6m.wav", RoomPreset.Arcade, 6f),
        };
        bool allOk = true;
        string details = "";
        foreach ((string fileName, RoomPreset preset, float distance) in cases)
        {
            using RoomSound sound = CreateOffline(preset: preset);
            SetListener(sound);
            SetStereoCabinet(sound, 0, distance);
            sound.StartOffline(TestRate, 2, 128);
            float[] output = RenderPushed(sound, beat, frames, TestRate, block: 480, prefill: 960);
            float peak = SignalTools.Peak(output);
            bool finite = SignalTools.AllFinite(output);
            string path = Path.Combine(directory, fileName);
            SignalTools.WriteWav(path, output, frames, TestRate);
            long expectedSize = 44L + frames * 2L * sizeof(short);
            bool fileOk = File.Exists(path) && new FileInfo(path).Length == expectedSize;
            allOk &= fileOk && finite && peak > 0.005f && peak <= 0.8912515f;
            details += $"{fileName}: {new FileInfo(path).Length} bytes peak={F(peak, 4)}; ";
        }
        Check("wav-renders", allOk, details + $"directory={directory}");
    }

    private static void TestCpu()
    {
        const int frames = 480000;
        const int block = 240;
        const int prefill = 960;
        using RoomSound sound = new RoomSound();
        SetListener(sound);
        SetStereoCabinet(sound, 0, 0.8f);
        sound.StartOffline(TestRate, 2, 128);
        float[] source = SignalTools.MakeStereo(frames + prefill, 440.0, TestRate, 0.2);
        float[] chunk = new float[block * 2];
        float[] feed = new float[block * 2];
        int accepted = sound.PushStereo(0, source, prefill, TestRate);
        if (accepted != prefill)
            throw new InvalidOperationException($"push accepted {accepted} of {prefill} frames");

        int produced = prefill;
        int rendered = 0;
        int warmupEnd = 4800;
        void Pump()
        {
            Array.Clear(chunk, 0, chunk.Length);
            sound.RenderOffline(chunk, block);
            FillFeed(feed, produced, block, source);
            int got = sound.PushStereo(0, feed, block, TestRate);
            if (got != block)
                throw new InvalidOperationException($"push accepted {got} of {block} frames");
            produced += block;
        }

        while (rendered < warmupEnd)
        {
            Pump();
            rendered += block;
        }

        Process process = Process.GetCurrentProcess();
        TimeSpan cpuBefore = process.TotalProcessorTime;
        long wallBefore = Stopwatch.GetTimestamp();
        int measured = 0;
        while (measured < frames - warmupEnd)
        {
            Pump();
            measured += block;
        }
        TimeSpan cpuAfter = process.TotalProcessorTime;
        double wallSeconds = (Stopwatch.GetTimestamp() - wallBefore) / (double)Stopwatch.Frequency;
        double audioSeconds = measured / (double)TestRate;
        double cpuSeconds = (cpuAfter - cpuBefore).TotalSeconds;
        double cpuPercent = cpuSeconds / audioSeconds * 100.0;
        Check("cpu-per-game-below-2pct", cpuPercent < 2.0,
            $"Arcade, 1 active game: CPU {F(cpuSeconds, 4)} s for {F(audioSeconds, 2)} s audio = " +
            $"{F(cpuPercent, 3)}% of one core (wall {F(wallSeconds, 3)} s)");
    }
}
