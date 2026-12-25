using System;
using System.Collections.Generic;
using Godot;

namespace Xrcade.Packages;

/// <summary>Makes the files of a checked package readable below res://.</summary>
public static class PackageMounter
{
    /// <param name="zipPath">Must end with .zip: Godot refuses every other extension.</param>
    /// <returns>What went wrong, null when nothing did.</returns>
    public static string Mount(string zipPath, IReadOnlyList<string> files)
    {
        // Files XRCade has are never replaced, whatever is in the package.
        if (!ProjectSettings.LoadResourcePack(zipPath, false))
            return "Godot cannot open the file";
        AddUids(files);
        return null;
    }

    // A finished build knows only the uids of its own files. Scenes also name the path, but a script
    // that loads "uid://..." would find nothing.
    private static void AddUids(IReadOnlyList<string> files)
    {
        foreach (string file in files)
        {
            if (file.StartsWith(PackageFile.ImportedFolder, StringComparison.Ordinal))
                continue;
            string path = "res://" + file;
            foreach (string ending in new[] { ".import", ".remap", ".uid" })
                path = path.TrimSuffix(ending);
            if (!ResourceLoader.Exists(path))
                continue;
            long uid = ResourceLoader.GetResourceUid(path);
            if (uid != ResourceUid.InvalidId && !ResourceUid.HasId(uid))
                ResourceUid.AddId(uid, path);
        }
    }
}
