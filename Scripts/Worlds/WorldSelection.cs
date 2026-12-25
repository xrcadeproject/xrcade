using System;
using System.Linq;
using Godot;
using Xrcade.Settings;

namespace Xrcade.Worlds;

/// <summary>
/// Which world to stand in, saved by id as <c>world.selected</c> in user://settings.json.
/// Can be overridden for one run with the user argument <c>--world=midnight</c>
/// (after <c>--</c> on the Godot command line); the override is not saved.
/// </summary>
public static class WorldSelection
{
    public const string SettingPath = "world.selected";
    private const string ArgPrefix = "--world=";

    public static readonly ChoiceSetting Setting = new()
    {
        Path = SettingPath, Label = "World",
        Default = Math.Max(0, WorldRegistry.BuiltIn.ToList().FindIndex(w => w.Id == WorldRegistry.DefaultId)),
    };

    static WorldSelection()
    {
        WorldRegistry.Changed += UseRegistry;
        UseRegistry();
    }

    private static void UseRegistry()
    {
        Setting.Options = WorldRegistry.All.Select(w => w.DisplayName).ToArray();
        Setting.Values = WorldRegistry.All.Select(w => w.Id).ToArray();
        Setting.Images = WorldRegistry.All.Select(w => w.Thumbnail).ToArray();
    }

    /// <summary>The world chosen on the settings panel, or the default.</summary>
    public static WorldInfo Saved =>
        WorldRegistry.All[Setting.Value] is { Available: true } world ? world : WorldRegistry.Find(WorldRegistry.DefaultId);

    /// <summary>The world to start with: the command line's, else the saved one.</summary>
    public static WorldInfo Load()
    {
        foreach (var arg in OS.GetCmdlineUserArgs())
        {
            if (!arg.StartsWith(ArgPrefix, StringComparison.Ordinal))
                continue;
            string id = arg[ArgPrefix.Length..].Trim();
            var world = WorldRegistry.Find(id);
            if (world is { Available: true })
                return world;
            GD.PushWarning($"Unknown world '{id}'. Known worlds: {string.Join(", ", WorldRegistry.All.Where(w => w.Available).Select(w => w.Id))}");
        }
        return Saved;
    }
}
