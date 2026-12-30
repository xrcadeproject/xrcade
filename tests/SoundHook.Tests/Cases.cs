using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xrcade.Sound;

namespace SoundHookTests;

internal static class Cases
{
    private const double Tone = 300.0;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private sealed record ReadyInfo(string Mode, SampleKind? Kind, int Channels, int Rate);

    public static List<(string Name, Action Action)> PhaseOne() => new()
    {
        ("shared_formats", () => SharedFormats(Program.Primary)),
        ("client3", () => Client3(Program.Primary)),
        ("silence_loopback", () => SilenceLoopback(Program.Primary)),
        ("ramp", () => Ramp(Program.Primary)),
        ("prehook_stream", () => PreHookStream(Program.Primary)),
        ("two_streams", () => TwoStreams(Program.Primary)),
        ("open_many", () => OpenMany(Program.Primary)),
        ("delay", () => Delay(Program.Primary)),
        ("legacy_dsound", () => LegacyDsound(Program.Primary)),
        ("legacy_waveout", () => LegacyWaveout(Program.Primary)),
        ("asio_no_sound", AsioNoSound),
        ("hard_kill", () => HardKill(Program.Primary)),
        ("paused_guard", () => PausedGuard(Program.Primary)),
        ("exclusive_secondary", ExclusiveSecondary),
    };

    private static string Arg(int value) => value.ToString(Invariant);

    private static TestApp StartPlay(DeviceInfo device, bool waitGo, string mode, string format, int channels,
        int rate, params string[] extra)
    {
        var args = new List<string>
        {
            "play", "--device", Arg(device.Index), "--mode", mode,
        };
        if (format != null) args.AddRange(new[] { "--format", format });
        if (channels > 0) args.AddRange(new[] { "--channels", Arg(channels) });
        if (rate > 0) args.AddRange(new[] { "--rate", Arg(rate) });
        if (waitGo) args.Add("--wait-go");
        args.AddRange(extra);
        return new TestApp(Program.AppExe, $"{mode} {device.Index}", args.ToArray());
    }

    private static bool WaitWaiting(TestApp app, string name) =>
        app.WaitForPrefix("waiting", 4000);

    private static SoundBlock OpenValid(int pid, int timeoutMs)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            SoundBlock block = SoundBlock.Open(pid);
            if (block != null)
            {
                if (block.Valid) return block;
                block.Dispose();
            }
            Thread.Sleep(10);
        }
        return null;
    }

    private static ReadyInfo WaitReady(TestApp app, int timeoutMs)
    {
        if (!app.WaitForPrefix("ready", timeoutMs, out var record)) return null;
        return ParseReady(record.Text);
    }

    private static ReadyInfo ParseReady(string line)
    {
        string mode = "", format = "";
        int channels = 0, rate = 0;
        foreach (string token in line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (token.StartsWith("mode=", StringComparison.Ordinal)) mode = token[5..];
            else if (token.StartsWith("format=", StringComparison.Ordinal)) format = token[7..];
            else if (token.StartsWith("channels=", StringComparison.Ordinal)
                    && int.TryParse(token[9..], NumberStyles.Integer, Invariant, out int ch)) channels = ch;
            else if (token.StartsWith("rate=", StringComparison.Ordinal)
                    && int.TryParse(token[5..], NumberStyles.Integer, Invariant, out int rt)) rate = rt;
        }
        return new ReadyInfo(mode, Audio.KindFromName(format), channels, rate);
    }

    private static SoundStreamInfo? WaitStream(SoundHookService service, int pid,
        Func<SoundStreamInfo, bool> match, int timeoutMs)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            foreach (SoundStreamInfo stream in service.Streams(pid))
                if (stream.Serial != 0 && match(stream)) return stream;
            Thread.Sleep(10);
        }
        return null;
    }

    private static ulong WaitWritten(SoundBlock block, int slot, ulong minimum, int timeoutMs)
    {
        var clock = Stopwatch.StartNew();
        ulong written = 0;
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            written = block.Written(slot);
            if (written >= minimum) return written;
            Thread.Sleep(5);
        }
        return written;
    }

    private static bool WaitFlag(SoundHookService service, int pid, uint serial, Func<SoundStreamInfo, bool> test,
        int timeoutMs)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            foreach (SoundStreamInfo stream in service.Streams(pid))
                if (stream.Serial == serial && test(stream)) return true;
            Thread.Sleep(10);
        }
        return false;
    }

    private static bool AttachBeforeGo(TestApp app, SoundHookService service, out SoundBlock block, string name)
    {
        bool waiting = WaitWaiting(app, name);
        bool attached = service.Attach(app.Pid);
        block = OpenValid(app.Pid, 5000);
        Program.Check(waiting && attached && block != null,
            $"{name}: hook loaded before the stream ({service.Problem})");
        return block != null;
    }

    public static void BlockLayout()
    {
        Program.Check(SoundBlock.Magic == 0x444E5358u && SoundBlock.Version == 1u
                && SoundBlock.BlockSize == 1048760 && SoundBlock.StreamSize == 262184
                && SoundBlock.RingFrames == 32768 && SoundBlock.MaxStreams == 4,
            "layout: XSND magic, version 1, 4 streams of 262184 bytes, block 1048760 bytes");

        const int fakePid = 780001;
        using (var map = MemoryMappedFile.CreateNew(SoundBlock.MapName(fakePid), SoundBlock.BlockSize))
        using (var view = map.CreateViewAccessor(0, SoundBlock.BlockSize, MemoryMappedFileAccess.ReadWrite))
        {
            view.Write(0, SoundBlock.Magic);
            view.Write(4, SoundBlock.Version);
            view.Write(8, (uint)SoundBlock.BlockSize);
            view.Write(12, 1u);
            view.Write(16, 123456789UL);
            const int s0 = SoundBlock.HeaderSize;
            view.Write(s0 + 0, 7u);
            view.Write(s0 + 4, (uint)SoundStreamState.Running);
            view.Write(s0 + 8, 48000u);
            view.Write(s0 + 12, 2u);
            view.Write(s0 + 16, 1u | 2u | 4u);
            view.Write(s0 + 20, 111u);
            view.Write(s0 + 24, 32770UL);
            view.Write(s0 + 32, 777UL);
            long ring = s0 + 40;
            WriteStereo(view, ring, 32767, 0.1f, -0.1f);
            WriteStereo(view, ring, 0, 0.2f, -0.2f);
            WriteStereo(view, ring, 1, 0.3f, -0.3f);

            using SoundBlock block = SoundBlock.Open(fakePid);
            Program.Check(block != null && block.Valid, "SoundBlock: opens valid block");
            if (block == null) return;
            Program.Check(block.Command == 1u && block.HeartbeatMs == 123456789UL,
                "SoundBlock: reads command and heartbeat");
            SoundStreamInfo[] streams = block.ReadStreams();
            Program.Check(streams.Length == 1 && streams[0].Serial == 7
                    && streams[0].State == SoundStreamState.Running && streams[0].Rate == 48000
                    && streams[0].Channels == 2 && streams[0].PaddingFrames == 111
                    && streams[0].Exclusive && streams[0].Guessed && streams[0].SilencedNow
                    && streams[0].Written == 32770 && streams[0].LastWriteQpc == 777,
                "SoundBlock: reads stream metadata and flags");

            var buffer = new float[6];
            int got = block.ReadFrames(0, 32767, buffer);
            Program.Check(got == 3 && buffer[0] == 0.1f && buffer[1] == -0.1f
                    && buffer[2] == 0.2f && buffer[3] == -0.2f && buffer[4] == 0.3f && buffer[5] == -0.3f,
                "SoundBlock: ring read wraps across frame 32767 to 0");
            var latest = new float[6];
            int count = block.ReadLatest(0, latest, out long first);
            Program.Check(count == 3 && first == 32767 && latest[0] == 0.1f && latest[4] == 0.3f,
                "SoundBlock: ReadLatest reports the first absolute frame");

            block.WriteCommand(0);
            block.WriteHeartbeat(555UL);
            Program.Check(view.ReadUInt32(12) == 0 && view.ReadUInt64(16) == 555UL,
                "SoundBlock: writes command and heartbeat");

            view.Write(0, 0x12345678u);
            Program.Check(!block.Valid && !block.MagicOk, "SoundBlock: rejects wrong magic");
            view.Write(0, SoundBlock.Magic);
            view.Write(4, 2u);
            Program.Check(!block.Valid && block.MagicOk && !block.VersionOk, "SoundBlock: rejects wrong version");
            view.Write(4, SoundBlock.Version);
            view.Write(8, 123u);
            Program.Check(!block.Valid && !block.SizeOk, "SoundBlock: rejects wrong size");
        }
        Program.Check(SoundBlock.Open(0) == null && SoundBlock.Open(987654) == null,
            "SoundBlock: missing block opens as null");

        string missing = Path.Combine(Program.TempDir, "missing_sound_hook.dll");
        using var service = new SoundHookService(missing);
        Program.Check(!service.Attach(Environment.ProcessId), "SoundHookService: missing DLL refuses attach");
        Program.Check(service.Problem.Contains(SoundHookService.DllFileName, StringComparison.Ordinal),
            "SoundHookService: missing DLL named in Problem");
        Program.Check(!service.Silence(Environment.ProcessId, true), "SoundHookService: Silence before attach is false");
        Program.Check(service.Streams(Environment.ProcessId).Length == 0,
            "SoundHookService: Streams before attach is empty");
        Program.Check(!service.Attach(0) && !service.Attach(-1), "SoundHookService: invalid pid refused");

        using var fileService = new SoundHookService(Program.HookDll);
        Program.Check(!string.IsNullOrEmpty(fileService.DllPath) && File.Exists(fileService.DllPath),
            $"SoundHookService: resolves DLL ({fileService.DllPath})");
    }

    private static void WriteStereo(MemoryMappedViewAccessor view, long ring, int frame, float l, float r)
    {
        long at = ring + (long)frame * 2 * sizeof(float);
        view.Write(at, l);
        view.Write(at + sizeof(float), r);
    }

    private static void SharedFormats(DeviceInfo device)
    {
        using var app = StartPlay(device, true, "shared", "pcm16", 2, 48000);
        using var service = new SoundHookService(Program.HookDll);
        if (!AttachBeforeGo(app, service, out SoundBlock block, "shared_formats"))
        {
            app.Quit();
            return;
        }
        using (block)
        {
            app.Send("go");
            ReadyInfo ready = WaitReady(app, 4000);
            Program.Check(ready != null, "shared_formats: initial stream started");
            if (ready == null) return;

            var configs = new List<(SampleKind Kind, int Channels, int Rate)>();
            foreach (SampleKind kind in Enum.GetValues<SampleKind>())
                for (int channels = 1; channels <= 8; channels++)
                    configs.Add((kind, channels, 48000));
            configs.Add((SampleKind.Pcm16, 2, 44100));
            configs.Add((SampleKind.Float32, 6, 96000));
            configs.Add((SampleKind.Pcm24, 2, 22050));
            configs.Add((SampleKind.Pcm32, 1, 96000));

            uint lastSerial = 0;
            foreach (var (kind, channels, rate) in configs)
            {
                string label = $"shared {Audio.Name(kind)} {channels}ch {rate}";
                app.Send($"reinit {Audio.Name(kind)} {channels} {rate}");
                if (!app.WaitForPrefix("reinit ", 3000, out LineRecord line))
                {
                    Program.Check(false, $"{label}: no answer to reinit");
                    continue;
                }
                SoundStreamInfo? stream = WaitStream(service, app.Pid,
                    s => s.IsRunning && s.Rate == (uint)rate && s.Channels == (uint)channels && s.Serial != lastSerial,
                    3000);
                if (stream == null)
                {
                    Program.Check(false, $"{label}: new stream did not appear ({line.Text})");
                    continue;
                }
                bool advanced = stream.Value.Serial != lastSerial;
                lastSerial = stream.Value.Serial;
                bool flags = !stream.Value.Exclusive && !stream.Value.Guessed && !stream.Value.SilencedNow;
                WaitWritten(block, stream.Value.Slot, 2048, 1500);
                var (error, frames) = Audio.CompareAligned(block, stream.Value.Slot, rate, channels, kind, Tone);
                float tolerance = Audio.Tolerance(kind, channels);
                Program.Check(advanced && flags && frames == 1024 && error <= tolerance,
                    $"{label}: serial +, flags ok, ring max error {error:E2} <= {tolerance:E2} over {frames} frames");
            }
        }
        app.Quit();
        Program.Check(!app.HasExited || app.ExitCode == 0, $"shared_formats: exit {app.ExitCode}");
    }

    private static void Client3(DeviceInfo device)
    {
        using var app = StartPlay(device, true, "client3", null, 0, 0);
        using var service = new SoundHookService(Program.HookDll);
        if (!AttachBeforeGo(app, service, out SoundBlock block, "client3"))
        {
            app.Quit();
            return;
        }
        using (block)
        {
            app.Send("go");
            ReadyInfo ready = WaitReady(app, 4000);
            Program.Check(ready != null && ready.Kind != null,
                $"client3: InitializeSharedAudioStream client started ({ready?.Mode} {ready?.Kind} {ready?.Channels}ch {ready?.Rate})");
            if (ready == null || ready.Kind == null) return;
            SoundStreamInfo? stream = WaitStream(service, app.Pid,
                s => s.IsRunning && s.Rate == (uint)ready.Rate && s.Channels == (uint)ready.Channels, 3000);
            Program.Check(stream != null && !stream.Value.Guessed && !stream.Value.Exclusive,
                "client3: stream known with the mix format, not guessed");
            if (stream == null) return;
            WaitWritten(block, stream.Value.Slot, 2048, 1500);
            var (error, frames) = Audio.CompareAligned(block, stream.Value.Slot, ready.Rate, ready.Channels,
                ready.Kind.Value, Tone);
            Program.Check(frames == 1024 && error <= Audio.Tolerance(ready.Kind.Value, ready.Channels),
                $"client3: ring matches signal (err {error:E2})");

            CaptureStats before = Capture.Run(Program.AppExe, app.Pid, 300, Program.TempDir);
            Program.Check(before.Peak > 0.012 && before.Peak < 0.03,
                $"client3: loopback hears signal before silence (peak {before.Peak:F4})");
            Program.Check(service.Silence(app.Pid, true), "client3: Silence on written");
            Program.Check(WaitFlag(service, app.Pid, stream.Value.Serial, s => s.SilencedNow, 1000),
                "client3: SilencedNow flag set");
            CaptureStats silent = Capture.Run(Program.AppExe, app.Pid, 350, Program.TempDir);
            Program.Check(silent.Peak < 0.001,
                $"client3: loopback silent while SilencedNow (peak {silent.Peak:F5})");
            var (silentRingError, _) = Audio.CompareAligned(block, stream.Value.Slot, ready.Rate, ready.Channels,
                ready.Kind.Value, Tone);
            Program.Check(silentRingError <= Audio.Tolerance(ready.Kind.Value, ready.Channels),
                $"client3: ring keeps the game signal while silent (err {silentRingError:E2})");
            Program.Check(service.Silence(app.Pid, false), "client3: Silence off written");
            Program.Check(WaitFlag(service, app.Pid, stream.Value.Serial, s => !s.SilencedNow, 1000),
                "client3: SilencedNow flag cleared");
            CaptureStats after = Capture.Run(Program.AppExe, app.Pid, 300, Program.TempDir);
            Program.Check(after.Peak > 0.012,
                $"client3: loopback hears signal after silence (peak {after.Peak:F4})");
        }
        app.Quit();
    }

    private static void SilenceLoopback(DeviceInfo device)
    {
        using var app = StartPlay(device, true, "shared", "float32", 2, 48000);
        using var service = new SoundHookService(Program.HookDll);
        if (!AttachBeforeGo(app, service, out SoundBlock block, "silence_loopback"))
        {
            app.Quit();
            return;
        }
        using (block)
        {
            app.Send("go");
            ReadyInfo ready = WaitReady(app, 4000);
            if (ready?.Kind == null)
            {
                Program.Check(false, "silence_loopback: stream did not start");
                return;
            }
            SoundStreamInfo? stream = WaitStream(service, app.Pid, s => s.IsRunning, 3000);
            Program.Check(stream != null, "silence_loopback: running stream seen");
            if (stream == null) return;
            WaitWritten(block, stream.Value.Slot, 2048, 1500);

            CaptureStats baseline = Capture.Run(Program.AppExe, app.Pid, 400, Program.TempDir);
            Program.Check(baseline.Peak > 0.012 && baseline.Peak < 0.03,
                $"silence_loopback: baseline loopback peak {baseline.Peak:F4}, rms {baseline.Rms:F4}");

            Program.Check(service.Silence(app.Pid, true), "silence_loopback: Silence on returns true");
            Program.Check(block.Command == SoundBlock.CommandSilent, "silence_loopback: command is 1");
            Program.Check(WaitFlag(service, app.Pid, stream.Value.Serial, s => s.SilencedNow, 1000),
                "silence_loopback: stream flags say silenced now");
            Thread.Sleep(200);
            CaptureStats silent = Capture.Run(Program.AppExe, app.Pid, 500, Program.TempDir);
            Program.Check(silent.Peak < 0.001 && silent.Rms < 0.0003,
                $"silence_loopback: loopback silent (peak {silent.Peak:F5}, rms {silent.Rms:F5})");
            var (ringError, _) = Audio.CompareAligned(block, stream.Value.Slot, 48000, 2,
                SampleKind.Float32, Tone);
            Program.Check(ringError <= Audio.Tolerance(SampleKind.Float32, 2),
                $"silence_loopback: ring still carries the signal while Windows gets zeros (err {ringError:E2})");

            Program.Check(service.Silence(app.Pid, false), "silence_loopback: Silence off returns true");
            Program.Check(block.Command == SoundBlock.CommandPlay, "silence_loopback: command is 0");
            Program.Check(WaitFlag(service, app.Pid, stream.Value.Serial, s => !s.SilencedNow, 1000),
                "silence_loopback: SilencedNow cleared");
            CaptureStats audible = Capture.Run(Program.AppExe, app.Pid, 400, Program.TempDir);
            Program.Check(audible.Peak > 0.012 && audible.Peak < 0.03,
                $"silence_loopback: loopback audible again (peak {audible.Peak:F4})");
        }
        app.Quit();
    }

    private static void Ramp(DeviceInfo device)
    {
        using var app = StartPlay(device, true, "shared", "float32", 2, 48000);
        using var service = new SoundHookService(Program.HookDll);
        if (!AttachBeforeGo(app, service, out SoundBlock block, "ramp"))
        {
            app.Quit();
            return;
        }
        using (block)
        {
            app.Send("go");
            ReadyInfo ready = WaitReady(app, 4000);
            SoundStreamInfo? stream = WaitStream(service, app.Pid, s => s.IsRunning && s.Written > 1000, 3000);
            Program.Check(ready != null && stream != null, "ramp: stream running");
            if (stream == null) return;
            CaptureStats captured = null;
            Task captureTask = Task.Run(() => captured = Capture.Run(Program.AppExe, app.Pid, 1200,
                Program.TempDir, () =>
                {
                    Thread.Sleep(350);
                    Program.Check(service.Silence(app.Pid, true), "ramp: silence on");
                    Thread.Sleep(350);
                    Program.Check(service.Silence(app.Pid, false), "ramp: silence off");
                }));
            captureTask.Wait(5000);
            if (captured == null || captured.Samples.Length == 0)
            {
                Program.Check(false, "ramp: no loopback samples");
                return;
            }
            RampAnalysis analysis = Audio.AnalyzeRamp(captured.Samples, 48000);
            Program.Check(analysis.AudibleStart && analysis.SilentMiddle && analysis.AudibleEnd,
                $"ramp: audible, silent, audible (start {analysis.AudibleStart}, middle {analysis.SilentMiddle}, end {analysis.AudibleEnd})");
            Program.Check(analysis.MaxDelta < 0.003f,
                $"ramp: no click, max sample delta {analysis.MaxDelta:F5} (< 0.003)");
            Program.Check(analysis.SilentPeak < 0.001f,
                $"ramp: silent middle peak {analysis.SilentPeak:F5}");
            Program.Check(analysis.RampDownMs is >= 1.0f and <= 12.0f
                    && analysis.RampUpMs is >= 1.0f and <= 12.0f,
                $"ramp: about 5 ms, down {analysis.RampDownMs:F2} ms, up {analysis.RampUpMs:F2} ms");
            Program.Check(analysis.Gradual, "ramp: envelope passes through intermediate levels");
        }
        app.Quit();
    }

    private static void PreHookStream(DeviceInfo device)
    {
        using var app = StartPlay(device, false, "shared", "mix", 0, 0);
        ReadyInfo ready = WaitReady(app, 4000);
        Program.Check(ready != null && ready.Kind != null && ready.Channels > 0 && ready.Rate > 0,
            $"prehook_stream: stream started before the hook ({ready?.Kind} {ready?.Channels}ch {ready?.Rate})");
        if (ready == null || ready.Kind == null) return;
        Thread.Sleep(350);

        using var service = new SoundHookService(Program.HookDll);
        bool attached = service.Attach(app.Pid);
        using SoundBlock block = OpenValid(app.Pid, 5000);
        Program.Check(attached && block != null, $"prehook_stream: hook attached after the stream ({service.Problem})");
        if (block == null) return;
        SoundStreamInfo? stream = WaitStream(service, app.Pid, s => s.Guessed && s.IsRunning, 5000);
        Program.Check(stream != null, "prehook_stream: pre-existing stream found from GetBuffer");
        if (stream == null) return;
        Program.Check(stream.Value.Guessed && !stream.Value.Exclusive && stream.Value.IsRunning
                && stream.Value.Rate == (uint)ready.Rate && stream.Value.Channels == (uint)ready.Channels,
            $"prehook_stream: flagged guessed, running, {stream.Value.Rate} Hz {stream.Value.Channels}ch");
        WaitWritten(block, stream.Value.Slot, 4096, 3000);
        var (error, offset, frames) = Audio.CompareWithOffset(block, stream.Value.Slot, ready.Rate,
            ready.Channels, ready.Kind.Value, Tone);
        float tolerance = Audio.Tolerance(ready.Kind.Value, ready.Channels);
        Program.Check(frames == 1024 && error <= tolerance,
            $"prehook_stream: ring matches guessed mix-format signal (offset {offset}, err {error:E2})");

        Program.Check(service.Silence(app.Pid, true), "prehook_stream: Silence on accepted");
        Thread.Sleep(350);
        SoundStreamInfo? after = null;
        foreach (SoundStreamInfo candidate in service.Streams(app.Pid))
            if (candidate.Serial == stream.Value.Serial) after = candidate;
        Program.Check(after.HasValue && after.Value.Serial == stream.Value.Serial && !after.Value.SilencedNow,
            "prehook_stream: guessed stream is not marked SilencedNow");
        CaptureStats audible = Capture.Run(Program.AppExe, app.Pid, 400, Program.TempDir);
        Program.Check(audible.Peak > 0.012 && audible.Peak < 0.03,
            $"prehook_stream: guessed stream is not silenced (loopback peak {audible.Peak:F4})");
        var (error2, _, frames2) = Audio.CompareWithOffset(block, stream.Value.Slot, ready.Rate,
            ready.Channels, ready.Kind.Value, Tone);
        Program.Check(frames2 == 1024 && error2 <= tolerance,
            $"prehook_stream: ring keeps capturing while silence is refused (err {error2:E2})");
        service.Silence(app.Pid, false);
        app.Quit();
    }

    private static void TwoStreams(DeviceInfo device)
    {
        using var app = new TestApp(Program.AppExe, "two_streams", "two", "--device", Arg(device.Index), "--wait-go");
        using var service = new SoundHookService(Program.HookDll);
        if (!AttachBeforeGo(app, service, out SoundBlock block, "two_streams"))
        {
            app.Quit();
            return;
        }
        using (block)
        {
            app.Send("go");
            Program.Check(app.WaitForPrefix("ready", 4000), "two_streams: both streams started");
            SoundStreamInfo[] streams = Array.Empty<SoundStreamInfo>();
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 3000)
            {
                streams = service.Streams(app.Pid);
                if (streams.Length >= 2) break;
                Thread.Sleep(10);
            }
            Program.Check(streams.Length == 2, $"two_streams: 2 active streams (found {streams.Length})");
            if (streams.Length != 2) return;
            SoundStreamInfo fast = streams.FirstOrDefault(s => s.Rate == 48000);
            SoundStreamInfo slow = streams.FirstOrDefault(s => s.Rate == 44100);
            Program.Check(fast.Serial != 0 && slow.Serial != 0 && fast.Serial != slow.Serial
                    && fast.IsRunning && slow.IsRunning && !fast.Guessed && !slow.Guessed,
                $"two_streams: serials {fast.Serial}/{slow.Serial}, rates 48000/44100, running, known");
            WaitWritten(block, fast.Slot, 4096, 2000);
            WaitWritten(block, slow.Slot, 4096, 2000);
            var (errorFast, _) = Audio.CompareAligned(block, fast.Slot, 48000, 2, SampleKind.Float32, 300.0);
            var (errorSlow, _) = Audio.CompareAligned(block, slow.Slot, 44100, 2, SampleKind.Pcm16, 800.0);
            Program.Check(errorFast <= Audio.Tolerance(SampleKind.Float32, 2),
                $"two_streams: 48k float ring error {errorFast:E2}");
            Program.Check(errorSlow <= Audio.Tolerance(SampleKind.Pcm16, 2),
                $"two_streams: 44.1k pcm16 ring error {errorSlow:E2}");

            Program.Check(service.Silence(app.Pid, true), "two_streams: silence on");
            Program.Check(WaitFlag(service, app.Pid, fast.Serial, s => s.SilencedNow, 1000)
                    && WaitFlag(service, app.Pid, slow.Serial, s => s.SilencedNow, 1000),
                "two_streams: both streams marked SilencedNow");
            CaptureStats silent = Capture.Run(Program.AppExe, app.Pid, 400, Program.TempDir);
            Program.Check(silent.Peak < 0.001, $"two_streams: loopback silent (peak {silent.Peak:F5})");
            SoundStreamInfo[] afterSilence = service.Streams(app.Pid);
            Program.Check(afterSilence.Length == 2 && afterSilence.Any(s => s.Serial == fast.Serial)
                    && afterSilence.Any(s => s.Serial == slow.Serial),
                "two_streams: silence does not reopen streams or change serials");
            var (duringFast, _) = Audio.CompareAligned(block, fast.Slot, 48000, 2, SampleKind.Float32, 300.0);
            var (duringSlow, _) = Audio.CompareAligned(block, slow.Slot, 44100, 2, SampleKind.Pcm16, 800.0);
            Program.Check(duringFast <= Audio.Tolerance(SampleKind.Float32, 2)
                    && duringSlow <= Audio.Tolerance(SampleKind.Pcm16, 2),
                "two_streams: both rings still carry their signals during silence");

            Program.Check(service.Silence(app.Pid, false), "two_streams: silence off");
            CaptureStats audible = Capture.Run(Program.AppExe, app.Pid, 350, Program.TempDir);
            Program.Check(audible.Peak > 0.012, $"two_streams: loopback audible again (peak {audible.Peak:F4})");
        }
        app.Quit();
    }

    private static void OpenMany(DeviceInfo device)
    {
        using var app = new TestApp(Program.AppExe, "open_many", "openmany", "--device", Arg(device.Index),
            "--opens", "1000", "--wait-go");
        using var service = new SoundHookService(Program.HookDll);
        if (!AttachBeforeGo(app, service, out SoundBlock block, "open_many"))
        {
            app.Quit();
            return;
        }
        using (block)
        {
            app.Send("go");
            bool done = app.WaitForPrefix("openmany done=", 45000, out LineRecord doneLine);
            Program.Check(done && doneLine.Text.Contains("done=1000", StringComparison.Ordinal),
                $"open_many: 1000 opens finished ({doneLine.Text})");
            Program.Check(app.WaitForPrefix("ready", 5000), "open_many: final stream started");
            SoundStreamInfo? stream = WaitStream(service, app.Pid, s => s.IsRunning && s.Written > 0, 4000);
            SoundStreamInfo[] streams = service.Streams(app.Pid);
            Program.Check(streams.Length == 1 && stream != null && stream.Value.Serial >= 1000,
                $"open_many: one slot left, serial {stream?.Serial}, active {streams.Length}");
            if (stream != null)
            {
                Program.Check(stream.Value.Rate == 48000 && stream.Value.Channels == 2
                        && !stream.Value.Guessed && !stream.Value.Exclusive,
                    "open_many: final stream 48k 2ch known");
                WaitWritten(block, stream.Value.Slot, 4096, 2000);
                var (error, frames) = Audio.CompareAligned(block, stream.Value.Slot, 48000, 2,
                    SampleKind.Pcm16, Tone);
                Program.Check(frames == 1024 && error <= Audio.Tolerance(SampleKind.Pcm16, 2),
                    $"open_many: final stream ring matches signal (err {error:E2})");
            }
            Program.Check(service.Problem.Length == 0, $"open_many: no problem ({service.Problem})");
        }
        app.Quit();
        Program.Check(app.WaitExit(2000) && app.ExitCode == 0, $"open_many: exit {app.ExitCode}");
    }

    private static void Delay(DeviceInfo device)
    {
        using var app = StartPlay(device, true, "shared", "float32", 2, 48000,
            "--duration-ms", "1400", "--log-release");
        using var service = new SoundHookService(Program.HookDll);
        if (!AttachBeforeGo(app, service, out SoundBlock block, "delay"))
        {
            app.Quit();
            return;
        }
        using (block)
        {
            app.Send("go");
            Program.Check(WaitReady(app, 4000) != null, "delay: stream started");
            SoundStreamInfo? stream = WaitStream(service, app.Pid, s => s.IsRunning && s.Written > 0, 3000);
            if (stream == null)
            {
                Program.Check(false, "delay: no running stream");
                return;
            }
            int slot = stream.Value.Slot;
            var snapshots = new List<(ulong Written, long Qpc)>();
            bool running = true;
            var poll = new Thread(() =>
            {
                ulong last = 0;
                while (Volatile.Read(ref running))
                {
                    ulong written = block.Written(slot);
                    if (written > last)
                    {
                        long qpc = Stopwatch.GetTimestamp();
                        snapshots.Add((written, qpc));
                        last = written;
                    }
                    else if (written == 0 && last > 0)
                    {
                        break;
                    }
                    Thread.SpinWait(80);
                }
            })
            { IsBackground = true, Name = "written poll" };
            poll.Start();
            var releases = new List<(ulong Frames, long Qpc)>();
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 5000)
            {
                while (app.TryTakeLine(out LineRecord line, 0))
                {
                    if (!line.Text.StartsWith("rb ", StringComparison.Ordinal)) continue;
                    string[] parts = line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3 && ulong.TryParse(parts[1], NumberStyles.Integer, Invariant, out ulong frames)
                            && long.TryParse(parts[2], NumberStyles.Integer, Invariant, out long qpc))
                        releases.Add((frames, qpc));
                }
                if (app.HasExited) break;
                Thread.Sleep(2);
            }
            while (app.TryTakeLine(out LineRecord line, 50))
            {
                if (!line.Text.StartsWith("rb ", StringComparison.Ordinal)) continue;
                string[] parts = line.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3 && ulong.TryParse(parts[1], NumberStyles.Integer, Invariant, out ulong frames)
                        && long.TryParse(parts[2], NumberStyles.Integer, Invariant, out long qpc))
                    releases.Add((frames, qpc));
            }
            Volatile.Write(ref running, false);
            poll.Join(1000);

            var delaysUs = new List<double>();
            int cursor = 0;
            foreach (var release in releases)
            {
                while (cursor + 1 < snapshots.Count && snapshots[cursor].Written < release.Frames) cursor++;
                if (cursor < snapshots.Count && snapshots[cursor].Written >= release.Frames)
                    delaysUs.Add((snapshots[cursor].Qpc - release.Qpc) * 1e6 / Stopwatch.Frequency);
            }
            ulong lastWritten = snapshots.Count > 0 ? snapshots.Max(s => s.Written) : 0;
            ulong lastRelease = releases.Count > 0 ? releases.Max(r => r.Frames) : 0;
            Program.Check(releases.Count >= 20 && delaysUs.Count >= 20,
                $"delay: {releases.Count} ReleaseBuffer events, {delaysUs.Count} matched");
            Program.Check(lastRelease > 0 && lastWritten == lastRelease,
                $"delay: written {lastWritten} equals last released frame {lastRelease}");
            if (delaysUs.Count > 0)
            {
                delaysUs.Sort();
                double median = delaysUs[delaysUs.Count / 2];
                double p95 = delaysUs[(int)(delaysUs.Count * 0.95)];
                double max = delaysUs[^1];
                Program.Check(median < 5000 && p95 < 20000,
                    $"delay: ReleaseBuffer to reader median {median:F0} us, p95 {p95:F0} us, max {max:F0} us");
            }
        }
    }

    private static TestApp StartLegacy(string command, DeviceInfo device, out string tag)
    {
        string simpleName = device.Name;
        int paren = simpleName.IndexOf(" (", StringComparison.Ordinal);
        if (paren > 0) simpleName = simpleName[..paren];
        tag = $"legacy_{command}";
        if (command == "dsound")
            return new TestApp(Program.AppExe, tag, "dsound", "--device-name", simpleName, "--wait-go");
        return new TestApp(Program.AppExe, tag, "waveout", "--device-name", simpleName, "--wait-go");
    }

    private static void LegacyDsound(DeviceInfo device) => Legacy("dsound", device);

    private static void LegacyWaveout(DeviceInfo device) => Legacy("waveout", device);

    private static void Legacy(string command, DeviceInfo device)
    {
        string tag;
        using var app = StartLegacy(command, device, out tag);
        using var service = new SoundHookService(Program.HookDll);
        if (!AttachBeforeGo(app, service, out SoundBlock block, tag))
        {
            app.Quit();
            return;
        }
        using (block)
        {
            app.Send("go");
            bool ready = app.WaitForPrefix("ready", 5000);
            if (!ready)
            {
                Program.Check(false, $"{tag}: did not start ({app.History.Trim()} {app.Errors.Trim()})");
                return;
            }
            SoundStreamInfo? stream = null;
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 4000)
            {
                foreach (SoundStreamInfo candidate in service.Streams(app.Pid))
                {
                    if (block.Written(candidate.Slot) > 4096
                            && (stream == null || block.Written(candidate.Slot) > block.Written(stream.Value.Slot)))
                        stream = candidate;
                }
                if (stream != null) break;
                Thread.Sleep(10);
            }
            Program.Check(stream != null, $"{tag}: the legacy stream reaches the WASAPI hook and fills the ring");
            if (stream == null)
            {
                Program.Check(false, $"{tag}: no sound seen after 3 s");
                return;
            }
            SoundStreamInfo info = stream.Value;
            Program.Info($"{tag}: rate {info.Rate}, channels {info.Channels}, flags {info.Flags}, serial {info.Serial}");
            WaitWritten(block, info.Slot, 4096, 1500);
            var (error, offset, frames) = Audio.CompareWithOffset(block, info.Slot, (int)info.Rate,
                (int)info.Channels, SampleKind.Float32, Tone, 512);
            Program.Check(frames == 512 && error <= Audio.LooseTolerance((int)info.Channels),
                $"{tag}: ring matches the signal (offset {offset}, err {error:E2})");

            CaptureStats baseline = Capture.Run(Program.AppExe, app.Pid, 350, Program.TempDir);
            Program.Check(baseline.Peak > 0.01,
                $"{tag}: loopback hears the legacy API stream (peak {baseline.Peak:F4})");
            Program.Check(service.Silence(app.Pid, true), $"{tag}: silence on");
            Program.Check(WaitFlag(service, app.Pid, info.Serial, s => s.SilencedNow, 1000),
                $"{tag}: SilencedNow flag set");
            Thread.Sleep(200);
            CaptureStats silent = Capture.Run(Program.AppExe, app.Pid, 400, Program.TempDir);
            Program.Check(silent.Peak < 0.001, $"{tag}: loopback silent (peak {silent.Peak:F5})");
            var (ringError, _, _) = Audio.CompareWithOffset(block, info.Slot, (int)info.Rate,
                (int)info.Channels, SampleKind.Float32, Tone, 512);
            Program.Check(ringError <= Audio.LooseTolerance((int)info.Channels),
                $"{tag}: ring keeps capturing while silent (err {ringError:E2})");
            Program.Check(service.Silence(app.Pid, false), $"{tag}: silence off");
            CaptureStats audible = Capture.Run(Program.AppExe, app.Pid, 350, Program.TempDir);
            Program.Check(audible.Peak > 0.01,
                $"{tag}: loopback audible again (peak {audible.Peak:F4})");
        }
        app.Quit();
    }

    private static void AsioNoSound()
    {
        using var app = new TestApp(Program.AppExe, "asio_no_sound", "idle", "--duration-ms", "5000");
        using var service = new SoundHookService(Program.HookDll);
        bool attached = service.Attach(app.Pid);
        SoundBlock block = OpenValid(app.Pid, 4000);
        Program.Check(attached && block != null, $"asio_no_sound: hook loaded ({service.Problem})");
        block?.Dispose();
        if (!attached) return;
        Thread.Sleep(3000);
        SoundStreamInfo[] streams = service.Streams(app.Pid);
        Program.Check(streams.Length == 0 && service.Problem.Length == 0,
            $"asio: no sound seen after 3 s (streams {streams.Length}, problem '{service.Problem}')");
        app.Quit();
    }

    private static Process StartHost(int pid, out string error)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "SoundHook.Tests.exe");
        var info = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (File.Exists(exe))
        {
            info.FileName = exe;
        }
        else
        {
            info.FileName = "dotnet";
            info.ArgumentList.Add(typeof(Program).Assembly.Location);
        }
        info.ArgumentList.Add("--host");
        info.ArgumentList.Add(pid.ToString(Invariant));
        info.ArgumentList.Add(Program.HookDll);
        Process process = Process.Start(info);
        error = "";
        return process;
    }

    private static void HardKill(DeviceInfo device)
    {
        using var app = StartPlay(device, true, "shared", "float32", 2, 48000);
        Program.Check(WaitWaiting(app, "hard_kill"), "hard_kill: game waits for go");
        using Process host = StartHost(app.Pid, out _);
        string line = null;
        Task<string> hostLine = host.StandardOutput.ReadLineAsync();
        var hostClock = Stopwatch.StartNew();
        while (hostClock.ElapsedMilliseconds < 6000 && !host.HasExited && !hostLine.IsCompleted)
            Thread.Sleep(20);
        if (hostLine.IsCompleted)
        {
            try { line = hostLine.Result; } catch (Exception) { line = null; }
        }
        Program.Check(line != null && line.StartsWith("host attached", StringComparison.Ordinal),
            $"hard_kill: helper attached and silenced (line '{line}')");
        if (line == null || !line.StartsWith("host attached", StringComparison.Ordinal))
        {
            try { host.Kill(true); } catch (Exception) { }
            return;
        }
        using SoundBlock block = OpenValid(app.Pid, 3000);
        Program.Check(block != null, "hard_kill: shared memory visible");
        if (block == null) return;
        app.Send("go");
        ReadyInfo ready = WaitReady(app, 4000);
        using var readerService = new SoundHookService(Program.HookDll);
        SoundStreamInfo? stream = WaitStream(readerService, app.Pid, s => s.IsRunning, 3000);
        Program.Check(ready != null && stream != null, "hard_kill: game stream running under helper heartbeat");
        if (stream == null) return;
        Thread.Sleep(200);
        ulong beat1 = block.HeartbeatMs;
        Thread.Sleep(160);
        ulong beat2 = block.HeartbeatMs;
        Program.Check(beat2 > beat1 && (ulong)Environment.TickCount64 - beat2 < 500,
            $"hard_kill: heartbeat advances every 100 ms ({beat1} -> {beat2})");
        CaptureStats silent = Capture.Run(Program.AppExe, app.Pid, 400, Program.TempDir);
        Program.Check(silent.Peak < 0.001, $"hard_kill: loopback silent before the kill (peak {silent.Peak:F5})");

        host.Kill(entireProcessTree: true);
        host.WaitForExit(2000);
        Program.Check(host.HasExited, "hard_kill: helper killed hard");
        ulong frozen1 = block.HeartbeatMs;
        Thread.Sleep(250);
        ulong frozen2 = block.HeartbeatMs;
        Program.Check(frozen1 == frozen2 && block.Command == SoundBlock.CommandSilent,
            $"hard_kill: heartbeat stops at {frozen2}, command still 1");
        Thread.Sleep(500);
        CaptureStats audible = Capture.Run(Program.AppExe, app.Pid, 500, Program.TempDir);
        Program.Check(audible.Peak > 0.012 && audible.Peak < 0.03,
            $"hard_kill: game is heard again without XRCade (peak {audible.Peak:F4})");
        SoundStreamInfo? after = WaitStream(readerService, app.Pid,
            s => s.Serial == stream.Value.Serial && !s.SilencedNow, 1500);
        Program.Check(after != null, "hard_kill: SilencedNow cleared after the heartbeat grew old");
        var (error, _) = Audio.CompareAligned(block, stream.Value.Slot, 48000, 2, SampleKind.Float32, Tone);
        Program.Check(error <= Audio.Tolerance(SampleKind.Float32, 2),
            $"hard_kill: ring still carries the game signal (err {error:E2})");
        app.Quit();
    }

    private static void PausedGuard(DeviceInfo device)
    {
        using (var app = StartPlay(device, true, "shared", "pcm16", 2, 48000))
        {
            Program.Check(WaitWaiting(app, "paused_guard"), "paused_guard: process waits before audio");
            Program.Check(ProcessControl.Suspend(app.Pid), "paused_guard: process suspended");
            using var service = new SoundHookService(Program.HookDll);
            var clock = Stopwatch.StartNew();
            bool attached = service.Attach(app.Pid);
            long attachMs = clock.ElapsedMilliseconds;
            Program.Check(attachMs < 1000, $"paused_guard: Attach returns at once on a paused game ({attachMs} ms)");
            clock.Restart();
            service.Silence(app.Pid, true);
            long silenceMs = clock.ElapsedMilliseconds;
            Program.Check(silenceMs < 200, $"paused_guard: Silence does not wait ({silenceMs} ms)");
            clock.Restart();
            SoundStreamInfo[] streams = service.Streams(app.Pid);
            long streamsMs = clock.ElapsedMilliseconds;
            Program.Check(streamsMs < 200 && streams.Length == 0,
                $"paused_guard: Streams does not wait ({streamsMs} ms)");
            clock.Restart();
            string problem = service.Problem;
            long problemMs = clock.ElapsedMilliseconds;
            Program.Check(problemMs < 100, $"paused_guard: Problem does not wait ({problemMs} ms)");
            clock.Restart();
            service.Dispose();
            long disposeMs = clock.ElapsedMilliseconds;
            Program.Check(disposeMs < 2000, $"paused_guard: Dispose does not wait for the paused game ({disposeMs} ms)");
            Program.Check(ProcessControl.Resume(app.Pid), "paused_guard: process resumed");
            Thread.Sleep(150);
            Program.Check(!app.HasExited, "paused_guard: process still alive after resume");
            app.Quit();
        }

        using (var app = StartPlay(device, true, "shared", "pcm16", 2, 48000))
        using (var service = new SoundHookService(Program.HookDll))
        {
            Program.Check(WaitWaiting(app, "paused_guard running"), "paused_guard: attached game waits for go");
            Program.Check(service.Attach(app.Pid), "paused_guard: attach running game");
            SoundBlock block = OpenValid(app.Pid, 4000);
            Program.Check(block != null, "paused_guard: block valid before pause");
            app.Send("go");
            Program.Check(WaitReady(app, 4000) != null, "paused_guard: stream started");
            Program.Check(ProcessControl.Suspend(app.Pid), "paused_guard: running game suspended");
            var clock = Stopwatch.StartNew();
            service.Silence(app.Pid, true);
            long silenceMs = clock.ElapsedMilliseconds;
            clock.Restart();
            SoundStreamInfo[] streams = service.Streams(app.Pid);
            long streamsMs = clock.ElapsedMilliseconds;
            clock.Restart();
            string problem = service.Problem;
            long problemMs = clock.ElapsedMilliseconds;
            Program.Check(silenceMs < 200 && streamsMs < 200 && problemMs < 100,
                $"paused_guard: calls on suspended running game return quickly ({silenceMs}/{streamsMs}/{problemMs} ms)");
            if (block != null)
            {
                ulong beat1 = block.HeartbeatMs;
                Thread.Sleep(160);
                ulong beat2 = block.HeartbeatMs;
                Program.Check(beat2 > beat1, "paused_guard: heartbeat keeps running while the game is suspended");
                block.Dispose();
            }
            Program.Check(ProcessControl.Resume(app.Pid), "paused_guard: running game resumed");
            service.Silence(app.Pid, false);
            app.Quit();
        }
    }

    private static void ExclusiveSecondary()
    {
        if (Program.Secondary == null)
        {
            Program.Skip("exclusive on a second virtual device: no independent second virtual device");
            return;
        }
        ExclusiveOne(Program.Secondary, SampleKind.Pcm16, 2, 48000, allowSkip: true);
    }

    private static void ExclusiveOne(DeviceInfo device, SampleKind kind, int channels, int rate, bool allowSkip)
    {
        string label = $"exclusive {Audio.Name(kind)} {channels}ch {rate} on device {device.Index}";
        using var app = StartPlay(device, true, "exclusive", Audio.Name(kind), channels, rate);
        using var service = new SoundHookService(Program.HookDll);
        if (!WaitWaiting(app, label))
        {
            Program.Check(false, $"{label}: process did not wait");
            app.Quit();
            return;
        }
        bool attached = service.Attach(app.Pid);
        SoundBlock block = OpenValid(app.Pid, 4000);
        Program.Check(attached && block != null, $"{label}: hook loaded before stream ({service.Problem})");
        if (block == null)
        {
            app.Quit();
            return;
        }
        using (block)
        {
            app.Send("go");
            bool answered = app.WaitFor(l => l.StartsWith("ready", StringComparison.Ordinal)
                    || l.StartsWith("error init", StringComparison.Ordinal), 4000, out LineRecord line);
            if (answered && line.Text.StartsWith("error init", StringComparison.Ordinal))
            {
                if (allowSkip)
                {
                    Program.Skip($"{label}: virtual endpoint refused the exclusive format ({line.Text})");
                    app.Quit();
                    return;
                }
                Program.Check(false, $"{label}: refused ({line.Text})");
                app.Quit();
                return;
            }
            if (!answered)
            {
                Program.Check(false, $"{label}: no answer to go");
                app.Quit();
                return;
            }
            SoundStreamInfo? stream = WaitStream(service, app.Pid,
                s => s.IsRunning && s.Rate == (uint)rate && s.Channels == (uint)channels, 3000);
            Program.Check(stream != null && stream.Value.Exclusive && !stream.Value.Guessed,
                $"{label}: stream known and flagged exclusive");
            if (stream == null) return;
            WaitWritten(block, stream.Value.Slot, 2048, 1500);
            var (error, frames) = Audio.CompareAligned(block, stream.Value.Slot, rate, channels, kind, Tone);
            float tolerance = Audio.Tolerance(kind, channels);
            Program.Check(frames == 1024 && error <= tolerance,
                $"{label}: ring matches signal (err {error:E2} <= {tolerance:E2})");
            Program.Check(service.Silence(app.Pid, true), $"{label}: silence on");
            Program.Check(WaitFlag(service, app.Pid, stream.Value.Serial, s => s.SilencedNow, 1000),
                $"{label}: SilencedNow flag set");
            var (silentRing, _) = Audio.CompareAligned(block, stream.Value.Slot, rate, channels, kind, Tone);
            Program.Check(silentRing <= tolerance,
                $"{label}: ring keeps the game signal while silent (err {silentRing:E2})");
            service.Silence(app.Pid, false);
            app.Quit();
            Program.Check(!app.HasExited || app.ExitCode == 0, $"{label}: exit {app.ExitCode}");
        }
    }

    public static void ExclusiveSweep(DeviceInfo device)
    {
        Program.Info("exclusive: process loopback cannot observe exclusive-mode WASAPI streams; "
            + "exclusive silence is checked through the SilencedNow flag and the preserved ring signal");
        foreach (SampleKind kind in new[] { SampleKind.Pcm16, SampleKind.Pcm24 })
            for (int channels = 1; channels <= 8; channels++)
                ExclusiveOne(device, kind, channels, 48000, allowSkip: false);
        foreach (SampleKind kind in new[] { SampleKind.Pcm24In32, SampleKind.Pcm32, SampleKind.Float32 })
            ExclusiveOne(device, kind, 2, 48000, allowSkip: true);
    }
}

