// End-to-end test of the touch hook, see TouchHookHarness.csproj.
// usage: harness <touch_test_app.exe> <xrcade_touch_hook.dll> <other_hook.dll> [system]
//        harness hold <touch_test_app.exe> <xrcade_touch_hook.dll>   (started by the test itself)
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Xrcade.Touch;

const string Exe = "touch_test_app.exe";
if (args[0] == "hold")
{
    // An XRCade that vanishes with a finger on the glass.
    var held = TouchLink.Acquire(Exe, false, false, new TouchLink.Setup(args[2], (_, _) => { }));
    while (!held.IsConnected) Thread.Sleep(5);
    held.Down(0.5f, 0.5f, 0.02f, TouchMode.Automatic);
    held.Down(0.2f, 0.2f, 0.02f, TouchMode.Automatic);
    held.Flush();
    Console.WriteLine("holding");
    Thread.Sleep(Timeout.Infinite);
}

string app = Path.GetFullPath(args[0]), dll = Path.GetFullPath(args[1]), other = Path.GetFullPath(args[2]);
bool system = args.Length > 3 && args[3] == "system";
int failures = 0;
var logs = new List<string>();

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
var setup = new TouchLink.Setup(dll, (line, warning) =>
{
    lock (logs) logs.Add((warning ? "warning: " : "") + line);
    Console.WriteLine($"      {(warning ? "warning" : "log")}: {line}");
});
bool Logged(string text) { lock (logs) return logs.Any(l => l.Contains(text)); }
TouchLink Connect(bool sys = false, bool screen = false)
{
    var link = TouchLink.Acquire(Exe, sys, screen, setup);
    Check(Until(() => link.IsConnected, 8000), "connected");
    return link;
}
Process Start(string arguments)
{
    var p = Process.Start(new ProcessStartInfo(app, arguments) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false });
    p.StandardOutput.ReadLine();
    return p;
}
List<string> Ask(Process p, string command)
{
    p.StandardInput.WriteLine(command);
    var lines = new List<string>();
    for (string line; (line = p.StandardOutput.ReadLine()) != null && line != ".";) lines.Add(line);
    return lines;
}
void Quit(Process p)
{
    p.StandardInput.WriteLine("quit");
    if (!p.WaitForExit(3000)) p.Kill();
}
List<Note> Notes(Process p, string kind = null) =>
    Ask(p, "dump").Select(Note.Parse).Where(n => kind == null || n.Kind == kind || n.Kind == "error").ToList();
void Settle(TouchLink link)
{
    Thread.Sleep(60);
    Until(() => ((HookTouchLink)link).Block?.Waiting is null or 0, 3000);
    Thread.Sleep(20);
}
(int X, int Y, int W, int H) Client(Process p)
{
    var n = Ask(p, "client")[0].Split(' ').Select(int.Parse).ToArray();
    return (n[0], n[1], n[2], n[3]);
}
int Pixel(float share, int length) => Math.Clamp((int)MathF.Floor(share * length), 0, length - 1);

// The game's window lies under this one, and neither is ever in the foreground.
IntPtr foreground = Win.GetForegroundWindow();
Win.GetCursorPos(out var cursor);
var cover = Start("mouse 90 90");
Ask(cover, "size 420 340");

foreach (string kind in new[] { "touch", "pointer" })
{
    Console.WriteLine($"--- {kind}");
    var game = Start($"{kind} 120 120");
    Ask(game, "back");
    Ask(cover, "front");
    var link = Connect();
    Notes(game); Notes(cover);
    var (_, _, w, h) = Client(game);
    IntPtr top = Win.At(120 + 160, 120 + 120);
    Win.GetWindowThreadProcessId(top, out int topPid);
    Check(topPid == cover.Id, "the game's window is covered");

    foreach (int fingers in new[] { 1, 10, 40 })
    {
        var spots = Enumerable.Range(0, fingers).Select(i => (X: (i % 8 + 0.5f) / 8.2f, Y: (i / 8 + 0.5f) / 5.5f)).ToArray();
        var slots = spots.Select(s => link.Down(s.X, s.Y, 0.05f, TouchMode.Automatic)).ToArray();
        link.Flush(); Settle(link);
        for (int i = 0; i < fingers; i++) link.Move(slots[i], spots[i].X + 0.05f, spots[i].Y + 0.05f);
        link.Flush(); Settle(link);
        foreach (int slot in slots) link.Up(slot);
        link.Flush(); Settle(link);
        var notes = Notes(game, kind);
        if (fingers == 1) foreach (var n in notes) Console.WriteLine($"      {n.Text}");
        if (notes.Count == 0) { var b = ((HookTouchLink)link).Block; Console.WriteLine($"      nothing arrived: frames {b.Frames}, waiting {b.Waiting}, errors {b.Errors}"); }
        var downs = notes.Where(n => n.What == "down").ToList();
        bool places = downs.Select(n => (n.X, n.Y)).ToHashSet().SetEquals(spots.Select(s => (Pixel(s.X, w), Pixel(s.Y, h))));
        bool moves = notes.Where(n => n.What == "move").Select(n => (n.X, n.Y)).ToHashSet()
            .IsSupersetOf(spots.Select(s => (Pixel(s.X + 0.05f, w), Pixel(s.Y + 0.05f, h))));
        bool orders = notes.GroupBy(n => n.Id).All(g => g.First().What == "down" && g.Last().What == "up" && g.Count(n => n.What == "down") == 1 && g.Count(n => n.What == "up") == 1);
        Check(downs.Count == fingers && notes.Select(n => n.Id).Distinct().Count() == fingers && orders && notes.All(n => n.Kind != "error"),
            $"{fingers} fingers: each goes down, moves, lifts");
        Check(places && moves, $"{fingers} fingers: exact pixels");
        Check(notes.Count(n => n.Primary && n.What == "down") == 1, $"{fingers} fingers: one primary");
        var times = notes.Select(n => n.Number("time")).ToList();
        Check(times.SequenceEqual(times.OrderBy(t => t)), $"{fingers} fingers: times rise");
        if (kind == "pointer")
            Check(notes.All(n => n.Number("same") == 1 && n.Number("target") == 1 && n.Number("count") == fingers), $"{fingers} fingers: whole frames, matching messages");
    }

    // Many moves while the game hangs.
    int f = link.Down(0.1f, 0.1f, 0.05f, TouchMode.Automatic);
    link.Flush(); Settle(link); Notes(game);
    Ask(game, "busy 1500");
    Thread.Sleep(50);
    uint most = 0;
    var block = ((HookTouchLink)link).Block;
    for (int i = 0; i < 1000; i++)
    {
        link.Move(f, 0.1f + i * 0.0008f, 0.3f); link.Flush();
        if (i % 10 == 0) Thread.Sleep(1);
        most = Math.Max(most, block.Waiting);
    }
    // Taps made meanwhile are kept.
    for (int i = 0; i < 5; i++)
    {
        int tap = link.Down(0.8f, 0.8f, 0.05f, TouchMode.Automatic); link.Flush(); Thread.Sleep(20);
        link.Up(tap); link.Flush(); Thread.Sleep(20);
    }
    link.Up(f); link.Flush();
    Thread.Sleep(1300); Settle(link);
    var hung = Notes(game, kind);
    Check(most <= 3, $"1000 moves while the game hangs: at most {most} messages wait");
    Check(hung.Count(n => n.What == "down") == 5 && hung.Count(n => n.What == "up") == 6, "5 taps while it hangs all arrive");
    Check(hung.Last(n => n.What == "move" && n.Id == hung.Last(u => u.What == "up").Id).X == Pixel(0.1f + 999 * 0.0008f, w), "the last place is right");

    // Down and up between two looks.
    f = link.Down(0.4f, 0.4f, 0.05f, TouchMode.Automatic); link.Up(f); link.Flush(); Settle(link);
    var quick = Notes(game, kind);
    Check(quick.Count(n => n.What == "down") == 1 && quick.Count(n => n.What == "up") == 1, "a tap within one frame is not lost");

    // While Windows runs the message loop.
    Ask(game, "dialog 500");
    Thread.Sleep(100);
    f = link.Down(0.4f, 0.4f, 0.05f, TouchMode.Automatic); link.Flush(); Settle(link);
    link.Up(f); link.Flush(); Settle(link);
    var modal = Notes(game, kind);
    Check(modal.Count(n => n.What == "down") == 1 && modal.Count(n => n.What == "up") == 1 && modal.All(n => n.Kind != "error"), "touches arrive during a menu or dialog");
    Thread.Sleep(500);

    // Moved window, also to a screen left of or above the main one.
    foreach (var (x, y) in new[] { (400, 200), (Win.GetSystemMetrics(76) + 40, 200), (120, 120) })
    {
        Ask(game, $"move {x} {y}"); Ask(game, "back");
        f = link.Down(0.25f, 0.75f, 0.05f, TouchMode.Automatic); link.Flush(); Settle(link);
        link.Up(f); link.Flush(); Settle(link);
        var moved = Notes(game, kind);
        Check(moved.Count > 1 && moved.All(n => n.X == Pixel(0.25f, w) && n.Y == Pixel(0.75f, h)), $"window moved to {x},{y}: same place");
    }

    if (kind == "touch")
    {
        // A game with room for 10 contacts only.
        Ask(game, "limit 10");
        var many = Enumerable.Range(0, 25).Select(i => link.Down(i / 25f, 0.5f, 0.05f, TouchMode.Automatic)).ToArray();
        link.Flush(); Settle(link);
        for (int i = 0; i < 25; i++) link.Move(many[i], i / 25f, 0.6f);
        link.Flush(); Settle(link);
        foreach (int slot in many) link.Up(slot);
        link.Flush(); Settle(link);
        var parts = Notes(game, kind);
        Check(parts.GroupBy(n => n.Id).Count() == 25 && parts.GroupBy(n => n.Id).All(g => string.Join(' ', g.Select(n => n.What).Distinct()) == "down move up"
            && g.Count(n => n.What == "down") == 1 && g.Count(n => n.What == "up") == 1), "25 fingers in a game that takes 10 at a time");
        Ask(game, "limit 256");
    }

    // XRCade is stopped with two fingers down, then comes back.
    link.Release();
    Thread.Sleep(300); Notes(game);
    var vanishing = Process.Start(new ProcessStartInfo(Environment.ProcessPath, $"hold \"{app}\" \"{dll}\"") { RedirectStandardOutput = true, UseShellExecute = false });
    vanishing.StandardOutput.ReadLine();
    Thread.Sleep(400);
    bool wentDown = Notes(game, kind).Count(n => n.What == "down") == 2;
    var clock = Stopwatch.StartNew();
    vanishing.Kill();
    int lifted = 0;
    Until(() => (lifted += Notes(game, kind).Count(n => n.What == "up")) >= 2);
    Check(wentDown && lifted == 2 && clock.ElapsedMilliseconds < 1300, $"XRCade gone: both fingers lifted after {clock.ElapsedMilliseconds} ms");
    link = Connect();
    Thread.Sleep(300);
    Check(Notes(game, kind).Count == 0, "XRCade is back: nothing pressed by itself");
    f = link.Down(0.5f, 0.5f, 0.05f, TouchMode.Automatic); link.Flush(); Settle(link);
    Check(Notes(game, kind).Count(n => n.What == "down") == 1, "XRCade is back: touches work");
    link.Release();
    Thread.Sleep(200);
    Check(Notes(game, kind).Count(n => n.What == "up") == 1, "XRCade closes: lifted at once");
    link = Connect();

    // Minimised: no window to touch.
    f = link.Down(0.5f, 0.5f, 0.05f, TouchMode.Automatic); link.Flush(); Settle(link);
    Ask(game, "minimize");
    Check(Until(() => !link.IsConnected, 2000) && Notes(game, kind).Count(n => n.What == "up") == 1, "minimised: lifted and not connected");
    link.Up(f); link.Flush();
    Ask(game, "restore"); Ask(game, "back");
    Check(Until(() => link.IsConnected, 2000), "restored: connected again");

    Check(Notes(cover).Count == 0, "the covering window got nothing");
    link.Release();
    Quit(game);
}

Console.WriteLine("--- whole frames, SkipPointerFrameMessages");
{
    var game = Start("skip 120 120");
    var link = Connect(); Notes(game);
    var slots = Enumerable.Range(0, 5).Select(i => link.Down(0.1f + i * 0.1f, 0.5f, 0.05f, TouchMode.Automatic)).ToArray();
    link.Flush(); Settle(link);
    foreach (int s in slots) link.Up(s);
    link.Flush(); Settle(link);
    var notes = Notes(game);
    Check(notes.Count(n => n.What == "down") == 5 && notes.Count(n => n.What == "up") == 5 && notes.All(n => n.Kind != "error"), "5 fingers come once each");
    link.Release(); Quit(game);
}

Console.WriteLine("--- hook first, RegisterTouchWindow later; child window; other modes");
{
    var game = Start("touch 120 120 late child");
    var link = Connect(); Notes(game);
    Check(Ask(game, "register")[0] == "ok", "registered after the hook was loaded");
    int f = link.Down(0.5f, 0.5f, 0.05f, TouchMode.Automatic); link.Flush(); Settle(link);
    link.Up(f); link.Flush(); Settle(link);
    Check(Notes(game).Count(n => n.Kind == "touch") == 2, "WM_TOUCH arrives in the child window");
    link.Release(); Quit(game);

    game = Start("mouse 120 120");
    link = Connect(); Notes(game);
    var (_, _, w, h) = Client(game);
    f = link.Down(0.5f, 0.5f, 0.05f, TouchMode.Mouse); int second = link.Down(0.1f, 0.1f, 0.05f, TouchMode.Mouse);
    link.Flush(); Settle(link);
    link.Move(f, 0.6f, 0.6f); link.Move(second, 0.2f, 0.2f); link.Flush(); Settle(link);
    link.Up(f); link.Up(second); link.Flush(); Settle(link);
    var notes = Notes(game);
    Check(string.Join(' ', notes.Select(n => n.What)) == "move down move move up" && notes[^1].X == Pixel(0.6f, w) && notes[^1].Y == Pixel(0.6f, h),
        "Mouse: one finger is the left button");
    f = link.Down(0.5f, 0.5f, 0.05f, TouchMode.PointerMessages); link.Flush(); Settle(link);
    link.Up(f); link.Flush(); Settle(link);
    Notes(game);
    Check(!game.HasExited, "a game that ignores WM_POINTER goes on");
    link.Release(); Quit(game);

    game = Start("mouse 120 120");
    string plain = Ask(game, "metrics")[0];
    link = Connect();
    Check(Ask(game, "metrics")[0] == plain, "no touch screen is reported unless asked for");
    link.Release();
    link = Connect(screen: true);
    var seen = Ask(game, "metrics")[0].Split(' ').Select(int.Parse).ToArray();
    Check((seen[0] & 0xC1) == 0xC1 && seen[1] >= 40, $"ReportTouchScreen: the game sees a touch screen ({plain} -> {seen[0]} {seen[1]})");
    link.Release(); Quit(game);
}

Console.WriteLine("--- another tool on the same functions");
foreach (string kind in new[] { "touch", "pointer" })
foreach (bool before in new[] { true, false })
{
    var game = Start($"{kind} 120 120");
    if (before) Ask(game, $"load {other}");
    var link = Connect(); Notes(game);
    if (!before) Ask(game, $"load {other}");
    int f = link.Down(0.5f, 0.5f, 0.05f, TouchMode.Automatic); link.Flush(); Settle(link);
    link.Up(f); link.Flush(); Settle(link);
    var notes = Notes(game, kind);
    int calls = int.Parse(Ask(game, "calls other_hook.dll")[0]);
    Check(notes.Count(n => n.What == "down") == 1 && notes.Count(n => n.What == "up") == 1 && notes.All(n => n.Kind != "error"),
        $"{kind}: works with the other hook {(before ? "before" : "after")} ours (it saw {calls} calls)");
    link.Release(); Quit(game);
}

Win.GetCursorPos(out var cursorNow);
Check(cursor.Equals(cursorNow), $"the mouse pointer did not move ({cursor.X},{cursor.Y} -> {cursorNow.X},{cursorNow.Y}; fails too when you move it)");
Check(foreground == Win.GetForegroundWindow(), "the foreground window is the same (fails too when you switch)");

if (system) SystemTest();
Quit(cover);
Console.WriteLine(failures == 0 ? "All checks passed" : $"{failures} checks FAILED");
return failures == 0 ? 0 : 1;

void SystemTest()
{
    Console.WriteLine("--- System: real Windows touches, at the same time as ours");
    Win.GetCursorPos(out var back);
    // Windows takes places relative to the corner of all monitors. A mistake there must not touch
    // another program, so a second window waits at the wrong place.
    int dx = -Win.GetSystemMetrics(76), dy = -Win.GetSystemMetrics(77);
    var guard = dx == 0 && dy == 0 ? null : Start($"pointer {700 + dx - 60} {600 + dy - 60}");
    var guard2 = dx == 0 && dy == 0 ? null : Start($"pointer {700 - dx - 60} {600 - dy - 60}");
    foreach (var g in new[] { guard, guard2 }) if (g != null) { Ask(g, "size 440 360"); Ask(g, "front"); }
    Thread.Sleep(200);
    foreach (string kind in new[] { "touch", "pointer" })
    {
        var game = Start($"{kind} 700 600");
        Ask(game, "front");
        // Of several programs with one name the newest is the game.
        var real = Connect(sys: true); var ours = Connect(); Notes(game);
        Thread.Sleep(300);
        var (_, _, w, h) = Client(game);
        int a = ours.Down(0.2f, 0.2f, 0.05f, TouchMode.Automatic); ours.Flush();
        Thread.Sleep(50);
        int b = real.Down(0.7f, 0.7f, 0.05f, TouchMode.System); real.Flush();
        Thread.Sleep(80);
        real.Move(b, 0.6f, 0.6f); real.Flush(); ours.Move(a, 0.3f, 0.3f); ours.Flush();
        Thread.Sleep(80);
        real.Up(b); real.Flush(); Thread.Sleep(80); ours.Up(a); ours.Flush();
        Thread.Sleep(200);
        var fingers = Notes(game, kind).GroupBy(n => n.Id).ToList();
        var windows = fingers.SingleOrDefault(g => g.Key < 0xE000)?.ToList();
        var mine = fingers.SingleOrDefault(g => g.Key >= 0xE000)?.ToList();
        Check(windows != null && windows[0].What == "down" && windows[0].X == Pixel(0.7f, w) && windows[0].Y == Pixel(0.7f, h) && windows[^1].What == "up" && windows[^1].X == Pixel(0.6f, w),
            $"{kind}: a real touch arrives as before, exact pixels");
        Check(mine != null && mine[0].What == "down" && mine[0].X == Pixel(0.2f, w) && mine[^1].What == "up" && mine[^1].X == Pixel(0.3f, w),
            $"{kind}: ours at the same time");

        var (left, top, _, _) = Client(game);
        a = ours.Down(0.2f, 0.2f, 0.05f, TouchMode.Automatic); ours.Flush(); Thread.Sleep(50);
        Win.SetCursorPos(left + 100, top + 50); Thread.Sleep(50);
        Win.mouse_event(0x2, 0, 0, 0, 0); Thread.Sleep(30); Win.mouse_event(0x4, 0, 0, 0, 0); Thread.Sleep(50);
        ours.Move(a, 0.3f, 0.3f); ours.Flush(); Thread.Sleep(50);
        ours.Up(a); ours.Flush(); Thread.Sleep(50);
        var both = Notes(game);
        Check(both.Count(n => n is { Kind: "mouse", What: "down", X: 100, Y: 50 }) == 1 && both.Count(n => n is { Kind: "mouse", What: "up", X: 100, Y: 50 }) == 1
            && string.Join(' ', both.Where(n => n.Kind == kind).Select(n => n.What)) == "down move up", $"{kind}: the real mouse clicks as before while a finger is down");
        Win.GetCursorPos(out var stayed);
        Check(stayed.X == left + 100 && stayed.Y == top + 50, $"{kind}: and the finger does not move it");

        Ask(game, "back"); Ask(cover, "move 680 580"); Ask(cover, "front");
        Notes(cover);
        b = real.Down(0.5f, 0.5f, 0.05f, TouchMode.System); real.Flush(); Thread.Sleep(80); real.Up(b); real.Flush(); Thread.Sleep(80);
        Check(Logged("another window covers it") && Notes(game, kind).Count == 0 && Notes(cover).Count(n => n.What == "down") == 0, $"{kind}: covered: a warning, and no touch for the window above");
        Ask(cover, "move 90 90");
        real.Release(); ours.Release(); Quit(game);
        lock (logs) logs.Clear();
    }
    foreach (var g in new[] { guard, guard2 }) if (g != null) { Check(Notes(g).Count == 0, "no stray touch"); Quit(g); }
    Win.SetCursorPos(back.X, back.Y);
}

internal sealed record Note(string Kind, long Id, string What, int X, int Y, string Text)
{
    public static Note Parse(string line)
    {
        var p = line.Split(' ');
        return p[0] == "error" || p.Length < 5 ? new Note(p[0], 0, "", 0, 0, line) : new Note(p[0], long.Parse(p[1]), p[2], int.Parse(p[3]), int.Parse(p[4]), line);
    }

    public long Number(string name) => long.Parse(Regex.Match(Text, $@"\b{name}=(\d+)").Groups[1].Value);

    public bool Primary => (Convert.ToInt64(Regex.Match(Text, @" flags=(\w+)").Groups[1].Value, 16) & (Kind == "touch" ? 0x10 : 0x2000)) != 0;
}

internal static class Win
{
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint flags, int x, int y, uint data, nuint extra);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
    public static IntPtr At(int x, int y) => WindowFromPoint(new Point { X = x, Y = y });
}
