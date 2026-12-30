using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using Xrcade.Sound;

namespace RoomSoundTests;

internal static partial class Program
{
    private static bool IsVirtualRenderEndpoint(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        string lower = name.ToLowerInvariant();
        return lower.Contains("virtual cable", StringComparison.Ordinal) ||
            lower.Contains("virtual audio cable", StringComparison.Ordinal) ||
            lower.Contains("voicemeeter", StringComparison.Ordinal) ||
            lower.Contains("vb-audio", StringComparison.Ordinal) ||
            lower.Contains("vb audio", StringComparison.Ordinal);
    }

    private static Dictionary<string, string> ParseProbeFields(string line)
    {
        Dictionary<string, string> fields = new(StringComparer.Ordinal);
        foreach (string part in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = part.IndexOf('=');
            if (equals > 0)
                fields[part[..equals]] = part[(equals + 1)..];
        }
        return fields;
    }

    private static void TestRealDevice(string root)
    {
        RoomDeviceInfo[] devices = RoomSound.ListDevices();
        for (int i = 0; i < devices.Length; i++)
        {
            RoomDeviceInfo device = devices[i];
            Info($"device[{i}] default={device.DefaultDevice} rate={device.SampleRate} " +
                $"channels={device.Channels} period={device.PeriodFrames} name=\"{device.NameText}\" " +
                $"id=\"{device.IdText}\"");
        }

        RoomDeviceInfo chosen = default;
        bool found = false;
        for (int i = 0; i < devices.Length; i++)
        {
            if (IsVirtualRenderEndpoint(devices[i].NameText) && devices[i].SampleRate > 0 &&
                devices[i].Channels > 0)
            {
                chosen = devices[i];
                found = true;
                break;
            }
        }
        if (!found)
        {
            Skip("real-device", $"no virtual render endpoint among {devices.Length} devices; no device opened");
            return;
        }

        string probePath = Path.Combine(root, "native", "room_sound", "build", "Release",
            "room_sound_loopback_probe.exe");
        if (!File.Exists(probePath))
        {
            Skip("real-device", $"no loopback probe at {probePath}, native/room_sound/build.ps1 builds it");
            return;
        }

        Process probe = null;
        object lineLock = new();
        List<string> lines = new();
        List<string> errors = new();
        using SemaphoreSlim lineSignal = new(0);
        Thread producer = null;
        int producerStop = 0;
        try
        {
            ProcessStartInfo startInfo = new()
            {
                FileName = probePath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("--device");
            startInfo.ArgumentList.Add(chosen.IdText);
            startInfo.ArgumentList.Add("--timeout-ms");
            startInfo.ArgumentList.Add("9000");
            startInfo.ArgumentList.Add("--quiet-ms");
            startInfo.ArgumentList.Add("200");
            startInfo.ArgumentList.Add("--threshold");
            startInfo.ArgumentList.Add("0.004");
            probe = new Process { StartInfo = startInfo };
            probe.OutputDataReceived += (_, e) =>
            {
                lock (lineLock)
                    lines.Add(e.Data);
                lineSignal.Release();
            };
            probe.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null)
                {
                    lock (lineLock)
                        errors.Add(e.Data);
                }
            };
            probe.Start();
            probe.BeginOutputReadLine();
            probe.BeginErrorReadLine();

            int readIndex = 0;
            string[] WaitFor(Func<string, bool> match, int timeoutMs)
            {
                double deadline = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency + timeoutMs / 1000.0;
                while (true)
                {
                    lock (lineLock)
                    {
                        while (readIndex < lines.Count)
                        {
                            string line = lines[readIndex++];
                            if (line == null)
                                return null;
                            if (match(line))
                                return new[] { line };
                        }
                    }
                    double remaining = deadline - Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
                    if (remaining <= 0.0)
                        return null;
                    lineSignal.Wait((int)Math.Clamp(remaining * 1000.0, 1.0, 50.0));
                }
            }

            string ready = WaitFor(line => line.StartsWith("READY ", StringComparison.Ordinal), 8000)?[0];
            if (ready == null)
            {
                string detail;
                lock (lineLock)
                    detail = errors.Count > 0 ? string.Join(" | ", errors) : "no stderr";
                Check("real-device-probe-ready", false, $"probe did not arm: {detail}");
                return;
            }
            Dictionary<string, string> readyFields = ParseProbeFields(ready);
            long qpcFrequency = long.Parse(readyFields["freq"], CultureInfo.InvariantCulture);
            uint probeRate = uint.Parse(readyFields["rate"], CultureInfo.InvariantCulture);
            uint probeChannels = uint.Parse(readyFields["channels"], CultureInfo.InvariantCulture);
            Check("real-device-probe-ready",
                probeRate == chosen.SampleRate && probeChannels == chosen.Channels,
                $"device=\"{chosen.NameText}\" probe_rate={probeRate} probe_channels={probeChannels} " +
                $"qpc_freq={qpcFrequency} stopwatch_freq={Stopwatch.Frequency}");

            int pid = (int)NextSharedPid();
            using SharedSoundBlock block = new SharedSoundBlock(pid);
            block.ResetStream(0, 1, 48000, SharedSoundBlock.StateRunning);
            float[] silence = new float[1024 * 2];
            using RoomSound sound = new RoomSound();
            sound.SetPreset(RoomPreset.Arcade);
            SetListener(sound);
            SetStereoCabinet(sound, 0, 0.8f);
            sound.SetMasterVolume(1f);
            sound.SetSharedMemory(0, (uint)pid);

            float[] burst = new float[480 * 2];
            for (int i = 0; i < 480; i++)
            {
                float value = (float)(Math.Sin(2.0 * Math.PI * 1000.0 * i / 48000.0) * 0.009);
                burst[i * 2] = value;
                burst[i * 2 + 1] = value;
            }

            block.Publish(0, silence, 0, 992, out _);
            const int startupLeadFrames = 512;
            int produced = 992;
            long scheduledFrames = 992;
            double qpcToSeconds = 1.0 / Stopwatch.Frequency;
            int leadRequested = 0;
            int burstArmed = 0;
            long burstAtQpc = 0;
            long burstPublishQpc = 0;
            RoomSoundStatus beforeBurst = default;
            Exception producerFailure = null;
            using ManualResetEventSlim burstPublished = new(false);
            long producerStartQpc = Stopwatch.GetTimestamp();

            void ProducerLoop()
            {
                try
                {
                    bool burstSent = false;
                    while (Volatile.Read(ref producerStop) == 0)
                    {
                        long nowQpc = Stopwatch.GetTimestamp();
                        double elapsed = (nowQpc - producerStartQpc) * qpcToSeconds;
                        long due = scheduledFrames + (long)(Math.Max(0.0, elapsed) * 48000.0);
                        while (produced < due)
                        {
                            int count = (int)Math.Min(240, due - produced);
                            block.Publish(0, silence, 0, count, out _);
                            produced += count;
                        }
                        if (Volatile.Read(ref leadRequested) != 0)
                        {
                            block.Publish(0, silence, 0, startupLeadFrames, out _);
                            produced += startupLeadFrames;
                            scheduledFrames += startupLeadFrames;
                            Volatile.Write(ref leadRequested, 0);
                        }
                        if (!burstSent && Volatile.Read(ref burstArmed) != 0 &&
                            nowQpc >= Volatile.Read(ref burstAtQpc))
                        {
                            beforeBurst = sound.Status;
                            block.Publish(0, burst, 0, 480, out long publishQpc);
                            produced += 480;
                            Interlocked.Exchange(ref burstPublishQpc, publishQpc);
                            burstSent = true;
                            burstPublished.Set();
                        }
                        Thread.SpinWait(400);
                    }
                }
                catch (Exception exception)
                {
                    producerFailure = exception;
                    burstPublished.Set();
                }
            }

            producer = new Thread(ProducerLoop)
            {
                IsBackground = true,
                Priority = ThreadPriority.Highest,
            };
            producer.Start();

            sound.Start(chosen.IdText);
            Volatile.Write(ref leadRequested, 1);
            RoomSoundStatus opened = sound.Status;
            string openedDeviceName = sound.DeviceName;
            string openedProblem = sound.Problem;
            Check("real-device-open",
                opened.Running == 1 && opened.Offline == 0 && openedProblem.Length == 0 &&
                opened.SampleRate == chosen.SampleRate && opened.Channels == chosen.Channels &&
                openedDeviceName == chosen.NameText,
                $"device=\"{openedDeviceName}\" rate={opened.SampleRate} channels={opened.Channels} " +
                $"period={opened.PeriodFrames} ({F(opened.OutputPeriodMs, 3)} ms) " +
                $"client3={opened.UsingClient3} reopens={opened.Reopens} problem=\"{openedProblem}\"");

            burstAtQpc = Stopwatch.GetTimestamp() + (long)(2.5 * Stopwatch.Frequency);
            Thread.MemoryBarrier();
            Volatile.Write(ref burstArmed, 1);
            if (!burstPublished.Wait(5000) || producerFailure != null)
            {
                Check("real-device-run", false,
                    producerFailure != null ? producerFailure.Message : "producer did not publish the test burst");
                return;
            }
            long afterBurstQpc = Volatile.Read(ref burstAtQpc) + Stopwatch.Frequency;
            while (true)
            {
                long remaining = afterBurstQpc - Stopwatch.GetTimestamp();
                if (remaining <= 0)
                    break;
                if (remaining > Stopwatch.Frequency / 1000)
                    Thread.Sleep(1);
                else
                    Thread.SpinWait(500);
            }
            RoomSoundStatus afterBurst = sound.Status;
            string finalDeviceName = sound.DeviceName;
            string finalProblem = sound.Problem;
            Volatile.Write(ref producerStop, 1);
            producer.Join();
            long publishQpc = Interlocked.Read(ref burstPublishQpc);

            string clickLine = WaitFor(
                line => line.StartsWith("CLICK ", StringComparison.Ordinal) ||
                    line.StartsWith("TIMEOUT", StringComparison.Ordinal), 3000)?[0];
            if (clickLine == null || !clickLine.StartsWith("CLICK ", StringComparison.Ordinal))
            {
                string detail;
                lock (lineLock)
                    detail = errors.Count > 0 ? string.Join(" | ", errors) : "no stderr";
                Check("real-device-click-detected", false,
                    $"probe result={clickLine ?? "none"} errors={detail} status_peak={F(afterBurst.Peak, 5)}");
                return;
            }

            Dictionary<string, string> fields = ParseProbeFields(clickLine);
            long nowQpc = long.Parse(fields["now"], CultureInfo.InvariantCulture);
            long bufferQpc = long.Parse(fields["buffer_qpc"], CultureInfo.InvariantCulture);
            long firstQpc = long.Parse(fields["first_qpc"], CultureInfo.InvariantCulture);
            int packetFrames = int.Parse(fields["frames"], CultureInfo.InvariantCulture);
            int firstFrame = int.Parse(fields["first_frame"], CultureInfo.InvariantCulture);
            double capturedPeak = double.Parse(fields["peak"], CultureInfo.InvariantCulture);
            double capturedMaxPeak = double.Parse(fields["max_peak"], CultureInfo.InvariantCulture);
            double packetMs = double.Parse(fields["packet_ms"], CultureInfo.InvariantCulture);
            double firstFrameMs = double.Parse(fields["first_frame_ms"], CultureInfo.InvariantCulture);

            double writeToDetectMs = (nowQpc - publishQpc) * 1000.0 / qpcFrequency;
            bool bufferQpcValid = bufferQpc > 0 && firstQpc > 0 &&
                firstQpc >= publishQpc - (long)(0.002 * qpcFrequency) && firstQpc <= nowQpc;
            double writeToFirstLoudMs;
            double firstLoudToDetectMs;
            if (bufferQpcValid)
            {
                writeToFirstLoudMs = (firstQpc - publishQpc) * 1000.0 / qpcFrequency;
                double packetStartToDetectMs = (nowQpc - bufferQpc) * 1000.0 / qpcFrequency;
                firstLoudToDetectMs = (nowQpc - firstQpc) * 1000.0 / qpcFrequency;
                Info($"delay real-device stages: ring_write->packet_start=" +
                    $"{F((bufferQpc - publishQpc) * 1000.0 / qpcFrequency, 3)} ms, " +
                    $"packet_start->first_loud={F(firstFrameMs, 3)} ms, " +
                    $"ring_write->first_loud={F(writeToFirstLoudMs, 3)} ms, " +
                    $"first_loud->detect={F(firstLoudToDetectMs, 3)} ms, " +
                    $"packet_start->detect={F(packetStartToDetectMs, 3)} ms, " +
                    $"ring_write->detect={F(writeToDetectMs, 3)} ms");
            }
            else
            {
                double tailMs = (packetFrames - firstFrame) * 1000.0 / probeRate;
                writeToFirstLoudMs = writeToDetectMs - tailMs;
                firstLoudToDetectMs = tailMs;
                Info($"delay real-device stages (buffer_qpc invalid={bufferQpc}): " +
                    $"ring_write->first_loud_estimate={F(writeToFirstLoudMs, 3)} ms, " +
                    $"first_loud->detect={F(firstLoudToDetectMs, 3)} ms, " +
                    $"ring_write->detect={F(writeToDetectMs, 3)} ms");
            }

            bool periodOk = opened.UsingClient3 == 1
                ? opened.PeriodFrames == chosen.PeriodFrames
                : opened.PeriodFrames > 0 && opened.PeriodFrames <= (uint)(opened.SampleRate / 50);
            Check("real-device-latency",
                writeToDetectMs > 0.0 && writeToDetectMs < 500.0 &&
                writeToFirstLoudMs > -0.5 && writeToFirstLoudMs <= writeToDetectMs + 1.0 &&
                firstLoudToDetectMs >= 0.0,
                $"ring_write->first_loud={F(writeToFirstLoudMs, 3)} ms, " +
                $"ring_write->loopback_detect={F(writeToDetectMs, 3)} ms, " +
                $"first_loud->detect={F(firstLoudToDetectMs, 3)} ms, buffer_qpc_valid={bufferQpcValid}");
            Check("real-device-status",
                opened.Running == 1 && opened.Offline == 0 && periodOk &&
                Math.Abs(opened.OutputPeriodMs - opened.PeriodFrames * 1000.0 / opened.SampleRate) < 1.0e-6 &&
                afterBurst.Gaps == 0 && afterBurst.Peak > 0.005f && afterBurst.Peak <= 0.02f &&
                capturedPeak >= 0.001 && capturedMaxPeak <= 0.0201 &&
                finalProblem.Length == 0 && finalDeviceName == chosen.NameText,
                $"device=\"{finalDeviceName}\" period={opened.PeriodFrames} frames " +
                $"{F(opened.OutputPeriodMs, 3)} ms client3={opened.UsingClient3} gaps={afterBurst.Gaps} " +
                $"wait_before_burst={F(beforeBurst.WaitMs, 3)} ms target={F(beforeBurst.TargetWaitMs, 3)} ms " +
                $"wait_after={F(afterBurst.WaitMs, 3)} ms peak={F(afterBurst.Peak, 5)} " +
                $"captured_packet_peak={F(capturedPeak, 5)} captured_max={F(capturedMaxPeak, 5)} " +
                $"frames_rendered={afterBurst.FramesRendered} problem=\"{finalProblem}\"");
        }
        catch (RoomSoundException exception)
        {
            Check("real-device-run", false,
                $"RoomSoundException code={exception.ResultCode}: {exception.Message}");
        }
        finally
        {
            Volatile.Write(ref producerStop, 1);
            if (producer != null && producer.IsAlive)
                producer.Join(2000);
            if (probe != null)
            {
                try
                {
                    if (!probe.HasExited)
                        probe.Kill(true);
                }
                catch (InvalidOperationException)
                {
                }
                catch (System.ComponentModel.Win32Exception)
                {
                }
                probe.Dispose();
            }
        }
    }
}
