using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Xrcade.GameState;

/// <summary>
/// How to tell a game's phase from the signals of the state hook. Loaded from the user's
/// game_profiles/&lt;program&gt;.json; the format is described in docs/game-state.md and
/// docs/game-profile.schema.json. XRCade ships no profile of a real game.
/// </summary>
public sealed class GameProfile
{
    public const int FormatVersion = 1;

    /// <summary>How long a game with no matching signal yet counts as starting.</summary>
    public double StartingSeconds { get; private init; }

    public IReadOnlyList<Rule> Rules { get; private init; }

    /// <summary>Where the game's LED colours can be read; null: the profile does not say.</summary>
    public LedLayout Leds { get; private init; }

    /// <summary>Functions of the game whose calls are reported.</summary>
    public IReadOnlyList<WatchSpec> Watches { get; private init; }

    public sealed class Rule
    {
        public string Signal { get; internal init; }
        public Regex Match { get; internal init; }
        /// <summary>Phase the signal starts; null: the rule only changes the detail.</summary>
        public GamePhase? Phase { get; internal init; }
        /// <summary>The rule only counts in these phases; empty: always.</summary>
        public IReadOnlyList<GamePhase> When { get; internal init; }
        public IReadOnlyDictionary<string, string> Detail { get; internal init; }
        public string Count { get; internal init; }
        public IReadOnlyList<string> Clear { get; internal init; }
    }

    /// <exception cref="FormatException">The text is not a valid profile; the message says what is wrong.</exception>
    public static GameProfile Parse(string json)
    {
        ProfileJson file;
        try { file = JsonSerializer.Deserialize<ProfileJson>(json, Options); }
        catch (JsonException e) { throw new FormatException(e.Message, e); }
        if (file == null || file.Version != FormatVersion)
            throw new FormatException($"\"version\" must be {FormatVersion}");
        if (file.Rules == null || file.Rules.Count == 0)
            throw new FormatException("\"rules\" is missing or empty");
        if (file.StartingSeconds < 0)
            throw new FormatException("\"starting_seconds\" must not be negative");
        return new GameProfile
        {
            StartingSeconds = file.StartingSeconds,
            Rules = file.Rules.Select((rule, i) => ToRule(rule, i + 1)).ToArray(),
            Leds = file.Leds == null ? null : ToLeds(file.Leds),
            Watches = ToWatches(file.Watches),
        };
    }

    /// <summary>One "leds" object in the format of a profile's; e.g. the description a cabinet brings along.</summary>
    /// <exception cref="FormatException">The text is not a valid LED description; the message says what is wrong.</exception>
    public static LedLayout ParseLeds(string json)
    {
        LedsJson leds;
        try { leds = JsonSerializer.Deserialize<LedsJson>(json ?? "", Options); }
        catch (JsonException e) { throw new FormatException($"leds: {e.Message}", e); }
        if (leds == null)
            throw new FormatException("leds: it is not an object");
        return ToLeds(leds);
    }

    /// <summary>File a program's profile is read from, e.g. "game.json" for "game.exe".</summary>
    public static string FileName(string program) => Path.GetFileNameWithoutExtension(program) + ".json";

    private static IReadOnlyList<WatchSpec> ToWatches(List<JsonElement> list)
    {
        if (list == null)
            return Array.Empty<WatchSpec>();
        if (list.Count > WatchSpec.MaxPerProfile)
            throw new FormatException($"\"watches\" may list at most {WatchSpec.MaxPerProfile}");
        var watches = list.Select((entry, i) => WatchSpec.From(entry, i + 1)).ToArray();
        if (watches.GroupBy(w => w.Name).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new FormatException($"watch \"{twice.Key}\": two watches have this name");
        return watches;
    }

    internal static bool IsModule(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= LedHook.MaxModule && name.IndexOfAny(new[] { '/', '\\' }) < 0;

    internal static bool IsFunction(string name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= LedHook.MaxFunction && name.All(char.IsAscii);

    private static LedLayout ToLeds(LedsJson leds)
    {
        if (!IsModule(leds.Module))
            throw new FormatException("leds: \"module\" must be the file name of a DLL, without a folder");
        if (!IsFunction(leds.Function))
            throw new FormatException("leds: \"function\" must be the name of a function in the module");
        if (leds.Argument is < 1 or > 4)
            throw new FormatException("leds: \"argument\" must be 1 to 4");
        if (leds.Offset is < 0 or > 65536)
            throw new FormatException("leds: \"offset\" must be 0 to 65536");
        if (!Regex.IsMatch(leds.Format ?? "", "^(?=.*r)(?=.*g)(?=.*b)[rgbx]{3,4}$") || leds.Format.Distinct().Count() != leds.Format.Length)
            throw new FormatException($"leds: unknown format \"{leds.Format}\"; use r, g, b and at most one x, for example \"rgbx\"");
        if (leds.Count < 1 || leds.Count > LedLayout.MaxBytes / leds.Format.Length)
            throw new FormatException($"leds: \"count\" must be 1 to {LedLayout.MaxBytes / leds.Format.Length}");
        if (leds.Layout is not ("interleaved" or "planar"))
            throw new FormatException($"leds: unknown layout \"{leds.Layout}\"; use \"interleaved\" or \"planar\"");
        LedOpen open = null;
        if (leds.Open != null)
        {
            if (!IsFunction(leds.Open.Function))
                throw new FormatException("leds: \"function\" of \"open\" must be the name of a function in the module");
            if (leds.Open.Result is < 0 or > 4294967295L)
                throw new FormatException("leds: \"result\" of \"open\" must be 0 to 4294967295");
            open = new LedOpen(leds.Open.Function, (uint)leds.Open.Result);
        }
        return new LedLayout(leds.Module, leds.Function, leds.Argument, leds.Offset, leds.Count, leds.Format,
            leds.Layout == "planar",
            leds.When == null ? null : ToCondition(leds.When, "leds", index => index == leds.Argument, "the one of the buffer"),
            open);
    }

    internal static LedCondition ToCondition(ConditionJson when, string where, Func<int, bool> taken, string takenName)
    {
        if (when.Argument is < 1 or > 4 || taken(when.Argument))
            throw new FormatException($"{where}: \"argument\" of \"when\" must be 1 to 4 and not {takenName}");
        if (when.Bits is not (8 or 16 or 32))
            throw new FormatException($"{where}: \"bits\" of \"when\" must be 8, 16 or 32");
        long highest = (1L << when.Bits) - 1;
        if (when.Value is not { } value || value < 0 || value > highest)
            throw new FormatException($"{where}: \"value\" of \"when\" must be 0 to {highest}");
        return new LedCondition(when.Argument, (uint)value, when.Bits);
    }

    private static Rule ToRule(RuleJson rule, int number)
    {
        if (string.IsNullOrWhiteSpace(rule?.Match))
            throw new FormatException($"rule {number}: \"match\" is missing");
        if (rule.Signal != "file_open")
            throw new FormatException($"rule {number}: unknown signal \"{rule.Signal}\"");
        if (rule.Phase == null && rule.Detail == null && rule.Count == null && rule.Clear == null && !rule.Match.Contains('{'))
            throw new FormatException($"rule {number} has no effect: give it a \"phase\", \"detail\", \"count\", \"clear\" or a {{name}} in \"match\"");
        return new Rule
        {
            Signal = rule.Signal,
            Match = ToRegex(rule.Match, number),
            Phase = rule.Phase == null ? null : ToPhase(rule.Phase, number),
            When = (rule.When ?? new()).Select(name => ToPhase(name, number)).ToArray(),
            Detail = rule.Detail ?? new(),
            Count = rule.Count,
            Clear = rule.Clear ?? new(),
        };
    }

    private static GamePhase ToPhase(string name, int number)
    {
        // By name only: Enum.Parse would also take numbers.
        foreach (var phase in Enum.GetValues<GamePhase>())
        {
            if (string.Equals(phase.ToString(), name, StringComparison.OrdinalIgnoreCase))
                return phase;
        }
        throw new FormatException($"rule {number}: unknown phase \"{name}\"");
    }

    // "*" any text, "?" one character, "{name}" text without a slash that goes into the detail.
    private static Regex ToRegex(string pattern, int number)
    {
        string source = Regex.Replace(pattern.Replace('\\', '/'), @"\*|\?|\{[^{}]*\}|[^*?{]+|\{", token => token.Value switch
        {
            "*" => ".*",
            "?" => ".",
            ['{', .. var name, '}'] => Regex.IsMatch(name, "^[a-z][a-z0-9_]*$")
                ? $"(?<{name}>[^/]+)"
                : throw new FormatException($"rule {number}: \"{{{name}}}\" is not a name of lower-case letters, digits and _"),
            _ => Regex.Escape(token.Value),
        });
        return new Regex($"^{source}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking);
    }

    internal static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, // a misspelt key must not be ignored
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private sealed class ProfileJson
    {
        [JsonPropertyName("$schema")] public string Schema { get; set; }
        public int Version { get; set; }
        public string Description { get; set; }
        public double StartingSeconds { get; set; } = 60;
        public List<RuleJson> Rules { get; set; }
        public LedsJson Leds { get; set; }
        public List<JsonElement> Watches { get; set; }
    }

    private sealed class LedsJson
    {
        public string Description { get; set; }
        public string Module { get; set; }
        public string Function { get; set; }
        public int Argument { get; set; } = 1;
        public int Offset { get; set; }
        public int Count { get; set; }
        public string Format { get; set; } = "rgb";
        public string Layout { get; set; } = "interleaved";
        public ConditionJson When { get; set; }
        public OpenJson Open { get; set; }
    }

    private sealed class OpenJson
    {
        public string Function { get; set; }
        public long Result { get; set; } = 1;
    }

    internal sealed class ConditionJson
    {
        public int Argument { get; set; }
        public long? Value { get; set; }
        public int Bits { get; set; } = 32;
    }

    private sealed class RuleJson
    {
        public string Description { get; set; }
        public string Signal { get; set; } = "file_open";
        public string Match { get; set; }
        public string Phase { get; set; }
        public List<string> When { get; set; }
        public Dictionary<string, string> Detail { get; set; }
        public string Count { get; set; }
        public List<string> Clear { get; set; }
    }
}
