using System.Text.Json.Nodes;

namespace Xrcade.Settings;

/// <summary>Settings that are stored under another name since an update. The player keeps the value.</summary>
internal static class MovedSettings
{
    private static readonly (string Section, string Key, string NewSection, string NewKey)[] Moves =
    {
        ("graphics", "reflections", "ring", "reflections"),
    };

    /// <summary>True when something was moved, so the file has to be written.</summary>
    public static bool Apply(JsonObject root)
    {
        bool moved = false;
        foreach (var (section, key, newSection, newKey) in Moves)
        {
            if (root[section] is not JsonObject from || from[key] is not { } value)
                continue;
            from.Remove(key);
            moved = true;
            if (root[newSection] is not JsonObject to)
                root[newSection] = to = new JsonObject();
            // A value chosen under the new name is the newer one.
            to.TryAdd(newKey, value);
        }
        return moved;
    }
}
