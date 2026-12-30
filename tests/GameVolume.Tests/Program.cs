using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xrcade.Sound;

namespace GameVolumeTests;

internal static class Program
{
    private const float TonePeak = 0.02f;

    private sealed record Spec(string Cabinet, int ProcessId, float Factor);

    private sealed record JournalEntry(string EndpointId, string SessionId, string InstanceId, string ImagePath,
        float Own, float Applied, float Factor);

    private sealed record CaseResult(string Name, bool Passed, string Detail, double Seconds);

    private static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            switch (args[0])
            {
                case "--player": return PlayerMain(args);
                case "--host": return HostMain(args);
                case "--session": return SessionMain(args);
            }
        }
        return RunTests().GetAwaiter().GetResult();
    }

    // ---- child roles -------------------------------------------------------

    private static int PlayerMain(string[] args)
    {
        float frequency = 440f;
        bool silent = true, twoSessions = false, child = false;
        int delayMs = 0, lifeMs = 30000;
        foreach (string arg in args.Skip(1))
        {
            if (arg == "--tone") silent = false;
            else if (arg == "--silent") silent = true;
            else if (arg == "--two-sessions") twoSessions = true;
            else if (arg == "--child") child = true;
            else if (arg.StartsWith("--frequency=", StringComparison.Ordinal))
                float.TryParse(arg[12..], NumberStyles.Float, CultureInfo.InvariantCulture, out frequency);
            else if (arg.StartsWith("--delay-ms=", StringComparison.Ordinal))
                int.TryParse(arg[11..], NumberStyles.Integer, CultureInfo.InvariantCulture, out delayMs);
            else if (arg.StartsWith("--life-ms=", StringComparison.Ordinal))
                int.TryParse(arg[10..], NumberStyles.Integer, CultureInfo.InvariantCulture, out lifeMs);
        }
        Console.WriteLine($"PID={Environment.ProcessId}");
        Console.Out.Flush();
        try
        {
            AudioProbe.Initialize();
            if (child)
            {
                var info = new ProcessStartInfo(Environment.ProcessPath)
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                info.ArgumentList.Add("--player");
                info.ArgumentList.Add(silent ? "--silent" : "--tone");
                info.ArgumentList.Add($"--frequency={frequency.ToString(CultureInfo.InvariantCulture)}");
                info.ArgumentList.Add($"--life-ms={Math.Max(1000, lifeMs)}");
                using var spawned = Process.Start(info);
                if (spawned != null)
                {
                    spawned.OutputDataReceived += (_, _) => { };
                    spawned.ErrorDataReceived += (_, _) => { };
                    spawned.BeginOutputReadLine();
                    spawned.BeginErrorReadLine();
                    Console.WriteLine($"CHILD_PID={spawned.Id}");
                    Console.Out.Flush();
                }
            }
            if (delayMs > 0)
                Thread.Sleep(delayMs);
            var streams = new List<ToneStream> { new ToneStream(null, frequency, silent) };
            if (twoSessions)
                streams.Add(new ToneStream(Guid.NewGuid(), frequency * 1.5f, silent));
            foreach (var stream in streams)
                stream.Start();
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < lifeMs)
            {
                foreach (var stream in streams)
                    stream.Pump();
            }
            foreach (var stream in streams)
                stream.Dispose();
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 2;
        }
    }

    private static int HostMain(string[] args)
    {
        if (args.Length < 3)
            return 2;
        string journal = args[1];
        var specs = new List<Spec>();
        for (int i = 2; i < args.Length; i++)
        {
            string[] parts = args[i].Split(':');
            if (parts.Length != 3)
                continue;
            specs.Add(new Spec(parts[0], int.Parse(parts[1], CultureInfo.InvariantCulture),
                float.Parse(parts[2], CultureInfo.InvariantCulture)));
        }
        using var volume = new GameVolume(journal, message =>
        {
            Console.Error.WriteLine(message);
            Console.Error.Flush();
        });
        volume.SetMode(GameSoundMode.Simple);
        WaitUntil(() => volume.Mode == GameSoundMode.Simple, 3000, "host mode Simple");
        foreach (var spec in specs)
            volume.SetTarget(spec.Cabinet, spec.ProcessId, spec.Factor);
        Console.WriteLine("HOST_READY");
        Console.Out.Flush();
        Thread.Sleep(20000);
        return 0;
    }

    private static int SessionMain(string[] args)
    {
        if (args.Length < 3)
            return 2;
        AudioProbe.Initialize();
        string operation = args[1];
        int pid = int.Parse(args[2], CultureInfo.InvariantCulture);
        var sessions = AudioProbe.Sessions(pid);
        if (operation == "query")
        {
            Console.WriteLine($"SESSIONS={sessions.Count}");
            for (int i = 0; i < sessions.Count; i++)
            {
                Console.WriteLine($"SESSION {i} volume={sessions[i].Volume.ToString("R", CultureInfo.InvariantCulture)} " +
                    $"mute={(sessions[i].Muted ? 1 : 0)} session_id={sessions[i].SessionId}");
            }
            return 0;
        }
        if (operation == "volume")
        {
            float value = float.Parse(args[3], CultureInfo.InvariantCulture);
            foreach (var session in sessions)
                session.Volume = value;
            Console.WriteLine($"SET={sessions.Count}");
            return 0;
        }
        if (operation == "mute")
        {
            bool muted = args[3] == "1";
            foreach (var session in sessions)
                session.Muted = muted;
            Console.WriteLine($"SET={sessions.Count}");
            return 0;
        }
        return 2;
    }

    // ---- test runner -------------------------------------------------------

    private static async Task<int> RunTests()
    {
        AudioProbe.Initialize();
        if (!HasRenderDevice())
        {
            Console.WriteLine("SKIPPED: no active playback device");
            return 0;
        }
        string root = Path.Combine(Path.GetTempPath(), $"xrcade-gamevolume-tests-{Environment.ProcessId}");
        TryDelete(root);
        Directory.CreateDirectory(root);
        var cases = new (string Name, Func<string, Task> Run)[]
        {
            ("glide and write rate", GlideAndRate),
            ("user moves the slider", UserSlider),
            ("user mute stays", UserMute),
            ("two sessions", TwoSessions),
            ("session begins later", SessionBeginsLater),
            ("child process", ChildProcess),
            ("program ends and comes back", EndsAndComesBack),
            ("hard kill host and journal restore", HardKillAndJournal),
            ("broken journal", BrokenJournal),
            ("mode change restores", ModeChange),
            ("two programs with the same file name", SameFileName),
            ("guest level at volume 0.001", GuestCapture),
        };
        var results = new CaseResult[cases.Length];
        var clock = Stopwatch.StartNew();
        var tasks = new Task[cases.Length];
        for (int i = 0; i < cases.Length; i++)
        {
            int index = i;
            tasks[i] = Task.Run(async () =>
            {
                var own = Stopwatch.StartNew();
                string dir = Path.Combine(root, $"case-{index}");
                Directory.CreateDirectory(dir);
                try
                {
                    Task body = cases[index].Run(dir);
                    if (await Task.WhenAny(body, Task.Delay(55000)) != body)
                        throw new TimeoutException("case took longer than 55 s");
                    await body;
                    results[index] = new CaseResult(cases[index].Name, true, "", own.Elapsed.TotalSeconds);
                }
                catch (Exception e)
                {
                    results[index] = new CaseResult(cases[index].Name, false, e.Message, own.Elapsed.TotalSeconds);
                }
            });
        }
        await Task.WhenAll(tasks);
        int failed = 0;
        foreach (var result in results)
        {
            if (result == null)
                continue;
            if (result.Passed)
                Console.WriteLine($"ok   {result.Name} ({result.Seconds:0.0} s)");
            else
            {
                failed++;
                Console.WriteLine($"FAIL {result.Name} ({result.Seconds:0.0} s): {result.Detail}");
            }
        }
        TryDelete(root);
        Console.WriteLine(failed == 0 ? "PASS" : $"FAILED: {failed}");
        return failed == 0 ? 0 : 1;
    }

    private static bool HasRenderDevice()
    {
        try
        {
            IMMDeviceEnumerator enumerator = AudioProbe.Enumerator();
            int hr = enumerator.GetDefaultAudioEndpoint(0, 0, out _);
            return hr >= 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static async Task GlideAndRate(string dir)
    {
        using var env = new CaseEnv(dir);
        using var player = env.StartPlayer("--silent");
        AudioSession session = WaitOwnSession(player.Pid, 1.0f);
        var warnings = new ConcurrentQueue<string>();
        using var volume = new GameVolume(env.Journal("glide.json"), warnings.Enqueue);
        volume.SetMode(GameSoundMode.Simple);
        WaitUntil(() => volume.Mode == GameSoundMode.Simple, 2000, "Simple mode");
        volume.SetTarget("cab", player.Pid, 1.0f);
        Thread.Sleep(350);
        Check(volume.WriteCount == 0, $"factor 1 at own 1 wrote {volume.WriteCount} times");

        var samples = new List<(double Ms, float Value)>();
        var sampleGate = new object();
        using var ready = new ManualResetEventSlim(false);
        using var go = new ManualResetEventSlim(false);
        using var done = new ManualResetEventSlim(false);
        var clock = new Stopwatch();
        var sampler = new Thread(() =>
        {
            Native.CoInitializeEx(IntPtr.Zero, 0);
            try
            {
                ready.Set();
                go.Wait();
                while (!done.IsSet)
                {
                    float value = session.Volume;
                    double ms = clock.Elapsed.TotalMilliseconds;
                    lock (sampleGate)
                        samples.Add((ms, value));
                    Thread.Sleep(1);
                }
            }
            finally
            {
                Native.CoUninitialize();
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.Highest,
        };
        sampler.Start();
        Check(ready.Wait(500), "glide sampler started");
        clock.Start();
        go.Set();
        WaitUntil(() =>
        {
            lock (sampleGate)
                return samples.Count > 0;
        }, 1000, "glide sampler warmed up");
        double changedAt = clock.Elapsed.TotalMilliseconds;
        volume.SetTarget("cab", player.Pid, 0.2f);
        WaitUntil(() =>
        {
            lock (sampleGate)
                return samples.Any(s => s.Ms >= changedAt && Math.Abs(s.Value - 0.2f) <= 0.01f);
        }, 1000, "glide reached the target");
        WaitUntil(() => NearValue(session.Volume, 0.2f, 0.0005f), 500, "glide settled at 0.2");
        Thread.Sleep(20);
        done.Set();
        sampler.Join(1000);
        List<(double Ms, float Value)> captured;
        lock (sampleGate)
            captured = samples.Where(s => s.Ms >= changedAt).ToList();
        double reached = -1;
        int between = 0;
        foreach (var (ms, value) in captured)
        {
            if (reached < 0 && Math.Abs(value - 0.2f) <= 0.01f)
                reached = ms - changedAt;
            if (value > 0.2005f && value < 0.9995f)
                between++;
        }
        Check(between > 0, "the volume jumped straight to the target instead of gliding");
        Check(reached >= 0 && reached <= 80, $"glide reached 0.2 after {reached:0.0} ms");
        Note($"glide to 0.2 in {reached:0.0} ms, {between} intermediate sample(s)");

        long stableStart = volume.WriteCount;
        Thread.Sleep(400);
        Check(volume.WriteCount == stableStart, "wrote while nothing changed");

        long windowStart = volume.WriteCount;
        var rapid = Stopwatch.StartNew();
        bool high = false;
        var rateSamples = new List<(double Ms, long Count)>();
        while (rapid.ElapsedMilliseconds < 1250)
        {
            high = !high;
            volume.SetTarget("cab", player.Pid, high ? 0.9f : 0.1f);
            rateSamples.Add((rapid.Elapsed.TotalMilliseconds, volume.WriteCount));
            Thread.Sleep(6);
        }
        rateSamples.Add((rapid.Elapsed.TotalMilliseconds, volume.WriteCount));
        long writes = rateSamples[^1].Count - windowStart;
        long mostInSecond = 0;
        for (int i = 0; i < rateSamples.Count; i++)
        {
            for (int j = i; j < rateSamples.Count && rateSamples[j].Ms - rateSamples[i].Ms <= 1000.0; j++)
                mostInSecond = Math.Max(mostInSecond, rateSamples[j].Count - rateSamples[i].Count);
        }
        Check(mostInSecond <= 30, $"{mostInSecond} writes in one second (more than 30 a second)");
        volume.SetTarget("cab", player.Pid, 0.5f);
        WaitUntil(() => NearValue(session.Volume, 0.5f, 0.02f), 1500, "final 0.5 after rapid changes");
        Note($"{mostInSecond} writes in the busiest second ({writes} in {rapid.Elapsed.TotalSeconds:0.00} s)");
        volume.SetMode(GameSoundMode.Off);
        WaitMode(volume, GameSoundMode.Off);
        WaitUntil(() => NearValue(session.Volume, 1.0f, 0.005f), 2000, "restore after Off");
    }

    private static async Task UserSlider(string dir)
    {
        using var env = new CaseEnv(dir);
        using var player = env.StartPlayer("--silent");
        AudioSession session = WaitOwnSession(player.Pid, 1.0f);
        using var volume = new GameVolume(env.Journal("slider.json"));
        volume.SetMode(GameSoundMode.Simple);
        WaitMode(volume, GameSoundMode.Simple);
        volume.SetTarget("cab", player.Pid, 0.5f);
        WaitUntil(() => NearValue(session.Volume, 0.5f, 0.008f), 3000, "0.5 applied");
        WaitJournalCount(env.Journal("slider.json"), 1);
        Check(JournalEntries(env.Journal("slider.json")).Single().Own == 1.0f, "own before slider was not 1");

        session.Volume = 0.8f;
        WaitUntil(() => NearValue(session.Volume, 0.4f, 0.008f), 2500, "user own 0.8 times 0.5");
        WaitUntil(() => JournalEntries(env.Journal("slider.json")).SingleOrDefault() is { } entry
            && NearValue(entry.Own, 0.8f, 0.002f), 2000, "journal keeps the user's new own value 0.8");

        volume.SetTarget("cab", player.Pid, 1.0f);
        WaitUntil(() => NearValue(session.Volume, 0.8f, 0.008f), 2500, "new own value becomes 100 percent");
        volume.SetMode(GameSoundMode.Off);
        WaitMode(volume, GameSoundMode.Off);
        Check(NearValue(session.Volume, 0.8f, 0.008f), $"restore after Off gave {session.Volume:0.####} instead of 0.8");
        WaitJournalCount(env.Journal("slider.json"), 0);
        Note("user slider 0.8 became the new own value and survived Off");
    }

    private static async Task UserMute(string dir)
    {
        using var env = new CaseEnv(dir);
        using var player = env.StartPlayer("--silent");
        AudioSession session = WaitOwnSession(player.Pid, 0.8f);
        session.Muted = true;
        using var volume = new GameVolume(env.Journal("mute.json"));
        volume.SetMode(GameSoundMode.Simple);
        WaitMode(volume, GameSoundMode.Simple);
        volume.SetTarget("cab", player.Pid, 0.5f);
        WaitUntil(() => NearValue(session.Volume, 0.4f, 0.008f), 3000, "0.4 applied while muted");
        Check(session.Muted, "XRCade unmuted the user's session");

        session.Volume = 0.6f;
        WaitUntil(() => NearValue(session.Volume, 0.3f, 0.008f), 2500, "user moves slider while muted");
        Check(session.Muted, "mute switch changed while following the slider");

        session.Muted = false;
        Thread.Sleep(350);
        Check(!session.Muted && NearValue(session.Volume, 0.3f, 0.01f), "mute or volume changed without a user change");
        session.Muted = true;
        volume.SetMode(GameSoundMode.Off);
        WaitMode(volume, GameSoundMode.Off);
        Check(NearValue(session.Volume, 0.6f, 0.008f), $"restored volume {session.Volume:0.####} instead of 0.6");
        Check(session.Muted, "restore cleared the user's mute");
        session.Muted = false;
        Note("mute stayed on through attenuation, slider move, unmute and restore");
    }

    private static async Task TwoSessions(string dir)
    {
        using var env = new CaseEnv(dir);
        using var player = env.StartPlayer("--silent", "--two-sessions");
        var sessions = WaitSessionCount(player.Pid, 2, 6000);
        Check(sessions.Count == 2, $"expected two sessions, got {sessions.Count}");
        var ordered = sessions.OrderBy(s => s.SessionId, StringComparer.Ordinal).ToList();
        float[] own = { 0.9f, 0.6f };
        for (int i = 0; i < ordered.Count; i++)
        {
            ordered[i].Muted = false;
            ordered[i].Volume = own[i];
        }
        using var volume = new GameVolume(env.Journal("two.json"));
        volume.SetMode(GameSoundMode.Simple);
        WaitMode(volume, GameSoundMode.Simple);
        volume.SetTarget("cab", player.Pid, 0.5f);
        WaitUntil(() => NearValue(ordered[0].Volume, own[0] * 0.5f, 0.01f)
            && NearValue(ordered[1].Volume, own[1] * 0.5f, 0.01f), 3000, "both sessions at half");
        WaitJournalCount(env.Journal("two.json"), 2);
        volume.SetMode(GameSoundMode.Off);
        WaitMode(volume, GameSoundMode.Off);
        Check(NearValue(ordered[0].Volume, own[0], 0.008f) && NearValue(ordered[1].Volume, own[1], 0.008f),
            $"sessions restored to {ordered[0].Volume:0.###} and {ordered[1].Volume:0.###}");
        WaitJournalCount(env.Journal("two.json"), 0);
        Note("both sessions of one process followed own 0.9 and 0.6");
    }

    private static async Task SessionBeginsLater(string dir)
    {
        using var env = new CaseEnv(dir);
        using var player = env.StartPlayer("--silent", "--delay-ms=1400");
        Thread.Sleep(250);
        Check(AudioProbe.Sessions(player.Pid).Count == 0, "the delayed player already has a session");
        using var volume = new GameVolume(env.Journal("later.json"));
        volume.SetMode(GameSoundMode.Simple);
        WaitMode(volume, GameSoundMode.Simple);
        volume.SetTarget("cab", player.Pid, 0.4f);
        Thread.Sleep(300);
        Check(AudioProbe.Sessions(player.Pid).Count == 0, "the delayed player opened its session too early");
        WaitUntil(() =>
        {
            var found = AudioProbe.Sessions(player.Pid);
            return found.Count > 0 && NearValue(found[0].Volume, 0.4f, 0.01f);
        }, 6000, "session opened later gets 0.4");
        WaitJournalCount(env.Journal("later.json"), 1);
        var session = AudioProbe.Sessions(player.Pid)[0];
        volume.SetMode(GameSoundMode.Off);
        WaitMode(volume, GameSoundMode.Off);
        WaitUntil(() => NearValue(session.Volume, 1.0f, 0.008f), 2000, "later session restored");
        Note("a session that opened after the target was set was picked up");
    }

    private static async Task ChildProcess(string dir)
    {
        using var env = new CaseEnv(dir);
        using var parent = env.StartPlayer("--silent", "--child");
        Check(parent.WaitLine("CHILD_PID=", 5000, out string childLine), "parent did not report a child pid");
        int childPid = int.Parse(childLine["CHILD_PID=".Length..], CultureInfo.InvariantCulture);
        parent.ExtraPids.Add(childPid);
        AudioSession parentSession = WaitOwnSession(parent.Pid, 1.0f);
        AudioSession childSession = WaitOwnSession(childPid, 1.0f);
        using var volume = new GameVolume(env.Journal("child.json"));
        volume.SetMode(GameSoundMode.Simple);
        WaitMode(volume, GameSoundMode.Simple);
        volume.SetTarget("cab", parent.Pid, 0.6f);
        WaitUntil(() => NearValue(parentSession.Volume, 0.6f, 0.01f) && NearValue(childSession.Volume, 0.6f, 0.01f),
            3500, "parent and child sessions at 0.6");
        WaitJournalCount(env.Journal("child.json"), 2);
        volume.SetMode(GameSoundMode.Off);
        WaitMode(volume, GameSoundMode.Off);
        Check(NearValue(parentSession.Volume, 1.0f, 0.008f) && NearValue(childSession.Volume, 1.0f, 0.008f),
            $"parent {parentSession.Volume:0.###}, child {childSession.Volume:0.###} after Off");
        WaitJournalCount(env.Journal("child.json"), 0);
        Note("child process session followed the parent's target");
    }

    private static async Task EndsAndComesBack(string dir)
    {
        using var env = new CaseEnv(dir);
        string journal = env.Journal("reopen.json");
        var first = env.StartPlayer("--silent");
        AudioSession session = WaitOwnSession(first.Pid, 1.0f);
        using var volume = new GameVolume(journal);
        volume.SetMode(GameSoundMode.Simple);
        WaitMode(volume, GameSoundMode.Simple);
        volume.SetTarget("cab", first.Pid, 0.5f);
        WaitUntil(() => NearValue(session.Volume, 0.5f, 0.008f), 3000, "0.5 before closing");
        WaitJournalCount(journal, 1);
        first.Kill();
        WaitUntil(() => volume.CurrentFactorOf("cab") == 0f, 2500, "target ended after the program closed");
        WaitJournalCount(journal, 1);
        Check(JournalEntries(journal).Single().Own == 1.0f, "journal lost the own value when the program closed");

        using var second = env.StartPlayer("--silent");
        AudioSession next = WaitOwnSession(second.Pid, 0f, allowAlreadyRestored: true);
        Note($"returning program started at {next.Volume:0.###} before recovery");
        WaitUntil(() => NearValue(next.Volume, 1.0f, 0.008f), 4000, "returning program gets own 1.0 back");
        WaitJournalCount(journal, 0);

        volume.SetTarget("cab", second.Pid, 0.5f);
        WaitUntil(() => NearValue(next.Volume, 0.5f, 0.008f), 3000, "0.5 after restart");
        volume.Release("cab");
        WaitUntil(() => NearValue(next.Volume, 1.0f, 0.008f), 2500, "cabinet removed restores own");
        WaitJournalCount(journal, 0);
        Note("journal kept the own value across the closed program and restored it on return");
    }

    private static async Task HardKillAndJournal(string dir)
    {
        string journalA = Path.Combine(dir, "crash-alive.json");
        using (var envA = new CaseEnv(dir))
        {
            using var player = envA.StartPlayer("--silent", "--life-ms=20000");
            AudioSession session = WaitOwnSession(player.Pid, 1.0f);
            using var host = StartProcess(CopyApp(Path.Combine(dir, "host-a")), "--host", journalA,
                $"cab:{player.Pid}:0.3");
            WaitUntil(() => NearValue(session.Volume, 0.3f, 0.01f), 5000, "host applied 0.3");
            WaitJournalCount(journalA, 1);
            Check(JournalEntries(journalA).Single().Own == 1.0f, "journal own is not 1 before the first change");
            host.Process.Kill();
            host.Process.WaitForExit(2000);
            Check(host.Process.HasExited && NearValue(session.Volume, 0.3f, 0.01f), "host was not killed hard with 0.3 still set");
            using var recovered = new GameVolume(journalA, message => Note($"recovery warning: {message}"));
            WaitUntil(() => NearValue(session.Volume, 1.0f, 0.008f), 3000, "next start restored the live program");
            WaitJournalCount(journalA, 0);
        }

        string journalB = Path.Combine(dir, "crash-gone.json");
        using (var env = CreateEnv(Path.Combine(dir, "case-b")))
        {
            using var first = env.StartPlayer("--silent", "--life-ms=20000");
            AudioSession session = WaitOwnSession(first.Pid, 1.0f);
            using var host = StartProcess(CopyApp(Path.Combine(dir, "host-b")), "--host", journalB,
                $"cab:{first.Pid}:0.3");
            WaitUntil(() => NearValue(session.Volume, 0.3f, 0.01f), 5000, "second host applied 0.3");
            WaitJournalCount(journalB, 1);
            host.Process.Kill();
            host.Process.WaitForExit(2000);
            first.Kill();
            WaitUntil(() => first.Process.HasExited, 2000, "program gone after host kill");
            using var recovered = new GameVolume(journalB, message => Note($"recovery warning: {message}"));
            Thread.Sleep(400);
            Check(JournalCount(journalB) == 1, "journal dropped a record for a program that is gone");
            using var returned = env.StartPlayer("--silent");
            AudioSession again = WaitOwnSession(returned.Pid, 0.3f, allowAlreadyRestored: true);
            WaitUntil(() => NearValue(again.Volume, 1.0f, 0.008f), 4000, "returning program restored by journal");
            WaitJournalCount(journalB, 0);
        }
        Note("both crash cases restored by journal: program alive and program returning later");
    }

    private static async Task BrokenJournal(string dir)
    {
        using var env = new CaseEnv(dir);
        string journal = env.Journal("broken.json");
        string broken = "{ \"version\": 1, \"sessions\": [ { \"endpoint_id\": \"x\"";
        File.WriteAllText(journal, broken, new UTF8Encoding(false));
        using var player = env.StartPlayer("--silent");
        AudioSession session = WaitOwnSession(player.Pid, 1.0f);
        var warnings = new ConcurrentQueue<string>();
        using var volume = new GameVolume(journal, warnings.Enqueue);
        Check(volume.JournalBroken, "broken journal was not reported");
        Thread.Sleep(150);
        Check(warnings.Count == 1 && warnings.First().Contains("journal", StringComparison.OrdinalIgnoreCase),
            $"expected one journal warning, got {warnings.Count}");
        volume.SetMode(GameSoundMode.Simple);
        WaitMode(volume, GameSoundMode.Simple);
        volume.SetTarget("cab", player.Pid, 0.2f);
        Thread.Sleep(650);
        Check(session.Volume == 1.0f || NearValue(session.Volume, 1.0f, 0.0005f),
            $"broken journal changed the volume to {session.Volume:0.####}");
        Check(File.ReadAllText(journal) == broken, "broken journal was overwritten");
        Check(warnings.Count == 1, $"warned {warnings.Count} times for one broken journal");
        Task restore = volume.RestoreAllAsync();
        Check(await Task.WhenAny(restore, Task.Delay(1500)) == restore, "RestoreAllAsync did not finish for broken journal");
        Check(NearValue(session.Volume, 1.0f, 0.0005f), "broken journal restore changed the volume");
        volume.Dispose();
        Check(warnings.Count == 1, $"warned again after dispose: {warnings.Count}");

        string nullJournal = env.Journal("broken-null.json");
        File.WriteAllText(nullJournal, "{ \"version\": 1, \"sessions\": [ null ] }", new UTF8Encoding(false));
        var nullWarnings = new ConcurrentQueue<string>();
        using var nullVolume = new GameVolume(nullJournal, nullWarnings.Enqueue);
        Check(nullVolume.JournalBroken, "journal with a null record was not reported");
        Check(nullWarnings.Count == 1, $"expected one warning for a null record, got {nullWarnings.Count}");
        nullVolume.SetMode(GameSoundMode.Simple);
        WaitMode(nullVolume, GameSoundMode.Simple);
        nullVolume.SetTarget("cab", player.Pid, 0.2f);
        Thread.Sleep(400);
        Check(NearValue(session.Volume, 1.0f, 0.0005f),
            $"journal with a null record changed the volume to {session.Volume:0.####}");
        Note("one warning, no volume change, journal untouched");
    }

    private static async Task ModeChange(string dir)
    {
        using var env = new CaseEnv(dir);
        string journal = env.Journal("mode.json");
        using var player = env.StartPlayer("--silent");
        AudioSession session = WaitOwnSession(player.Pid, 0.7f);
        using var volume = new GameVolume(journal);
        volume.SetMode(GameSoundMode.Simple);
        WaitMode(volume, GameSoundMode.Simple);
        volume.SetTarget("cab", player.Pid, 0.5f);
        WaitUntil(() => NearValue(session.Volume, 0.35f, 0.008f), 3000, "own 0.7 times 0.5");
        WaitJournalCount(journal, 1);

        volume.SetMode(GameSoundMode.Off);
        WaitMode(volume, GameSoundMode.Off);
        Check(NearValue(session.Volume, 0.7f, 0.008f), $"Off left {session.Volume:0.####} instead of own 0.7");
        Check(JournalCount(journal) == 0, "Off left journal records behind");
        volume.SetTarget("cab", player.Pid, 0.1f);
        Thread.Sleep(300);
        Check(NearValue(session.Volume, 0.7f, 0.008f), "SetTarget wrote while mode was Off");

        volume.SetMode(GameSoundMode.Simple);
        WaitMode(volume, GameSoundMode.Simple);
        volume.SetTarget("cab", player.Pid, 0.2f);
        WaitUntil(() => NearValue(session.Volume, 0.14f, 0.008f), 3000, "own 0.7 times 0.2");
        Task release = volume.RestoreAllAsync();
        Check(await Task.WhenAny(release, Task.Delay(2000)) == release, "RestoreAllAsync did not finish");
        Check(NearValue(session.Volume, 0.7f, 0.008f), $"RestoreAllAsync gave {session.Volume:0.####} instead of 0.7");
        Check(JournalCount(journal) == 0, "RestoreAllAsync left journal records behind");

        volume.SetTarget("cab", player.Pid, 0.2f);
        WaitUntil(() => NearValue(session.Volume, 0.14f, 0.008f), 3000, "0.14 again");
        volume.SetMode(GameSoundMode.Room);
        WaitMode(volume, GameSoundMode.Room);
        Check(NearValue(session.Volume, 0.7f, 0.008f), $"Simple to Room left {session.Volume:0.####} instead of 0.7");
        Check(JournalCount(journal) == 0, "Room left journal records behind");
        volume.SetTarget("cab", player.Pid, 0.1f);
        WaitUntil(() => NearValue(session.Volume, 0.07f, 0.008f), 3000, "Room fallback target 0.07");
        WaitJournalCount(journal, 1);
        volume.SetRoomServed("cab", true);
        WaitUntil(() => NearValue(session.Volume, 0.7f, 0.008f), 3000, "Room served cabinet restored");
        WaitJournalCount(journal, 0);
        Check(JournalCount(journal) == 0, "Room served cabinet left journal records behind");
        long writesServed = volume.WriteCount;
        volume.SetTarget("cab", player.Pid, 0.2f);
        Thread.Sleep(700);
        Check(NearValue(session.Volume, 0.7f, 0.008f) && volume.WriteCount == writesServed,
            "SetTarget wrote while Room served the cabinet");
        volume.SetRoomServed("cab", false);
        volume.SetTarget("cab", player.Pid, 0.2f);
        WaitUntil(() => NearValue(session.Volume, 0.14f, 0.008f), 3000, "Room fallback target after unserving");
        volume.SetMode(GameSoundMode.Off);
        WaitMode(volume, GameSoundMode.Off);
        Note("Off, Room and RestoreAllAsync gave every volume back before finishing");
    }

    private static async Task SameFileName(string dir)
    {
        string exeA = CopyApp(Path.Combine(dir, "program-a"));
        string exeB = CopyApp(Path.Combine(dir, "program-b"));
        Check(Path.GetFileName(exeA) == Path.GetFileName(exeB), "test copies do not share a file name");
        string journal = Path.Combine(dir, "same.json");
        using var a = Launch(exeA, "--player", "--silent", "--life-ms=20000");
        using var b = Launch(exeB, "--player", "--silent", "--life-ms=20000");
        AudioSession sessionA = WaitOwnSession(a.Pid, 0.9f);
        AudioSession sessionB = WaitOwnSession(b.Pid, 0.7f);
        using (var host = StartProcess(CopyApp(Path.Combine(dir, "host")), "--host", journal,
            $"cabA:{a.Pid}:0.5", $"cabB:{b.Pid}:0.3"))
        {
            WaitUntil(() => NearValue(sessionA.Volume, 0.45f, 0.01f) && NearValue(sessionB.Volume, 0.21f, 0.01f),
                5000, "both same-name programs attenuated independently");
            WaitJournalCount(journal, 2);
            var entries = JournalEntries(journal);
            Check(entries.Any(e => NearValue(e.Own, 0.9f, 0.002f)) && entries.Any(e => NearValue(e.Own, 0.7f, 0.002f)),
                "journal did not keep both own values");
            Check(entries.Select(e => e.SessionId).Distinct().Count() == 2, "journal records share a session id");
            host.Process.Kill();
            host.Process.WaitForExit(2000);
        }
        a.Kill();
        b.Kill();
        WaitUntil(() => a.Process.HasExited && b.Process.HasExited, 2000, "players killed");
        using (var recovered = new GameVolume(journal, message => Note($"same-name recovery: {message}")))
        {
            Thread.Sleep(300);
            Check(JournalCount(journal) == 2, "journal lost a same-name record while both programs were gone");
            using var a2 = Launch(exeA, "--player", "--silent", "--life-ms=20000");
            using var b2 = Launch(exeB, "--player", "--silent", "--life-ms=20000");
            AudioSession againA = WaitOwnSession(a2.Pid, 0.45f, allowAlreadyRestored: true);
            AudioSession againB = WaitOwnSession(b2.Pid, 0.21f, allowAlreadyRestored: true);
            WaitUntil(() => NearValue(againA.Volume, 0.9f, 0.008f) && NearValue(againB.Volume, 0.7f, 0.008f),
                4000, "each same-name program got its own value back");
            WaitJournalCount(journal, 0);
        }
        Note("two programs with the same exe file name kept separate volumes and journal entries");
    }

    private static async Task GuestCapture(string dir)
    {
        float raw = TonePeak * 0.001f;
        float[] floats = { raw, -raw, raw * 0.5f, -raw * 0.5f, 0f, 0f };
        byte[] bytes = MemoryMarshal.AsBytes(floats.AsSpan()).ToArray();
        short[] pcm = GameSoundCapture.ToPcm16(bytes, 0.001f);
        Check(pcm.Length == 6, $"expected 6 samples, got {pcm.Length}");
        int expectedPeak = (int)MathF.Round(TonePeak * 32767f);
        Check(Math.Abs(pcm[0] - expectedPeak) <= 1 && Math.Abs(pcm[1] + expectedPeak) <= 1,
            $"0.001 volume restored peak {pcm[0]} / {pcm[1]}, expected {expectedPeak}");
        Check(Math.Abs(pcm[2] - expectedPeak / 2) <= 1, $"half amplitude sample {pcm[2]}");
        short[] clamped = GameSoundCapture.ToPcm16(floats, 0f);
        Check(Math.Abs(clamped[0] - expectedPeak) <= 1, "volume floor did not clamp to 0.001");
        short[] plain = GameSoundCapture.ToPcm16(floats, float.NaN);
        Check(Math.Abs(plain[0]) <= 1, "NaN volume did not fall back to dividing by 1");
        short[] silent = GameSoundCapture.ToPcm16(new float[8], 0.001f);
        Check(silent.All(s => s == 0), "silence did not stay silent");

        using var env = new CaseEnv(dir);
        using var player = env.StartPlayer("--silent");
        AudioSession session = WaitOwnSession(player.Pid, 0.4f);
        using var volume = new GameVolume(env.Journal("guest.json"));
        volume.SetMode(GameSoundMode.Simple);
        WaitMode(volume, GameSoundMode.Simple);
        volume.SetGuestListening("cab", true);
        volume.SetTarget("cab", player.Pid, 0f);
        WaitUntil(() => NearValue(session.Volume, 0.001f, 0.0003f), 3000, "listening floor 0.001 at factor 0");
        Check(NearValue(volume.AppliedVolumeOf(player.Pid), 0.001f, 0.0003f),
            $"AppliedVolumeOf returned {volume.AppliedVolumeOf(player.Pid):0.######}");
        Check(!session.Muted, "listening floor used mute instead of volume");
        volume.SetGuestListening(player.Pid, false);
        WaitUntil(() => NearValue(session.Volume, 0f, 0.0003f), 2500, "floor released when nobody listens");
        volume.SetGuestListening(player.Pid, true);
        WaitUntil(() => NearValue(session.Volume, 0.001f, 0.0003f), 2500, "floor from process id");
        volume.SetGuestListening("cab", false);
        WaitUntil(() => NearValue(session.Volume, 0f, 0.0003f), 2500, "floor cleared by cabinet");
        volume.SetMode(GameSoundMode.Off);
        WaitMode(volume, GameSoundMode.Off);
        WaitUntil(() => NearValue(session.Volume, 0.4f, 0.008f), 2000, "own 0.4 restored from floor");
        Note("float capture at 0.001 restores a 0.02 peak; session floor held at 0.001 while listening");
    }

    // ---- helpers -----------------------------------------------------------

    private static CaseEnv CreateEnv(string dir)
    {
        Directory.CreateDirectory(dir);
        return new CaseEnv(dir);
    }

    private static string CopyApp(string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        string source = AppContext.BaseDirectory;
        foreach (string folder in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, folder);
            Directory.CreateDirectory(Path.Combine(targetDir, relative));
        }
        foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            if (file.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase))
                continue;
            string relative = Path.GetRelativePath(source, file);
            File.Copy(file, Path.Combine(targetDir, relative), true);
        }
        string exe = Path.Combine(targetDir, "GameVolume.Tests.exe");
        if (!File.Exists(exe))
            throw new FileNotFoundException("The test apphost was not built", exe);
        return exe;
    }

    private static StartedProcess Launch(string exe, params string[] args)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string arg in args)
            info.ArgumentList.Add(arg);
        var process = new Process { StartInfo = info };
        var lines = new List<string>();
        var errors = new List<string>();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null)
                lock (lines)
                    lines.Add(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
                lock (errors)
                    errors.Add(e.Data);
        };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return new StartedProcess(exe, process, lines, errors);
    }

    private static StartedProcess StartProcess(string exe, params string[] args) => Launch(exe, args);

    private static AudioSession WaitOwnSession(int processId, float ownVolume, bool allowAlreadyRestored = false)
    {
        var sessions = AudioProbe.WaitSessions(processId, 1, 6000);
        var session = sessions[0];
        session.Muted = false;
        if (!allowAlreadyRestored)
            session.Volume = ownVolume;
        return session;
    }

    private static List<AudioSession> WaitSessionCount(int processId, int count, int timeoutMs)
    {
        return AudioProbe.WaitSessions(processId, count, timeoutMs);
    }

    private static void WaitMode(GameVolume volume, GameSoundMode mode)
    {
        WaitUntil(() => volume.Mode == mode, 3000, $"mode {mode}");
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs, string what)
    {
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            if (condition())
                return;
            Thread.Sleep(6);
        }
        throw new TimeoutException($"timed out after {timeoutMs} ms: {what}");
    }

    private static bool NearValue(float actual, float expected, float tolerance)
    {
        return !float.IsNaN(actual) && !float.IsInfinity(actual) && Math.Abs(actual - expected) <= tolerance;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }

    private static void Note(string message)
    {
        lock (typeof(Program))
            Console.WriteLine("     " + message);
    }

    private static int JournalCount(string path)
    {
        try
        {
            var entries = JournalEntries(path);
            return entries.Count;
        }
        catch (Exception)
        {
            return -1;
        }
    }

    private static void WaitJournalCount(string path, int count)
    {
        WaitUntil(() => JournalCount(path) == count, 2500, $"journal {Path.GetFileName(path)} has {count} session(s)");
    }

    private static List<JournalEntry> JournalEntries(string path)
    {
        var entries = new List<JournalEntry>();
        if (!File.Exists(path))
            return entries;
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        if (!document.RootElement.TryGetProperty("sessions", out JsonElement array) || array.ValueKind != JsonValueKind.Array)
            throw new JsonException("no sessions array");
        foreach (JsonElement item in array.EnumerateArray())
        {
            entries.Add(new JournalEntry(
                item.GetProperty("endpoint_id").GetString() ?? "",
                item.GetProperty("session_id").GetString() ?? "",
                item.GetProperty("instance_id").GetString() ?? "",
                item.GetProperty("image_path").GetString() ?? "",
                item.GetProperty("own").GetSingle(),
                item.GetProperty("applied").GetSingle(),
                item.GetProperty("factor").GetSingle()));
        }
        return entries;
    }

    private static void TryDelete(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(folder, true);
                return;
            }
            catch (Exception)
            {
                Thread.Sleep(100);
            }
        }
    }

    private sealed class CaseEnv : IDisposable
    {
        private readonly string _dir;
        private readonly string _exe;

        public CaseEnv(string dir)
        {
            _dir = dir;
            _exe = CopyApp(Path.Combine(dir, "app"));
        }

        public string Journal(string name) => Path.Combine(_dir, name);

        public StartedProcess StartPlayer(params string[] args)
        {
            var all = new List<string> { "--player" };
            all.AddRange(args);
            return Launch(_exe, all.ToArray());
        }

        public void Dispose()
        {
        }
    }

    private sealed class StartedProcess : IDisposable
    {
        private readonly List<string> _lines;
        private readonly List<string> _errors;

        public StartedProcess(string exe, Process process, List<string> lines, List<string> errors)
        {
            Exe = exe;
            Process = process;
            Pid = process.Id;
            _lines = lines;
            _errors = errors;
        }

        public string Exe { get; }
        public Process Process { get; }
        public int Pid { get; }
        public List<int> ExtraPids { get; } = new();

        public bool WaitLine(string prefix, int timeoutMs, out string line)
        {
            var clock = Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < timeoutMs)
            {
                lock (_lines)
                {
                    foreach (string text in _lines)
                    {
                        if (text.StartsWith(prefix, StringComparison.Ordinal))
                        {
                            line = text;
                            return true;
                        }
                    }
                }
                if (Process.HasExited)
                    break;
                Thread.Sleep(10);
            }
            lock (_errors)
                line = _errors.LastOrDefault() ?? "";
            return false;
        }

        public void Kill()
        {
            try
            {
                if (!Process.HasExited)
                    Process.Kill();
            }
            catch (Exception) { }
        }

        public void Dispose()
        {
            foreach (int extra in ExtraPids)
            {
                try
                {
                    using var process = Process.GetProcessById(extra);
                    if (!process.HasExited)
                        process.Kill();
                }
                catch (Exception) { }
            }
            try
            {
                if (!Process.HasExited)
                    Process.Kill(true);
            }
            catch (Exception) { }
            try { Process.WaitForExit(1000); } catch (Exception) { }
            Process.Dispose();
        }
    }
}
