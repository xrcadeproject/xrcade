using System;
using System.Collections.Generic;
using Godot;

namespace Xrcade.Packages;

/// <summary>Makes the files of a checked package readable below res://.</summary>
public static class PackageMounter
{
    /// <param name="zipPath">Must end with .zip: Godot refuses every other extension.</param>
    /// <param name="replace">Files of the same names from a package that was loaded before are replaced.</param>
    /// <returns>What went wrong, null when nothing did.</returns>
    public static string Mount(string zipPath, IReadOnlyList<string> files, bool replace = false)
    {
        // Files XRCade has are never replaced, whatever is in the package. The check refuses a package with such a file.
        if (!ProjectSettings.LoadResourcePack(zipPath, replace))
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
