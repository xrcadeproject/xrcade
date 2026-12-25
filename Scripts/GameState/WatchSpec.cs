using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace Xrcade.GameState;

/// <summary>How an argument of a watched function is read. The numbers are the DLL's (watch_block.h).</summary>
public enum WatchType { U8, U16, U32, U64, I8, I16, I32, I64, Bytes, Text, WText }

/// <param name="Name">Key of the value in the signal's dictionary.</param>
/// <param name="Index">Which argument of the function, 1 for the first.</param>
/// <param name="Size">Bytes of <see cref="WatchType.Bytes"/>, most characters of a text, 0 for numbers.</param>
public sealed record WatchArgument(string Name, int Index, WatchType Type, int Size = 0);

/// <summary>
/// One function of a game whose calls are reported: an entry of "watches" in a <see cref="GameProfile"/>,
/// or the definition a cabinet brings along. See docs/game-state.md.
/// </summary>
public sealed class WatchSpec
{
    public const int MaxPerProfile = 16, MaxArguments = 4, MaxBytes = 1024, MaxText = 256;
    private const int NullLength = 0xFFFF;

    public string Name { get; private init; }
    public string Module { get; private init; }
    public string Function { get; private init; }
    public IReadOnlyList<WatchArgument> Arguments { get; private init; }
    /// <summary>Only these calls count; null: every call.</summary>
    public LedCondition When { get; private init; }
    /// <summary>Only the newest call is kept, instead of every one.</summary>
    public bool LatestOnly { get; private init; }
    /// <summary>Same for two entries that differ in names only: the DLL then copies the call once.</summary>
    public ulong Id { get; private init; }

    /// <summary>One entry in the format of the profile's "watches".</summary>
    /// <exception cref="FormatException">It is not valid; the message names the watch and says what is wrong.</exception>
    public static WatchSpec Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json ?? "", new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return From(document.RootElement, 1);
        }
        catch (JsonException e) { throw new FormatException($"watch: {e.Message}", e); }
    }

    internal static WatchSpec From(JsonElement element, int number)
    {
        string where = element.ValueKind == JsonValueKind.Object && element.TryGetProperty("name", out var named)
            && named.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(named.GetString())
                ? $"watch \"{named.GetString()}\""
                : $"watch {number}";
        WatchJson watch;
        try { watch = element.Deserialize<WatchJson>(GameProfile.Options); }
        catch (JsonException e) { throw new FormatException($"{where}: {e.Message}", e); }
        FormatException Wrong(string what) => new($"{where}: {what}");

        if (watch == null)
            throw Wrong("it is not an object");
        if (string.IsNullOrWhiteSpace(watch.Name) || watch.Name.Length > 64)
            throw Wrong("\"name\" must be a text of 1 to 64 characters");
        if (!GameProfile.IsModule(watch.Module))
            throw Wrong("\"module\" must be the file name of a DLL, without a folder");
        if (!GameProfile.IsFunction(watch.Function))
            throw Wrong("\"function\" must be the name of a function in the module");
        if (watch.Keep is not ("all" or "latest"))
            throw Wrong($"unknown \"keep\" \"{watch.Keep}\"; use \"all\" or \"latest\"");
        if (watch.Arguments is { Count: > MaxArguments })
            throw Wrong($"\"arguments\" may list at most {MaxArguments}");
        var arguments = (watch.Arguments ?? new()).Select((a, i) => ToArgument(a, i + 1, where)).ToArray();
        if (arguments.GroupBy(a => a.Name).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw Wrong($"two arguments are called \"{twice.Key}\"");
        var when = watch.When == null ? null : GameProfile.ToCondition(watch.When, where,
            index => arguments.Any(a => a.Index == index && a.Type >= WatchType.Bytes), "a pointer argument");
        var spec = new StringBuilder($"{watch.Module.ToLowerInvariant()}\n{watch.Function}\n{watch.Keep}\n{when}\n");
        foreach (var a in arguments)
            spec.Append($"{a.Index},{(int)a.Type},{a.Size};");
        return new WatchSpec
        {
            Name = watch.Name, Module = watch.Module, Function = watch.Function, Arguments = arguments,
            When = when, LatestOnly = watch.Keep == "latest", Id = Hash(spec.ToString()),
        };
    }

    private static WatchArgument ToArgument(ArgumentJson argument, int number, string where)
    {
        string name = string.IsNullOrWhiteSpace(argument?.Name) ? null : argument.Name;
        FormatException Wrong(string what) => new($"{where}: argument {(name == null ? number : $"\"{name}\"")}: {what}");

        if (name == null)
            throw Wrong("\"name\" is missing");
        if (argument.Index is not (>= 1 and <= MaxArguments))
            throw Wrong($"\"index\" must be 1 to {MaxArguments}");
        if (argument.Type is "float" or "double" or "f32" or "f64")
            throw Wrong($"floating point arguments (\"{argument.Type}\") cannot be watched");
        // By name only: Enum.Parse would also take numbers.
        var known = Enum.GetValues<WatchType>().Where(t => t.ToString().ToLowerInvariant() == argument.Type).ToArray();
        if (known.Length == 0)
            throw Wrong($"unknown \"type\" \"{argument.Type}\"; use u8, u16, u32, u64, i8, i16, i32, i64, bytes, text or wtext");
        var type = known[0];
        if (type < WatchType.Bytes && argument.Size != null)
            throw Wrong($"\"size\" does not belong to the type {argument.Type}");
        if (type == WatchType.Bytes && argument.Size is not (>= 1 and <= MaxBytes))
            throw Wrong($"\"size\" must be 1 to {MaxBytes}");
        if (type > WatchType.Bytes && argument.Size is < 1 or > MaxText)
            throw Wrong($"\"size\" must be 1 to {MaxText}");
        return new WatchArgument(name, argument.Index.Value, type,
            type < WatchType.Bytes ? 0 : argument.Size ?? MaxText);
    }

    /// <summary>The values of one call, in the order of <see cref="Arguments"/>: long, byte[], string, or null for a bad pointer.</summary>
    internal object[] Decode(ReadOnlySpan<byte> data, ReadOnlySpan<ushort> lengths)
    {
        var values = new object[Arguments.Count];
        int at = 0;
        for (int i = 0; i < values.Length; i++)
        {
            if (lengths[i] == NullLength || at + lengths[i] > data.Length)
                continue;
            var raw = data.Slice(at, lengths[i]);
            at += lengths[i];
            var type = Arguments[i].Type;
            if (type == WatchType.Bytes)
                values[i] = raw.ToArray();
            else if (type == WatchType.Text)
                values[i] = Encoding.UTF8.GetString(raw);
            else if (type == WatchType.WText)
                values[i] = Encoding.Unicode.GetString(raw);
            else
                values[i] = Narrow(type, BitConverter.ToInt64(raw));
        }
        return values;
    }

    // The rest of a small argument's register is garbage.
    private static long Narrow(WatchType type, long value) => type switch
    {
        WatchType.U8 => (byte)value,
        WatchType.U16 => (ushort)value,
        WatchType.U32 => (uint)value,
        WatchType.I8 => (sbyte)value,
        WatchType.I16 => (short)value,
        WatchType.I32 => (int)value,
        _ => value,
    };

    // FNV-1a. Never 0, which marks an empty entry in the DLL.
    private static ulong Hash(string text)
    {
        ulong hash = 14695981039346656037;
        foreach (char c in text)
            hash = (hash ^ c) * 1099511628211;
        return hash == 0 ? 1 : hash;
    }

    private sealed class WatchJson
    {
        public string Description { get; set; }
        public string Name { get; set; }
        public string Module { get; set; }
        public string Function { get; set; }
        public List<ArgumentJson> Arguments { get; set; }
        public GameProfile.ConditionJson When { get; set; }
        public string Keep { get; set; } = "all";
    }

    private sealed class ArgumentJson
    {
        public string Name { get; set; }
        public int? Index { get; set; }
        public string Type { get; set; }
        public int? Size { get; set; }
    }
}
