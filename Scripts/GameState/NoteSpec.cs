using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xrcade.GameState;

/// <summary>
/// Where a game keeps its notes. Loaded from the user's game_profiles/&lt;program&gt;.notes.json; the format is described in
/// docs/game-state.md and docs/game-notes.schema.json. XRCade ships none of a real game.
/// </summary>
public abstract class NoteSpec
{
    /// <summary>The game's numbers for its notes, what to do for each, and the name of the type. Other notes are left out.</summary>
    public IReadOnlyDictionary<int, (NoteKind Kind, string Type)> Kinds { get; private init; }

    /// <summary>File a program's notes are described in, e.g. "game.notes.json" for "game.exe".</summary>
    public static string FileName(string program) => Path.GetFileNameWithoutExtension(program) + ".notes.json";

    /// <exception cref="FormatException">The text is not valid; the message says what is wrong.</exception>
    public static NoteSpec Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var element = document.RootElement;
            string runtime = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("runtime", out var value) ? value.ToString() : null;
            return runtime switch
            {
                "mono" => ToScript(element.Deserialize<ScriptJson>(Options)),
                "native" => ToObject(element.Deserialize<ObjectJson>(Options)),
                _ => throw new FormatException("notes: \"runtime\" must be \"mono\" or \"native\""),
            };
        }
        catch (JsonException e) { throw new FormatException($"notes: {e.Message}", e); }
    }

    private static ScriptNoteSpec ToScript(ScriptJson json)
    {
        foreach (var (name, value) in new[]
        {
            ("assembly", json.Assembly), ("class", json.Class), ("players", json.Players), ("time", json.Time), ("list", json.List),
            ("start", json.Start), ("end", json.End), ("kind", json.Kind), ("place", json.Place), ("done", json.Done),
        })
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new FormatException($"notes: \"{name}\" is missing");
        }
        return new ScriptNoteSpec
        {
            Kinds = ToKinds(json),
            Assembly = json.Assembly, Class = json.Class, Players = json.Players, Time = json.Time, Running = json.Running, List = json.List,
            Start = json.Start, End = json.End, Kind = json.Kind, Place = json.Place, Area = json.Area, Done = json.Done, Areas = json.Areas ?? new(),
        };
    }

    private static ObjectNoteSpec ToObject(ObjectJson json)
    {
        if (!GameProfile.IsModule(json.Module))
            throw new FormatException("notes: \"module\" must be the file name of the program or a DLL, without a folder");
        if (json.Types is not { Count: > 0 })
            throw new FormatException("notes: \"types\" is missing or empty");
        if (json.Pointer <= 0)
            throw new FormatException("notes: \"pointer\" is missing");
        if (json.Waiting is not { Count: > 0 })
            throw new FormatException("notes: \"waiting\" is missing or empty");
        if (json.StepMs <= 0)
            throw new FormatException("notes: \"step_ms\" must be more than 0");
        if (json.Places < 1)
            throw new FormatException("notes: \"places\" must be at least 1");
        if (json.Objects is <= 0 or > ObjectNoteSpec.MaxOffset || json.List is <= 0 or > ObjectNoteSpec.MaxOffset)
            throw new FormatException($"notes: \"objects\" and \"list\" must be 1 to {ObjectNoteSpec.MaxOffset}");
        int[] fields = { json.Position, json.Speed, json.State, json.Kind, json.Place, json.Width, json.Next };
        if (fields.Any(offset => offset is <= 0 or > ObjectNoteSpec.MaxOffset))
            throw new FormatException($"notes: \"position\", \"speed\", \"state\", \"kind\", \"place\", \"width\" and \"next\" must be 1 to {ObjectNoteSpec.MaxOffset}");
        return new ObjectNoteSpec
        {
            Kinds = ToKinds(json),
            Module = json.Module, Pointer = json.Pointer, Path = json.Path ?? new(), Objects = json.Objects, Types = json.Types.Select(t => (long)t).ToHashSet(),
            List = json.List, StepMs = json.StepMs, Places = json.Places, Position = json.Position, Speed = json.Speed, State = json.State,
            Waiting = json.Waiting.ToHashSet(), Kind = json.Kind, Place = json.Place, Width = json.Width, Next = json.Next,
        };
    }

    private static Dictionary<int, (NoteKind, string)> ToKinds(KindsJson json)
    {
        if (json.Taps == null || json.Holds == null || json.Taps.Count + json.Holds.Count == 0)
            throw new FormatException("notes: \"taps\" and \"holds\" must list the kinds of notes");
        var kinds = new Dictionary<int, (NoteKind, string)>();
        foreach (var (list, kind) in new[] { (json.Taps, NoteKind.Tap), (json.Holds, NoteKind.Hold), (json.Swipes, NoteKind.Swipe), (json.Traces, NoteKind.Trace) })
        {
            foreach (int number in list ?? new())
            {
                if (!kinds.TryAdd(number, (kind, kind.ToString().ToLowerInvariant())))
                    throw new FormatException($"notes: the kind {number} is listed twice");
            }
        }
        foreach (var (type, numbers) in json.Names ?? new())
        {
            if (!IsType(type))
                throw new FormatException($"notes: the name \"{type}\" may only have a-z, 0-9 and _");
            foreach (int number in numbers ?? new())
            {
                if (!kinds.TryGetValue(number, out var known))
                    throw new FormatException($"notes: \"names\" has the kind {number}, which is in no list of kinds");
                kinds[number] = (known.Item1, type);
            }
        }
        return kinds;
    }

    /// <summary>True for a name that a type of note can have.</summary>
    public static bool IsType(string name) => name is { Length: > 0 and <= 24 } && name.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');

    private static readonly JsonSerializerOptions Options = new(GameProfile.Options) { Converters = { new OffsetConverter() } };

    /// <summary>Numbers may also be written like "0x1f0", as tools show them.</summary>
    private sealed class OffsetConverter : JsonConverter<int>
    {
        public override int Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
                return reader.GetInt32();
            string text = reader.GetString();
            return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int value)
                    ? value : throw new JsonException($"\"{text}\" is not a number");
        }

        public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
    }

    private abstract class KindsJson
    {
        public List<int> Taps { get; set; }
        public List<int> Holds { get; set; }
        public List<int> Swipes { get; set; }
        public List<int> Traces { get; set; }
        public Dictionary<string, List<int>> Names { get; set; }
    }

    private sealed class ScriptJson : KindsJson
    {
        [JsonPropertyName("$schema")] public string Schema { get; set; }
        public string Description { get; set; }
        public string Runtime { get; set; }
        public string Assembly { get; set; }
        public string Class { get; set; }
        public string Players { get; set; }
        public string Time { get; set; }
        public string Running { get; set; }
        public string List { get; set; }
        public string Start { get; set; }
        public string End { get; set; }
        public string Kind { get; set; }
        public string Place { get; set; }
        public string Area { get; set; }
        public string Done { get; set; }
        public Dictionary<string, string> Areas { get; set; }
    }

    private sealed class ObjectJson : KindsJson
    {
        [JsonPropertyName("$schema")] public string Schema { get; set; }
        public string Description { get; set; }
        public string Runtime { get; set; }
        public string Module { get; set; }
        public int Pointer { get; set; }
        public List<int> Path { get; set; }
        public int Objects { get; set; }
        public List<int> Types { get; set; }
        public int List { get; set; }
        public double StepMs { get; set; }
        public int Places { get; set; }
        public int Position { get; set; }
        public int Speed { get; set; }
        public int State { get; set; }
        public List<int> Waiting { get; set; }
        public int Kind { get; set; }
        public int Place { get; set; }
        public int Width { get; set; }
        public int Next { get; set; }
    }
}

/// <summary>The notes are objects of the game's scripts, found by the names of classes and fields.</summary>
public sealed class ScriptNoteSpec : NoteSpec
{
    public string Assembly { get; init; }
    public string Class { get; init; }
    /// <summary>Static fields of the class: one object per player, the time in ms, whether a song runs (may be null).</summary>
    public string Players { get; init; }
    public string Time { get; init; }
    public string Running { get; init; }
    /// <summary>Path from a player's object to the List of notes.</summary>
    public string List { get; init; }
    /// <summary>Fields of a note. <see cref="Area"/> may be null.</summary>
    public string Start { get; init; }
    public string End { get; init; }
    public string Kind { get; init; }
    public string Place { get; init; }
    public string Area { get; init; }
    public string Done { get; init; }
    /// <summary>Names for the values of <see cref="Area"/>.</summary>
    public IReadOnlyDictionary<string, string> Areas { get; init; }
}

/// <summary>The notes are objects of a compiled program, found by offsets that only fit one build of it.</summary>
public sealed class ObjectNoteSpec : NoteSpec
{
    public const int MaxOffset = 4096;

    /// <summary>The pointer is at Module + Pointer. Every entry of the path is added before the next pointer is read.</summary>
    public string Module { get; init; }
    public int Pointer { get; init; }
    public IReadOnlyList<int> Path { get; init; }
    /// <summary>Offset of a list of objects, and the vtables (Module + n) of those that have notes.</summary>
    public int Objects { get; init; }
    public IReadOnlySet<long> Types { get; init; }
    /// <summary>Offset of the list of notes in such an object. A list is a pointer and a count.</summary>
    public int List { get; init; }
    /// <summary>A note reaches the line when its position is 0; it moves by its speed in every step.</summary>
    public double StepMs { get; init; }
    public int Position { get; init; }
    public int Speed { get; init; }
    public int State { get; init; }
    /// <summary>States of a note that is still to be hit or held.</summary>
    public IReadOnlySet<int> Waiting { get; init; }
    public int Kind { get; init; }
    public int Place { get; init; }
    public int Width { get; init; }
    /// <summary>Offset of the pointer to the next part of a held note, null at its end.</summary>
    public int Next { get; init; }
    /// <summary>Places in a full circle.</summary>
    public int Places { get; init; }
}
