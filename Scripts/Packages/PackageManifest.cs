using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Xrcade.Packages;

public enum PackageKind { Cabinet, Room }

/// <summary>
/// manifest.json of a package, see docs/package-manifest.schema.json. Free of Godot types, so
/// tests/Packages.Tests can check it without the engine.
/// </summary>
public sealed partial class PackageManifest
{
    public const string FileName = "manifest.json";
    public const int CurrentFormat = 1;
    public const int MaxName = 40;
    public const int MaxDescription = 200;
    private const int MaxSettings = 40;

    private static readonly string[] CommonFields =
        { "$schema", "format", "type", "id", "name", "author", "version", "min_api", "description", "scene", "thumbnail", "settings" };
    private static readonly string[] CabinetFields = { "width", "spawn_offset" };
    private static readonly string[] RoomFields = { "walk_area" };

    public PackageKind Kind { get; private set; }
    public string Id { get; private set; } = "";
    public string Name { get; private set; } = "";
    public string Author { get; private set; } = "";
    public string Version { get; private set; } = "";
    public int MinApi { get; private set; } = 1;
    /// <summary>One line, empty for none.</summary>
    public string Description { get; private set; } = "";
    /// <summary>Path below the package's folder.</summary>
    public string Scene { get; private set; } = "";
    /// <summary>Path below the package's folder, empty for none.</summary>
    public string Thumbnail { get; private set; } = "";
    /// <summary>Cabinets: metres.</summary>
    public float Width { get; private set; } = 1f;
    /// <summary>Cabinets: x, y, z in metres.</summary>
    public float[] SpawnOffset { get; private set; } = { 0, 0, 0 };
    /// <summary>Rooms: x, z, width, depth in metres.</summary>
    public float[] WalkArea { get; private set; } = { -2.5f, -2.5f, 5, 5 };
    public IReadOnlyList<SettingSpec> Settings { get; private set; } = Array.Empty<SettingSpec>();

    /// <summary>The package's folder in a zip, e.g. "mods/neon/".</summary>
    public string Folder => FolderOf(Id);
    public string ScenePath => "res://" + Folder + Scene;
    public string ThumbnailPath => Thumbnail.Length == 0 ? "" : "res://" + Folder + Thumbnail;

    public static string FolderOf(string id) => "mods/" + id + "/";

    [GeneratedRegex(@"\A[a-z][a-z0-9_-]{0,39}\z")]
    private static partial Regex IdPattern();

    [GeneratedRegex(@"\A[0-9]+(\.[0-9]+){0,3}(-preview\.[0-9]{1,9})?\z")]
    private static partial Regex VersionPattern();

    public static bool IsVersion(string version) => VersionPattern().IsMatch(version);

    /// <summary>False for control and direction characters, which could make a question say something else.</summary>
    internal static bool IsShowable(string text) => !text.Any(c => char.IsControl(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format
        or System.Globalization.UnicodeCategory.LineSeparator or System.Globalization.UnicodeCategory.ParagraphSeparator);

    public static bool IsId(string id) => id != null && IdPattern().IsMatch(id);

    /// <summary>Reads a manifest. Null when <paramref name="errors"/> has entries, one per wrong field.</summary>
    public static PackageManifest Parse(string json, out List<string> errors, Func<string, bool> isKey = null)
    {
        errors = new List<string>();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (JsonException e)
        {
            errors.Add($"{FileName} is not valid JSON: {e.Message}");
            return null;
        }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{FileName} must be a JSON object");
                return null;
            }
            var manifest = new PackageManifest();
            manifest.Read(new Fields(document.RootElement, "", errors), errors, isKey);
            return errors.Count == 0 ? manifest : null;
        }
    }

    private void Read(Fields fields, List<string> errors, Func<string, bool> isKey)
    {
        int format = fields.Int("format", 0, true);
        if (format > CurrentFormat)
        {
            errors.Add($"format {format} needs a newer XRCade");
            return;
        }
        if (fields.Has("format") && format != CurrentFormat)
            errors.Add($"format must be {CurrentFormat}");

        string type = fields.Text("type", 10, true);
        bool known = type is "cabinet" or "room";
        if (type.Length > 0 && !known)
            errors.Add($"type must be \"cabinet\" or \"room\", not \"{type}\"");
        Kind = type == "room" ? PackageKind.Room : PackageKind.Cabinet;
        if (known)
            fields.OnlyKnown(CommonFields.Concat(Kind == PackageKind.Cabinet ? CabinetFields : RoomFields).ToArray(), $"a {type}");

        Id = fields.Text("id", 200, true);
        if (Id.Length > 0 && !IsId(Id))
            errors.Add("id may only have a-z, 0-9, - and _, starts with a letter and has at most 40 characters");
        Name = fields.Text("name", MaxName, true);
        Author = fields.Text("author", MaxName, true);
        Version = fields.Text("version", 30, true);
        if (Version.Length > 0 && !VersionPattern().IsMatch(Version))
            errors.Add("version must be numbers with dots, optionally ending in \"-preview.N\", for example \"1.0.0\" or \"1.1.0-preview.3\"");
        MinApi = fields.Int("min_api", 1, true);
        if (MinApi < 1)
            errors.Add("min_api must be 1 or more");
        Description = fields.Text("description", MaxDescription, false);
        Scene = PathField(fields, errors, "scene", true, ".tscn", ".scn");
        Thumbnail = PathField(fields, errors, "thumbnail", false, ".png", ".jpg", ".jpeg", ".webp");

        if (known && Kind == PackageKind.Cabinet)
        {
            Width = (float)fields.Number("width", 1, true);
            if (!(Width >= 0.2f && Width <= 10f))
                errors.Add("width must be between 0.2 and 10 metres");
            SpawnOffset = fields.Numbers("spawn_offset", new float[] { 0, 0, 0 }, 10);
        }
        else if (known)
        {
            WalkArea = fields.Numbers("walk_area", WalkArea, 500);
            if (WalkArea[2] < 1 || WalkArea[3] < 1)
                errors.Add("walk_area is [x, z, width, depth]; width and depth must be 1 metre or more");
        }
        if (known)
            ReadSettings(fields, errors, isKey);
    }

    private void ReadSettings(Fields fields, List<string> errors, Func<string, bool> isKey)
    {
        if (!fields.Array("settings", out var list))
            return;
        var specs = new List<SettingSpec>();
        int number = 0;
        foreach (var element in list.EnumerateArray())
        {
            string at = $"settings[{number++}]";
            if (element.ValueKind != JsonValueKind.Object)
            {
                errors.Add($"{at} must be an object");
                continue;
            }
            int before = errors.Count;
            var row = new Fields(element, at + ".", errors);
            string type = row.Text("type", 10, true);
            string name = row.Text("name", 40, true);
            string label = row.Text("label", SettingSpec.MaxLabel, true);
            string[] common = { "name", "label", "type", "default" };
            SettingSpec spec = null;
            switch (type)
            {
                case "bool":
                    row.OnlyKnown(common, "a bool setting");
                    spec = new SettingSpec { Kind = SettingKind.Bool, DefaultBool = row.Bool("default", false) };
                    break;
                case "number":
                    row.OnlyKnown(common.Concat(new[] { "min", "max", "step", "unit" }).ToArray(), "a number setting");
                    double min = row.Number("min", 0, true);
                    double max = row.Number("max", 1, true);
                    spec = new SettingSpec
                    {
                        Kind = SettingKind.Number, Min = min, Max = max, Step = row.Number("step", (max - min) / 10, false),
                        DefaultNumber = row.Number("default", min, false), Unit = row.Text("unit", 8, false),
                    };
                    break;
                case "choice":
                    row.OnlyKnown(common.Append("options").ToArray(), "a choice setting");
                    string[] options = row.Texts("options", SettingSpec.MaxLabel);
                    spec = new SettingSpec
                    {
                        Kind = SettingKind.Choice, Options = options,
                        DefaultText = row.Has("default") ? row.Text("default", SettingSpec.MaxLabel, false) : options.FirstOrDefault() ?? "",
                    };
                    break;
                case "key":
                    row.OnlyKnown(common, "a key setting");
                    spec = new SettingSpec { Kind = SettingKind.Key, DefaultText = row.Text("default", 30, false) };
                    break;
                case "":
                    break;
                default:
                    errors.Add($"{at}.type must be bool, number, choice or key, not \"{type}\"");
                    break;
            }
            if (spec == null || errors.Count > before)
                continue;
            spec = spec with { Name = name, Label = label };
            if (spec.Problem(isKey) is string problem)
                errors.Add($"{at}: {problem}");
            else if (specs.Exists(s => s.Name == name))
                errors.Add($"{at}: there are two settings with the name '{name}'");
            else
                specs.Add(spec);
        }
        if (number > MaxSettings)
            errors.Add($"settings: at most {MaxSettings}");
        Settings = specs;
    }

    private static string PathField(Fields fields, List<string> errors, string name, bool required, params string[] endings)
    {
        string path = fields.Text(name, 200, required);
        if (path.Length == 0)
            return "";
        if (PackageFile.NameProblem(path) is string problem)
            errors.Add($"{name}: {problem}. Give the path below the package's folder, for example \"cabinet.tscn\"");
        else if (!endings.Any(e => path.EndsWith(e, StringComparison.Ordinal)))
            errors.Add($"{name} must end with {string.Join(" or ", endings)}");
        return path;
    }

    /// <summary>Reads the fields of one JSON object and notes what is wrong with them.</summary>
    private sealed class Fields
    {
        private readonly JsonElement _object;
        private readonly string _at;
        private readonly List<string> _errors;

        public Fields(JsonElement element, string at, List<string> errors) => (_object, _at, _errors) = (element, at, errors);

        public bool Has(string name) => _object.TryGetProperty(name, out _);

        public void OnlyKnown(string[] names, string what)
        {
            foreach (var property in _object.EnumerateObject())
            {
                if (!names.Contains(property.Name))
                    _errors.Add($"{_at}{property.Name} is not a field of {what}");
            }
        }

        private bool Find(string name, bool required, JsonValueKind kind, string expected, out JsonElement value)
        {
            if (!_object.TryGetProperty(name, out value))
            {
                if (required)
                    _errors.Add($"{_at}{name} is missing");
                return false;
            }
            bool fits = value.ValueKind == kind || (kind == JsonValueKind.True && value.ValueKind == JsonValueKind.False);
            if (!fits)
                _errors.Add($"{_at}{name} must be {expected}");
            return fits;
        }

        public string Text(string name, int max, bool required)
        {
            if (!Find(name, required, JsonValueKind.String, "a text", out var value))
                return "";
            return Check(name, value, max, required);
        }

        private string Check(string name, JsonElement value, int max, bool required)
        {
            string text;
            try { text = value.GetString().Trim(); }
            catch (InvalidOperationException) { text = "\0"; } // half a surrogate pair
            if (!IsShowable(text))
                _errors.Add($"{_at}{name} has characters that cannot be shown");
            else if (text.Length > max)
                _errors.Add($"{_at}{name} may have at most {max} characters");
            else if (required && text.Length == 0)
                _errors.Add($"{_at}{name} is empty");
            else
                return text;
            return "";
        }

        public string[] Texts(string name, int max)
        {
            if (!Array(name, out var list))
            {
                if (!Has(name))
                    _errors.Add($"{_at}{name} is missing");
                return System.Array.Empty<string>();
            }
            if (list.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.String))
            {
                _errors.Add($"{_at}{name} must be a list of texts");
                return System.Array.Empty<string>();
            }
            return list.EnumerateArray().Select(e => Check(name, e, max, true)).ToArray();
        }

        public bool Bool(string name, bool fallback) =>
            Find(name, false, JsonValueKind.True, "true or false", out var value) ? value.GetBoolean() : fallback;

        public int Int(string name, int fallback, bool required)
        {
            if (!Find(name, required, JsonValueKind.Number, "a whole number", out var value))
                return fallback;
            if (value.TryGetInt32(out int number))
                return number;
            _errors.Add($"{_at}{name} must be a whole number");
            return fallback;
        }

        public double Number(string name, double fallback, bool required)
        {
            if (!Find(name, required, JsonValueKind.Number, "a number", out var value))
                return fallback;
            if (value.TryGetDouble(out double number) && double.IsFinite(number))
                return number;
            _errors.Add($"{_at}{name} is not a usable number");
            return fallback;
        }

        public bool Array(string name, out JsonElement value) => Find(name, false, JsonValueKind.Array, "a list", out value);

        public float[] Numbers(string name, float[] fallback, double limit)
        {
            if (!Array(name, out var list))
                return fallback;
            var numbers = new List<float>();
            foreach (var element in list.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out double n) && Math.Abs(n) <= limit)
                    numbers.Add((float)n);
            }
            if (numbers.Count == fallback.Length && list.GetArrayLength() == fallback.Length)
                return numbers.ToArray();
            _errors.Add($"{_at}{name} must be a list of {fallback.Length} numbers, none above {limit}");
            return fallback;
        }
    }
}
