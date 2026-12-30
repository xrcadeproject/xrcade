using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Threading;
using SoundHookTests;
using Xrcade.Sound;

namespace RoomModeTests;

internal static class Program
{
    private const string Cabinet = "cab";
    private const int OutputRate = 48000;

    private static string _appExe = "";
    private static string _hookDll = "";
    private static string _roomDll = "";
    private static string _probeExe = "";
    private static string _tempDir = "";
    private static DeviceInfo _device;
    private static RoomDeviceInfo _roomDevice;
    private static string _deviceSelector = "";
    private static int _passed;
    private static int _failed;
    private static int _skipped;
    private static readonly List<string> Failures = new();
    private static readonly object PrintLock = new();

    private static int Main(string[] args)
    {
        if (args.Length >= 3 && args[0] == "--child-host")
            return ChildHost(args[1], args[2]);

        string root = FindRepoRoot();
        _appExe = Path.Combine(root, "native", "sound_hook", "build", "Release", "sound_test_app.exe");
        _hookDll = Path.Combine(root, "native", "sound_hook", "bin", SoundHookService.DllFileName);
        _roomDll = Path.Combine(root, "native", "room_sound", "bin", "xrcade_room_sound.dll");
        _probeExe = Path.Combine(root, "native", "room_sound", "build", "Release",
            "room_sound_loopback_probe.exe");
        if (!RequireFile(_appExe) || !RequireFile(_hookDll) || !RequireFile(_roomDll) || !RequireFile(_probeExe))
            return 2;

        _tempDir = Path.Combine(Path.GetTempPath(), $"xrcade-room-mode-{Environment.ProcessId}");
        Directory.CreateDirectory(_tempDir);
        try
        {
            List<DeviceInfo> devices = TestApp.ListDevices(_appExe);
            _device = devices
                .Where(device => device.Virtual && !device.Default)
                .OrderByDescending(device => device.Name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(device => device.Name.Contains("Oculus", StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
            RoomDeviceInfo[] roomDevices = RoomSound.ListDevices();
            if (_device != null)
            {
                _roomDevice = roomDevices.FirstOrDefault(room =>
                    string.Equals(room.NameText, _device.Name, StringComparison.OrdinalIgnoreCase) &&
                    room.SampleRate > 0 && room.Channels > 0);
                if (string.IsNullOrEmpty(_roomDevice.NameText))
                {
                    _roomDevice = roomDevices.FirstOrDefault(room =>
                        room.DefaultDevice == 0 && room.SampleRate > 0 && room.Channels > 0 &&
                        room.NameText.Contains("Virtual Cable", StringComparison.OrdinalIgnoreCase));
                }
                _deviceSelector = !string.IsNullOrEmpty(_roomDevice.IdText)
                    ? _roomDevice.IdText : _device.Name;
            }

            Info($"root={root} app={_appExe} room_dll={_roomDll}");
            Info(_device == null
                ? "no virtual render device found"
                : $"device={_device.Index} \"{_device.Name}\" selector=\"{(string.IsNullOrEmpty(_roomDevice.NameText) ? _deviceSelector : _roomDevice.NameText)}\"");
            if (_device == null)
            {
                Skip("audio cases: no virtual, non-default render endpoint exists");
            }
            else
            {
                RunCase("real-chain", TestRealChain);
                RunCase("two-games", TestTwoGames);
                RunCase("guessed-fallback", TestGuessedFallback);
                RunCase("hook-device-fallback", TestHookAndDeviceFallback);
                RunCase("child-process", TestChildProcess);
                RunCase("no-stream-timeout", TestNoStreamTimeout);
                RunCase("late-sound", TestLateSound);
            }
        }
        catch (Exception exception)
        {
            Check(false, $"harness: {exception.GetType().Name}: {exception.Message}");
        }
        finally
        {
            try { Directory.Delete(_tempDir, true); } catch (Exception) { }
        }

        lock (PrintLock)
        {
            Console.WriteLine($"SUMMARY passed={_passed} failed={_failed} skipped={_skipped}");
            foreach (string failure in Failures)
                Console.WriteLine($"FAILED {failure}");
        }
        return _failed == 0 ? 0 : 1;
    }

    private static bool RequireFile(string path)
    {
        if (File.Exists(path))
            return true;
        Check(false, $"missing build output {path}");
        return false;
    }

    private static void RunCase(string name, Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            Check(false, $"{name}: threw {exception.GetType().Name}: {exception.Message}");
        }
    }

    private static void Check(bool ok, string what)
    {
        lock (PrintLock)
        {
            if (ok)
                _passed++;
            else
            {
                _failed++;
                Failures.Add(what);
            }
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
        }
    }

    private static void Skip(string what)
    {
        lock (PrintLock)
        {
            _skipped++;
            Console.WriteLine($"SKIP {what}");
        }
    }

    private static void Info(string what)
    {
        lock (PrintLock)
            Console.WriteLine($"INFO {what}");
    }

    private static string F(double value, int digits = 2) =>
        value.ToString("F" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static string FindRepoRoot()
    {
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            DirectoryInfo directory = new(start);
            for (int depth = 0; directory != null && depth < 10; depth++, directory = directory.Parent)
            {
                if (File.Exists(Path.Combine(directory.FullName, "XRCade.csproj")) &&
                    Directory.Exists(Path.Combine(directory.FullName, "native", "sound_hook")))
                    return directory.FullName;
            }
        }
        return Environment.CurrentDirectory;
    }

    private static TestApp StartPlay(int rate = 48000, bool waitGo = true, string mode = "shared",
        string format = "pcm16")
    {
        var args = new List<string>
        {
            "play", "--device", _device.Index.ToString(CultureInfo.InvariantCulture),
            "--mode", mode, "--format", format, "--channels", "2",
            "--rate", rate.ToString(CultureInfo.InvariantCulture),
        };
        if (waitGo)
            args.Add("--wait-go");
        return new TestApp(_appExe, $"play {rate} {waitGo}", args.ToArray());
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMs)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            if (condition())
                return true;
            Thread.Sleep(10);
        }
        return condition();
    }

    private static bool WaitBlock(int processId, int timeoutMs)
    {
        return WaitUntil(() =>
        {
            using SoundBlock block = SoundBlock.Open(processId);
            return block != null && block.Valid;
        }, timeoutMs);
    }

    private static Vector3 CabinetPosition(string cabinet, int index, int count)
    {
        if (count <= 1)
            return Vector3.Zero;
        return new Vector3((index - (count - 1) * 0.5f) * 2.4f, 0f, 0f);
    }

    private static RoomPose CabinetPose(Vector3 position, Vector3 listenerPosition)
    {
        Vector3 forward = new(listenerPosition.X - position.X, 0f, listenerPosition.Z - position.Z);
        float length = forward.Length();
        forward = length > 1.0e-4f ? forward / length : new Vector3(0f, 0f, 1f);
        return new RoomPose(position, forward, Vector3.UnitY);
    }

    private sealed class Rig : IDisposable
    {
        public GameVolume Volume;
        public RoomGameSoundCore Core;

        public Rig(string hookDll = null)
        {
            string journal = Path.Combine(_tempDir, $"journal-{Guid.NewGuid():N}.json");
            Volume = new GameVolume(journal);
            Core = new RoomGameSoundCore(Volume, hookDll ?? _hookDll, _roomDll);
            Volume.SetMode(GameSoundMode.Room);
            WaitUntil(() => Volume.Mode == GameSoundMode.Room, 3000);
        }

        public void Dispose()
        {
            Core.Dispose();
            Volume.Dispose();
        }
    }

    private sealed class Slot
    {
        public string Cabinet;
        public int Pid;
        public Vector3 Position;
        public float FallbackLevel = 1f;
        public bool Active = true;
        public volatile bool EnginePlayed;
        public volatile bool Silenced;
        public volatile int EngineOrder;
        public volatile int SilenceOrder;
        public long EngineAtQpc;
        public long SilenceAtQpc;
    }

    private sealed class Pump : IDisposable
    {
        private readonly Rig _rig;
        private readonly object _gate = new();
        private readonly List<Slot> _slots = new();
        private readonly Thread _thread;
        private volatile bool _stop;
        private int _order;

        public volatile float OutputScale = 1f;
        public float Reach = 6f;
        public RoomPreset Preset = RoomPreset.Arcade;
        public float Reverb = 50f;
        public float Bass = 0f;
        public float SpeakerWidth = 100f;
        public float DelayMs = 0f;
        public Vector3 ListenerPosition = new(0f, 1.6f, 1.35f);

        public Pump(Rig rig)
        {
            _rig = rig;
            _thread = new Thread(Loop) { IsBackground = true, Name = "RoomMode test pump" };
            _thread.Start();
        }

        public Rig Rig => _rig;

        public Slot Add(string cabinet, int pid, int index, int count, float fallbackLevel = 1f)
        {
            var slot = new Slot
            {
                Cabinet = cabinet,
                Pid = pid,
                Position = CabinetPosition(cabinet, index, count),
                FallbackLevel = fallbackLevel,
            };
            lock (_gate)
                _slots.Add(slot);
            return slot;
        }

        public void SetActive(Slot slot, bool active) => slot.Active = active;

        public void Loop()
        {
            while (!_stop)
            {
                Slot[] slots;
                lock (_gate)
                    slots = _slots.ToArray();
                foreach (Slot slot in slots)
                {
                    if (!slot.Active || slot.Pid <= 0)
                        continue;
                    RoomPose cabinetPose = CabinetPose(slot.Position, ListenerPosition);
                    RoomPose listener = new(ListenerPosition, new Vector3(0f, 0f, -1f), Vector3.UnitY);
                    _rig.Core.Update(slot.Cabinet, slot.Pid, slot.FallbackLevel * OutputScale, OutputScale,
                        Reach, listener, cabinetPose, 1.2f, Preset, Reverb, Bass, SpeakerWidth, DelayMs,
                        _deviceSelector);
                    if (!slot.EnginePlayed && _rig.Core.IsEnginePlaying(slot.Cabinet))
                    {
                        slot.EngineAtQpc = Stopwatch.GetTimestamp();
                        slot.EngineOrder = Interlocked.Increment(ref _order);
                        slot.EnginePlayed = true;
                    }
                    if (!slot.Silenced && _rig.Core.IsRoomSilenced(slot.Cabinet))
                    {
                        slot.SilenceAtQpc = Stopwatch.GetTimestamp();
                        slot.SilenceOrder = Interlocked.Increment(ref _order);
                        slot.Silenced = true;
                    }
                }
                Thread.Sleep(12);
            }
        }

        public void Dispose()
        {
            _stop = true;
            if (_thread.IsAlive)
                _thread.Join(1000);
        }
    }

    private static bool WaitRoomServed(Pump pump, Slot slot, int timeoutMs)
    {
        return WaitUntil(() =>
        {
            if (pump == null)
                return false;
            string reason = pump.Rig.Core.FallbackReasonOf(slot.Cabinet);
            if (!string.IsNullOrEmpty(reason))
            {
                Info($"{slot.Cabinet} fallback: {reason}");
                return true;
            }
            return slot.Silenced && slot.EnginePlayed;
        }, timeoutMs) && slot.Silenced && slot.EnginePlayed;
    }

    private static bool AttachBeforeGo(Rig rig, Pump pump, TestApp app, Slot slot)
    {
        if (!app.WaitForPrefix("waiting", 5000))
        {
            Check(false, $"{slot.Cabinet}: test app did not wait for go");
            return false;
        }
        bool block = WaitBlock(app.Pid, 8000);
        Check(block, $"{slot.Cabinet}: sound hook block exists before the stream opens");
        return block;
    }

    private static void TestRealChain()
    {
        const int rate = 96000;
        using TestApp app = StartPlay(rate);
        using Rig rig = new();
        using Pump pump = new(rig);
        Slot slot = pump.Add(Cabinet, app.Pid, 0, 1);
        if (!AttachBeforeGo(rig, pump, app, slot))
            return;
        app.Send("go");
        bool ready = app.WaitForPrefix("ready", 5000);
        Check(ready, "real-chain: 96 kHz test stream started");
        if (!ready)
            return;
        bool served = WaitRoomServed(pump, slot, 8000);
        Check(served, $"real-chain: room plays and silences clean stream " +
            $"(engine={slot.EnginePlayed}, silenced={slot.Silenced}, reason=\"{rig.Core.FallbackReasonOf(Cabinet)}\")");
        if (!served)
            return;
        Check(slot.EngineOrder > 0 && slot.SilenceOrder > slot.EngineOrder,
            $"silence starts only after the engine plays (engine_order={slot.EngineOrder}, " +
            $"silence_order={slot.SilenceOrder})");

        CaptureStats gameLoopback = Capture.Run(_appExe, app.Pid, 700, _tempDir);
        Check(gameLoopback.Frames > 0 && gameLoopback.Peak < 0.001,
            $"game process loopback is silent in Room mode (frames={gameLoopback.Frames}, peak={F(gameLoopback.Peak, 5)})");

        using (SharedSoundReader reader = new(app.Pid))
        {
            List<short> pcm = ReadShared(reader, 700);
            (double peak, double leftHz, double rightHz) = AnalyzePcm(pcm);
            double frames = pcm.Count / 2.0;
            Check(pcm.Count > 0 && peak > 0.003 && leftHz > 280.0 && leftHz < 320.0 &&
                rightHz > 380.0 && rightHz < 420.0,
                $"shared reader resamples 96 kHz to 48 kHz stereo PCM16 while silenced " +
                $"(frames={F(frames, 0)}, peak={F(peak, 4)}, left={F(leftHz, 1)} Hz, right={F(rightHz, 1)} Hz)");
        }

        pump.OutputScale = 0f;
        Thread.Sleep(400);
        Check(rig.Core.IsRoomSilenced(Cabinet),
            "muted Room mode keeps the original game silenced");
        bool probeClicked = ProbeEngineOutput(pump);
        Check(probeClicked, "engine output is non-silent through the virtual endpoint");
        Thread.Sleep(150);
        CaptureStats afterRestoreMute = Capture.Run(_appExe, app.Pid, 500, _tempDir);
        Check(afterRestoreMute.Peak < 0.001,
            $"original stays silent after unmuting Room (peak={F(afterRestoreMute.Peak, 5)})");

        bool restored = ReleaseAndMeasureRestore(rig, pump, slot, app.Pid, out double restoreMs, out double restoredPeak);
        Check(restored && restoreMs >= -25.0 && restoreMs <= 500.0 && restoredPeak > 0.005,
            $"release restores the original within 0.5 s (delay={F(restoreMs, 1)} ms, peak={F(restoredPeak, 4)})");
    }

    private static bool ProbeEngineOutput(Pump pump)
    {
        ProcessStartInfo info = new(_probeExe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string arg in new[]
                 {
                     "--device", _deviceSelector, "--timeout-ms", "6000", "--quiet-ms", "150",
                     "--threshold", "0.001",
                 })
            info.ArgumentList.Add(arg);
        using Process probe = Process.Start(info);
        if (probe == null)
            return false;
        var lines = new BlockingCollection<string>();
        var error = new StringBuilder();
        probe.OutputDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data != null)
            {
                try { lines.Add(eventArgs.Data); } catch (InvalidOperationException) { }
            }
        };
        probe.ErrorDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data != null)
                lock (error) error.AppendLine(eventArgs.Data);
        };
        probe.BeginOutputReadLine();
        probe.BeginErrorReadLine();
        string ready = WaitLine(lines, line => line.StartsWith("READY ", StringComparison.Ordinal), 5000);
        if (ready == null)
        {
            Info($"probe did not arm: {(probe.HasExited ? $"exit={probe.ExitCode}" : "running")} stderr={error}");
            TryStop(probe);
            return false;
        }
        pump.OutputScale = 1f;
        string click = WaitLine(lines,
            line => line.StartsWith("CLICK ", StringComparison.Ordinal) ||
                line.StartsWith("TIMEOUT", StringComparison.Ordinal), 5000);
        bool exited = probe.WaitForExit(1500);
        bool ok = click != null && click.StartsWith("CLICK ", StringComparison.Ordinal) &&
            exited && probe.ExitCode == 0;
        if (!ok)
            Info($"probe result={click ?? "none"} exited={exited} stderr={error}");
        TryStop(probe);
        return ok;
    }

    private static string WaitLine(BlockingCollection<string> lines, Func<string, bool> match, int timeoutMs)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (true)
        {
            int remaining = timeoutMs - (int)clock.ElapsedMilliseconds;
            if (remaining <= 0)
                return null;
            if (!lines.TryTake(out string line, Math.Min(remaining, 50)))
                continue;
            if (match(line))
                return line;
        }
    }

    private static void TryStop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
            process.WaitForExit(1000);
        }
        catch (Exception)
        {
        }
    }

    private static List<short> ReadShared(SharedSoundReader reader, int durationMs)
    {
        var all = new List<short>();
        Stopwatch clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < durationMs)
        {
            short[] pcm = reader.ReadPcm16();
            if (pcm.Length > 0)
                all.AddRange(pcm);
            Thread.Sleep(10);
        }
        return all;
    }

    private static (double Peak, double LeftHz, double RightHz) AnalyzePcm(List<short> pcm)
    {
        if (pcm.Count < 960)
            return (0.0, 0.0, 0.0);
        double peak = 0.0;
        foreach (short sample in pcm)
            peak = Math.Max(peak, Math.Abs(sample / 32768.0));
        return (peak, ZeroCrossHz(pcm, 0), ZeroCrossHz(pcm, 1));
    }

    private static double ZeroCrossHz(List<short> pcm, int channel)
    {
        int frames = pcm.Count / 2;
        if (frames < 480)
            return 0.0;
        double first = -1.0;
        double last = -1.0;
        int crossings = 0;
        for (int frame = 1; frame < frames; frame++)
        {
            double previous = pcm[(frame - 1) * 2 + channel] / 32768.0;
            double current = pcm[frame * 2 + channel] / 32768.0;
            if (previous <= 0.0 && current > 0.0)
            {
                double crossing = frame - 1 + (-previous) / (current - previous);
                if (first < 0.0)
                    first = crossing;
                last = crossing;
                crossings++;
            }
        }
        if (crossings < 2 || last <= first)
            return 0.0;
        return (crossings - 1) * OutputRate / (last - first);
    }

    private static bool ReleaseAndMeasureRestore(Rig rig, Pump pump, Slot slot, int processId,
        out double restoreMs, out double peak)
    {
        restoreMs = 9999.0;
        peak = 0.0;
        pump.SetActive(slot, false);
        Thread.Sleep(50);
        using ManualResetEventSlim captureReady = new(false);
        long readyQpc = 0;
        var captureTask = System.Threading.Tasks.Task.Run(() => Capture.Run(_appExe, processId, 900, _tempDir,
            () =>
            {
                readyQpc = Stopwatch.GetTimestamp();
                captureReady.Set();
            }));
        if (!captureReady.Wait(4000))
        {
            Info("capture did not start before release");
            return false;
        }
        Thread.Sleep(100);
        long releaseQpc = Stopwatch.GetTimestamp();
        rig.Core.Release(slot.Cabinet);
        CaptureStats stats = captureTask.Result;
        peak = stats.Peak;
        double releaseOffsetMs = (releaseQpc - readyQpc) * 1000.0 / Stopwatch.Frequency;
        int onset = FindOnsetFrame(stats.Samples, 0.001);
        if (onset < 0)
            return false;
        double onsetMs = onset * 1000.0 / OutputRate;
        restoreMs = onsetMs - releaseOffsetMs;
        int earlyEnd = Math.Min(stats.Frames, Math.Max(0, (int)(releaseOffsetMs * OutputRate / 1000.0) - 100));
        double earlyPeak = 0.0;
        for (int frame = 0; frame < earlyEnd; frame++)
            earlyPeak = Math.Max(earlyPeak, Math.Max(
                Math.Abs(stats.Samples[frame * 2] / 32768.0),
                Math.Abs(stats.Samples[frame * 2 + 1] / 32768.0)));
        Check(earlyPeak < 0.001, $"original was silent before release (early peak={F(earlyPeak, 5)})");
        return true;
    }

    private static int FindOnsetFrame(short[] samples, double threshold)
    {
        for (int frame = 0; frame < samples.Length / 2; frame++)
        {
            double left = Math.Abs(samples[frame * 2] / 32768.0);
            double right = Math.Abs(samples[frame * 2 + 1] / 32768.0);
            if (Math.Max(left, right) >= threshold)
                return frame;
        }
        return -1;
    }

    private static void TestTwoGames()
    {
        using TestApp first = StartPlay();
        using TestApp second = StartPlay();
        using Rig rig = new();
        using Pump pump = new(rig);
        Slot firstSlot = pump.Add("cabA", first.Pid, 0, 2);
        Slot secondSlot = pump.Add("cabB", second.Pid, 1, 2);
        if (!AttachBeforeGo(rig, pump, first, firstSlot) ||
            !AttachBeforeGo(rig, pump, second, secondSlot))
            return;
        first.Send("go");
        second.Send("go");
        bool firstReady = first.WaitForPrefix("ready", 5000);
        bool secondReady = second.WaitForPrefix("ready", 5000);
        Check(firstReady && secondReady, "two-games: both test streams started");
        if (!firstReady || !secondReady)
            return;
        bool bothServed = WaitUntil(() =>
            rig.Core.IsRoomSilenced("cabA") && rig.Core.IsRoomSilenced("cabB") &&
            rig.Core.IsEnginePlaying("cabA") && rig.Core.IsEnginePlaying("cabB"), 8000);
        Check(bothServed, $"two-games: both cabinets are served in the room " +
            $"(A={rig.Core.IsRoomSilenced("cabA")}, B={rig.Core.IsRoomSilenced("cabB")})");
        if (!bothServed)
            return;
        CaptureStats firstSilent = Capture.Run(_appExe, first.Pid, 500, _tempDir);
        CaptureStats secondSilent = Capture.Run(_appExe, second.Pid, 500, _tempDir);
        Check(firstSilent.Peak < 0.001 && secondSilent.Peak < 0.001,
            $"two-games: both original loops are silent (A={F(firstSilent.Peak, 5)}, B={F(secondSilent.Peak, 5)})");

        bool firstRestored = ReleaseAndMeasureRestore(rig, pump, firstSlot, first.Pid,
            out double firstMs, out double firstPeak);
        Check(firstRestored && firstMs >= -25.0 && firstMs <= 500.0 && firstPeak > 0.005,
            $"two-games: releasing A restores A only (delay={F(firstMs, 1)} ms, peak={F(firstPeak, 4)})");
        Check(rig.Core.IsRoomSilenced("cabB") && rig.Core.IsEnginePlaying("cabB"),
            "two-games: B stays served after A is released");
        CaptureStats secondStillSilent = Capture.Run(_appExe, second.Pid, 500, _tempDir);
        Check(secondStillSilent.Peak < 0.001,
            $"two-games: B stays silent after A is released (peak={F(secondStillSilent.Peak, 5)})");
        pump.SetActive(secondSlot, false);
        Thread.Sleep(50);
        rig.Core.Release("cabB");
    }

    private static void TestGuessedFallback()
    {
        using TestApp app = StartPlay(waitGo: false);
        using Rig rig = new();
        bool ready = app.WaitForPrefix("ready", 5000);
        Check(ready, "guessed-fallback: pre-hook test stream started");
        if (!ready)
            return;
        Thread.Sleep(150);
        using Pump pump = new(rig);
        Slot slot = pump.Add(Cabinet, app.Pid, 0, 1, fallbackLevel: 0.5f);
        bool fellBack = WaitUntil(() =>
            rig.Core.IsFallback(Cabinet) &&
            rig.Core.FallbackReasonOf(Cabinet) == RoomGameSoundCore.ReasonRestart, 8000);
        Check(fellBack, $"guessed-fallback: guessed stream uses simple sound " +
            $"(fallback={rig.Core.IsFallback(Cabinet)}, reason=\"{rig.Core.FallbackReasonOf(Cabinet)}\")");
        Check(!rig.Core.IsRoomSilenced(Cabinet) && rig.Core.Notices.Any(notice =>
                notice.Cabinet == Cabinet && notice.Reason == RoomGameSoundCore.ReasonRestart),
            "guessed-fallback: original is not silenced and the notice is present");
        WaitUntil(() => Math.Abs(rig.Volume.CurrentFactorOf(Cabinet) - 0.5f) < 0.02f, 1000);
        Check(Math.Abs(rig.Volume.CurrentFactorOf(Cabinet) - 0.5f) < 0.02f,
            $"guessed-fallback: GameVolume serves the cabinet in Room mode " +
            $"(factor={F(rig.Volume.CurrentFactorOf(Cabinet), 3)})");
        CaptureStats loopback = Capture.Run(_appExe, app.Pid, 500, _tempDir);
        Check(loopback.Peak > 0.005,
            $"guessed-fallback: original remains audible (peak={F(loopback.Peak, 4)})");
        pump.SetActive(slot, false);
        Thread.Sleep(50);
        rig.Core.Release(Cabinet);
        Thread.Sleep(500);
        CaptureStats restored = Capture.Run(_appExe, app.Pid, 400, _tempDir);
        Check(restored.Peak > 0.018,
            $"guessed-fallback: cleanup restores the test app's own volume (peak={F(restored.Peak, 4)})");
    }

    private static void TestHookAndDeviceFallback()
    {
        using TestApp app = StartPlay(waitGo: false);
        bool ready = app.WaitForPrefix("ready", 5000);
        Check(ready, "hook-device-fallback: test stream started");
        if (!ready)
            return;
        string missingHook = Path.Combine(_tempDir, "missing_sound_hook.dll");
        using (Rig rig = new(missingHook))
        using (Pump pump = new(rig))
        {
            Slot slot = pump.Add("hook", app.Pid, 0, 1);
            bool hookFallback = WaitUntil(() =>
                rig.Core.IsFallback("hook") &&
                rig.Core.FallbackReasonOf("hook") == RoomGameSoundCore.ReasonHook, 3000);
            Check(hookFallback && !rig.Core.IsRoomSilenced("hook"),
                $"missing hook DLL falls back to simple sound (reason=\"{rig.Core.FallbackReasonOf("hook")}\")");
            CaptureStats loopback = Capture.Run(_appExe, app.Pid, 400, _tempDir);
            Check(loopback.Peak > 0.005, $"missing hook keeps original audible (peak={F(loopback.Peak, 4)})");
        }

        using (Rig rig = new())
        using (Pump pump = new(rig))
        {
            Slot slot = pump.Add("device", app.Pid, 0, 1);
            string previous = _deviceSelector;
            _deviceSelector = "__xrcade_no_such_playback_device__";
            try
            {
                bool deviceFallback = WaitUntil(() =>
                    rig.Core.IsFallback("device") &&
                    rig.Core.FallbackReasonOf("device") == RoomGameSoundCore.ReasonNoDevice, 6000);
                Check(deviceFallback && !rig.Core.IsRoomSilenced("device"),
                    $"missing playback device falls back to simple sound " +
                    $"(reason=\"{rig.Core.FallbackReasonOf("device")}\")");
            }
            finally
            {
                _deviceSelector = previous;
            }
            CaptureStats loopback = Capture.Run(_appExe, app.Pid, 400, _tempDir);
            Check(loopback.Peak > 0.005, $"missing device keeps original audible (peak={F(loopback.Peak, 4)})");
        }
    }

    private static int ChildHost(string appExe, string deviceIndex)
    {
        ProcessStartInfo info = new(appExe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string arg in new[]
                 {
                     "play", "--device", deviceIndex, "--mode", "shared", "--format", "pcm16",
                     "--channels", "2", "--rate", "48000", "--wait-go",
                 })
            info.ArgumentList.Add(arg);
        using Process child = Process.Start(info);
        if (child == null)
            return 2;
        object stdoutGate = new();
        child.OutputDataReceived += (_, eventArgs) =>
        {
            if (eventArgs.Data == null)
                return;
            lock (stdoutGate)
            {
                if (eventArgs.Data == "waiting")
                {
                    Console.WriteLine($"child {child.Id}");
                    Console.Out.Flush();
                }
            }
        };
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();
        string line;
        while ((line = Console.ReadLine()) != null)
        {
            if (line == "go")
                child.StandardInput.WriteLine("go");
            else if (line is "q" or "quit")
            {
                child.StandardInput.WriteLine("q");
                break;
            }
        }
        if (!child.WaitForExit(2000))
        {
            try { child.Kill(entireProcessTree: true); } catch (Exception) { }
        }
        return 0;
    }

    private static void TestChildProcess()
    {
        string hostExe = Environment.ProcessPath;
        ProcessStartInfo info = new(hostExe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = false,
            CreateNoWindow = true,
        };
        if (Path.GetFileNameWithoutExtension(hostExe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(Program).Assembly.Location);
        info.ArgumentList.Add("--child-host");
        info.ArgumentList.Add(_appExe);
        info.ArgumentList.Add(_device.Index.ToString(CultureInfo.InvariantCulture));
        using Process host = Process.Start(info);
        if (host == null)
        {
            Check(false, "child-process: could not start host");
            return;
        }
        string line = null;
        var readLine = System.Threading.Tasks.Task.Run(() => line = host.StandardOutput.ReadLine());
        bool gotLine = readLine.Wait(8000);
        int childPid = 0;
        if (gotLine && !string.IsNullOrEmpty(line) && line.StartsWith("child ", StringComparison.Ordinal))
            int.TryParse(line[6..], NumberStyles.Integer, CultureInfo.InvariantCulture, out childPid);
        Check(childPid > 0, $"child-process: host spawned child game (pid={childPid}, line=\"{line}\")");
        if (childPid <= 0)
        {
            TryStop(host);
            return;
        }
        try
        {
            using Rig rig = new();
            using Pump pump = new(rig);
            Slot slot = pump.Add(Cabinet, host.Id, 0, 1);
            bool block = WaitBlock(childPid, 8000);
            Check(block, "child-process: hook attached to the child that owns the stream");
            if (block)
            {
                host.StandardInput.WriteLine("go");
                host.StandardInput.Flush();
                bool served = WaitUntil(() =>
                    rig.Core.IsRoomSilenced(Cabinet) && rig.Core.IsEnginePlaying(Cabinet), 8000);
                Check(served, $"child-process: room serves the child stream " +
                    $"(silenced={rig.Core.IsRoomSilenced(Cabinet)}, reason=\"{rig.Core.FallbackReasonOf(Cabinet)}\")");
                if (served)
                {
                    CaptureStats loopback = Capture.Run(_appExe, childPid, 500, _tempDir);
                    Check(loopback.Peak < 0.001,
                        $"child-process: child process loopback is silent (peak={F(loopback.Peak, 5)})");
                }
                pump.SetActive(slot, false);
                Thread.Sleep(50);
                rig.Core.Release(Cabinet);
            }
        }
        finally
        {
            try
            {
                if (!host.HasExited)
                {
                    host.StandardInput.WriteLine("q");
                    host.StandardInput.Flush();
                    if (!host.WaitForExit(3000))
                        TryStop(host);
                }
            }
            catch (Exception)
            {
                TryStop(host);
            }
        }
    }

    /// <summary>A game that needs longer to start its sound than Room mode waits for it.</summary>
    private static void TestLateSound()
    {
        using TestApp app = StartPlay(waitGo: true);
        using Rig rig = new();
        using Pump pump = new(rig);
        Slot slot = pump.Add(Cabinet, app.Pid, 0, 1);
        if (!AttachBeforeGo(rig, pump, app, slot))
            return;
        bool fallback = WaitUntil(() =>
            rig.Core.FallbackReasonOf(Cabinet) == RoomGameSoundCore.ReasonNoStream, 14000);
        Check(fallback, "late-sound: simple sound while the game has no stream");
        string previous = _deviceSelector;
        app.Send("go");
        bool ready = app.WaitForPrefix("ready", 5000);
        bool served = WaitUntil(() => rig.Core.IsRoomSilenced(Cabinet) && !rig.Core.IsFallback(Cabinet), 5000);
        Check(ready && served && rig.Core.Notices.Count == 0,
            $"late-sound: Room mode takes over when the sound starts (reason=\"{rig.Core.FallbackReasonOf(Cabinet)}\")");
        _deviceSelector = "__xrcade_no_such_playback_device__";
        bool lost = WaitUntil(() => rig.Core.FallbackReasonOf(Cabinet) == RoomGameSoundCore.ReasonNoDevice, 6000);
        Check(lost && !rig.Core.IsRoomSilenced(Cabinet), "late-sound: a lost device gives the game its own sound back");
        _deviceSelector = previous;
        bool back = WaitUntil(() => rig.Core.IsRoomSilenced(Cabinet) && !rig.Core.IsFallback(Cabinet), 6000);
        Check(back, "late-sound: Room mode comes back with the device");
    }

    private static void TestNoStreamTimeout()
    {
        using TestApp app = new(_appExe, "idle", "idle", "--duration-ms", "20000");
        using Rig rig = new();
        using Pump pump = new(rig);
        Slot slot = pump.Add(Cabinet, app.Pid, 0, 1);
        bool fallback = WaitUntil(() =>
            rig.Core.IsFallback(Cabinet) &&
            rig.Core.FallbackReasonOf(Cabinet) == RoomGameSoundCore.ReasonNoStream, 14000);
        Check(fallback && !rig.Core.IsRoomSilenced(Cabinet),
            $"no running stream after 10 s falls back to simple sound " +
            $"(fallback={rig.Core.IsFallback(Cabinet)}, reason=\"{rig.Core.FallbackReasonOf(Cabinet)}\")");
    }
}
