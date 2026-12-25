using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Godot;

namespace Xrcade.Settings;

/// <summary>
/// Persistent user settings, stored as JSON in <c>user://settings.json</c>
/// (on Windows: <c>%APPDATA%\Godot\app_userdata\xrcade\settings.json</c>).
///
/// Keys are dotted paths, the first part is the section: <c>player.hand_size</c>,
/// <c>washer.touch_offset_mm</c>. Missing keys return the caller's default, so the
/// file only holds what the user changed. Writes are batched and flushed about a
/// second after the last change, and on <see cref="Flush"/>.
///
/// The file is read once on first use; edits made by hand while XRCade runs are
/// overwritten by the next change, so edit it with XRCade closed.
/// </summary>
public static class Config
{
    public const string FilePath = "user://settings.json";
    private const double SaveDelaySeconds = 1.0;

    /// <summary>Raised on the main thread after a value changed. Argument: the dotted path, or a section name after <see cref="ResetSection"/>.</summary>
    public static event Action<string> Changed;

    private static JsonObject _root;
    private static bool _dirty;
    private static bool _saveScheduled;

    private static JsonObject Root
    {
        get
        {
            if (_root == null)
                Load();
            return _root;
        }
    }

    // ---- getters -------------------------------------------------------

    public static bool Has(string path) => Find(path) != null;

    public static float GetFloat(string path, float fallback)
    {
        var node = Find(path);
        try { return node != null ? node.GetValue<float>() : fallback; }
        catch (Exception) { return TryParse(node, fallback); }
    }

    public static int GetInt(string path, int fallback)
    {
        var node = Find(path);
        try { return node != null ? node.GetValue<int>() : fallback; }
        catch (Exception) { return (int)TryParse(node, fallback); }
    }

    public static bool GetBool(string path, bool fallback)
    {
        var node = Find(path);
        try { return node != null ? node.GetValue<bool>() : fallback; }
        catch (Exception) { return fallback; }
    }

    public static string GetString(string path, string fallback)
    {
        var node = Find(path);
        try { return node != null ? node.GetValue<string>() : fallback; }
        catch (Exception) { return node?.ToJsonString() ?? fallback; }
    }

    public static Vector3 GetVector3(string path, Vector3 fallback)
    {
        var a = GetFloats(path, 3);
        return a == null ? fallback : new Vector3(a[0], a[1], a[2]);
    }

    public static Quaternion GetQuaternion(string path, Quaternion fallback)
    {
        var a = GetFloats(path, 4);
        return a == null ? fallback : new Quaternion(a[0], a[1], a[2], a[3]).Normalized();
    }

    /// <summary>A list of strings, or null when the key is missing or not a list of strings.</summary>
    public static string[] GetStrings(string path)
    {
        if (Find(path) is not JsonArray arr)
            return null;
        try { return arr.Select(n => n.GetValue<string>()).ToArray(); }
        catch (Exception) { return null; }
    }

    /// <summary>Names directly below a path, e.g. the ids below "packages.installed".</summary>
    public static string[] GetKeys(string path) => Find(path) is JsonObject group ? group.Select(p => p.Key).ToArray() : Array.Empty<string>();

    // ---- setters -------------------------------------------------------

    public static void Set(string path, string[] values) =>
        SetNode(path, new JsonArray((values ?? Array.Empty<string>()).Select(v => (JsonNode)JsonValue.Create(v)).ToArray()));

    public static void Set(string path, float value) => SetNode(path, JsonValue.Create(Math.Round(value, 4)));
    public static void Set(string path, int value) => SetNode(path, JsonValue.Create(value));
    public static void Set(string path, bool value) => SetNode(path, JsonValue.Create(value));
    public static void Set(string path, string value) => SetNode(path, JsonValue.Create(value));
    public static void Set(string path, Vector3 v) => SetNode(path, new JsonArray(R(v.X), R(v.Y), R(v.Z)));
    public static void Set(string path, Quaternion q) => SetNode(path, new JsonArray(R(q.X), R(q.Y), R(q.Z), R(q.W)));

    /// <summary>Removes one key, so the default applies again.</summary>
    public static void Remove(string path)
    {
        var (parent, key) = Walk(path, create: false);
        if (parent == null || !parent.Remove(key))
            return;
        MarkDirty();
        Changed?.Invoke(path);
    }

    /// <summary>Removes every key of a section (e.g. "player"), so all its defaults apply again.</summary>
    public static void ResetSection(string section)
    {
        if (!Root.Remove(section))
            return;
        MarkDirty();
        Changed?.Invoke(section);
    }

    /// <summary>Writes pending changes now. Call when quitting.</summary>
    public static void Flush()
    {
        if (!_dirty || _root == null)
            return;
        _dirty = false;
        try
        {
            var json = Sorted(_root).ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            using var file = FileAccess.Open(FilePath, FileAccess.ModeFlags.Write);
            if (file == null)
            {
                GD.PushWarning($"Settings: cannot write {GlobalPath}: {FileAccess.GetOpenError()}");
                return;
            }
            file.StoreString(json);
        }
        catch (Exception e)
        {
            GD.PushWarning($"Settings: cannot write {GlobalPath}: {e.Message}");
        }
    }

    public static string GlobalPath => ProjectSettings.GlobalizePath(FilePath);

    // ---- internals -----------------------------------------------------

    private static void Load()
    {
        _root = new JsonObject();
        if (!FileAccess.FileExists(FilePath))
            return;
        string text = FileAccess.GetFileAsString(FilePath);
        try
        {
            if (JsonNode.Parse(text) is JsonObject obj)
            {
                _root = obj;
                if (MovedSettings.Apply(obj))
                    MarkDirty();
                GD.Print($"Settings: loaded {GlobalPath}");
                return;
            }
        }
        catch (JsonException) { }

        // Keep the broken file for the user instead of silently overwriting it.
        string backup = FilePath + ".broken";
        DirAccess.CopyAbsolute(FilePath, backup);
        GD.PushWarning($"Settings: {GlobalPath} is not valid JSON, starting with defaults (copy saved as {ProjectSettings.GlobalizePath(backup)})");
    }

    private static JsonNode Find(string path)
    {
        var (parent, key) = Walk(path, create: false);
        return parent != null && parent.TryGetPropertyValue(key, out var node) ? node : null;
    }

    private static (JsonObject parent, string key) Walk(string path, bool create)
    {
        string[] parts = path.Split('.');
        JsonObject obj = Root;
        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (obj[parts[i]] is JsonObject child)
            {
                obj = child;
                continue;
            }
            if (!create)
                return (null, null);
            child = new JsonObject();
            obj[parts[i]] = child;
            obj = child;
        }
        return (obj, parts[^1]);
    }

    private static void SetNode(string path, JsonNode value)
    {
        // Round-trip through text so every value is backed the same way as a loaded file
        // (GetValue<float> then works on numbers written as int and vice versa).
        value = JsonNode.Parse(value.ToJsonString());
        var (parent, key) = Walk(path, create: true);
        if (parent.TryGetPropertyValue(key, out var old) && old != null && JsonNode.DeepEquals(old, value))
            return;
        parent[key] = value;
        MarkDirty();
        Changed?.Invoke(path);
    }

    private static void MarkDirty()
    {
        _dirty = true;
        if (_saveScheduled)
            return;
        if (Engine.GetMainLoop() is SceneTree tree)
        {
            _saveScheduled = true;
            tree.CreateTimer(SaveDelaySeconds, processAlways: true, processInPhysics: false, ignoreTimeScale: true)
                .Timeout += () => { _saveScheduled = false; Flush(); };
        }
        else
        {
            Flush();
        }
    }

    private static float[] GetFloats(string path, int count)
    {
        if (Find(path) is not JsonArray arr || arr.Count != count)
            return null;
        try { return arr.Select(n => n.GetValue<float>()).ToArray(); }
        catch (Exception) { return null; }
    }

    private static float TryParse(JsonNode node, float fallback) =>
        node != null && float.TryParse(node.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out float f) ? f : fallback;

    private static double R(float f) => Math.Round(f, 5);

    private static JsonObject Sorted(JsonObject obj)
    {
        var copy = new JsonObject();
        foreach (var (key, value) in obj.OrderBy(p => p.Key, StringComparer.Ordinal))
            copy[key] = value is JsonObject child ? Sorted(child) : value?.DeepClone();
        return copy;
    }
}
