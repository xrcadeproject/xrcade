using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Xrcade.GameState;

static class NoteTests
{
    private const string Mono = """
        {
          "$schema": "game-notes.schema.json",
          "description": "sample mono notes",
          "runtime": "mono",
          "assembly": "Game",
          "class": "Notes.Manager",
          "players": "Players",
          "time": "Time",
          "list": "Notes",
          "start": "Start",
          "end": "End",
          "kind": "Kind",
          "place": "Place",
          "done": "Done",
          "taps": [1],
          "holds": [2]
        }
        """;

    private const string Native = """
        {
          "$schema": "game-notes.schema.json",
          "description": "sample native notes",
          "runtime": "native",
          "module": "Game.dll",
          "pointer": "0x1F0",
          "path": [0, 8],
          "objects": 64,
          "types": [4096],
          "list": 32,
          "step_ms": 16,
          "places": 8,
          "position": 1,
          "speed": 2,
          "state": 3,
          "waiting": [0],
          "kind": 4,
          "place": 496,
          "width": 6,
          "next": 7,
          "taps": [1],
          "holds": [2]
        }
        """;

    public static void Run(Action<bool, string> check)
    {
        Profiles(check);
        Scans(check);
    }

    private static void Profiles(Action<bool, string> check)
    {
        Check(NoteSpec.FileName("game.exe") == "game.notes.json", "note profile file name", check);

        var mono = Parse(check, Mono, "mono profile");
        Check(mono is ScriptNoteSpec script && script.Assembly == "Game" && script.Class == "Notes.Manager"
            && script.Kinds[1] == (NoteKind.Tap, "tap") && script.Kinds[2] == (NoteKind.Hold, "hold"), "mono profile parses with schema and description", check);

        var native = Parse(check, Native, "native profile");
        Check(native is ObjectNoteSpec objects && objects.Pointer == 496 && objects.Place == 496 && objects.Position == 1
            && objects.StepMs == 16 && objects.Kinds[1] == (NoteKind.Tap, "tap") && objects.Kinds[2] == (NoteKind.Hold, "hold"),
            "native profile parses hexadecimal and plain numbers", check);

        Missing(check, Mono, "runtime", "assembly", "class", "players", "time", "list", "start", "end", "kind", "place", "done", "taps", "holds");
        Missing(check, Native, "runtime", "module", "pointer", "objects", "types", "list", "step_ms", "places", "position", "speed",
            "state", "waiting", "kind", "place", "width", "next", "taps", "holds");
        Rejects(check, Change(Mono, "runtime", JsonValue.Create("other")), "unknown runtime");
        Rejects(check, Change(Mono, "asembly", JsonValue.Create("Game")), "misspelt mono key");
        Rejects(check, Change(Native, "plac", JsonValue.Create(5)), "misspelt native key");
        foreach (string json in new[] { Mono, Native })
        {
            var full = JsonNode.Parse(json).AsObject();
            full["taps"] = new JsonArray(1, 5);
            full["swipes"] = new JsonArray(3);
            full["traces"] = new JsonArray(4);
            full["names"] = new JsonObject { ["star"] = new JsonArray(5), ["slide"] = new JsonArray(3) };
            var kinds = Parse(check, full.ToJsonString(), "profile with all kinds of notes").Kinds;
            Check(kinds.Count == 5 && kinds[1] == (NoteKind.Tap, "tap") && kinds[5] == (NoteKind.Tap, "star")
                && kinds[3] == (NoteKind.Swipe, "slide") && kinds[4] == (NoteKind.Trace, "trace"), "kinds and names of notes", check);
            Rejects(check, Change(json, "swipes", new JsonArray(1)), "a kind in taps and swipes");
            Rejects(check, Change(json, "names", new JsonObject { ["star"] = new JsonArray(9) }), "a name for a kind that is in no list");
            Rejects(check, Change(json, "names", new JsonObject { ["Big star"] = new JsonArray(1) }), "a name with other characters");
        }
        Rejects(check, Overlap(Mono), "mono kind in both taps and holds");
        Rejects(check, Overlap(Native), "native kind in both taps and holds");
        Rejects(check, Change(Native, "place", JsonValue.Create(5000)), "place offset 5000");
        RejectsGameProfileNotes(check);
    }

    private static void Scans(Action<bool, string> check)
    {
        foreach (var (start, expected) in new[] { (150.0, true), (151.0, false), (-150.0, true), (-151.0, false) })
        {
            var scan = new NoteScan();
            var source = Source(new NoteView(start, start, false, NoteKind.Tap, "", 0, 1, ""));
            Update(scan, source, 0);
            Check(scan.Due.Length == (expected ? 1 : 0), $"tap at {start} ms is {(expected ? "due" : "not due")}", check);
        }

        var doneScan = new NoteScan();
        var doneSource = Source(new NoteView(0, 0, false, NoteKind.Tap, "", 0, 1, ""));
        Update(doneScan, doneSource, 0);
        Check(doneScan.Due.Length == 1, "tap is due before it is done", check);
        doneSource.Read = (_, _) => new NoteView(0, 0, true, NoteKind.Tap, "", 0, 1, "");
        Update(doneScan, doneSource, 5);
        Check(doneScan.Due.Length == 0, "done tap is never due", check);

        var holdScan = new NoteScan();
        var holdSource = new FakeSource
        {
            ListsValue = Song(new long[] { 1 }),
            Read = (_, now) => new NoteView(-100, 100 - now, false, NoteKind.Hold, "", 2, 1, ""),
        };
        Update(holdScan, holdSource, 0);
        Check(holdScan.Due.Length == 1 && holdScan.Due[0].Kind == NoteKind.Hold, "hold is due before its end", check);
        Update(holdScan, holdSource, 100);
        Check(holdScan.Due.Length == 1, "hold is due at its end", check);
        Update(holdScan, holdSource, 101);
        Check(holdScan.Due.Length == 0, "hold is not due after its end", check);

        var farScan = new NoteScan();
        var farSource = new FakeSource
        {
            ListsValue = Song(new long[] { 1 }),
            Read = (_, now) =>
            {
                double start = 10000 - now;
                return new NoteView(start, start, false, NoteKind.Tap, "", 0, 1, "");
            },
        };
        for (double now = 0; now <= 900; now += 5)
            Update(farScan, farSource, now);
        Check(farSource.Looks is > 0 and <= 3, $"far note is looked at {farSource.Looks} times in 900 ms", check);

        var stableScan = new NoteScan();
        var stableSource = Source(new NoteView(0, 0, false, NoteKind.Tap, "", 0, 1, ""));
        Update(stableScan, stableSource, 0);
        var stableDue = stableScan.Due;
        Update(stableScan, stableSource, 5);
        Check(stableDue.Length == 1 && ReferenceEquals(stableDue, stableScan.Due), "unchanged Due keeps its array instance", check);
        stableSource.ListsValue = null;
        Update(stableScan, stableSource, 10);
        Check(stableScan.Due.Length == 0 && !stableScan.HasSong, "null Lists empties Due and clears HasSong", check);

        var restartScan = new NoteScan();
        var restartSource = new FakeSource
        {
            ListsValue = Song(new long[] { 1 }),
            Read = (_, now) =>
            {
                double start = 10000 - now;
                return new NoteView(start, start, false, NoteKind.Tap, "", 0, 1, "");
            },
        };
        Update(restartScan, restartSource, 0);
        Update(restartScan, restartSource, 5);
        int beforeRestart = restartSource.Looks;
        restartSource.ListsValue = Song(new long[] { 1 });
        Update(restartScan, restartSource, 10);
        Check(restartSource.Looks == beforeRestart + 1, "a new notes array restarts the song", check);
    }

    private static NoteSpec Parse(Action<bool, string> check, string json, string what)
    {
        try { return NoteSpec.Parse(json); }
        catch (Exception e)
        {
            Check(false, $"{what}: {e.GetType().Name}: {e.Message}", check);
            return null;
        }
    }

    private static void Missing(Action<bool, string> check, string json, params string[] keys)
    {
        foreach (string key in keys)
        {
            var obj = JsonNode.Parse(json).AsObject();
            obj.Remove(key);
            Rejects(check, obj.ToJsonString(), $"missing {key}");
        }
    }

    private static string Change(string json, string key, JsonNode value)
    {
        var obj = JsonNode.Parse(json).AsObject();
        obj[key] = value;
        return obj.ToJsonString();
    }

    private static string Overlap(string json)
    {
        var obj = JsonNode.Parse(json).AsObject();
        obj["taps"] = JsonNode.Parse("[1, 2]");
        return obj.ToJsonString();
    }

    private static void Rejects(Action<bool, string> check, string json, string what)
    {
        try
        {
            NoteSpec.Parse(json);
            Check(false, what + " (accepted)", check);
        }
        catch (FormatException e)
        {
            Check(e.Message.StartsWith("notes:", StringComparison.Ordinal), $"{what}: {e.Message}", check);
        }
        catch (Exception e)
        {
            Check(false, $"{what}: {e.GetType().Name}: {e.Message}", check);
        }
    }

    private static void RejectsGameProfileNotes(Action<bool, string> check)
    {
        const string json = """{ "version": 1, "rules": [ { "match": "*", "phase": "Menu" } ], "notes": {} }""";
        try
        {
            GameProfile.Parse(json);
            Check(false, "GameProfile accepts unknown notes key", check);
        }
        catch (FormatException e)
        {
            Check(e.Message.Contains("notes", StringComparison.OrdinalIgnoreCase), $"GameProfile rejects notes key: {e.Message}", check);
        }
        catch (Exception e)
        {
            Check(false, $"GameProfile notes key: {e.GetType().Name}: {e.Message}", check);
        }
    }

    private static void Check(bool ok, string what, Action<bool, string> check) => check(ok, what);

    private static void Update(NoteScan scan, FakeSource source, double now)
    {
        source.Now = now;
        scan.Update(source, now);
    }

    private static NoteList[] Song(long[] notes) => new[] { new NoteList(1, 1, notes) };

    private static FakeSource Source(NoteView view) => new()
    {
        ListsValue = Song(new long[] { 1 }),
        Read = (_, _) => view,
    };

    private sealed class FakeSource : INoteSource
    {
        public IReadOnlyList<NoteList> ListsValue;
        public Func<long, double, NoteView> Read;
        public double Now;
        public int Looks;

        public IReadOnlyList<NoteList> Lists() => ListsValue;

        public bool TryLook(long note, out NoteView view)
        {
            Looks++;
            view = Read(note, Now);
            return true;
        }
    }
}
