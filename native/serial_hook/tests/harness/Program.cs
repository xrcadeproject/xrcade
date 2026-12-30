// End-to-end test of the serial hook: XRCade side (HookedSerialChannel + SerialHookService) against
// serial_test_app.exe, which plays the game. See SerialHookHarness.csproj.
//
// The groups below run at the same time, on a small machine fewer at once so that their timing stays true.
// Each uses its own ports or its own copy of the test app.
// Every output line starts with the name of its group.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xrcade.Cabinets;
using Xrcade.Serial;

static class Program
{
    const string Game = "serial_test_app.exe";
    static int _failures, _passes;
    static string _app;
    static readonly AsyncLocal<string> Group = new();
    static readonly List<string> Infos = new(), Warnings = new();

    static int Main(string[] args)
    {
        string dll = null, only = null;
        for (int i = 0; i + 1 < args.Length; i += 2)
        {
            if (args[i] == "--client") return NetClient(args[i + 1]); // this program as the "game"
            if (args[i] == "--app") _app = Path.GetFullPath(args[i + 1]);
            if (args[i] == "--dll") dll = Path.GetFullPath(args[i + 1]);
            if (args[i] == "--only") only = args[i + 1];
        }
        if (_app == null || dll == null || !File.Exists(_app) || !File.Exists(dll))
        {
            Console.Error.WriteLine("usage: harness --app serial_test_app.exe --dll xrcade_serial_hook.dll (both must exist) [--only group]");
            return 100;
        }
        SerialLog.InfoSink = line => { lock (Infos) Infos.Add(line); Console.WriteLine("xrcade| " + line); };
        SerialLog.WarningSink = line => { lock (Infos) Warnings.Add(line); Console.WriteLine("xrcade| WARNING " + line); };
        SerialHookService.DllPath = dll;

        var total = Stopwatch.StartNew();
        var groups = new List<(string Name, Action Run)>
        {
            ("basics", ChannelBasics),
            ("suite-3", () => Suite("COM3")),
            ("suite-21", () => Suite("COM21")),
            ("suite-200", () => Suite("COM200")),
            // The whole suite again with a paced line: apart from timing nothing may change.
            ("suite-paced", () => Suite("COM31", 1_000_000)),
            ("unclaimed", Unclaimed),
            ("reconnect", Reconnect),
            ("late", Late),
            ("names", ProcessNameChanges),
            ("games", SeveralGames),
            ("numbers", NumberFormat),
            ("many", ManyPorts),
            ("extended", () => Simple("extended COM11", "COM11")),
            ("enumerate", () => Simple("enumerate COM12 COM113", "COM12", "COM113")),
            ("unpaced", () => Simple("unpaced COM29", "COM29")),
            ("pace-9600", () => Pace("COM30", 9600, 20, 1900)),
            ("pace-19200-8e2", () => Pace("COM32", 19200, 24, 3200)),
            ("pace-115200", () => Pace("COM34", 115200, 20, 23000)),
            ("pace-2M", () => Pace("COM35", 2_000_000, 20, 300_000)),
            ("live", () => Simple("live COM33", "COM33")),
            ("tail", PacedTail),
            ("real", RealPort),
            ("comport", ComPort),
            ("redirect-before", () => RedirectGroup("before")),
            ("redirect-after", () => RedirectGroup("after")),
            ("settings-copy", SettingsCopy),
            ("settings-text", SettingsText),
            ("settings-noclaim", SettingsNoClaim),
            ("settings-redirect", SettingsRedirect),
            ("settings-malformed", SettingsMalformed),
            ("settings-memory", SettingsMemory),
            ("pause", PauseSimulation),
            ("pause-timeout", PauseTimeout),
        };
        using var slots = new SemaphoreSlim(Environment.ProcessorCount >= 16 ? groups.Count : Math.Max(1, Environment.ProcessorCount / 2));
        var tasks = groups.Where(g => only == null || g.Name.StartsWith(only)).Select(g => Task.Factory.StartNew(() =>
        {
            Group.Value = g.Name;
            slots.Wait();
            try { g.Run(); }
            catch (Exception e) { Check(false, "group_runs", e.ToString()); }
            finally { slots.Release(); }
        }, TaskCreationOptions.LongRunning)).ToArray();
        Task.WaitAll(tasks);

        Console.WriteLine();
        Console.WriteLine($"{_passes} passed, {_failures} failed, {tasks.Length} groups in {total.Elapsed.TotalSeconds:0} s");
        Console.WriteLine(_failures == 0 ? "ALL PASSED" : "FAILED");
        Console.WriteLine($"Hook log: {Path.Combine(Path.GetTempPath(), "xrcade_serial_hook.log")}");
        return _failures;
    }

    static void Check(bool ok, string name, string detail = "")
    {
        Interlocked.Increment(ref ok ? ref _passes : ref _failures);
        Console.WriteLine($"{Group.Value}| {(ok ? "PASS" : "FAIL")} {name} {detail}");
    }

    static void Note(string text) => Console.WriteLine($"{Group.Value}| {text}");

    static bool WaitFor(Func<bool> condition, int timeoutMs)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            Thread.Sleep(2);
        }
        return condition();
    }

    // ISerialChannel behaviour while no game is connected.
    static void ChannelBasics()
    {
        using var ch = new HookedSerialChannel(Game, "COM7");
        ch.Open();
        ch.ReadTimeout = 100;
        var sw = Stopwatch.StartNew();
        int n = ch.Read(new byte[8], 0, 8);
        long ms = sw.ElapsedMilliseconds;
        Check(n == 0 && ms >= 90 && ms < 400, "read_times_out_when_disconnected", $"n={n} in {ms} ms");
        sw.Restart();
        int b = ch.ReadByte();
        Check(b == -1, "readbyte_times_out", $"{sw.ElapsedMilliseconds} ms");
        ch.Write(new byte[] { 1, 2, 3 }, 0, 3);
        Check(!ch.IsOpen && ch.BytesToRead == 0, "write_dropped_when_disconnected");
        using var bad = new HookedSerialChannel(Game, "LPT1");
        bad.Open(); // must only warn
        Check(!bad.IsOpen, "bad_endpoint_does_not_throw");
        // A reader that waits forever must end when the channel closes.
        var waiting = new HookedSerialChannel(Game, "COM8") { ReadTimeout = -1 };
        waiting.Open();
        var read = Task.Factory.StartNew(waiting.ReadByte, TaskCreationOptions.LongRunning);
        Thread.Sleep(100);
        waiting.Dispose();
        Check(read.Wait(2000) && read.Result == -1, "close_wakes_blocked_reader");
        Check(SerialHookNames.NormalizePort("COM255") == "COM255" && SerialHookNames.NormalizePort("COM256") == null &&
              SerialHookNames.NormalizePort("COM0") == null && SerialHookNames.NormalizePort(@"\\.\com1") == "COM1", "port_names");
    }

    static void Suite(string port, int baud = 0)
    {
        using var r = new Responder(port, baud: baud);
        int code = RunApp("suite " + port, 60000);
        Check(code == 0, "suite_app_exit_code", $"exit={code}");
        Check(r.Connections >= 1 && r.Requests > 0, $"suite_{port}_connections", $"connections={r.Connections}, requests={r.Requests}");
    }

    static void Simple(string args, params string[] ports)
    {
        var responders = ports.Select(p => new Responder(p)).ToList();
        int code = RunApp(args, 60000);
        Check(code == 0, "app_exit_code", $"exit={code}");
        foreach (var r in responders) r.Dispose();
    }

    static void Pace(string port, int baud, int bitsX2, int bytes)
    {
        using var r = new Responder(port, baud: baud);
        int code = RunApp($"pace {port} {baud} {bitsX2} {bytes}", 60000);
        Check(code == 0, "app_exit_code", $"exit={code}");
    }

    static void PacedTail()
    {
        using var r = new Responder("COM36", baud: 1200);
        int code = RunApp("tail COM36", 30000);
        Check(code == 0, "app_exit_code", $"exit={code}");
        Check(r.LastSink != null && r.LastSink.EndsWith(" 1"), "bytes_before_close_arrive", r.LastSink);
    }

    static void Unclaimed()
    {
        using var claimed = new Responder("COM6"); // something is claimed, but not COM250
        int code = RunApp("unclaimed COM250", 30000);
        Check(code == 0, "unclaimed_app_exit_code", $"exit={code}");
    }

    static void Reconnect()
    {
        var r = new Responder("COM4");
        var app = StartApp("reconnect COM4");
        // Let a few pings through, then close the channel for 1.5 s and open a fresh one.
        var sw = Stopwatch.StartNew();
        while (r.Requests < 3 && sw.ElapsedMilliseconds < 20000) Thread.Sleep(10);
        r.Channel.SessionNote = "was here";
        r.Dispose();
        Note($"closed COM4 after {r.Requests} pings");
        Thread.Sleep(1500);
        var r2 = new Responder("COM4");
        Note("reopened COM4");
        while (!r2.Channel.IsOpen && sw.ElapsedMilliseconds < 30000) Thread.Sleep(5);
        Check(r2.Channel.SessionNote == "was here", "note_kept_for_the_same_game");
        int code = WaitApp(app, 30000);
        Check(code == 0, "reconnect_app_exit_code", $"exit={code}");
        Check(r2.Connections == 1 && r2.Requests >= 3, "reconnect_served_after_reopen", $"connections={r2.Connections}, requests={r2.Requests}");
        app = StartApp("reconnect COM4");
        while (r2.Connections < 2 && sw.ElapsedMilliseconds < 60000) Thread.Sleep(5);
        Check(r2.Channel.SessionNote == null, "note_gone_for_a_new_game");
        try { app.Kill(); } catch (Exception) { }
        r2.Dispose();
    }

    // XRCade starts after the game opened its port. Own copy: no other group may bring the hook early.
    static void Late()
    {
        string late = CopyApp("late_test.exe");
        var app = StartApp("late COM5", late);
        Thread.Sleep(700);
        using var r = new Responder("COM5", "late_test.exe");
        int code = WaitApp(app, 30000);
        Check(code == 0, "late_app_exit_code", $"exit={code}");
    }

    // The game process of an open channel is a user setting: empty, changed and restored at runtime.
    static void ProcessNameChanges()
    {
        string a = CopyApp("name_test_a.exe"), b = CopyApp("name_test_b.exe");
        static int Count(List<string> log, string text)
        {
            lock (Infos) return log.Count(l => l.Contains(":COM9:") && l.Contains(text));
        }
        using var r = new Responder("COM9", "");
        for (int i = 0; i < 5; i++) r.Channel.SetTarget(i % 2 == 0 ? "" : "  ", "COM9");
        Thread.Sleep(200);
        Check(!r.Channel.IsOpen && Count(Warnings, "") == 0 && Count(Infos, "no game process") == 1, "empty_process_idles_and_logs_once");
        r.Channel.SetTarget("name_test_a", "COM9");
        int n0 = Count(Infos, "");
        r.Channel.SetTarget("NAME_TEST_A.EXE", "com9");
        Check(Count(Infos, "") == n0, "same_process_is_no_change", r.Channel.Name);
        Check(WaitApp(StartApp("ping COM9", a), 20000) == 0, "first_process_served");
        r.Channel.SetTarget("name_test_b.exe", "COM9");
        Check(WaitApp(StartApp("ping COM9", b), 20000) == 0, "second_process_served_after_change");
        Check(r.Requests == 2, "same_channel_answered_both", $"requests={r.Requests}");
        // Taking the name away from a running game makes its port idle; giving it back reconnects.
        var app = StartApp("reconnect COM9", b);
        while (r.Requests < 5 && !app.HasExited) Thread.Sleep(10);
        r.Channel.SetTarget("", "COM9");
        Check(!r.Channel.IsOpen, "cleared_process_disconnects");
        Thread.Sleep(1200);
        r.Channel.SetTarget("name_test_b.exe", "COM9");
        Check(WaitApp(app, 30000) == 0, "restored_process_reconnects");
        r.Channel.SetTarget("name_test_b.exe", "COM10");
        Check(WaitApp(StartApp("ping COM10", b), 20000) == 0, "changed_port_served");
    }

    // Only the game that asks for it sees English numbers.
    static void NumberFormat()
    {
        string english = CopyApp("numbers_en.exe"), own = CopyApp("numbers_own.exe");
        using var format = new GameNumberFormat("numbers_en");
        using var a = new Responder("COM3", "numbers_en.exe");
        using var b = new Responder("COM3", "numbers_own.exe");
        Check(WaitApp(StartApp("numbers en-US", english), 20000) == 0, "english_numbers_for_the_game");
        GetUserDefaultLocaleName(_region, _region.Capacity);
        Check(WaitApp(StartApp("numbers " + _region, own), 20000) == 0, "own_region_without_it", _region.ToString());
    }

    static readonly StringBuilder _region = new(85);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetUserDefaultLocaleName(StringBuilder name, int size);

    // Different games may use the same port numbers at the same time.
    static void SeveralGames()
    {
        var games = new[] { "game_one.exe", "game_two.exe", "game_three.exe" };
        var responders = games.Select(g => new Responder("COM3", g)).ToList();
        var apps = games.Select(g => StartApp("suite COM3", CopyApp(g))).ToList();
        for (int i = 0; i < games.Length; i++)
        {
            int code = WaitApp(apps[i], 60000);
            Check(code == 0 && responders[i].Connections >= 1 && responders[i].Requests > 0, "game_has_its_own_port", $"{games[i]} exit={code} requests={responders[i].Requests}");
        }
        responders.ForEach(r => r.Dispose());
    }

    static void ManyPorts()
    {
        string many = CopyApp("many_test.exe");
        var responders = Enumerable.Range(1, 255).Select(n => new Responder("COM" + n, "many_test.exe")).ToList();
        int code = WaitApp(StartApp("many", many), 60000);
        Check(code == 0 && responders.All(r => r.Requests == 1), "all_ports_answered", $"exit={code}, {responders.Count(r => r.Requests == 1)} ports");
        // On own threads: blocking the thread pool would stall the pipes of every other group.
        var closing = responders.Select(r => new Thread(r.Dispose, 256 * 1024)).ToList();
        closing.ForEach(t => t.Start());
        closing.ForEach(t => t.Join());
    }

    static void RealPort()
    {
        // The hook must arrive after the app's fake driver, so nothing is claimed before it says so.
        string exe = CopyApp("real_test.exe");
        using var ready = new ManualResetEventSlim();
        var app = StartApp("real COM77 COM78 COM79", exe, line => { if (line == "FAKE READY") ready.Set(); });
        Check(ready.Wait(10000), "fake_driver_ready");
        using var real = new SerialPassthroughOverride("", "COM77", 250000);
        real.GameProcess = "real_test.exe"; // set later, like a user setting
        using var r = new Responder("COM79", "real_test.exe") { RealBaud = baud => real.Baud = baud };
        int code = WaitApp(app, 30000);
        Check(code == 0, "app_exit_code", $"exit={code}");
        bool threw = false;
        try { _ = new SerialPassthroughOverride("game.exe", "nonsense"); } catch (ArgumentException) { threw = true; }
        Check(threw, "bad_port_rejected");
    }

    // ComPort transport, with this program's own .NET SerialPort as a second kind of "game".
    static void ComPort()
    {
        var tried = new List<int>();
        int Apply(int wanted, Func<int, Exception> fail)
        {
            tried.Clear();
            return ComPortChannel.ApplyBaud(9600, wanted, b => { tried.Add(b); if (fail(b) is { } e) throw e; }, "COMx");
        }
        Check(Apply(0, _ => null) == 9600 && tried.SequenceEqual(new[] { 9600 }), "off_opens_at_configured_rate");
        Check(Apply(250000, _ => null) == 250000 && tried.SequenceEqual(new[] { 250000 }), "override_opens_at_override");
        Check(Apply(250000, b => b == 250000 ? new ArgumentOutOfRangeException() : null) == 9600 && tried.SequenceEqual(new[] { 250000, 9600 }),
            "refused_override_falls_back");
        bool missing = false;
        try { Apply(250000, _ => new FileNotFoundException()); } catch (FileNotFoundException) { missing = true; }
        Check(missing && tried.Count == 1, "missing_port_is_not_retried");
        using (var gone = new ComPortChannel("COM252", 9600) { ExperimentalBaudOverride = 250000 })
        {
            gone.Open(); // must only warn
            Check(!gone.IsOpen, "missing_port_does_not_throw");
        }

        string dir = AppContext.BaseDirectory;
        string client = Path.Combine(dir, "net_client.exe");
        File.Copy(Path.Combine(dir, "SerialHookHarness.exe"), client, true);
        using var r = new Responder("COM40", "net_client.exe");
        int code = WaitApp(StartApp("--client COM40", client), 30000);
        Check(code == 0 && r.Requests == 4, "net_client_exit_code", $"exit={code}, requests={r.Requests}");
    }

    static int NetClient(string port)
    {
        Group.Value = "client";
        var sw = Stopwatch.StartNew();
        while (!SerialPort.GetPortNames().Contains(port) && sw.ElapsedMilliseconds < 15000) Thread.Sleep(20);
        Check(SerialPort.GetPortNames().Contains(port), "get_port_names", string.Join(' ', SerialPort.GetPortNames()));
        using var ch = new ComPortChannel(port, 9600) { ReadTimeout = 3000 };
        ch.Open();
        Check(ch.IsOpen && ch.CurrentBaudRate == 9600 && Ping(ch), "net_serial_port", $"baud={ch.CurrentBaudRate}");
        ch.ExperimentalBaudOverride = 250000;
        Check(ch.IsOpen && ch.CurrentBaudRate == 250000 && Ping(ch), "override_changed_while_open", $"baud={ch.CurrentBaudRate}");
        ch.ExperimentalBaudOverride = 0;
        Check(ch.CurrentBaudRate == 9600 && Ping(ch), "override_off_while_open", $"baud={ch.CurrentBaudRate}");
        ch.Close();
        ch.ExperimentalBaudOverride = 500000;
        ch.Open();
        Check(ch.IsOpen && ch.CurrentBaudRate == 500000 && Ping(ch), "reopened_at_override", $"baud={ch.CurrentBaudRate}");
        return _failures;
    }

    static bool Ping(ISerialChannel ch)
    {
        ch.Write(Encoding.ASCII.GetBytes("PING net\n"), 0, 9);
        var line = new StringBuilder();
        for (int b; (b = ch.ReadByte()) >= 0 && b != '\n';) line.Append((char)b);
        return line.ToString() == "PONG net";
    }

    static void RedirectGroup(string mode)
    {
        string exe = $"redirect_{mode}.exe";
        string app = CopyApp(exe);
        using var r = new Responder("COM41", exe);
        int code = WaitApp(StartApp($"redirect {mode} COM41 COM240", app), 30000);
        Check(code == 0, "redirect_app_exit_code", $"exit={code}");
    }

    static void SettingsCopy()
    {
        string exe = "settings_copy.exe";
        string app = CopyApp(exe);
        string ini = Path.Combine(Path.GetDirectoryName(app), "settings_copy.ini");
        File.WriteAllBytes(ini, Encoding.UTF8.GetBytes("[Input]\r\nFakePanel=1\r\nFakeLamp=1\r\n[Other]\r\nFakePanel=1\r\n"));
        try
        {
            using var r = new Responder("COM43", exe, settings: new[] { "Input/FakePanel=0" });
            int code = WaitApp(StartApp($"settings copy \"{ini}\"", app), 30000);
            Check(code == 0, "settings_copy_app_exit_code", $"exit={code}");
        }
        finally { TryDelete(ini); }
    }

    static void SettingsText()
    {
        string exe = "settings_text.exe";
        string app = CopyApp(exe);
        string dir = Path.GetDirectoryName(app);
        string ini = Path.Combine(dir, "settings_text.ini");
        string utf16 = Path.Combine(dir, "settings_text_utf16.ini");
        string outside = Path.Combine(Path.GetTempPath(), $"settings_outside_{Environment.ProcessId}_{Guid.NewGuid():N}.ini");
        byte[] bom = { 0xEF, 0xBB, 0xBF };
        string text = ";FakePanel=1\r\n#FakePanel=1\r\n[INPUT]\r\n  fakepanel = 1  \r\nFakeLamp=1\r\n[Other]\r\nFakePanel=1\r\n";
        File.WriteAllBytes(ini, bom.Concat(Encoding.UTF8.GetBytes(text)).ToArray());
        File.WriteAllBytes(utf16, new byte[] { 0xFF, 0xFE }.Concat(Encoding.Unicode.GetBytes("[Input]\r\nFakePanel=1\r\n")).ToArray());
        File.WriteAllBytes(outside, Encoding.UTF8.GetBytes("[Input]\r\nFakePanel=1\r\n"));
        try
        {
            using var r = new Responder("COM44", exe, settings: new[] { "Input/FakePanel=0" });
            int code = WaitApp(StartApp($"settings text \"{ini}\" \"{utf16}\" \"{outside}\"", app), 30000);
            Check(code == 0, "settings_text_app_exit_code", $"exit={code}");
        }
        finally
        {
            TryDelete(ini);
            TryDelete(utf16);
            TryDelete(outside);
        }
    }

    static void SettingsNoClaim()
    {
        string exe = "settings_noclaim.exe";
        string app = CopyApp(exe);
        string ini = Path.Combine(Path.GetDirectoryName(app), "settings_noclaim.ini");
        File.WriteAllBytes(ini, Encoding.UTF8.GetBytes("[Input]\r\nFakePanel=1\r\nFakeLamp=1\r\n"));
        try
        {
            SerialHookService.Watch(exe);
            try
            {
                // A settings block without a claim event must not override anything.
                using var rogue = new SharedSettings(SerialHookNames.SettingsName(SerialHookNames.NormalizeExe(exe), "COM45"));
                rogue.Write(new[] { "Input/FakePanel=0" });
                int code = WaitApp(StartApp($"settings noclaim \"{ini}\"", app), 30000);
                Check(code == 0, "settings_noclaim_app_exit_code", $"exit={code}");
            }
            finally { SerialHookService.Unwatch(exe); }
        }
        finally { TryDelete(ini); }
    }

    static void SettingsRedirect()
    {
        string exe = "settings_redirect.exe";
        string app = CopyApp(exe);
        string ini = Path.Combine(Path.GetDirectoryName(app), "settings_redirect.ini");
        File.WriteAllBytes(ini, Encoding.UTF8.GetBytes("[Input]\r\nFakePanel=1\r\nFakeLamp=1\r\n[Other]\r\nFakePanel=1\r\n"));
        try
        {
            using var r = new Responder("COM46", exe, settings: new[] { "Input/FakePanel=0" });
            int code = WaitApp(StartApp($"settings redirect \"{ini}\" COM46", app), 30000);
            Check(code == 0, "settings_redirect_app_exit_code", $"exit={code}");
        }
        finally { TryDelete(ini); }
    }

    static void SettingsMalformed()
    {
        string exe = "settings_malformed.exe";
        string app = CopyApp(exe);
        string ini = Path.Combine(Path.GetDirectoryName(app), "settings_malformed.ini");
        File.WriteAllBytes(ini, Encoding.UTF8.GetBytes("[Input]\r\nFakePanel=1\r\nFakeLamp=1\r\n[Other]\r\nFakePanel=1\r\n"));
        int CountMalformed()
        {
            lock (Infos)
                return Warnings.Count(l => l.Contains("settings_malformed.exe:COM47") && l.Contains("malformed"));
        }
        try
        {
            int before = CountMalformed();
            using var r = new Responder("COM47", exe, settings: new[] { "NoSlash", "Input/FakePanel=0" });
            int after = CountMalformed();
            Check(after - before == 1, "malformed_warns_once", $"warnings={after - before}");
            int code = WaitApp(StartApp($"settings copy \"{ini}\"", app), 30000);
            Check(code == 0, "settings_malformed_app_exit_code", $"exit={code}");
        }
        finally { TryDelete(ini); }
    }

    static void SettingsMemory()
    {
        string exe = "settings_memory.exe";
        string name = SerialHookNames.SettingsName(SerialHookNames.NormalizeExe(exe), "COM48");
        using var ch = new HookedSerialChannel(exe, "COM48");
        ch.RequiredGameSettings = new[] { "Input/FakePanel=0", "Video/Fullscreen=1" };
        ch.Open();
        byte[] data = ReadSharedMapping(name, 4096);
        int zero = data == null ? -1 : Array.IndexOf(data, (byte)0);
        string text = data == null || zero < 0 ? null : Encoding.UTF8.GetString(data, 0, zero);
        Check(data != null && data[0] != 0, "settings_mapping_exists_while_served");
        Check(text == "Input/FakePanel=0\nVideo/Fullscreen=1\n", "settings_mapping_utf8_text", text ?? "<missing>");
        ch.Close();
        Check(ReadSharedMapping(name, 4096) == null, "settings_mapping_gone_after_close");
    }

    // Rule 9: a reader like a game's touch thread (36 byte frames, header, checksum, timeout) is
    // paused 100 times for 0.2 to 6 s while frames keep arriving. The first frame after each pause
    // must be whole and fresh, and no timeout or stale frame may appear.
    static void PauseSimulation()
    {
        const string port = "COM50";
        using var responder = new PauseResponder(port);
        var gate = new object();
        long lastSeq = -1;
        int frames = 0, appFailures = 0, staleFrames = 0;
        bool ready = false;
        long continueTarget = 0, staleFloor = 0;
        bool watchingContinue = false;
        var app = StartApp($"pause {port}", null, line =>
        {
            if (line.StartsWith("F ", StringComparison.Ordinal))
            {
                long seq = long.Parse(line.AsSpan(2));
                lock (gate)
                {
                    // Lines printed just before the pause may arrive late; only frames from after
                    // the suspension that are older than the resume frame are stale.
                    if (watchingContinue && seq > staleFloor && seq < continueTarget) staleFrames++;
                    if (seq > lastSeq) lastSeq = seq;
                    frames++;
                }
            }
            else if (line == "PAUSE_READY")
            {
                lock (gate) ready = true;
            }
            else if (line.StartsWith("FAIL ", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref appFailures);
            }
        });

        Check(WaitFor(() => { lock (gate) return ready; }, 15000), "pause_app_ready");
        Check(WaitFor(() => { lock (gate) return frames >= 10; }, 5000), "pause_app_reads_initially");

        int[] holds = BuildHolds(100);
        int done = 0;
        for (int i = 0; i < holds.Length; i++)
        {
            long caught = responder.Sequence;
            if (!WaitFor(() => { lock (gate) return lastSeq >= caught - 2; }, 3000))
            {
                Check(false, "pause_reader_caught_up", $"cycle {i}: app seq {lastSeq}, sent {caught}");
                break;
            }

            // On one cycle leave half a frame in the game's pending read; the resume must drop it.
            bool partial = i == 9;
            if (partial)
            {
                responder.StopPeriodic();
                responder.WritePartial();
                Thread.Sleep(30);
            }

            string problem = GamePause.Pause(app.Id);
            if (problem.Length > 0)
            {
                Check(false, "pause_pause_call", $"cycle {i}: {problem}");
                break;
            }
            if (!WaitFor(() => GamePause.IsPaused(app.Id), 3000))
            {
                Check(false, "pause_process_stopped", $"cycle {i}");
                break;
            }
            if (partial) responder.StartPeriodic();
            long floor = responder.Sequence;
            Thread.Sleep(holds[i]);
            long target = responder.WriteLatestFrame();
            lock (gate)
            {
                continueTarget = target;
                staleFloor = floor;
                watchingContinue = true;
            }
            GamePause.Continue(app.Id);
            bool resumed = WaitFor(() => !GamePause.IsPaused(app.Id), 3000);
            bool fresh = WaitFor(() => { lock (gate) return lastSeq >= target; }, 3000);
            lock (gate) watchingContinue = false;
            if (!resumed || !fresh)
            {
                Check(false, "pause_reader_resumed_fresh",
                      $"cycle {i}: resumed={resumed}, fresh={fresh}, target={target}, last={lastSeq}");
                break;
            }
            done++;
            Thread.Sleep(20);
        }

        responder.StopPeriodic();
        long stopCaught = responder.Sequence;
        WaitFor(() => { lock (gate) return lastSeq >= stopCaught - 2; }, 2000);
        responder.WriteStopFrame();
        int code = WaitApp(app, 10000);
        Check(code == 0, "pause_app_exit_code", $"exit={code}");
        Check(Volatile.Read(ref appFailures) == 0, "pause_app_checks_passed", $"{appFailures} failed checks");
        Check(staleFrames == 0, "pause_no_stale_frames_after_resume", $"{staleFrames}");
        Check(done == holds.Length, "pause_cycles_completed", $"{done}/{holds.Length}");
        Check(holds.All(h => h >= 200 && h <= 6000) && holds.Min() == 200 && holds.Max() == 6000,
              "pause_holds_cover_0_2_to_6_s", $"{holds.Min()}-{holds.Max()} ms");
    }

    // A blocking read with a 600 ms timeout starts, the game is paused for 1.5 s, and the read must
    // still wait out its timeout in active time after resume instead of timing out at once.
    static void PauseTimeout()
    {
        const string port = "COM51";
        using var channel = new HookedSerialChannel(Game, port);
        channel.Open();
        var gate = new object();
        bool started = false, ended = false;
        long endTick = 0, bytes = -1;
        var app = StartApp($"pause-timeout {port}", null, line =>
        {
            if (line.StartsWith("TIMEOUT_START ", StringComparison.Ordinal))
            {
                lock (gate) started = true;
            }
            else if (line.StartsWith("TIMEOUT_END ", StringComparison.Ordinal))
            {
                string[] parts = line.Split(' ');
                lock (gate)
                {
                    endTick = long.Parse(parts[1]);
                    bytes = long.Parse(parts[2]);
                    ended = true;
                }
            }
        });
        Check(WaitFor(() => { lock (gate) return started; }, 10000), "timeout_read_started");
        string problem = GamePause.Pause(app.Id);
        Check(problem.Length == 0, "timeout_pause_call", problem);
        Check(WaitFor(() => GamePause.IsPaused(app.Id), 3000), "timeout_process_stopped");
        Thread.Sleep(1500);
        GamePause.Continue(app.Id);
        Check(WaitFor(() => !GamePause.IsPaused(app.Id), 3000), "timeout_process_resumed");
        long resumeTick = Environment.TickCount64;
        Check(WaitFor(() => { lock (gate) return ended; }, 5000), "timeout_read_ended");
        int code = WaitApp(app, 5000);
        long activeAfterResume, readBytes;
        lock (gate)
        {
            activeAfterResume = endTick - resumeTick;
            readBytes = bytes;
        }
        Check(code == 0 && readBytes == 0, "timeout_read_timed_out", $"exit={code}, bytes={readBytes}");
        Check(activeAfterResume >= 250 && activeAfterResume <= 1200, "timeout_not_shortened_by_pause",
              $"waited {activeAfterResume} ms after resume for a 600 ms read");
    }

    static int[] BuildHolds(int count)
    {
        var list = new List<int>();
        foreach ((int n, int ms) in new[] { (60, 200), (15, 400), (10, 800), (5, 1500), (5, 2500), (3, 4000), (1, 5000), (1, 6000) })
            for (int i = 0; i < n; i++) list.Add(ms);
        var random = new Random(20261230);
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
        while (list.Count < count) list.Add(200);
        return list.Take(count).ToArray();
    }

    /// <summary>Sends 36 byte frames at about 125 Hz to a hooked port.</summary>
    sealed class PauseResponder : IDisposable
    {
        readonly HookedSerialChannel _ch;
        readonly object _gate = new();
        readonly Thread _thread;
        volatile bool _stop;
        bool _periodic = true;
        long _seq;

        public PauseResponder(string port)
        {
            _ch = new HookedSerialChannel(Game, port);
            _ch.Open();
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
        }

        public long Sequence { get { lock (_gate) return _seq; } }

        void Loop()
        {
            while (!_stop)
            {
                lock (_gate)
                {
                    if (_periodic) WriteFrameLocked(0x81);
                }
                Thread.Sleep(8);
            }
        }

        static byte[] Frame(byte header, long seq)
        {
            var frame = new byte[36];
            frame[0] = header;
            frame[1] = (byte)seq;
            frame[2] = (byte)(seq >> 8);
            frame[3] = (byte)(seq >> 16);
            frame[4] = (byte)(seq >> 24);
            frame[34] = 0xA5;
            byte sum = 0;
            for (int i = 0; i < 35; i++) sum ^= frame[i];
            frame[35] = (byte)(sum & 0x7F);
            return frame;
        }

        void WriteFrameLocked(byte header)
        {
            _seq++;
            byte[] frame = Frame(header, _seq);
            _ch.Write(frame, 0, frame.Length);
        }

        public long WriteLatestFrame()
        {
            lock (_gate)
            {
                WriteFrameLocked(0x81);
                return _seq;
            }
        }

        public void WriteStopFrame()
        {
            lock (_gate) WriteFrameLocked(0x82);
        }

        public void WritePartial()
        {
            lock (_gate)
            {
                _seq++;
                byte[] frame = Frame(0x81, _seq);
                _ch.Write(frame, 0, 10);
            }
        }

        public void StopPeriodic() { lock (_gate) _periodic = false; }
        public void StartPeriodic() { lock (_gate) _periodic = true; }

        public void Dispose()
        {
            _stop = true;
            _thread.Join(2000);
            _ch.Dispose();
        }
    }

    static byte[] ReadSharedMapping(string name, int size)
    {
        IntPtr mapping = OpenFileMappingW(0x0004, false, name);
        if (mapping == IntPtr.Zero) return null;
        try
        {
            IntPtr view = MapViewOfFile(mapping, 0x0004, 0, 0, (UIntPtr)size);
            if (view == IntPtr.Zero) return null;
            try
            {
                var bytes = new byte[size];
                Marshal.Copy(view, bytes, 0, size);
                return bytes;
            }
            finally { UnmapViewOfFile(view); }
        }
        finally { CloseHandle(mapping); }
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (Exception) { }
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr OpenFileMappingW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr MapViewOfFile(IntPtr mapping, uint access, uint offsetHigh, uint offsetLow, UIntPtr size);
    [DllImport("kernel32.dll")]
    static extern bool UnmapViewOfFile(IntPtr view);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr handle);

    // Copies let groups use the same ports, and are separate games for the hook.
    static string CopyApp(string name)
    {
        string path = Path.Combine(Path.GetDirectoryName(_app), name);
        File.Copy(_app, path, true);
        return path;
    }

    static int RunApp(string args, int timeoutMs) => WaitApp(StartApp(args), timeoutMs);

    static Process StartApp(string args, string app = null, Action<string> onLine = null)
    {
        string group = Group.Value;
        var psi = new ProcessStartInfo(app ?? _app, args) { UseShellExecute = false, RedirectStandardOutput = true };
        var p = Process.Start(psi);
        p.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            if (!e.Data.StartsWith("F ", StringComparison.Ordinal))
                Console.WriteLine($"{group}/game| {e.Data}");
            if (e.Data.Contains("PASS ")) Interlocked.Increment(ref _passes);
            onLine?.Invoke(e.Data);
        };
        p.BeginOutputReadLine();
        return p;
    }

    static int WaitApp(Process p, int timeoutMs)
    {
        if (!p.WaitForExit(timeoutMs))
        {
            p.Kill();
            Note("app timed out");
            return -1;
        }
        p.WaitForExit();
        return p.ExitCode;
    }

    /// <summary>Plays the cabinet: answers the requests of serial_test_app on one port.</summary>
    sealed class Responder : IDisposable
    {
        public readonly string Port;
        readonly HookedSerialChannel _ch;
        public HookedSerialChannel Channel => _ch;
        readonly Thread _thread;
        volatile bool _stop;
        public volatile int Requests, Connections;
        public volatile string LastSink;
        public Action<int> RealBaud;

        public Responder(string port, string game = Game, int baud = 0, string[] settings = null)
        {
            Port = port;
            _ch = new HookedSerialChannel(game, port) { ExperimentalBaudOverride = baud };
            if (settings != null) _ch.RequiredGameSettings = settings;
            _ch.Open();
            _ch.ReadTimeout = 50;
            _thread = new Thread(Run, 256 * 1024) { IsBackground = true };
            _thread.Start();
        }

        void Run()
        {
            var line = new StringBuilder();
            bool wasOpen = false;
            while (!_stop)
            {
                bool open = _ch.IsOpen;
                if (open && !wasOpen) Connections++;
                wasOpen = open;
                int b = _ch.ReadByte();
                if (b < 0) continue;
                if (b != '\n')
                {
                    line.Append((char)b);
                    continue;
                }
                var text = line.ToString();
                line.Clear();
                Requests++;
                var words = text.Split(' ');
                switch (words[0])
                {
                    case "BURST":
                        var data = new byte[int.Parse(words[1])];
                        for (int i = 0; i < data.Length; i++) data[i] = (byte)i;
                        _ch.Write(data, 0, data.Length);
                        break;
                    case "SINK":
                        LastSink = Sink(int.Parse(words[1]));
                        Answer(LastSink);
                        break;
                    case "PING" or "RPING":
                        Answer("PONG " + text[(text.IndexOf(' ') + 1)..]);
                        break;
                    case "BAUD":
                        int baud = int.Parse(words[1]), delay = int.Parse(words[2]);
                        if (delay == 0) _ch.ExperimentalBaudOverride = baud;
                        Answer("BAUDOK");
                        if (delay > 0)
                            new Thread(() => { Thread.Sleep(delay); _ch.ExperimentalBaudOverride = baud; }) { IsBackground = true }.Start();
                        break;
                    case "REALBAUD":
                        RealBaud(int.Parse(words[1]));
                        Answer("BAUDOK");
                        break;
                }
            }
        }

        // Takes n pattern bytes: "SUNK <ms from first to last delivery> <size of the first> <1 = intact>".
        string Sink(int n)
        {
            var buf = new byte[65536];
            int got = 0, first = 0;
            bool intact = true;
            long t0 = 0, t1 = 0;
            _ch.ReadTimeout = 2000;
            while (got < n)
            {
                int k = _ch.Read(buf, 0, Math.Min(buf.Length, n - got));
                if (k == 0) break;
                t1 = Stopwatch.GetTimestamp();
                if (got == 0) (t0, first) = (t1, k);
                for (int i = 0; i < k; i++) intact &= buf[i] == (byte)(got + i);
                got += k;
            }
            _ch.ReadTimeout = 50;
            double ms = (t1 - t0) * 1000.0 / Stopwatch.Frequency;
            return FormattableString.Invariant($"SUNK {ms:0.00} {first} {(intact && got == n ? 1 : 0)}");
        }

        void Answer(string text)
        {
            var bytes = Encoding.ASCII.GetBytes(text + "\n");
            _ch.Write(bytes, 0, bytes.Length);
        }

        public void Dispose()
        {
            _stop = true;
            _thread.Join();
            _ch.Dispose();
        }
    }
}
