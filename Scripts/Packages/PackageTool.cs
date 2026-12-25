using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Api;
using Xrcade.Cabinets;
using Xrcade.Worlds;

namespace Xrcade.Packages;

/// <summary>The package builder and its checks for the editor add-on addons/xrcade_kit, which is GDScript.</summary>
[Tool]
public partial class PackageTool : RefCounted
{
    public int ApiVersion => XRCadeApi.CurrentVersion;

    /// <summary>Files the last <see cref="Build"/> left out.</summary>
    public string[] Notes { get; private set; } = Array.Empty<string>();

    /// <summary>Why an id cannot be used for something new, "" when it can.</summary>
    public string IdProblem(string id)
    {
        if (!PackageManifest.IsId(id))
            return "Use a-z, 0-9, - and _, and start with a letter";
        return Rules().IdProblem(id) ?? (PackageOrigins.OfficialOf(id) is { } official ? $"The id '{id}' belongs to github.com/{official}" : null) ?? (DirAccess.DirExistsAbsolute("res://mods/" + id) ? $"mods/{id} exists already" : "");
    }

    /// <summary>Writes mods/&lt;id&gt; as a package. Returns what is wrong, empty when the file was written.</summary>
    public string[] Build(string id, string outFile)
    {
        var errors = PackageBuilder.Build(ProjectSettings.GlobalizePath("res://"), id, ProjectSettings.GlobalizePath(outFile), Rules(), out List<string> notes);
        Notes = notes.ToArray();
        return errors.ToArray();
    }

    /// <summary>Writes the package and its xrcade.json into a folder, for a release on GitHub.</summary>
    public string[] BuildRelease(string id, string outFolder)
    {
        var errors = PackageBuilder.BuildRelease(ProjectSettings.GlobalizePath("res://"), id, ProjectSettings.GlobalizePath(outFolder), Rules(), out List<string> notes);
        Notes = notes.ToArray();
        return errors.ToArray();
    }

    private static PackageRules Rules() => new()
    {
        ApiVersion = XRCadeApi.CurrentVersion, IsKey = KeyCodes.IsKey, IdProblem = PackageStore.BuiltInProblem, Guard = () => PackageApi.Rules,
    };
}
