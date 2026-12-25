using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Settings;

namespace Xrcade.Cabinets;

/// <summary>
/// Which cabinets to put in the world, saved as <c>cabinets.selected</c> in the settings store
/// (user://settings.json, see <see cref="Config"/>). A selection saved by older builds in
/// user://cabinets.cfg is taken over once.
/// Can be overridden for one run with the user argument <c>--cabinets=washer,ring</c>
/// (after <c>--</c> on the Godot command line); the override is not saved. <c>--cabinets=washer@left</c>
/// also names the spot of the room.
///
/// Where the cabinets stand is saved for each room as <c>cabinets.spots.&lt;room&gt;.&lt;spot&gt;</c>.
/// </summary>
public static class CabinetSelection
{
    public const string SettingPath = "cabinets.selected";
    private const string SpotsPath = "cabinets.spots.";
    /// <summary>Where older builds saved the selection.</summary>
    public const string LegacyConfigPath = "user://cabinets.cfg";
    private const string ArgPrefix = "--cabinets=";

    /// <summary>Used when nothing is saved yet: MaiDXR, or the first cabinet there is without it.</summary>
    private const string Preferred = "washer";

    /// <summary>The cabinet to show when none is chosen. Empty when there is no cabinet at all.</summary>
    public static string[] Default()
    {
        var usable = CabinetRegistry.All.Where(c => c.Available).Select(c => c.Id).ToList();
        return usable.Contains(Preferred) ? new[] { Preferred } : usable.Take(1).ToArray();
    }

    /// <summary>The selected cabinet ids, in registry order, unknown ids dropped. Empty only when there is no cabinet at all.</summary>
    public static IReadOnlyList<string> Load()
    {
        string[] ids = FromCommandLine()?.Select(c => c.Id).ToArray() ?? Config.GetStrings(SettingPath) ?? LoadLegacy();

        // Saved ones that cannot be loaded right now stay saved.
        var result = Normalize(ids).Where(id => CabinetRegistry.Find(id).Available).ToList();
        return result.Count > 0 ? result : Default();
    }

    public static void Save(IEnumerable<string> ids)
    {
        _chosen = true;
        Config.Set(SettingPath, Normalize(ids?.ToArray()).ToArray());
        Config.Flush();
    }

    /// <summary>Which cabinet the player put into which spot of a room: cabinet id by spot id.</summary>
    public static Dictionary<string, string> LoadSpots(string roomId)
    {
        var saved = Config.GetKeys(SpotsPath + roomId).ToDictionary(spot => spot,
            spot => Config.GetString($"{SpotsPath}{roomId}.{spot}", ""), StringComparer.OrdinalIgnoreCase);
        foreach (var (id, spot) in (FromCommandLine() ?? new()).Where(c => c.Spot.Length > 0))
        {
            foreach (string other in saved.Where(s => string.Equals(s.Value, id, StringComparison.OrdinalIgnoreCase)).Select(s => s.Key).ToArray())
                saved.Remove(other);
            saved[spot] = id;
        }
        return saved;
    }

    public static void SaveSpots(string roomId, IReadOnlyDictionary<string, string> cabinetBySpot)
    {
        _chosen = true;
        Config.Remove(SpotsPath + roomId);
        foreach (var (spot, cabinet) in cabinetBySpot)
            Config.Set($"{SpotsPath}{roomId}.{spot}", cabinet);
        Config.Flush();
    }

    // What the player chooses during the run counts from then on.
    private static bool _chosen;

    /// <summary>Null: not given, or the player has chosen something else since.</summary>
    private static List<(string Id, string Spot)> FromCommandLine()
    {
        if (_chosen)
            return null;
        string arg = OS.GetCmdlineUserArgs().LastOrDefault(a => a.StartsWith(ArgPrefix, StringComparison.Ordinal));
        return arg?[ArgPrefix.Length..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(c => c.Split('@', 2, StringSplitOptions.TrimEntries)).Select(c => (c[0], c.Length > 1 ? c[1] : "")).ToList();
    }

    private static string[] LoadLegacy()
    {
        var config = new ConfigFile();
        if (config.Load(LegacyConfigPath) != Error.Ok)
            return null;
        var ids = config.GetValue("cabinets", "selected", new string[0]).AsStringArray();
        Config.Set(SettingPath, Normalize(ids).ToArray());
        GD.Print($"[{DateTime.Now:HH:mm:ss}] Cabinet selection moved from {LegacyConfigPath} to {Config.GlobalPath}");
        return ids;
    }

    private static List<string> Normalize(string[] ids)
    {
        var wanted = new HashSet<string>(ids ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        return CabinetRegistry.All.Where(c => wanted.Contains(c.Id)).Select(c => c.Id).ToList();
    }
}
