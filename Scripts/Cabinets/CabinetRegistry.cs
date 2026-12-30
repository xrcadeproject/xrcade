using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Xrcade.Cabinets;

/// <summary>A cabinet the player can choose.</summary>
/// <param name="Id">Stable id stored in the user's selection, e.g. "washer".</param>
/// <param name="DisplayName">Name shown in menus.</param>
/// <param name="ScenePath">Cabinet scene, instanced at runtime by <see cref="CabinetLoader"/>.</param>
/// <param name="Width">Footprint width in metres, used to place cabinets side by side.</param>
/// <param name="SpawnOffset">Offset from the cabinet's slot (e.g. to line up the play position).</param>
/// <param name="Thumbnail">Picture for the menus.</param>
/// <param name="Available">False: an imported cabinet that cannot be loaded. It is listed, but cannot be chosen.</param>
/// <param name="FromPackage">Imported, or made in this project below mods/.</param>
public sealed record CabinetInfo(string Id, string DisplayName, string ScenePath, float Width, Vector3 SpawnOffset, string Thumbnail = "",
    bool Available = true, bool FromPackage = false, bool CanPause = true);

/// <summary>The cabinets XRCade ships with, followed by the imported ones (see <see cref="Packages.PackageStore"/>).</summary>
public static class CabinetRegistry
{
    /// <summary>Cabinets inside the program itself. None: the ones XRCade ships with are packages too.</summary>
    public static readonly IReadOnlyList<CabinetInfo> BuiltIn = Array.Empty<CabinetInfo>();

    /// <summary>The one XRCade starts with comes first, so it gets its place in a room before the others. Can be empty.</summary>
    public static IReadOnlyList<CabinetInfo> All { get; private set; } = BuiltIn;

    /// <summary>Raised on the main thread after <see cref="All"/> changed.</summary>
    public static event Action Changed;

    internal static void SetPackages(IEnumerable<CabinetInfo> cabinets)
    {
        var all = BuiltIn.Concat(cabinets.OrderByDescending(c => c.Id == CabinetSelection.PreferredId)).ToArray();
        if (all.SequenceEqual(All))
            return;
        All = all;
        Changed?.Invoke();
    }

    public static CabinetInfo Find(string id)
    {
        foreach (var cabinet in All)
        {
            if (string.Equals(cabinet.Id, id, StringComparison.OrdinalIgnoreCase))
                return cabinet;
        }
        return null;
    }
}
