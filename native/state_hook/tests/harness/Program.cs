// End-to-end test of the state hook, see StateHookHarness.csproj.
// usage: harness <state_test_app.exe> <xrcade_state_hook.dll> <xrcade_serial_hook.dll>
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xrcade.GameState;
using Xrcade.Serial;
using Vector3 = System.Numerics.Vector3;

string app = Path.GetFullPath(args[0]), dll = Path.GetFullPath(args[1]), serialDll = Path.GetFullPath(args[2]);
int failures = 0;
var logs = new List<string>();
var warnings = new List<string>();
string folder = Path.Combine(AppContext.BaseDirectory, "work");
if (Directory.Exists(folder)) Directory.Delete(folder, true);
Directory.CreateDirectory(folder);
foreach (string name in new[] { "title.level", "songs.level", "stage.level", "score.level", "a1.chart" })
    File.WriteAllText(Path.Combine(folder, name), "x");
const string Exe = "state_test_app.exe";
string profile = Path.Combine(folder, "state_test_app.json");
const string Profile = """
    { "version": 1, "starting_seconds": 3600, "rules": [
      { "match": "*/title.level", "phase": "Attract", "clear": ["song", "stage"] },
      { "match": "*/songs.level", "phase": "SongSelect" },
      { "match": "*/{song}.chart", "when": ["SongSelect"] },
      { "match": "*/stage.level", "when": ["SongSelect"], "phase": "Playing", "count": "stage" },
      { "match": "*/score.level", "phase": "Result" } ] }
    """;

void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
    if (!ok) failures++;
}
GameStateWatcher Watch(string dllPath = null, bool record = false)
{
    lock (logs) { logs.Clear(); warnings.Clear(); }
    return new GameStateWatcher(Exe, new GameStateWatcher.Setup(folder, dllPath ?? dll, record, (line, warning) =>
    {
        lock (logs) (warning ? warnings : logs).Add(line);
        Console.WriteLine($"      {(warning ? "warning" : "log")}: {line}");
    }));
}
int Count(List<string> list) { lock (logs) return list.Count; }
bool Logged(string text) { lock (logs) return logs.Any(l => l.Contains(text)); }
int LoggedCount(string text) { lock (logs) return logs.Count(l => l.Contains(text)); }
bool Warned(string text) { lock (logs) return warnings.Any(l => l.Contains(text)); }
bool Until(Func<bool> done, int ms = 5000)
{
    for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < ms; Thread.Sleep(5))
        if (done()) return true;
    return false;
}
GameStateWatcher.Update last = default;
bool Reaches(GameStateWatcher w, GamePhase phase, int ms = 5000) => Until(() => (w.TryTake(out var u) && (last = u).Phase == phase) || last.Phase == phase, ms);
Process Start()
{
    var p = Process.Start(new ProcessStartInfo(app) { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false });
    p.StandardOutput.ReadLine();
    return p;
}
string Send(Process p, string command, string file)
{
    p.StandardInput.WriteLine($"{command} {(Path.IsPathRooted(file) ? file : Path.Combine(folder, file))}");
    return p.StandardOutput.ReadLine();
}
void Quit(Process p)
{
    p.StandardInput.WriteLine("q");
    p.WaitForExit();
}

// --- No profile: the program is left alone ---
var watcher = Watch();
var game = Start();
Check(Reaches(watcher, GamePhase.Unknown), "no profile: Unknown");
Thread.Sleep(700);
game.Refresh();
Check(SignalRing.Open(game.Id) == null && Logged("no profile"), "no profile: the hook is not loaded");

// --- A profile that appears while the program runs ---
File.WriteAllText(profile, Profile);
Check(Reaches(watcher, GamePhase.Starting) && Until(() => SignalRing.Open(game.Id) != null), "new profile is picked up, hook loaded");
Check(Send(game, "w", "title.level") == "ok" && Reaches(watcher, GamePhase.Attract), "CreateFileW: title");
Check(Send(game, "m", "missing.level") == "error 2", "the last error of a failed open is untouched");
Check(Send(game, "a", "songs.level") == "ok" && Reaches(watcher, GamePhase.SongSelect), "CreateFileA: song list");
Send(game, "w", "a1.chart");
Check(Until(() => { watcher.TryTake(out var u); if (u.Detail != null) last = u; return last.Detail.ContainsKey("song"); }) && (string)last.Detail["song"] == "a1", "song captured");
var delay = Stopwatch.StartNew();
Send(game, "w", "stage.level");
Check(Reaches(watcher, GamePhase.Playing), $"playing, {delay.ElapsedMilliseconds} ms after the file was opened");
Check((long)last.Detail["stage"] == 1, "stage counted");

// --- XRCade restarts while the game runs ---
watcher.Dispose();
last = default;
watcher = Watch();
Check(Reaches(watcher, GamePhase.Playing) && (string)last.Detail["song"] == "a1", "restarted watcher knows where the game is");
Check(Logged("already in"), "the hook is not loaded twice");

// --- Broken profile, then a good one again ---
File.WriteAllText(profile, "{ nonsense");
Check(Reaches(watcher, GamePhase.Unknown) && Until(() => Count(warnings) == 1), "broken profile: Unknown and one warning");
Thread.Sleep(1200);
Check(Count(warnings) == 1, "still one warning");
File.WriteAllText(profile, Profile);
Check(Reaches(watcher, GamePhase.Playing), "repaired profile: the past is read again");

// --- More signals than the ring holds ---
Send(game, "b 30000", "title.level");
Send(game, "w", "score.level");
Check(Reaches(watcher, GamePhase.Result), "the newest signal survives a flood");
var ring = SignalRing.Open(game.Id);
var (calls, average, _, _) = ring.Cost();
Check(average < 5, FormattableString.Invariant($"{calls} calls, {average:0.00} us each"));
ring.Dispose();
Quit(game);
Check(Reaches(watcher, GamePhase.NotRunning), "program gone: NotRunning");

// --- Both hooks in one program ---
bool bothWork = true;
for (int run = 0; run < 5 && bothWork; run++)
{
    game = Start();
    var serial = Task.Run(() => SerialHookInjector.Inject(game.Id, serialDll, out _));
    bothWork = Until(() => SignalRing.Open(game.Id) != null) && serial.Result == SerialHookInjector.Outcome.Injected;
    last = default;
    Send(game, "w", "title.level");
    bothWork &= Reaches(watcher, GamePhase.Attract);
    Quit(game);
    bothWork &= Reaches(watcher, GamePhase.NotRunning);
}
Check(bothWork, "works in a game that also has the serial hook, 5 runs");
Check(Count(warnings) == 1, "no further warnings");
watcher.Dispose();

// --- LED frames ---
const string Leds = """ "leds": { "module": "led_test_driver.dll", "function": "SetLeds", "argument": 2, "offset": 4, "count": 480, "format": "rgbx" }, "rules": """;
string LedsOpen = Leds.Replace("\"format\": \"rgbx\"", "\"format\": \"rgbx\", \"open\": { \"function\": \"OpenLeds\", \"result\": 1 }");
File.WriteAllText(profile, Profile.Replace("\"rules\":", Leds.Trim()));
var ledMemory = new LedReader();
var rgba = new byte[480 * 4];
bool FeedReady(GameStateWatcher w) => Until(() => w.Leds != null) && ledMemory.TryOpen(w.Leds.Pid);
bool FrameIs(GameStateWatcher w, int first) => ledMemory.TryRead(w.Leds.Layout, rgba)
    && Enumerable.Range(0, rgba.Length).All(i => rgba[i] == (i % 4 == 3 ? 255 : (byte)(first + i * 7)));
string Command(Process p, string line)
{
    p.StandardInput.WriteLine(line);
    return p.StandardOutput.ReadLine();
}
double Us(string text) => double.Parse(text, System.Globalization.CultureInfo.InvariantCulture);

watcher = Watch();
game = Start();
Check(Until(() => Logged("waiting for the game to load")), "LEDs: the hook waits for the driver");
Check(watcher.Leds == null, "LEDs: nothing to read yet");
Command(game, "load");
Check(FeedReady(watcher), "LEDs: hooked after the driver was loaded");
Check(!ledMemory.TryRead(watcher.Leds.Layout, rgba), "LEDs: no frame before the game sends one");
string answer = Command(game, "led 3");
Check(answer == "7 -5 arrived 0", $"LEDs: the driver gets every call and its result comes back, also a failure ({answer})");
Check(FrameIs(watcher, 3), "LEDs: all 480 colours exact and in order");
Check(Command(game, "led 90").Contains("arrived") && FrameIs(watcher, 90), "LEDs: the next frame");

Command(game, "unload");
Check(Command(game, "load") == "ok" && Command(game, "led 5").Contains("arrived") && FrameIs(watcher, 5), "LEDs: the game may unload its driver and load it again");

// Frames of one single byte value, read while they are written: a mixed one would be torn.
int whole = 0, torn = 0;
var flood = Task.Run(() => Command(game, "leds 400000"));
while (!flood.IsCompleted)
{
    if (!ledMemory.TryRead(watcher.Leds.Layout, rgba)) continue;
    if (Enumerable.Range(0, rgba.Length).All(i => i % 4 == 3 || rgba[i] == rgba[0])) whole++; else torn++;
}
Check(whole > 100 && torn == 0, $"LEDs: {whole} frames read during a flood, {torn} torn");

// --- LEDs: XRCade restarts ---
ledMemory.Dispose();
watcher.Dispose();
Check(Command(game, "led 1").Contains("arrived"), "LEDs: the game goes on without XRCade");
watcher = Watch();
Check(FeedReady(watcher) && Logged("already in"), "LEDs: a restarted XRCade connects again");
Command(game, "led 77");
Check(FrameIs(watcher, 77), "LEDs: and gets the frames");
using (var hook = LedHook.Open(game.Id))
{
    var (frames, copyUs, copyWorst) = hook.Cost();
    Check(copyUs < 5, FormattableString.Invariant($"LEDs: {frames} frames, {copyUs:0.000} us per copy, {copyWorst:0} us at worst"));
}
double hookedUs = Us(Command(game, "leds 100000"));
Quit(game);
Check(Until(() => watcher.Leds == null), "LEDs: the program is gone, so are its frames");
watcher.Dispose();
ledMemory.Dispose();
game = Start();
Command(game, "load");
double plainUs = Us(Command(game, "leds 100000"));
Console.WriteLine(FormattableString.Invariant($"      whole LED call: {plainUs:0.000} us without the hook, {hookedUs:0.000} us with it"));
Check(hookedUs - plainUs < 5, "LEDs: under 5 us added per call");

// --- LEDs: XRCade starts after the driver was loaded ---
watcher = Watch();
Check(FeedReady(watcher), "LEDs: hooked in a program that already uses its driver");
Command(game, "led 9");
Check(FrameIs(watcher, 9), "LEDs: frames arrive there too");
Quit(game);
watcher.Dispose();
ledMemory.Dispose();

// --- LEDs: a loader hands the game its own function ---
game = Start();
Check(Command(game, "replace") == "ok" && Command(game, "load") == "ok", "LEDs: function replaced");
watcher = Watch();
Check(FeedReady(watcher), "LEDs: the replacement is hooked");
answer = Command(game, "led 21");
Check(answer.StartsWith("100 99 ") && answer.EndsWith(" 2") && FrameIs(watcher, 21), $"LEDs: frames from the replacement, which is still called ({answer})");
answer = Command(game, "bad");
Check(answer == "100 100" && Until(() => Count(warnings) == 1) && watcher.Leds == null, $"LEDs: an unreadable buffer is one warning, the game goes on ({answer})");
Quit(game);
watcher.Dispose();
ledMemory.Dispose();

// --- LEDs: a function that does not exist ---
File.WriteAllText(profile, File.ReadAllText(profile).Replace("SetLeds", "NoSuchThing"));
game = Start();
Command(game, "load");
last = default;
watcher = Watch();
Check(Until(() => Count(warnings) == 1) && Reaches(watcher, GamePhase.Starting), "LEDs: a wrong function name is one warning, phases still work");
Quit(game);
watcher.Dispose();
File.WriteAllText(profile, Profile);

// --- LEDs: no board, the open function fails ---
File.WriteAllText(profile, Profile.Replace("\"rules\":", LedsOpen.Trim()));
watcher = Watch();
game = Start();
Check(Until(() => Logged("waiting for the game to load")), "open: the hook waits for the driver");
Check(Command(game, "loadopen -1") == "1", "open: a failed board open returns the profile's result");
Check(Command(game, "opencalls") == "1" && Command(game, "calls") == "0", "open: the driver's open ran, its LED function did not");
answer = Command(game, "led 3");
Check(answer == "1 1 lost 0" && FeedReady(watcher) && FrameIs(watcher, 3), $"open: frames arrive, the driver is not called ({answer})");
Check(Until(() => Logged("No LED board: XRCade answers in its place.")) && LoggedCount("No LED board: XRCade answers in its place.") == 1,
    "open: the stand-in is logged once");
Check(Command(game, "open 0") == "1" && Command(game, "opencalls") == "2", "open: a later successful open is passed through");
Check(Command(game, "led 5") == "7 -5 arrived 0" && FrameIs(watcher, 5), "open: the driver is called again after a working open");
Quit(game);
Check(Until(() => watcher.Leds == null), "open: the program is gone");
watcher.Dispose();
ledMemory.Dispose();

// --- LEDs: the open function succeeds ---
watcher = Watch();
game = Start();
Check(Until(() => Logged("waiting for the game to load")), "open success: the hook waits for the driver");
Check(Command(game, "loadopen 0") == "1" && Command(game, "opencalls") == "1" && Command(game, "calls") == "0",
    "open success: the driver's result is passed through, no stand-in");
answer = Command(game, "led 7");
Check(answer == "7 -5 arrived 0" && FeedReady(watcher) && FrameIs(watcher, 7), $"open success: the driver is called and frames arrive ({answer})");
Check(Command(game, "calls") == "2", "open success: both LED calls reached the driver");
Check(!Logged("No LED board: XRCade answers in its place."), "open success: no stand-in logged");
Quit(game);
watcher.Dispose();
ledMemory.Dispose();

// --- LEDs: without "open" a failed board open reaches the game unchanged ---
File.WriteAllText(profile, Profile.Replace("\"rules\":", Leds.Trim()));
watcher = Watch();
game = Start();
Check(Command(game, "load") == "ok", "no open: driver loaded");
Check(Command(game, "open -1") == "-5" && Command(game, "open 0") == "1", "no open: the driver's results reach the game unchanged");
Check(FeedReady(watcher) && Command(game, "led 3") == "7 -5 arrived 0" && FrameIs(watcher, 3), "no open: LEDs work as before");
Check(!Logged("No LED board: XRCade answers in its place."), "no open: no stand-in");
Quit(game);
watcher.Dispose();
ledMemory.Dispose();

// --- LEDs: the loader's replacement open function is hooked too ---
File.WriteAllText(profile, Profile.Replace("\"rules\":", LedsOpen.Trim()));
watcher = Watch();
game = Start();
Check(Command(game, "replace") == "ok" && Until(() => Logged("waiting for the game to load")), "open replacement: the hook waits");
Check(Command(game, "load") == "ok" && FeedReady(watcher), "open replacement: hooked");
Check(Command(game, "open 0") == "1" && Command(game, "replaced") == "0 1", "open replacement: success is passed through");
answer = Command(game, "led 21");
Check(answer.StartsWith("100 99 ") && answer.EndsWith(" 2") && Command(game, "replaced") == "2 1", $"open replacement: the replacement LED function is called ({answer})");
Check(Command(game, "open -1") == "1" && Command(game, "replaced") == "2 2", "open replacement: failure turns the stand-in on");
answer = Command(game, "led 22");
Check(answer == "1 1 lost 2" && Command(game, "replaced") == "2 2", $"open replacement: the stand-in answers without the replacement ({answer})");
Check(Command(game, "open 0") == "1" && Command(game, "led 23").StartsWith("100 99 "), "open replacement: a working open brings the replacement back");
Quit(game);
watcher.Dispose();
ledMemory.Dispose();

// --- LEDs: the stand-in stays active without XRCade and after it restarts ---
watcher = Watch();
game = Start();
Check(Until(() => Logged("waiting for the game to load")), "stand-in: the hook waits");
Check(Command(game, "loadopen -1") == "1" && FeedReady(watcher), "stand-in: active");
Check(Command(game, "led 3") == "1 1 lost 0" && FrameIs(watcher, 3), "stand-in: frames arrive");
Check(Until(() => Logged("No LED board: XRCade answers in its place.")), "stand-in: logged once");
watcher.Dispose();
ledMemory.Dispose();
Check(Command(game, "led 4") == "1 1 lost 0", "stand-in: stays active after XRCade closed");
watcher = Watch();
Check(FeedReady(watcher), "stand-in: a restarted XRCade connects");
Check(Until(() => Logged("No LED board: XRCade answers in its place.")) && LoggedCount("No LED board: XRCade answers in its place.") == 1,
    "stand-in: a restarted XRCade sees it and logs once");
Check(Command(game, "led 4") == "1 1 lost 0" && FrameIs(watcher, 4), "stand-in: still answers without the driver");
Check(Command(game, "open 0") == "1" && Command(game, "led 5") == "7 -5 arrived 0" && FrameIs(watcher, 5),
    "stand-in: a successful open calls the driver again");
Quit(game);
watcher.Dispose();
ledMemory.Dispose();

// --- LEDs: an open before the hook arrived leaves no stand-in ---
game = Start();
Check(Command(game, "load") == "ok", "open before hook: driver loaded");
Check(Command(game, "open -1") == "-5", "open before hook: the driver's failure reaches the game");
watcher = Watch();
Check(FeedReady(watcher), "open before hook: LEDs hooked");
answer = Command(game, "led 9");
Check(answer == "7 -5 arrived 0" && FrameIs(watcher, 9) && !Logged("No LED board: XRCade answers in its place."),
    $"open before hook: the driver is called as today ({answer})");
Quit(game);
watcher.Dispose();
ledMemory.Dispose();

// --- LEDs: a hook from an older XRCade gets no open function, but keeps the LEDs ---
game = Start();
Check(Command(game, "load") == "ok", "old DLL: driver loaded");
var oldInjected = SerialHookInjector.Inject(game.Id, dll, out _);
LedHook oldHook = null;
bool oldReady = oldInjected == SerialHookInjector.Outcome.Injected && Until(() => (oldHook = LedHook.Open(game.Id)) != null, 2000);
if (oldReady)
{
#pragma warning disable CA1416 // the harness runs on Windows only
    using var oldMap = MemoryMappedFile.OpenExisting(LedHook.MapName(game.Id), MemoryMappedFileRights.ReadWrite);
    using var oldView = oldMap.CreateViewAccessor();
#pragma warning restore CA1416
    oldView.Write(28, 1u);
}
oldHook?.Dispose();
watcher = Watch();
Check(oldReady && Until(() => Logged("older XRCade")) && LoggedCount("older XRCade") == 1, "old DLL: one line about the ignored open function");
Check(FeedReady(watcher) && watcher.Leds.Layout.Open == null, "old DLL: the layout without open is used");
Check(Command(game, "open -1") == "-5", "old DLL: the open function is not hooked");
Check(Command(game, "led 11") == "7 -5 arrived 0" && FrameIs(watcher, 11), "old DLL: the LEDs still work");
Check(Count(warnings) == 0, "old DLL: no warning");
Quit(game);
Check(Until(() => watcher.Leds == null), "old DLL: program gone");
watcher.Dispose();
ledMemory.Dispose();
File.WriteAllText(profile, Profile);

// --- LEDs: one function for many things, only one command carries colours ---
string LampProfile(int offset, string when) => Profile.Replace("\"rules\":", $$"""
    "leds": { "module": "led_test_driver.dll", "function": "SetLamps", "argument": 3, "offset": {{offset}}, "count": 2, "layout": "planar"{{when}} }, "rules":
    """.Trim());
const string OnlySeven = """, "when": { "argument": 2, "value": 7, "bits": 8 } """;
File.WriteAllText(profile, LampProfile(2, OnlySeven));
game = Start();
Command(game, "load");
watcher = Watch();
var top = new Lamps();
Vector3 red = Vector3.UnitX, blue = Vector3.UnitZ, green = Vector3.UnitY;
bool Shows(Vector3? p1, Vector3? p2) { top.Update(watcher.Leds); return top[0] == p1 && top[1] == p2; }
Check(Until(() => watcher.Leds != null) && Shows(null, null), "lamps: hooked, no colour yet");
Check(Command(game, "lamps 3 9 9 9 9 9 9 9 9") == "arrived" && Shows(null, null), "lamps: another command first is ignored");
Check(Command(game, "lamps 7 252 0 255 0 0 0 0 255") == "arrived" && Shows(red, blue), "lamps: the command arrives in spite of garbage in its register, planar");
bool passed = true;
for (int other = 0; other < 256; other++)
    if (other != 7) passed &= Command(game, $"lamps {other} 1 2 3 4 5 6 7 8") == "arrived";
Check(passed && Shows(red, blue), "lamps: the other 255 commands reach the game's driver and change nothing");
using (var hook = LedHook.Open(game.Id))
    Check(hook.Cost().Calls == 1, $"lamps: {hook.Cost().Calls} of 257 calls copied");
Check(Command(game, "nulllamps 7") == "arrived" && Shows(red, blue) && Count(warnings) == 0, "lamps: a null buffer is harmless");
Check(Command(game, "lamps 7 252 0 0 255 255 0 0 0") == "arrived" && Shows(green, red), "lamps: the next colour");

watcher.Dispose();
top.Dispose();
Command(game, "lamps 7 252 0 0 0 0 255 255 0");
Command(game, "lamps 8 1 1 1 1 1 1 1 1");
watcher = Watch();
top = new Lamps();
Check(Until(() => watcher.Leds != null) && Shows(blue, green), "lamps: a restarted XRCade has the last colour at once, also one sent while it was closed");

File.WriteAllText(profile, LampProfile(1, OnlySeven));
Check(Until(() => watcher.Leds is { Layout.Offset: 1 }), "lamps: the changed layout is taken over");
Check(Shows(null, null), "lamps: bytes of the old layout are not shown");
Command(game, "lamps 7 252 255 0 0 0 0 255 0");
Check(Shows(red, blue), "lamps: frames with the new layout");
File.WriteAllText(profile, LampProfile(2, ""));
Check(Until(() => watcher.Leds is { Layout.When: null }) && Command(game, "lamps 200 0 0 0 255 255 0 0 0") == "arrived" && Shows(green, red), "lamps: without a condition every call counts");
Quit(game);
Check(Until(() => watcher.Leds == null) && Count(warnings) == 0, "lamps: program gone, no warnings");
watcher.Dispose();
top.Dispose();
File.WriteAllText(profile, Profile);

// --- Recording ---
watcher = Watch(record: true);
game = Start();
Until(() => SignalRing.Open(game.Id) != null);
Send(game, "w", "title.level");
last = default;
Reaches(watcher, GamePhase.Attract);
Quit(game);
Reaches(watcher, GamePhase.NotRunning);
watcher.Dispose();
string recorded = File.ReadAllText(Path.Combine(folder, "state_test_app.signals.log"));
Check(recorded.Contains("/title.level  -> Attract"), "recording shows path and phase");

// --- Missing DLL ---
last = default;
watcher = Watch(Path.Combine(folder, "nothing.dll"));
game = Start();
Check(Reaches(watcher, GamePhase.Unknown), "missing DLL: Unknown");
Thread.Sleep(1200);
Check(Count(warnings) == 1, "missing DLL: one warning");
Quit(game);
watcher.Dispose();

// --- Watched functions ---
const string Watches = """
    "watches": [
      { "name": "one", "module": "watch_test_driver.dll", "function": "One", "arguments": [ { "name": "v", "index": 1, "type": "u32" } ] },
      { "name": "last", "module": "watch_test_driver.dll", "function": "One", "keep": "latest", "arguments": [ { "name": "v", "index": 1, "type": "u32" } ] },
      { "name": "unsigned", "module": "watch_test_driver.dll", "function": "Unsigned", "arguments": [
          { "name": "a", "index": 1, "type": "u8" }, { "name": "b", "index": 2, "type": "u16" },
          { "name": "c", "index": 3, "type": "u32" }, { "name": "d", "index": 4, "type": "u64" } ] },
      { "name": "signed", "module": "watch_test_driver.dll", "function": "Signed", "arguments": [
          { "name": "a", "index": 1, "type": "i8" }, { "name": "b", "index": 2, "type": "i16" },
          { "name": "c", "index": 3, "type": "i32" }, { "name": "d", "index": 4, "type": "i64" } ] },
      { "name": "lamp", "module": "watch_test_driver.dll", "function": "Lamp", "arguments": [
          { "name": "id", "index": 1, "type": "u8" }, { "name": "data", "index": 2, "type": "bytes", "size": 64 } ] },
      { "name": "seven", "module": "watch_test_driver.dll", "function": "Lamp", "when": { "argument": 1, "value": 7, "bits": 8 },
          "arguments": [ { "name": "data", "index": 2, "type": "bytes", "size": 2 } ] },
      { "name": "say", "module": "watch_test_driver.dll", "function": "Say", "arguments": [
          { "name": "text", "index": 1, "type": "text" }, { "name": "wide", "index": 2, "type": "wtext", "size": 100 },
          { "name": "tag", "index": 3, "type": "u32" } ] }
    ], "rules":
    """;
string watching = Profile.Replace("\"rules\":", Watches.Trim());
string[] allWatches = { "one", "last", "unsigned", "signed", "lamp", "seven", "say" };
var got = new List<GameStateWatcher.Call>();
List<GameStateWatcher.Call> Of(string name) => got.Where(c => c.Name == name).ToList();
// Everything that arrives within a few reading intervals.
void Drain(GameStateWatcher w, int ms = 200)
{
    for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < ms; Thread.Sleep(10))
        w.TakeCalls(got, 100000);
}
bool Watching(GameStateWatcher w, params string[] names) => Until(() => names.All(w.IsWatching));
bool Ints(GameStateWatcher.Call call, params long[] expected) => call.Values.Cast<long>().SequenceEqual(expected);

File.WriteAllText(profile, watching);
watcher = Watch();
game = Start();
Check(Until(() => Logged("waits for the game to load")) && !watcher.IsWatching("one"), "watch: waits for the module");
Command(game, "wload");
Check(Watching(watcher, allWatches), "watch: all hooked after the module was loaded");

got.Clear();
Check(Command(game, "one 41") == "ok", "watch: the call and its result are passed on");
Drain(watcher);
Check(Of("one").Count == 1 && Ints(Of("one")[0], 41) && Of("last").Count == 1 && Ints(Of("last")[0], 41), "watch: one argument, two watches on one function");
got.Clear();
Check(Command(game, "unsigned 200 60000 4000000000 123456789012345") == "ok", "watch: unsigned call passed on");
Check(Command(game, "signed -2 -3000 -100000 -5000000000") == "ok", "watch: signed call passed on");
Drain(watcher);
Check(Of("unsigned").Count == 1 && Ints(Of("unsigned")[0], 200, 60000, 4000000000, 123456789012345), "watch: u8, u16, u32, u64 without the garbage above them");
Check(Of("signed").Count == 1 && Ints(Of("signed")[0], -2, -3000, -100000, -5000000000), "watch: i8, i16, i32, i64 keep their sign");

got.Clear();
Check(Command(game, "lamp 3 10") == "ok" && Command(game, "lamp 7 100") == "ok", "watch: buffers passed on");
Drain(watcher);
Check(Of("lamp").Count == 2 && (long)Of("lamp")[0].Values[0] == 3 && ((byte[])Of("lamp")[0].Values[1]).SequenceEqual(Enumerable.Range(10, 64).Select(i => (byte)i))
    && ((byte[])Of("lamp")[1].Values[1]).SequenceEqual(Enumerable.Range(100, 64).Select(i => (byte)i)), "watch: 64 bytes exact, in the order of the calls");
Check(Of("seven").Count == 1 && ((byte[])Of("seven")[0].Values[0]).SequenceEqual(new byte[] { 100, 101 }), "watch: \"when\" picks the call of the second watch");

got.Clear();
foreach (string command in new[] { "say", "long", "edge", "nulls", "badptr" })
    Check(Command(game, command) == "ok", $"watch: \"{command}\" passed on");
Drain(watcher);
var said = Of("say");
Check(said.Count == 5 && (string)said[0].Values[0] == "h\u00e9llo" && (string)said[0].Values[1] == "w\u00efde \u2603", "watch: utf8 and utf16 texts");
Check((string)said[1].Values[0] == new string('a', 256) && (string)said[1].Values[1] == new string('b', 100), "watch: long texts are cut at their size");
Check((string)said[2].Values[0] == "end" && (string)said[2].Values[1] == "end", "watch: a text at the end of readable memory");
Check(said[3].Values[0] == null && said[3].Values[1] == null && (long)said[3].Values[2] == 4, "watch: null pointers give null");
Check(said[4].Values[0] == null && said[4].Values[1] == null && (long)said[4].Values[2] == 5, "watch: unreadable pointers give null");
var lampCalls = Of("lamp");
Check(lampCalls.Count == 2 && lampCalls.All(c => c.Values[1] == null), "watch: null and half readable buffers give null");

got.Clear();
for (int i = 1; i <= 5; i++) Command(game, $"one {i}");
Thread.Sleep(200);
watcher.TakeCalls(got, 100000);
Check(Of("one").Select(c => (long)c.Values[0]).SequenceEqual(new long[] { 1, 2, 3, 4, 5 }), "watch: \"all\" keeps every call");
Check(Of("last").Count == 1 && Ints(Of("last")[0], 5), "watch: \"latest\" keeps the newest");

// Four threads, fewer calls than the ring holds: nothing may be lost.
bool Consistent(GameStateWatcher.Call c)
{
    long t = (long)c.Values[0], i = (long)c.Values[1];
    return (long)c.Values[2] == (uint)~i && (long)c.Values[3] == (t << 32 | i);
}
bool InOrder(List<GameStateWatcher.Call> calls) => calls.GroupBy(c => (long)c.Values[0]).All(g => g.Select(c => (long)c.Values[1]).SequenceEqual(g.Select(c => (long)c.Values[1]).OrderBy(v => v)));
got.Clear();
Check(Command(game, "spam 4 200") == "ok", "watch: 800 calls from 4 threads passed on");
Thread.Sleep(300);
watcher.TakeCalls(got, 256);
Check(got.Count == 256, $"watch: at most 256 of a watch per take ({got.Count})");
Drain(watcher);
var spam = Of("unsigned");
Check(spam.Count == 800 && spam.All(Consistent) && InOrder(spam) && watcher.LostCalls("unsigned") == 0, $"watch: 800 of 800 arrive whole and in order per thread ({spam.Count}, {watcher.LostCalls("unsigned")} lost)");

// Far more than the ring holds: what is missing is counted.
got.Clear();
Check(Command(game, "spam 4 50000") == "ok", "watch: flood passed on");
Drain(watcher, 500);
Command(game, "unsigned 9 0 4294967295 38654705664");
Drain(watcher);
spam = Of("unsigned");
long lost = watcher.LostCalls("unsigned");
Check(spam.All(Consistent) && lost > 0 && spam.Count + lost == 200001, $"watch: flood, {spam.Count} read and {lost} counted as lost, none torn");

// --- Watches: XRCade goes away and comes back ---
watcher.Dispose();
var closed = WatchHook.Open(game.Id);
long copied = closed.Cost().Calls;
for (int i = 100; i < 110; i++) Check(Command(game, $"one {i}") == "ok", $"watch: call {i} without XRCade");
Check(Command(game, "spam 4 1000") == "ok", "watch: the game goes on without XRCade");
Check(closed.Cost().Calls >= copied + 4010, "watch: and its calls still go into the ring");
closed.Dispose();
watcher = Watch();
got.Clear();
Check(Watching(watcher, allWatches), "watch: a restarted XRCade connects again");
Drain(watcher);
Check(got.Count == 0, $"watch: nothing old arrives ({got.Count})");
Command(game, "one 200");
Drain(watcher);
Check(Of("one").Count == 1 && Ints(Of("one")[0], 200) && watcher.LostCalls("one") == 0, "watch: new calls arrive");

// --- Watches: two readers with their own lists, and a profile that changes ---
const string Extra = """{ "name": "extra", "module": "watch_test_driver.dll", "function": "Signed", "arguments": [ { "name": "d", "index": 4, "type": "i64" } ] }""";
var second = Watch();
second.SetExtraWatches(new[] { WatchSpec.Parse(Extra) });
Check(Watching(second, "extra", "one") && Watching(watcher, "one"), "watch: a second reader adds its own");
got.Clear();
Command(game, "signed 1 2 3 4");
var others = new List<GameStateWatcher.Call>();
Drain(watcher);
second.TakeCalls(others, 100);
Check(Of("signed").Count == 1 && others.Count(c => c.Name == "extra" && Ints(c, 4)) == 1, "watch: both get their calls");
second.Dispose();
File.WriteAllText(profile, Profile);
Check(Until(() => !watcher.IsWatching("one")), "watch: removed from the profile");
Thread.Sleep(700);
got.Clear();
Command(game, "one 300");
Drain(watcher);
Check(got.Count == 0, "watch: and no more calls");
Quit(game);
watcher.Dispose();

// --- Watches that a cabinet brings, without a profile file ---
File.Delete(profile);
watcher = Watch();
watcher.SetExtraWatches(new[] { WatchSpec.Parse(Extra) });
game = Start();
Command(game, "wload");
last = default;
Check(Watching(watcher, "extra") && Reaches(watcher, GamePhase.Unknown), "watch without a profile: hooked, phase Unknown");
got.Clear();
Command(game, "signed 1 2 3 -4");
Drain(watcher);
Check(got.Count == 1 && Ints(got[0], -4), "watch without a profile: the call arrives");
watcher.SetExtraWatches(new[] { WatchSpec.Parse(Extra), WatchSpec.Parse("""{ "name": "gone", "module": "watch_test_driver.dll", "function": "Nothing" }""") });
Check(Until(() => Count(warnings) == 1) && Logged("no profile"), "watch: a wrong function name is one warning");
Thread.Sleep(700);
Check(Count(warnings) == 1 && !watcher.IsWatching("gone") && watcher.IsWatching("extra"), "watch: the others go on");

// --- Watches: cost ---
using (var hook = WatchHook.Open(game.Id))
{
    Command(game, "spam 1 100000");
    var (before, _, _) = hook.Cost();
    watcher.SetExtraWatches(new[] { WatchSpec.Parse("""{ "name": "u", "module": "watch_test_driver.dll", "function": "Unsigned", "arguments": [ { "name": "d", "index": 4, "type": "u64" } ] }""") });
    Watching(watcher, "u");
    Command(game, "spam 1 100000");
    var (after, each, slowest) = hook.Cost();
    Check(after - before == 100000 && each < 5, FormattableString.Invariant($"watch: {after} calls, {each:0.000} us each, {slowest:0} us at worst"));
}
Quit(game);
watcher.Dispose();

// --- LEDs that a cabinet brings ---
var cabinetLeds = GameProfile.ParseLeds("""{ "module": "led_test_driver.dll", "function": "SetLeds", "argument": 2, "offset": 4, "count": 480, "format": "rgbx" }""");
watcher = Watch();
watcher.SetExtraLeds(cabinetLeds);
game = Start();
Command(game, "load");
last = default;
Check(FeedReady(watcher) && Reaches(watcher, GamePhase.Unknown), "no profile file, layout from the cabinet, colours read: hooked, phase Unknown");
Check(Command(game, "led 3") == "7 -5 arrived 0" && FrameIs(watcher, 3), "no profile file, layout from the cabinet, colours read: frame");
Check(Count(warnings) == 0, "no profile file, layout from the cabinet: no warnings");
File.WriteAllText(profile, Profile);
Check(Reaches(watcher, GamePhase.Starting) && FeedReady(watcher), "cabinet layout: a profile without leds keeps it");
Check(Command(game, "led 11").Contains("arrived") && FrameIs(watcher, 11), "cabinet layout: frames arrive with a profile without leds");
var zeroOffset = GameProfile.ParseLeds("""{ "module": "led_test_driver.dll", "function": "SetLeds", "argument": 2, "offset": 0, "count": 480, "format": "rgbx" }""");
watcher.SetExtraLeds(zeroOffset);
Check(Until(() => watcher.Leds is { Layout.Offset: 0 }) && Command(game, "led 5").Contains("arrived")
    && ledMemory.TryRead(watcher.Leds.Layout, rgba) && rgba[0] == 0xE0 && rgba[1] == 1 && rgba[4] == 5,
    "cabinet layout: a changed definition is taken over");
watcher.SetExtraLeds(null);
Check(Until(() => watcher.Leds == null), "cabinet layout: a removed definition stops the colours");
watcher.SetExtraLeds(zeroOffset);
Check(FeedReady(watcher), "cabinet layout: a definition added again is used");
File.WriteAllText(profile, Profile.Replace("\"rules\":", Leds.Trim()));
Check(Until(() => watcher.Leds is { Layout.Offset: 4 }) && Reaches(watcher, GamePhase.Starting),
    "profile leds win: the profile's layout replaces the cabinet's");
Check(Command(game, "led 17").Contains("arrived") && FrameIs(watcher, 17), "profile leds win: frames with the profile's layout");
File.WriteAllText(profile, Profile);
Check(Until(() => watcher.Leds is { Layout.Offset: 0 }) && Reaches(watcher, GamePhase.Starting),
    "cabinet layout: a profile that loses leds falls back to the cabinet's");
File.WriteAllText(profile, "{ nonsense");
Check(Reaches(watcher, GamePhase.Unknown) && Count(warnings) == 1 && Warned("cannot be used") && Until(() => watcher.Leds is { Layout.Offset: 0 }),
    "cabinet layout: an unusable profile keeps the cabinet's");
Check(Command(game, "led 21").Contains("arrived") && ledMemory.TryRead(watcher.Leds.Layout, rgba) && rgba[4] == 21,
    "cabinet layout: colours still arrive with an unusable profile");
Quit(game);
watcher.Dispose();
ledMemory.Dispose();
File.WriteAllText(profile, Profile);

// --- LEDs and a watch on the same function ---
File.WriteAllText(profile, Profile.Replace("\"rules\":", Leds.Trim().Replace("\"rules\":", "") + """
     "watches": [ { "name": "frames", "module": "led_test_driver.dll", "function": "SetLeds", "arguments": [
        { "name": "board", "index": 1, "type": "i32" }, { "name": "head", "index": 2, "type": "bytes", "size": 8 } ] } ], "rules":
    """));
watcher = Watch();
game = Start();
Command(game, "load");
Check(FeedReady(watcher) && Watching(watcher, "frames"), "LEDs and a watch: both hooked on one function");
got.Clear();
answer = Command(game, "led 33");
Drain(watcher);
Check(answer == "7 -5 arrived 0" && FrameIs(watcher, 33), $"LEDs and a watch: the driver is called once per call, colours arrive ({answer})");
var sent = Of("frames");
Check(sent.Count == 2 && (long)sent[0].Values[0] == 0 && (long)sent[1].Values[0] == -1
    && ((byte[])sent[0].Values[1]).SequenceEqual(new byte[] { 0xE0, 1, 0, 0, 33, 40, 47, 54 }), "LEDs and a watch: the watch gets both calls");
Quit(game);
watcher.Dispose();
ledMemory.Dispose();
File.WriteAllText(profile, Profile);

// --- LEDs: an open called right after LoadLibrary is hooked on every run ---
var openLayout = GameProfile.Parse(Profile.Replace("\"rules\":", LedsOpen.Trim())).Leds;
int caught = 0;
for (int run = 0; run < 50; run++)
{
    var proc = Start();
    var outcome = SerialHookInjector.Inject(proc.Id, dll, out _);
    for (int retry = 0; retry < 20 && outcome == SerialHookInjector.Outcome.NotReady; retry++)
    {
        Thread.Sleep(10);
        outcome = SerialHookInjector.Inject(proc.Id, dll, out _);
    }
    LedHook hook = null;
    bool ready = outcome == SerialHookInjector.Outcome.Injected && Until(() => (hook = LedHook.Open(proc.Id)) != null, 2000);
    bool waiting = ready && hook.Request(openLayout) && Until(() => hook.Current == LedHook.State.Waiting, 2000);
    if (waiting)
    {
        string opened = Command(proc, "loadopen -1");
        string led = Command(proc, "led 3");
        if (opened == "1" && led == "1 1 lost 0") caught++;
    }
    hook?.Dispose();
    Quit(proc);
}
Check(caught == 50, $"LEDs: an open right after LoadLibrary is caught in {caught} of 50 runs");

Console.WriteLine(failures == 0 ? "All checks passed" : $"{failures} checks FAILED");
return failures;

/// <summary>The colours of two lamps as a cabinet reads them; null until the game sends some.</summary>
sealed class Lamps : IDisposable
{
    private readonly LedReader _reader = new();
    private readonly byte[] _rgba = new byte[8];
    private LedFeed _feed;
    private bool _read;

    public Vector3? this[int lamp] => _read ? new Vector3(_rgba[lamp * 4], _rgba[lamp * 4 + 1], _rgba[lamp * 4 + 2]) / 255f : null;

    public void Update(LedFeed feed)
    {
        if (feed != _feed)
        {
            _reader.Dispose();
            (_feed, _read) = (feed, false);
        }
        if (feed != null && _reader.TryOpen(feed.Pid))
            _read |= _reader.TryRead(feed.Layout, _rgba);
    }

    public void Dispose() => _reader.Dispose();
}
