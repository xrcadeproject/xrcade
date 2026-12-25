// End-to-end test of the camera hook, see CameraHookHarness.csproj.
// usage: harness <camera_test_app.exe> <xrcade_camera_hook.dll> <xrcade_serial_hook.dll>
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Xrcade.GameCameras;
using Xrcade.Serial;

string app = Path.GetFullPath(args[0]), dll = Path.GetFullPath(args[1]), serialDll = Path.GetFullPath(args[2]);
const string Exe = "camera_test_app.exe";
int failures = 0;
var warnings = new List<string>();
CameraLink.Log = (line, warning) =>
{
    if (warning)
        lock (warnings) warnings.Add(line);
    Console.WriteLine($"      {(warning ? "warning" : "log")}: {line}");
};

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
Process Start(string arguments = "")
{
    var p = Process.Start(new ProcessStartInfo(app, arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false });
    p.StandardOutput.ReadLine();
    return p;
}
string Send(Process p, string command)
{
    p.StandardInput.WriteLine(command);
    var answer = p.StandardOutput.ReadLineAsync();
    if (answer.Wait(60000)) return answer.Result ?? "gone";
    p.Kill();
    return "hangs";
}
void Quit(Process p)
{
    p.StandardInput.WriteLine("q");
    Check(p.WaitForExit(5000), "the program ends");
    Thread.Sleep(700); // CameraLink looks twice a second
}
int[][] Colours(string answer) => answer.Split(' ').Skip(1).Select(c => c.Split(',').Select(int.Parse).ToArray()).ToArray();
bool Near(int[] colour, int r, int g, int b, int off = 6) => Math.Abs(colour[0] - r) <= off && Math.Abs(colour[1] - g) <= off && Math.Abs(colour[2] - b) <= off;
double[] Numbers(string answer) => answer.Split(' ').Select(n => double.TryParse(n, CultureInfo.InvariantCulture, out var v) ? v : double.NaN).ToArray();

// Red, green / blue, grey, as a viewer sees it.
int[] red = { 230, 20, 30 }, green = { 30, 200, 40 }, blue = { 20, 40, 220 }, grey = { 90, 90, 90 };
IntPtr Picture(int width, int height, bool bottomUp, bool rgba)
{
    var bytes = new byte[width * height * 4];
    for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            var c = y < height / 2 ? (x < width / 2 ? red : green) : (x < width / 2 ? blue : grey);
            int at = ((bottomUp ? height - 1 - y : y) * width + x) * 4;
            bytes[at] = (byte)c[rgba ? 0 : 2];
            bytes[at + 1] = (byte)c[1];
            bytes[at + 2] = (byte)c[rgba ? 2 : 0];
        }
    var memory = Marshal.AllocHGlobal(bytes.Length);
    Marshal.Copy(bytes, 0, memory, bytes.Length);
    return memory;
}
bool AllRight(string answer, bool mirrored = false)
{
    var c = answer == "none" ? null : Colours(answer);
    int[] order = mirrored ? new[] { 1, 0, 3, 2 } : new[] { 0, 1, 2, 3 };
    var wanted = new[] { red, green, blue, grey };
    return c is { Length: 4 } && Enumerable.Range(0, 4).All(i => Near(c[order[i]], wanted[i][0], wanted[i][1], wanted[i][2]));
}
bool AllNeutral(string answer) => answer != "none" && Colours(answer).All(c => Near(c, 43, 45, 48));

// Plays XRCade: writes the picture at the wanted size while the camera is open.
CameraPort port = null;
bool bottomUp = false, rgba = false, feeding = true;
int written = 0;
var pictures = new Dictionary<(int, int, bool, bool), IntPtr>();
new Thread(() =>
{
    while (true)
    {
        Thread.Sleep(16);
        var now = port;
        if (now is not { Open: true } || !feeding) continue;
        var key = (now.Width, now.Height, bottomUp, rgba);
        if (!pictures.TryGetValue(key, out var picture))
            picture = pictures[key] = Picture(now.Width, now.Height, bottomUp, rgba);
        now.Write(picture, now.Width, now.Height, (bottomUp ? CameraBlock.BottomUp : 0) | (rgba ? CameraBlock.Rgba : 0));
        written++;
    }
}) { IsBackground = true }.Start();
CameraPort Serve(string name = "Test camera", int width = 0, int height = 0, bool mirror = false, int extra = 0, bool alone = false)
{
    bool running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe)).Length > 0;
    var added = CameraLink.Add(Exe, dll, new CameraOffer(name, width, height, 30, mirror, alone, extra));
    if (running && !Until(() => added.Connected)) Check(false, "connects");
    return added;
}

// --- Before XRCade ---
var game = Start();
string before = Send(game, "list");
int real = before == "none" ? 0 : before.Count(c => c == '|');
Console.WriteLine($"      cameras of this PC: {before}");
Quit(game);

// --- XRCade first, then the game ---
port = Serve();
game = Start();
Check(Until(() => port.Connected), "the hook is loaded and answers");
string list = Send(game, "list");
Check(list.Contains("Test camera,") && list.Count(c => c == '|') == real + 1, $"listed after the real ones: {list}");
Check(before == "none" || list.StartsWith(before), "real cameras stay in the list");
Check(Until(() => port.Listed), "XRCade knows that the game saw it");
foreach (var (width, height) in new[] { (640, 480), (1280, 960) })
    foreach (string format in new[] { "rgb32", "rgb24", "yuy2", "nv12" })
    {
        string size = Send(game, $"open {real} {width} {height} 30 {format}");
        Send(game, "run");
        string picture = "";
        bool good = Until(() => AllRight(picture = Send(game, "grab")), 2000);
        Check(size == $"{width} {height}" && good, $"{format} {size}: colours and orientation ({picture})");
        Check(port.Width == width && port.Height == height && Math.Abs(port.IntervalSeconds - 1 / 30.0) < 0.001, "XRCade is told size and rate");
        Send(game, "close");
    }

// --- Rate, pause, stop ---
Send(game, $"open {real} 1280 960 30 rgb32");
Send(game, "run");
Thread.Sleep(300);
var rate = Numbers(Send(game, "rate 3000"));
Check(Math.Abs(rate[0] - 30) < 0.5 && rate[1] < 60 && rate[2] == 0, $"30 per second wanted: {rate[0]}, longest gap {rate[1]} ms, {rate[2]} time stamps backwards");
Send(game, "pause");
Check(Until(() => !port.Open), "pause: XRCade stops drawing");
int before_pause = written;
Thread.Sleep(200);
Check(written == before_pause, "no pictures are made while paused");
Send(game, "run");
Check(Until(() => AllRight(Send(game, "grab"))), "runs again after pause");
Send(game, "stop");
Check(Until(() => !port.Open), "stop: XRCade stops drawing");
Send(game, "close");
Send(game, $"open {real} 640 480 10 rgb24");
Send(game, "run");
Thread.Sleep(300);
rate = Numbers(Send(game, "rate 2000"));
Check(Math.Abs(rate[0] - 10) < 0.3, $"10 per second wanted: {rate[0]}");
Send(game, "close");

// --- The other picture layouts XRCade may send ---
(bottomUp, rgba) = (true, true);
Send(game, $"open {real} 640 480 30 rgb24");
Send(game, "run");
Check(Until(() => AllRight(Send(game, "grab"))), "bottom row first and red first");
Send(game, "close");
(bottomUp, rgba) = (false, false);

// --- 20 times ---
// One picture is 4.7 MB, so a leak of one per start would show.
var cycle = Numbers(Send(game, $"cycle 20 {real}"));
Check(cycle[0] == 20 && cycle[1] <= 2 && cycle[2] < 16384 && cycle[3] < 500,
    $"opened and closed 20 times: {cycle[0]} pictures, {cycle[1]} handles and {cycle[2]} KB more, slowest close {cycle[3]} ms");

// --- XRCade goes away and comes back while the camera is open ---
Send(game, $"open {real} 1280 960 30 rgb32");
Send(game, "run");
Until(() => AllRight(Send(game, "grab")));
port.Dispose();
port = null;
Check(AllRight(Send(game, "grab")), "XRCade gone: the last picture stays at first");
Check(Until(() => AllNeutral(Send(game, "grab")), 6000), "then it turns neutral");
rate = Numbers(Send(game, "rate 1000"));
Check(rate[0] > 28, $"and the game still gets pictures: {rate[0]} per second");
port = Serve();
Check(Until(() => AllRight(Send(game, "grab"))), "XRCade back: the picture returns without a restart");
Check(Send(game, "list").Contains("Test camera"), "still listed once");

// --- Switched off, and a slow XRCade ---
port.Withdraw();
port = null;
Check(Until(() => AllNeutral(Send(game, "grab"))), "switched off: neutral picture");
Check(!Send(game, "list").Contains("Test camera"), "switched off: not listed any more");
feeding = false;
port = Serve();
Send(game, $"open {real} 1280 960 30 rgb32");
Send(game, "run");
Check(Send(game, "grab") == "none", "a started camera shows no old picture");
Check(Until(() => AllNeutral(Send(game, "grab")), 2500), "no picture from XRCade: neutral after a second");
Check(Send(game, "stop") == "ok", "stops cleanly without pictures");
feeding = true;
Quit(game);
Check(Until(() => !port.Connected), "the end of the game is noticed");
port.Withdraw();

// --- Fixed size, mirror, extra dark cameras ---
port = Serve(width: 800, height: 450, mirror: true, extra: 2);
game = Start();
Until(() => port.Connected);
list = Send(game, "list");
Check(list.Count(c => c == '|') == real + 3 && list.Contains("Test camera (2)") && list.Contains("Test camera (3)"), $"extra cameras: {list}");
Check(Send(game, $"open {real} 1280 960 30 rgb32") == "800 450", "only the fixed size is offered");
Send(game, "run");
Check(Until(() => AllRight(Send(game, "grab"), mirrored: true)), "mirrored");
Send(game, "close");
Check(Send(game, $"open {real + 1} 1280 960 30 rgb32") == "640 480", "an extra camera offers no more than 640 x 480");
Send(game, "run");
string darkPicture = "none";
Check(Until(() => (darkPicture = Send(game, "grab")) != "none") && Colours(darkPicture).All(c => Near(c, 16, 16, 16)), "and is dark");
Quit(game);
port.Withdraw();

// --- Without the PC's own cameras ---
port = Serve(alone: true);
game = Start();
Until(() => port.Connected);
Check((list = Send(game, "list")).Count(c => c == '|') == 1 && list.Contains("Test camera"), $"other cameras hidden: {list}");
Quit(game);
port.Withdraw();

// --- Two cameras for one game ---
port = Serve("Left");
var second = Serve("Right");
game = Start();
Until(() => port.Connected && second.Connected);
list = Send(game, "list");
Check(list.Contains("Left,") && list.Contains("Right,"), $"two cameras: {list}");
Send(game, $"open {real + 1} 640 480 30 rgb32");
Send(game, "run");
Check(Until(() => second.Open) && !port.Open, "each has its own state");
Quit(game);
second.Withdraw();
port.Withdraw();

// --- Together with other tools ---
port = Serve();
bool good5 = true;
for (int i = 0; i < 5 && good5; i++)
{
    game = Start("--other-camera");
    var outcome = SerialHookInjector.Outcome.Failed;
    var serial = new Thread(() => outcome = SerialHookInjector.Inject(game.Id, serialDll, out _));
    serial.Start();
    good5 = Until(() => port.Connected);
    serial.Join();
    list = Send(game, "list");
    good5 &= outcome == SerialHookInjector.Outcome.Injected && list.Contains("other-camera") && list.Contains("Test camera") && list.Count(c => c == '|') == real + 2 && Send(game, $"open {real + 1} 640 480 30 rgb32") == "640 480";
    game.StandardInput.WriteLine("q");
    game.WaitForExit();
    good5 &= Until(() => !port.Connected);
}
Check(good5, $"with the serial hook and another tool that changes the camera list, 5 runs: {list}");
Check(warnings.Count == 0, "no warnings so far");

// --- XRCade comes after the game looked for cameras ---
port.Withdraw();
Thread.Sleep(300);
game = Start();
Send(game, "list");
port = Serve();
Check(Until(() => port.Connected) && Until(() => { lock (warnings) return warnings.Any(w => w.Contains("Restart the game")); }), "too late: asks to restart the game");
Quit(game);
port.Withdraw();
Thread.Sleep(300);
var missing = CameraLink.Add(Exe, dll + ".missing", new CameraOffer("x", 0, 0, 30, false, false, 0));
game = Start();
Check(Until(() => { lock (warnings) return warnings.Any(w => w.Contains("not found")); }), "missing DLL: one warning");
Thread.Sleep(500);
Check(warnings.Count == 2, "and only one");
Quit(game);
missing.Withdraw();

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures;
