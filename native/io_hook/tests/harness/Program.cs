// End-to-end test of the I/O board hook, see IoHookHarness.csproj.
// usage: harness <io_test_app.exe> <xrcade_io_hook.dll> <stress seconds> <other hook DLLs...>
//        harness hold <io_test_app.exe> <xrcade_io_hook.dll>    holds Test until it is killed
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xrcade.IoBoard;
using Xrcade.Serial;

const string Exe = "io_test_app.exe";
const int Test = 9, Service = 6;
var logs = new List<string>();
var warnings = new List<string>();

IoBoardLink Link(string dllPath, string ioProgram = "", bool virtualBoard = false, string game = Exe) =>
    new(new IoBoardLink.Setup(game, ioProgram, virtualBoard, dllPath, (line, warning) =>
    {
        lock (logs) (warning ? warnings : logs).Add(line);
        Console.WriteLine($"      {(warning ? "warning" : "log")}: {line}");
    }));

if (args[0] == "hold")
{
    var held = Link(args[2]);
    held.Press(1, Test, false);
    held.Press(1, 3, true);
    Thread.Sleep(Timeout.Infinite);
}

string app = Path.GetFullPath(args[0]), dll = Path.GetFullPath(args[1]);
int stressMs = int.Parse(args[2]) * 1000, failures = 0;
string file = Path.Combine(AppContext.BaseDirectory, "vid_0ca3.bin");

void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
    if (!ok) failures++;
}
bool Until(Func<bool> done, int ms = 5000)
{
    for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < ms; Thread.Sleep(5))
        if (done()) return true;
    return false;
}
Process Start(string path = null)
{
    var p = Process.Start(new ProcessStartInfo(path ?? app) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false });
    p.StandardOutput.ReadLine();
    return p;
}
string Send(Process p, string command)
{
    p.StandardInput.WriteLine(command);
    return p.StandardOutput.ReadLine() ?? "(program gone)";
}
void Quit(Process p)
{
    p.StandardInput.WriteLine("q");
    if (!p.WaitForExit(5000)) p.Kill();
}
void Inject(Process p, string path = null)
{
    var outcome = SerialHookInjector.Inject(p.Id, path ?? dll, out string message);
    if (outcome != SerialHookInjector.Outcome.Injected) Check(false, $"loading {Path.GetFileName(path ?? dll)}: {outcome} {message}");
}
Report Read(Process p, string command = "read")
{
    string line = Send(p, command);
    var words = line.Split(' ');
    if (words.Length != 17) return new Report(line, 0, 0, new int[12]);
    var values = words.Select(w => int.Parse(w, NumberStyles.HexNumber)).ToArray();
    return new Report(line, (uint)(values[0] | values[1] << 16), values[2], values[4..16]);
}
bool Buttons(Process p, uint expected, int ms = 2000) => Until(() => Read(p).Buttons == expected, ms);
const uint TestBit = 1u << Test, ServiceBit = 1u << Service;

// --- Every order of loading, every way of waiting ---
foreach (string order in new[] { "ours first", "theirs first", "after the board was opened" })
{
    foreach (string how in new[] { "event", "poll", "result", "resultevent", "sync" })
    {
        var p = Start();
        if (order == "ours first") Inject(p);
        Send(p, "emulate");
        if (order == "theirs first") Inject(p);
        var wrong = new List<string>();
        void Step(bool ok, string what) { if (!ok) wrong.Add(what); }
        Step(Send(p, "open") == "ok", "open");
        Send(p, "how " + how);
        // The made-up handle cannot be waited for, so without the hook this way of reading fails.
        if (how != "result") Step(Read(p).Buttons == 0, "before");
        if (order == "after the board was opened") Inject(p);
        using (var link = Link(dll))
        {
            Send(p, "theirs 40");
            Step(Buttons(p, ServiceBit), "theirs");
            Step(Until(() => { Read(p); return link.IsConnected; }), "connected");
            link.Press(1, Test, false);
            Step(Read(p).Buttons == (ServiceBit | TestBit), "both"); // both
            Send(p, "theirs 0");
            Step(Read(p).Buttons == TestBit, "ours"); // ours alone
            link.Release(1, Test, false);
            Send(p, "theirs 200");
            Step(Read(p).Buttons == TestBit, "theirs again"); // theirs alone, the same button
            link.Press(1, Test, false);
            Step(Read(p).Buttons == TestBit, "same button"); // both hold the same one
            Send(p, "theirs 0");
            Step(Read(p).Buttons == TestBit, "ours keeps it");
            link.Release(1, Test, false);
            // The made-up handle cannot be waited for, so without the hook this way of reading fails.
        if (how != "result") Step(Read(p).Buttons == 0, "released");
        }
        Check(wrong.Count == 0, $"{order}, {how}: theirs, ours, both {string.Join(", ", wrong)}");
        Quit(p);
    }
}

// --- An emulation that does not say what it is ---
foreach (string how in new[] { "resultevent", "sync" })
{
    var p = Start();
    Send(p, "emulate");
    Send(p, "nameless");
    Send(p, "open");
    Send(p, "how " + how);
    using var link = Link(dll);
    link.Press(1, Test, false);
    int good = 0, bad = 0, logged = logs.Count;
    long readMs = 0;
    var since = Stopwatch.StartNew();
    bool found = Until(() =>
    {
        var clock = Stopwatch.StartNew();
        var report = Read(p);
        readMs = Math.Max(readMs, clock.ElapsedMilliseconds);
        if (report.Values.Any(v => v != 0)) good++; else bad++;
        return report.Buttons == TestBit;
    }, 20000);
    // Usually half a second. GitHub's runners sometimes need more than 5.
    if (since.ElapsedMilliseconds > 5000)
        Console.WriteLine($"      SLOW after {since.ElapsedMilliseconds} ms ({good} reports, {bad} reads failed, slowest {readMs} ms, log [{string.Join("; ", logs.Skip(logged))}], connected {link.IsConnected}, last {Read(p).Text})");
    Check(found, $"nameless board, opened before, {how}: told by its reports");
    Quit(p);
}

// --- Everything else on one connection ---
var game = Start();
Send(game, "emulate");
Send(game, "open");
var board = Link(dll);
Check(Until(() => { Read(game); return board.IsConnected; }), "XRCade starts after the board was opened: connected");
Send(game, "theirs 0 5");
Check(Until(() => Read(game).Coins == 0x580), "coins of the emulation");
Check(board.InsertCoin(1) && Read(game).Coins == 0x680, "one coin more");
board.Press(2, 3, false);
board.Press(2, 3, false);
board.Release(2, 3, false);
Check(Read(game).Buttons == 1u << 19, "a button of player 2 with two holders stays down when one lets go");
board.Release(2, 3, false);
Check(Read(game).Buttons == 0, "and goes up with the other");
Send(game, "theirs 800a");
board.Press(1, 15, true);
Check(Read(game).Buttons == 0xA, "a button that is pressed at 0");
board.Release(1, 15, true);
Check(Read(game).Buttons == 0x800A, "and released");
var plain = Read(game);
board.Claim(2, 0xBEEF);
board.Claim(IoBoardLink.AnalogChannels + 1, 0x1234);
var claimed = Read(game);
Check(claimed.Values.Select((v, i) => v == (i == 2 ? 0xBEEF : i == 9 ? 0x1234 : plain.Values[i])).All(same => same), "claimed analog channel and spinner replaced, the others unchanged");
board.Unclaim(2);
board.Unclaim(IoBoardLink.AnalogChannels + 1);
Check(Read(game).Values.SequenceEqual(plain.Values), "and given back");
board.Press(1, Test, false);
Check(Read(game, "hidread").Buttons == (0x800A | TestBit), "HidD_GetInputReport");
Send(game, "dynamic");
Check(Read(game).Buttons == (0x800A | TestBit), "ReadFile from GetProcAddress");
board.Release(1, Test, false);

Check(Send(game, "write 4 a1 80 3") == "arrived" && Until(() => board.GeneralOutputs == 0x0380A1), "general outputs reach the board and XRCade");
Check(Send(game, "write 5 10 20 30") == "arrived" && Until(() => board.GetOutputs(IoBoardOutput.Pwm)[2] == 0x30), "PWM outputs");
Check(Send(game, "hidwrite 41 0 0 ff") == "arrived" && Until(() => board.GetOutputs(IoBoardOutput.Unique)[2] == 0xFF), "unique outputs through HidD_SetOutputReport");
Check(Send(game, "write 1 5") == "arrived" && board.GeneralOutputs == 0x0380A1, "other commands pass and change nothing");
Check(Send(game, "file " + file) == "unchanged" && Send(game, "pipe") == "unchanged", "a file and a pipe that look like reports are unchanged");

Check(Send(game, "close") == "ok" && Until(() => !board.IsConnected), "board closed");
Check(Send(game, "open") == "ok" && Until(() => { Read(game); return board.IsConnected; }), "and opened again");

// --- XRCade restarts ---
Send(game, "theirs 0 5");
board.Press(1, Test, false);
Check(Buttons(game, TestBit), "held");
board.Dispose();
Check(Read(game).Buttons == 0, "XRCade closes: released at once");
Check(Read(game).Coins == 0x680, "the coin count does not go back");
board = Link(dll);
Check(Until(() => { Read(game); return board.IsConnected; }) && board.InsertCoin(1) && Read(game).Coins == 0x780, "XRCade is back: works again");
board.Dispose();

var self = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false };
if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) == "dotnet") self.ArgumentList.Add(typeof(IoBoardLink).Assembly.Location);
foreach (string a in new[] { "hold", app, dll }) self.ArgumentList.Add(a);
var holder = Process.Start(self);
Send(game, "theirs 8");
Check(Buttons(game, TestBit, 10000), "another XRCade holds Test and a button that is pressed at 0");
holder.Kill();
var gone = Stopwatch.StartNew();
bool released = Buttons(game, 8, 3000);
Check(released && gone.ElapsedMilliseconds < 1300, $"it is killed: released after {gone.ElapsedMilliseconds} ms");
board = Link(dll);
board.Press(1, Test, false);
Check(Buttons(game, 8 | TestBit), "a new XRCade presses again, also a button held since before it connected");
Send(game, "how event");

// --- Speed and stress ---
double hooked = double.Parse(Send(game, "speed 20000"), CultureInfo.InvariantCulture);
var bare = Start();
Send(bare, "emulate");
Send(bare, "open");
double unhooked = double.Parse(Send(bare, "speed 20000"), CultureInfo.InvariantCulture);
Quit(bare);
Check(hooked - unhooked < 100, FormattableString.Invariant($"{unhooked:0.0} us per report without the hook, {hooked:0.0} us with it"));
using (var memory = IoBoardMemory.Open(game.Id))
    Console.WriteLine($"      {memory.RedirectedFunctions} foreign functions hooked, longest look at the import tables {memory.WorstScanUs} us");
board.Release(1, Test, false);
Send(game, "theirs a5");
var stress = Task.Run(() => Send(game, $"stress {stressMs} a5 {TestBit:x}"));
for (bool down = false; !stress.IsCompleted; Thread.Sleep(3))
{
    down = !down;
    if (down) board.Press(1, Test, false);
    else board.Release(1, Test, false);
}
string[] result = stress.Result.Split(' ');
Check(result.Length == 4 && long.Parse(result[0]) > 1000 && result[1] == "0" && long.Parse(result[2]) > 100 && result[3] == "0",
    $"{stressMs / 1000} s stress: reports {result[0]}, wrong {result.ElementAtOrDefault(1)}; files {result.ElementAtOrDefault(2)}, wrong {result.ElementAtOrDefault(3)}");
Quit(game);
Check(Until(() => !board.IsConnected), "program gone: not connected");
game = Start();
Send(game, "emulate");
Send(game, "open");
Check(Until(() => { Read(game); return board.IsConnected; }), "program restarted: connected again");
Quit(game);
board.Dispose();

// --- Together with XRCade's other hooks ---
game = Start();
var loads = args.Skip(3).Append(dll).Select(d => Task.Run(() => Inject(game, Path.GetFullPath(d)))).ToArray();
Send(game, "emulate");
Send(game, "open");
Task.WaitAll(loads);
board = Link(dll);
board.Press(1, Test, false);
Check(Buttons(game, TestBit, 5000) && Send(game, "file " + file) == "unchanged", "with the serial and the state hook in the same program");
board.Dispose();
Quit(game);

// --- The board is read by a helper of the game ---
string tree = Path.Combine(AppContext.BaseDirectory, "tree"), gameDir = Path.Combine(tree, "game"), helperDir = Path.Combine(tree, "bin");
Directory.CreateDirectory(gameDir);
Directory.CreateDirectory(helperDir);
string gameExe = Path.Combine(gameDir, "io_test_game.exe"), helperExe = Path.Combine(helperDir, "io_test_helper.exe");
File.Copy(app, gameExe, true);
File.Copy(app, helperExe, true);
File.Copy(Path.Combine(Path.GetDirectoryName(app)!, "io_test_emulator.dll"), Path.Combine(helperDir, "io_test_emulator.dll"), true);
var helper = Start(helperExe);
Send(helper, "emulate");
Send(helper, "open");
game = Start(gameExe);
board = Link(dll, game: "io_test_game.exe");
board.Press(1, Test, false);
// It only lies beside the game, so the link first waits whether another game follows it.
Check(Buttons(helper, TestBit, 20000) && board.IsConnected, "the helper beside the game is found");
Quit(helper);
Check(Until(() => !board.IsConnected), "helper gone");
helper = Start(helperExe);
Send(helper, "emulate");
Send(helper, "open");
Check(Buttons(helper, TestBit, 20000), "helper restarted");
board.Dispose();
Quit(game);
Quit(helper);
helper = Start(helperExe);
Send(helper, "emulate");
Send(helper, "open");
board = Link(dll, ioProgram: "io_test_helper.exe", game: "io_test_game.exe");
board.Press(1, Test, false);
Check(Buttons(helper, TestBit, 8000), "a chosen I/O program is used even without the game");
board.Dispose();
Quit(helper);

Check(IoBoardProcesses.SameTree(@"D:\Games\One\app\x64", @"D:\Games\One\bin") && !IoBoardProcesses.SameTree(@"D:\Games\One", @"D:\Games\Two")
    && !IoBoardProcesses.SameTree(@"D:\Work\code\one\bin", @"D:\Work\code\two\bin")
    && !IoBoardProcesses.SameTree(@"C:\Users\me\Desktop\a", @"C:\Users\me\Desktop\b") && !IoBoardProcesses.SameTree(@"C:\Program Files\A\x", @"C:\Program Files\B\x"),
    "folders of one game and of different programs");

// --- Whose helper is it: made-up programs, seconds after the first start ---
const string Desk = @"C:\Windows", Sys = @"C:\Windows\System32";
string Found(double nowS, params (int Pid, int Parent, string Exe, string Folder, double AtS)[] programs)
{
    var all = programs.ToDictionary(p => p.Pid, p => new IoBoardProcesses.Entry(p.Pid, p.Parent, p.Exe));
    long At(double s) => TimeSpan.FromSeconds(1000 + s).Ticks;
    var facts = new IoBoardProcesses.Facts(pid => At(programs.First(p => p.Pid == pid).AtS), pid => programs.First(p => p.Pid == pid).Folder);
    var main = programs.First(p => p.Exe == "game.exe");
    var found = IoBoardProcesses.Related(new IoBoardProcesses.Candidate(main.Pid, main.Exe, At(main.AtS)), all, facts, At(nowS));
    return string.Join(" ", found.Select(c => c.Pid));
}
const int Mine = 900001, MyService = 900002, MyLoader = 900003, ServiceLoader = 900004, Batch = 900005, Launcher = 900006,
    Theirs = 900011, TheirService = 900012, Explorer = 900020;
var explorer = (Explorer, 1, "explorer.exe", Desk, -900.0);

string one = @"C:\Users\me\AppData\Local\Games\one", two = @"C:\Users\me\AppData\Local\Games\two";
Check(Found(20, explorer, (Mine, Explorer, "game.exe", one, 0), (TheirService, Explorer, "service.exe", two, 3), (Theirs, Explorer, "other.exe", two, 5)) == "",
    "two games in sibling folders: the service of the other one is not taken");
Check(Found(4, explorer, (Mine, Explorer, "game.exe", one, 0), (TheirService, Explorer, "service.exe", two, 3)) == "",
    "nor in the seconds before its game starts");
Check(Found(20, explorer, (Mine, Explorer, "game.exe", one, 0), (TheirService, Explorer, "service.exe", two, 3), (Theirs, Explorer, "game.exe", two, 5)) == "",
    "nor when the other game is a copy with the same name");
Check(Found(20, explorer, (Launcher, Explorer, "starter.exe", @"D:\Tools", 1), (TheirService, Launcher, "service.exe", two, 3), (Theirs, Launcher, "other.exe", @"D:\Other", 5),
    (Mine, Explorer, "game.exe", one, 0)) == "", "nor when it was started together with a program elsewhere");

string root = @"D:\Games\Ring", deep = root + @"\WindowsNoEditor\Title\Binaries\Win64", bin = root + @"\bin";
Check(Found(3, explorer, (Batch, Explorer, "cmd.exe", Sys, 0), (ServiceLoader, Batch, "loader.exe", bin, 0.1), (MyService, ServiceLoader, "service.exe", bin, 0.3),
    (MyLoader, Batch, "loader.exe", bin, 0.2), (Mine, MyLoader, "game.exe", deep, 0.5)).Split(' ').Contains(MyService.ToString()), "game deep below, service in bin, one batch file: found at once");
Check(Found(3, explorer, (Launcher, Explorer, "launcher.exe", @"D:\Tools\Launcher", -200), (Batch, Launcher, "cmd.exe", Sys, 0), (ServiceLoader, Batch, "loader.exe", bin, 0.1),
    (MyService, ServiceLoader, "service.exe", bin, 0.3), (MyLoader, Batch, "loader.exe", bin, 0.2), (Mine, MyLoader, "game.exe", deep, 0.5)).Split(' ').Contains(MyService.ToString()),
    "the same, started by a launcher");
Check(Found(20, explorer, (Batch, Explorer, "cmd.exe", Sys, -800), (ServiceLoader, Batch, "loader.exe", bin, 0.1), (MyService, ServiceLoader, "service.exe", bin, 0.3),
    (MyLoader, Batch, "loader.exe", bin, 0.2), (Mine, MyLoader, "game.exe", deep, 0.5)).Split(' ').Contains(MyService.ToString()), "the same, from a console that has been open for long");

Check(Found(20, explorer, (MyService, Explorer, "service.exe", one, -60), (Mine, Explorer, "game.exe", one, 0), (TheirService, Explorer, "service.exe", two, 1),
    (Theirs, Explorer, "other.exe", two, 3)) == $"{MyService}", "game and service in one folder: only that service");
Check(Found(20, explorer, (Launcher, Explorer, "launcher.exe", @"D:\Tools\Launcher", -1), (MyService, Launcher, "service.exe", one, 0), (Mine, Launcher, "game.exe", one, 9),
    (TheirService, Launcher, "service.exe", two, 8), (Theirs, Launcher, "other.exe", two, 10)).Split(' ')[0] == $"{MyService}", "one launcher for two games: the own folder comes first");

// --- XRCade's own board ---
game = Start();
Check(Send(game, "open") == "no board", "no board, none asked for: none appears");
Quit(game);
game = Start();
board = Link(dll, virtualBoard: true);
Check(Until(() => Send(game, "open") == "ok"), "virtual board: found among the USB devices");
Check(Until(() => { Read(game); return board.IsConnected; }), "virtual board: read");
foreach (string how in new[] { "event", "poll", "result", "resultevent", "sync" })
{
    Send(game, "how " + how);
    board.Press(1, Service, false);
    bool ok = Read(game).Buttons == ServiceBit;
    board.Release(1, Service, false);
    Check(ok && Read(game).Buttons == 0, $"virtual board: {how}");
}
Check(Send(game, "write 1 5") == "arrived" && Read(game).Text.EndsWith(" 30") && Send(game, "write 3") == "arrived" && Read(game).Text.EndsWith(" 00"), "virtual board: status follows the set-up commands");
Check(Send(game, "write 4 7") == "arrived" && Until(() => board.GeneralOutputs == 7), "virtual board: outputs");
string ids = Send(game, "ids");
Check(ids.StartsWith("I/O CONTROL BD;15257") && ids.EndsWith(" ca3:21"), $"virtual board: {ids}");
Quit(game);
game = Start();
Send(game, "emulate");
Thread.Sleep(400);
Check(Send(game, "open") == "ok", "virtual board allowed, but there is an emulation: only that one is there");
Send(game, "theirs 40");
Check(Until(() => { Read(game); return board.IsConnected; }) && Read(game).Buttons == ServiceBit, "and it is used");
Quit(game);
board.Dispose();

Check(warnings.Count == 0, "no warnings");
Console.WriteLine(failures == 0 ? "All checks passed" : $"{failures} checks FAILED");
return failures;

record Report(string Text, uint Buttons, int Coins, int[] Values);
