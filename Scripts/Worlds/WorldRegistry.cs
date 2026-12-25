using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Xrcade.Worlds;

/// <summary>A room or environment the player can stand in.</summary>
/// <param name="Id">Stable id stored in the user's settings, e.g. "arcade".</param>
/// <param name="DisplayName">Name shown on the settings panel.</param>
/// <param name="ScenePath">
/// World scene, instanced at runtime by <see cref="WorldLoader"/>. Needs a floor with collision at
/// y = 0 and one WorldEnvironment. Cabinets stand around x = 0, z = -1.5 and face +Z; the player starts at the origin.
/// </param>
/// <param name="WalkArea">Free floor (X/Z). A player outside it after a world change is put back at the origin.</param>
/// <param name="Thumbnail">Picture for the menus. The built-in ones come from tools/render-thumbnails.gd.</param>
/// <param name="Available">False: an imported room that cannot be loaded. It is listed, but cannot be chosen.</param>
/// <param name="FromPackage">Imported, or made in this project below mods/.</param>
public sealed record WorldInfo(string Id, string DisplayName, string ScenePath, Rect2 WalkArea, string Thumbnail = "",
    bool Available = true, bool FromPackage = false);

/// <summary>The worlds XRCade ships with, followed by the imported ones (see <see cref="Packages.PackageStore"/>).</summary>
public static class WorldRegistry
{
    /// <summary>Used when nothing (or an unknown id) is saved.</summary>
    public const string DefaultId = "arcade";

    public static readonly IReadOnlyList<WorldInfo> BuiltIn = new[]
    {
        new WorldInfo("arcade", "Arcade room", "res://Scenes/Worlds/arcade_room.tscn", new Rect2(-2.9f, -3.1f, 5.8f, 6.2f),
            "res://Images/Thumbnails/world_arcade.png"),
        new WorldInfo("midnight", "Midnight grid", "res://Scenes/Worlds/midnight_grid.tscn", new Rect2(-15, -15, 30, 30),
            "res://Images/Thumbnails/world_midnight.png"),
        new WorldInfo("plain", "Plain floor", "res://Scenes/Worlds/plain_floor.tscn", new Rect2(-2.5f, -2.5f, 5, 5),
            "res://Images/Thumbnails/world_plain.png"),
    };

    /// <summary>Built-in worlds first, so the order does not change with an import. Never empty.</summary>
    public static IReadOnlyList<WorldInfo> All { get; private set; } = BuiltIn;

    /// <summary>Raised on the main thread after <see cref="All"/> changed.</summary>
    public static event Action Changed;

    internal static void SetPackages(IEnumerable<WorldInfo> worlds)
    {
        var all = BuiltIn.Concat(worlds).ToArray();
        if (all.SequenceEqual(All))
            return;
        All = all;
        Changed?.Invoke();
    }

    public static WorldInfo Find(string id)
    {
        foreach (var world in All)
        {
            if (string.Equals(world.Id, id, StringComparison.OrdinalIgnoreCase))
                return world;
        }
        return null;
    }
}
