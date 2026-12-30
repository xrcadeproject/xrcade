using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Xrcade.GameState;

int failures = 0;
void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
    if (!ok) failures++;
}
string Local(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, name));
GameSignal Open(string path) => new("file_open", path, DateTime.Now);
void Rejects(string json, string expected, string what)
{
    try { GameProfile.Parse(json); Check(false, what + " (accepted)"); }
    catch (FormatException e) { Check(e.Message.Contains(expected), $"{what}: {e.Message}"); }
}
GameProfile Rules(string rules) => GameProfile.Parse($$"""{ "version": 1, "rules": [ {{rules}} ] }""");

// --- One evening with the example profile ---
const string Root = "D:/Game/Content/";
var example = GameProfile.Parse(Local("example.json"));
var t = new PhaseTracker(example);
const double Old = 1000;
void Step(string file, GamePhase expected, string what)
{
    t.Feed(Open(Root + file));
    Check(t.PhaseAt(Old) == expected, $"{what}: {t.PhaseAt(Old)}");
}
Check(t.PhaseAt(5) == GamePhase.Starting, "young game is starting");
Check(t.PhaseAt(Old) == GamePhase.Unknown, "old game without a match is unknown");
Check(!t.Feed(Open("C:/Windows/System32/some.dll")) && t.PhaseAt(5) == GamePhase.Starting, "unrelated file changes nothing");
Step("Levels/Title.level", GamePhase.Attract, "title");
Step("Levels/Stage.level", GamePhase.Attract, "stage level in the demo is not playing");
Step("Levels/Login.level", GamePhase.Menu, "login");
Step("Levels/Stage.level", GamePhase.Menu, "stage level loaded for the preview is not playing");
Step("Levels/SongList.level", GamePhase.SongSelect, "song list");
Step("Songs/A01/A01_02.chart", GamePhase.SongSelect, "preview keeps the phase");
Check((string)t.Detail["song"] == "A01" && (string)t.Detail["difficulty"] == "02", "song and difficulty captured");
Step("Levels/Stage.level", GamePhase.Playing, "song starts");
Check((long)t.Detail["stage"] == 1, "first stage counted");
Step("Levels/Score.level", GamePhase.Result, "result");
Check((string)t.Detail["song"] == "A01", "result still knows the song");
Step("Levels/SongList.level", GamePhase.SongSelect, "second song list");
Step("Levels/Stage.level", GamePhase.Playing, "second song");
Check((long)t.Detail["stage"] == 2, "second stage counted");
Step("Levels/Score.level", GamePhase.Result, "second result");
Step("Levels/Title.level", GamePhase.Attract, "back to the title");
Check(t.Detail.Count == 0, "title clears the detail");
Step("Songs/A01/A01_02.chart", GamePhase.Attract, "song file outside \"when\"");
Check(t.Detail.Count == 0, "\"when\" keeps the detail empty");
Step("Levels/ServiceMenu.level", GamePhase.Unknown, "service menu is unknown");
Check(t.PhaseAt(5) == GamePhase.Unknown, "a rule's Unknown beats starting");

// --- Matching ---
bool Matches(string pattern, string path) =>
    new PhaseTracker(Rules($$"""{ "match": {{JsonSerializer.Serialize(pattern)}}, "phase": "Menu" }""")).Feed(Open(path));
Check(Matches("*/map/title.x", "D:/Game/Map/TITLE.x"), "case does not matter");
Check(Matches(@"*\Map\Title.x", "D:/Map/Title.x"), "backslashes in a pattern");
Check(!Matches("*/Title.x", "D:/SubTitle.x"), "the slash has to match");
Check(!Matches("*/Title.x", "D:/Title.x.bak"), "the end has to match");
Check(!Matches("*/a.b", "D:/aXb"), "a dot is a dot");
Check(Matches("*/s?.x", "D:/s1.x") && !Matches("*/s?.x", "D:/s12.x"), "? is one character");
Check(!Matches("*/{name}.x", "D:/") && Matches("*/{name}.x", "D:/q.x"), "{name} is not empty");
var first = new PhaseTracker(Rules("""
    { "match": "*.x", "phase": "Menu" }, { "match": "*/a.x", "phase": "Result", "detail": { "no": "1" } },
    { "match": "*/a.x", "detail": { "yes": "1" } }
    """));
first.Feed(Open("D:/a.x"));
Check(first.PhaseAt(Old) == GamePhase.Menu && first.Detail.Keys.SequenceEqual(new[] { "yes" }), "first phase wins, detail rules all apply");

// --- Broken profiles ---
Rejects("", "", "empty file");
Rejects("""{ "version": 2, "rules": [] }""", "version", "newer version");
Rejects("""{ "version": 1, "rules": [] }""", "rules", "no rules");
Rejects("""{ "version": 1, "rules": [ { "match": "*", "phase": "Dancing" } ] }""", "Dancing", "unknown phase");
Rejects("""{ "version": 1, "rules": [ { "match": "*", "phase": "5" } ] }""", "5", "phase as a number");
Rejects("""{ "version": 1, "rules": [ { "phase": "Menu" } ] }""", "match", "no match");
Rejects("""{ "version": 1, "rules": [ { "match": "*", "fase": "Menu" } ] }""", "fase", "misspelt key");
Rejects("""{ "version": 1, "rules": [ { "match": "*" } ] }""", "no effect", "rule without effect");
Rejects("""{ "version": 1, "rules": [ { "match": "{Bad Name}" } ] }""", "Bad Name", "bad capture name");
Rejects("""{ "version": 1, "rules": [ { "signal": "smell", "match": "*", "phase": "Menu" } ] }""", "smell", "unknown signal");

// --- LED function ---
Check(example.Leds == new LedLayout("led_driver.dll", "SetLeds", 2, 4, 480, "rgbx") && example.Leds.Bytes == 1920, "LED function read");
Check(Rules("""{ "match": "*", "phase": "Menu" }""").Leds == null, "no LED function is fine");
void RejectsLeds(string leds, string expected, string what) =>
    Rejects($$"""{ "version": 1, "leds": { {{leds}} }, "rules": [ { "match": "*", "phase": "Menu" } ] }""", expected, what);
RejectsLeds(""" "function": "F", "count": 1 """, "module", "LEDs without a module");
RejectsLeds(""" "module": "C:/a/b.dll", "function": "F", "count": 1 """, "module", "module with a folder");
RejectsLeds(""" "module": "b.dll", "count": 1 """, "function", "LEDs without a function");
RejectsLeds(""" "module": "b.dll", "function": "F", "count": 1, "argument": 5 """, "argument", "fifth argument");
RejectsLeds(""" "module": "b.dll", "function": "F", "count": 1, "offset": -1 """, "offset", "negative offset");
RejectsLeds(""" "module": "b.dll", "function": "F", "count": 0 """, "count", "no LEDs");
RejectsLeds(""" "module": "b.dll", "function": "F", "count": 1025, "format": "rgbx" """, "count", "too many LEDs");
foreach (string format in new[] { "rg", "rgxx", "rrgb", "rgba", "" })
    RejectsLeds($$""" "module": "b.dll", "function": "F", "count": 1, "format": "{{format}}" """, "format", $"format \"{format}\"");
var cabinetLeds = GameProfile.ParseLeds("""{ "module": "led_driver.dll", "function": "SetLeds", "argument": 2, "offset": 4, "count": 480, "format": "rgbx" }""");
Check(cabinetLeds == example.Leds, "a cabinet's LED description reads like the profile's");
Check(GameProfile.ParseLeds("""{ "module": "b.dll", "function": "F", "count": 1 }""") == new LedLayout("b.dll", "F", 1, 0, 1, "rgb"),
    "LED description defaults");
var describedLeds = GameProfile.ParseLeds("""{ "module": "b.dll", "function": "F", "count": 1, "layout": "planar", "when": { "argument": 2, "value": 7, "bits": 8 } }""");
Check(describedLeds.Planar && describedLeds.When == new LedCondition(2, 7, 8), "LED description reads layout and condition");
void RejectsLedDefinition(string json, string expected, string what)
{
    try { GameProfile.ParseLeds(json); Check(false, what + " (accepted)"); }
    catch (FormatException e) { Check(e.Message.Contains("leds") && e.Message.Contains(expected), $"{what}: {e.Message}"); }
}
RejectsLedDefinition("", "", "LED description empty");
RejectsLedDefinition("{ nonsense", "", "LED description broken JSON");
RejectsLedDefinition("[]", "", "LED description list");
RejectsLedDefinition("null", "object", "LED description null");
RejectsLedDefinition("""{ "module": "C:/a/b.dll", "function": "F", "count": 1 }""", "module", "LED description module with folder");
RejectsLedDefinition("""{ "module": "b.dll", "function": "F", "count": 1, "mood": 2 }""", "mood", "LED description misspelt key");
RejectsLedDefinition("""{ "module": "b.dll", "function": "F", "count": 0 }""", "count", "LED description no LEDs");
var rgba = new byte[8];
new LedLayout("m", "f", 1, 0, 2, "bgr").ToRgba(new byte[] { 1, 2, 3, 4, 5, 6 }, rgba);
Check(rgba.SequenceEqual(new byte[] { 3, 2, 1, 255, 6, 5, 4, 255 }), "bgr to RGBA");
new LedLayout("m", "f", 1, 0, 2, "xrgb").ToRgba(new byte[] { 9, 1, 2, 3, 9, 4, 5, 6 }, rgba);
Check(rgba.SequenceEqual(new byte[] { 1, 2, 3, 255, 4, 5, 6, 255 }), "xrgb to RGBA");

// --- Calls picked by an argument, planar colours ---
Check(!example.Leds.Planar && example.Leds.When == null, "a profile without the new keys means every call, interleaved");
var lamps = GameProfile.Parse(Local("lamps.json")).Leds;
Check(lamps == new LedLayout("lamps.dll", "SetLamps", 3, 2, 2, "rgb", true, new LedCondition(2, 7, 8)) && lamps.Bytes == 6, "planar layout with a condition read");
LedLayout Leds(string more) => GameProfile.Parse(
    $$"""{ "version": 1, "leds": { "module": "b.dll", "function": "F", "count": 1, {{more}} }, "rules": [ { "match": "*", "phase": "Menu" } ] }""").Leds;
Check(Leds(""" "when": { "argument": 2, "value": 4294967295 } """).When == new LedCondition(2, uint.MaxValue), "32 bits are the default");
Check(!Leds(""" "layout": "interleaved" """).Planar, "interleaved by name");
const string Base = """ "module": "b.dll", "function": "F", "count": 1, """;
RejectsLeds(Base + """ "layout": "diagonal" """, "diagonal", "unknown layout");
RejectsLeds(Base + """ "layout": null """, "layout", "layout null");
RejectsLeds(Base + """ "when": { "value": 1 } """, "argument", "condition without an argument");
RejectsLeds(Base + """ "when": { "argument": 5, "value": 1 } """, "argument", "condition on a fifth argument");
RejectsLeds(Base + """ "when": { "argument": 1, "value": 1 } """, "argument", "condition on the buffer");
RejectsLeds(Base + """ "when": { "argument": 2 } """, "value", "condition without a value");
RejectsLeds(Base + """ "when": { "argument": 2, "value": -1 } """, "value", "negative value");
RejectsLeds(Base + """ "when": { "argument": 2, "value": 256, "bits": 8 } """, "0 to 255", "value larger than its bits");
RejectsLeds(Base + """ "when": { "argument": 2, "value": 4294967296 } """, "value", "value over 32 bits");
RejectsLeds(Base + """ "when": { "argument": 2, "value": 1, "bits": 7 } """, "bits", "odd number of bits");
RejectsLeds(Base + """ "when": { "argument": 2, "value": 1, "mask": 3 } """, "mask", "misspelt key in the condition");
lamps.ToRgba(new byte[] { 1, 2, 3, 4, 5, 6 }, rgba);
Check(rgba.SequenceEqual(new byte[] { 1, 3, 5, 255, 2, 4, 6, 255 }), "planar rgb to RGBA");
new LedLayout("m", "f", 1, 0, 2, "xbgr", true).ToRgba(new byte[] { 9, 9, 1, 2, 3, 4, 5, 6 }, rgba);
Check(rgba.SequenceEqual(new byte[] { 5, 3, 1, 255, 6, 4, 2, 255 }), "planar xbgr to RGBA");

// --- The LED board's open function ---
Check(example.Leds.Open == null, "a profile without \"open\" has none");
LedLayout Opened(string open) => GameProfile.Parse(
    $$"""{ "version": 1, "leds": { "module": "b.dll", "function": "F", "count": 1, "open": {{open}} }, "rules": [ { "match": "*", "phase": "Menu" } ] }""").Leds;
Check(Opened("""{ "function": "OpenBoard" }""").Open == new LedOpen("OpenBoard", 1), "open function read, result defaults to 1");
Check(Opened("""{ "function": "OpenBoard", "result": 7 }""").Open == new LedOpen("OpenBoard", 7), "open result read");
Check(Opened("""{ "function": "OpenBoard", "result": 4294967295 }""").Open.Result == uint.MaxValue, "open result uses all 32 bits");
RejectsLeds(Base + """ "open": { "function": "" } """, "open", "open with an empty function");
RejectsLeds(Base + $$""" "open": { "function": "{{new string('a', 128)}}" } """, "open", "open with a too long function");
RejectsLeds(Base + """ "open": { } """, "open", "open without a function");
RejectsLeds(Base + """ "open": { "function": "OpenBoard", "mood": 1 } """, "mood", "misspelt key in open");
RejectsLeds(Base + """ "open": { "function": "OpenBoard", "result": -1 } """, "result", "negative open result");
RejectsLeds(Base + """ "open": { "function": "OpenBoard", "result": 4294967296 } """, "result", "open result over 32 bits");
RejectsLeds(Base + """ "open": { "function": "OpenBoard", "result": null } """, "result", "open result null");

// --- The request in shared memory, and the block of an older DLL ---
int pid = Environment.ProcessId;
using (var map = MemoryMappedFile.CreateNew(LedHook.MapName(pid), LedHook.Size))
using (var block = map.CreateViewAccessor())
using (var requested = new EventWaitHandle(false, EventResetMode.AutoReset, LedHook.MapName(pid) + "-request"))
{
    block.Write(0, LedHook.Magic);
    block.Write(4, LedHook.Version);
    using var hook = LedHook.Open(pid);
    Check(hook.Supports(example.Leds) && !hook.Supports(lamps), "an older DLL takes the ring's profile, but no condition");
    Check(hook.Request(example.Leds) && requested.WaitOne(0) && block.ReadInt32(64) == 1 && block.ReadInt32(68) == 4 && block.ReadInt32(72) == 1920
        && block.ReadInt32(76) == 0, "the ring's request has the same bytes as before");
    block.Write(28, 1u);
    Check(hook.Supports(lamps) && hook.Request(lamps) && block.ReadByte(64) == 2 && block.ReadByte(65) == 2 && block.ReadByte(66) == 8
        && block.ReadUInt32(76) == 7 && block.ReadInt32(72) == 6, "request with a condition");
    Check(block.ReadUInt32(64) >= 4, "an older DLL would refuse it");

    // --- Two lamps ---
    void Send(params byte[] colours)
    {
        block.Write(LedHook.SequenceAt, block.ReadInt64(LedHook.SequenceAt) + 1);
        block.WriteArray(LedHook.FrameAt, colours, 0, colours.Length);
        block.Write(LedHook.FrameBytesAt, colours.Length);
        block.Write(LedHook.SequenceAt, block.ReadInt64(LedHook.SequenceAt) + 1);
    }
    Vector3 red = Vector3.UnitX, blue = Vector3.UnitZ;
    var feed = new LedFeed(pid, lamps);
    var top = new Lamps();
    top.Update(feed);
    Check(top[0] == null, "lamps: nothing until the game sends a colour");
    Send(255, 0, 0, 0, 0, 255);
    top.Update(feed);
    Check(top[0] == red && top[1] == blue, "lamps: red and blue, at once");
    for (int i = 0; i < 500; i++) top.Update(feed);
    Check(top[0] == red && top[1] == blue, "lamps: keeps a colour that is sent once");
    Send(0, 0, 0, 0, 0, 0);
    top.Update(feed);
    Check(top[0] == Vector3.Zero, "lamps: the game may switch it off");
    Send(255, 0, 0, 0, 0, 255);
    top.Update(feed);
    using (var restarted = new Lamps())
    {
        restarted.Update(feed);
        Check(restarted[0] == red && restarted[1] == blue, "lamps: a restarted XRCade shows the last colour");
    }
    top.Update(null);
    Check(top[0] == null, "lamps: nothing without a game");
    top.Dispose();
}

// --- The open request and the stand-in state in shared memory ---
using (var map = MemoryMappedFile.CreateNew(LedHook.MapName(pid), LedHook.Size))
using (var block = map.CreateViewAccessor())
using (var requested = new EventWaitHandle(false, EventResetMode.AutoReset, LedHook.MapName(pid) + "-request"))
{
    block.Write(0, LedHook.Magic);
    block.Write(4, LedHook.Version);
    var openLayout = new LedLayout("b.dll", "F", 1, 0, 1, "rgb", false, null, new LedOpen("OpenBoard", 3));
    using var hook = LedHook.Open(pid);
    block.Write(28, 1u);
    Check(!hook.Supports(openLayout) && !hook.SupportsOpen, "a DLL with only the when feature does not take open");
    block.Write(28, 3u);
    Check(hook.Supports(openLayout) && hook.SupportsOpen, "a DLL with the open feature takes it");
    Check(hook.Request(openLayout) && requested.WaitOne(0) && block.ReadByte(67) == 1 && block.ReadInt32(336) == 3
        && block.ReadByte(340) == (byte)'O' && block.ReadByte(344) == (byte)'B', "the open request is appended behind the old fields");
    Check(block.ReadByte(64) == 0 && block.ReadByte(65) == 0 && block.ReadInt32(68) == 0 && block.ReadInt32(72) == 3, "the old request fields stay valid");
    block.Write(12, (int)LedHook.State.Hooked);
    var otherOpen = openLayout with { Open = new LedOpen("OtherBoard", 3) };
    Check(!hook.Request(otherOpen) && hook.Request(openLayout), "a hooked game keeps its open function");
    Check(hook.Request(openLayout with { Open = null }) && block.ReadByte(67) == 0 && requested.WaitOne(0), "a request without open clears the flag");
    Check(hook.Request(openLayout) && block.ReadByte(67) == 1, "open can be requested again on the same hook");
    block.Write(LedHook.StandinAt, 1);
    Check(hook.Standin, "the stand-in state is read");
    block.Write(LedHook.StandinAt, 0);
    Check(!hook.Standin, "and cleared");
}

// --- LED frames from shared memory (the block of led_block.h, written here by hand) ---
using (var leds = new LedReader())
{
    int self = Environment.ProcessId;
    Check(!leds.TryOpen(self), "LED frames: no hook in the program, no exception");
    using var map = MemoryMappedFile.CreateNew(LedHook.MapName(self), LedHook.Size);
    using var view = map.CreateViewAccessor();
    Check(!leds.TryOpen(self), "LED frames: a block that is not ready is refused");
    var layout = new LedLayout("m", "f", 2, 4, 480, "rgbx");
    var read = new byte[layout.Count * 4];
    var sent = new byte[layout.Bytes];
    for (int i = 0; i < sent.Length; i++) sent[i] = i % 4 == 3 ? (byte)0 : (byte)(i * 7);
    void Put(long sequence, int bytes)
    {
        view.WriteArray(LedHook.FrameAt, sent, 0, sent.Length);
        view.Write(LedHook.FrameBytesAt, bytes);
        view.Write(LedHook.SequenceAt, sequence);
    }
    view.Write(4, LedHook.Version);
    view.Write(0, LedHook.Magic);
    Check(leds.TryOpen(self) && !leds.TryRead(layout, read), "LED frames: none before the game sends one");
    Put(9, sent.Length);
    Check(!leds.TryRead(layout, read), "LED frames: one that is being written is skipped");
    Put(10, sent.Length);
    Check(leds.TryRead(layout, read) && read.Where((_, i) => i % 4 != 3).SequenceEqual(sent.Where((_, i) => i % 4 != 3)), "LED frames: a whole one is read exactly");
    Check(!leds.TryRead(layout, read), "LED frames: the same one is not new again");
    Put(12, 0);
    Check(!leds.TryRead(layout, read), "LED frames: one the hook marks as unusable is refused");
}

// --- Watched functions ---
GameProfile Watching(string watches) => GameProfile.Parse($$"""{ "version": 1, "watches": [ {{watches}} ], "rules": [ { "match": "*", "phase": "Menu" } ] }""");
const string Lamp = """
    { "name": "lamp", "description": "x", "module": "lamps.dll", "function": "SetLamps", "arguments": [
      { "name": "id", "index": 1, "type": "u8" }, { "name": "data", "index": 2, "type": "bytes", "size": 64 } ] }
    """;
var watch = Watching(Lamp).Watches.Single();
Check(watch.Name == "lamp" && watch.Module == "lamps.dll" && watch.Function == "SetLamps" && watch.When == null && !watch.LatestOnly
    && watch.Arguments.SequenceEqual(new[] { new WatchArgument("id", 1, WatchType.U8), new WatchArgument("data", 2, WatchType.Bytes, 64) }), "watch read");
Check(example.Watches.Single() is { Name: "lamp", Arguments.Count: 3 }, "the example profile's watch is read");
Check(Rules("""{ "match": "*", "phase": "Menu" }""").Watches.Count == 0, "no watches is fine");
var full = Watching("""
    { "name": "all", "module": "a.dll", "function": "F", "keep": "latest", "when": { "argument": 4, "value": 3 }, "arguments": [
      { "name": "t", "index": 1, "type": "text" }, { "name": "w", "index": 2, "type": "wtext", "size": 8 },
      { "name": "n", "index": 3, "type": "i64" }, { "name": "m", "index": 4, "type": "u32" } ] },
    { "name": "bare", "module": "a.dll", "function": "F" }
    """).Watches;
Check(full[0].LatestOnly && full[0].When == new LedCondition(4, 3) && full[0].Arguments[0].Size == 256 && full[0].Arguments[1].Size == 8
    && full[1].Arguments.Count == 0, "texts, condition, latest, no arguments");
Check(WatchSpec.Parse(Lamp).Id == watch.Id && WatchSpec.Parse(Lamp.Replace("\"lamp\"", "\"other\"").Replace("\"data\"", "\"d\"")).Id == watch.Id,
    "names do not change what is copied");
Check(WatchSpec.Parse(Lamp.Replace("64", "63")).Id != watch.Id && WatchSpec.Parse(Lamp.Replace("SetLamps", "setlamps")).Id != watch.Id, "anything else does");

void RejectsWatch(string body, string expected, string what, string named = "watch \"w\"")
{
    try { Watching($$"""{ {{body}} }"""); Check(false, what + " (accepted)"); }
    catch (FormatException e) { Check(e.Message.StartsWith(named) && e.Message.Contains(expected), $"{what}: {e.Message}"); }
}
const string Head = """ "name": "w", "module": "a.dll", "function": "F" """;
string With(string argument) => Head + $$""", "arguments": [ { {{argument}} } ]""";
RejectsWatch(""" "module": "a.dll", "function": "F" """, "name", "watch without a name", "watch 1");
RejectsWatch(""" "name": "w", "function": "F" """, "module", "watch without a module");
RejectsWatch(""" "name": "w", "module": "C:/a.dll", "function": "F" """, "module", "watch with a folder");
RejectsWatch(""" "name": "w", "module": "a.dll" """, "function", "watch without a function");
RejectsWatch(Head + """, "fase": 1 """, "fase", "misspelt key");
RejectsWatch(Head + """, "keep": "some" """, "some", "unknown keep");
RejectsWatch(Head + """, "arguments": 1 """, "arguments", "arguments that are no list");
RejectsWatch(Head + """, "arguments": [ {}, {}, {}, {}, {} ] """, "at most 4", "five arguments");
RejectsWatch(With(""" "index": 1, "type": "u8" """), "argument 1: \"name\"", "argument without a name");
RejectsWatch(With(""" "name": "x", "type": "u8" """), "argument \"x\": \"index\"", "argument without an index");
RejectsWatch(With(""" "name": "x", "index": 5, "type": "u8" """), "index", "fifth argument register");
RejectsWatch(With(""" "name": "x", "index": "1", "type": "u8" """), "index", "index as a text");
RejectsWatch(With(""" "name": "x", "index": 1 """), "type", "argument without a type");
RejectsWatch(With(""" "name": "x", "index": 1, "type": "u9" """), "u9", "unknown type");
RejectsWatch(With(""" "name": "x", "index": 1, "type": "8" """), "unknown \"type\"", "type as a number");
foreach (string type in new[] { "float", "double" })
    RejectsWatch(With($$""" "name": "x", "index": 1, "type": "{{type}}" """), "floating point", type);
RejectsWatch(With(""" "name": "x", "index": 1, "type": "u8", "size": 1 """), "size", "number with a size");
RejectsWatch(With(""" "name": "x", "index": 1, "type": "bytes" """), "1 to 1024", "bytes without a size");
RejectsWatch(With(""" "name": "x", "index": 1, "type": "bytes", "size": 1025 """), "1 to 1024", "too many bytes");
RejectsWatch(With(""" "name": "x", "index": 1, "type": "bytes", "size": 0 """), "1 to 1024", "no bytes");
RejectsWatch(With(""" "name": "x", "index": 1, "type": "text", "size": 257 """), "1 to 256", "too long text");
RejectsWatch(With(""" "name": "x", "index": 1, "type": "wtext", "size": 0 """), "1 to 256", "empty wtext");
RejectsWatch(With(""" "name": "x", "index": 1, "type": "u8", "sise": 1 """), "sise", "misspelt key in an argument");
RejectsWatch(Head + """, "arguments": [ { "name": "x", "index": 1, "type": "u8" }, { "name": "x", "index": 2, "type": "u8" } ] """, "two arguments", "two arguments of one name");
RejectsWatch(Head + """, "when": { "value": 1 } """, "argument", "condition without an argument");
RejectsWatch(With(""" "name": "x", "index": 2, "type": "bytes", "size": 4 """) + """, "when": { "argument": 2, "value": 1 } """, "pointer", "condition on a pointer");
RejectsWatch(Head + """, "when": { "argument": 2 } """, "value", "condition without a value");
RejectsWatch(Head + """, "when": { "argument": 2, "value": 256, "bits": 8 } """, "0 to 255", "value larger than its bits");
RejectsWatch(Head + """, "when": { "argument": 2, "value": 1, "bits": 7 } """, "bits", "odd number of bits");
RejectsWatch(Head + """, "when": { "argument": 2, "value": 1, "mask": 3 } """, "mask", "misspelt key in the condition");
Rejects($$"""{ "version": 1, "watches": [ {{Lamp}}, {{Lamp}} ], "rules": [ { "match": "*", "phase": "Menu" } ] }""", "watch \"lamp\": two watches", "two watches of one name");
Rejects($$"""{ "version": 1, "watches": [ {{string.Join(",", Enumerable.Range(0, 17).Select(i => Lamp.Replace("\"lamp\"", $"\"l{i}\"")))}} ], "rules": [ { "match": "*", "phase": "Menu" } ] }""", "at most 16", "17 watches");
Rejects("""{ "version": 1, "watches": {}, "rules": [ { "match": "*", "phase": "Menu" } ] }""", "watches", "watches that are no list");
Rejects("""{ "version": 1, "watches": [ 5 ], "rules": [ { "match": "*", "phase": "Menu" } ] }""", "watch 1", "a watch that is no object");
foreach (var (json, expected) in new[] { ("nonsense", "watch:"), ("", "watch:"), ("null", "watch 1"), ("""{ "name": "w" }""", "watch \"w\"") })
{
    try { WatchSpec.Parse(json); Check(false, $"definition '{json}' (accepted)"); }
    catch (FormatException e) { Check(e.Message.StartsWith(expected), $"definition '{json}': {e.Message}"); }
}

// --- The three lists of phases ---
string[] names = Enum.GetNames<GamePhase>();
var gd = Regex.Matches(Local("game_phase.gd"), @"^\t(\w+) = (\d+),", RegexOptions.Multiline).Select(m => (m.Groups[1].Value, int.Parse(m.Groups[2].Value)));
Check(gd.SequenceEqual(names.Select(n => (n, (int)Enum.Parse<GamePhase>(n)))), "game_phase.gd matches the C# enum");
using var schema = JsonDocument.Parse(Local("schema.json"));
var listed = schema.RootElement.GetProperty("$defs").GetProperty("phase").GetProperty("enum").EnumerateArray().Select(e => e.GetString());
Check(listed.SequenceEqual(names), "the schema lists the same phases");

NoteTests.Run(Check);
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
