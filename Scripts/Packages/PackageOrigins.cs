using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Xrcade.Settings;

namespace Xrcade.Packages;

/// <summary>Where packages come from: the repository each one is tied to, and the files that come with XRCade.</summary>
public static class PackageOrigins
{
    public const string OfficialOwner = "xrcadeproject";
    private const string SourcePath = "packages.source.";

    private static readonly Dictionary<string, GitHubRepository> Official = new(StringComparer.Ordinal)
    {
        ["washer"] = new(OfficialOwner, "maidxr-cabinet"), ["ring"] = new(OfficialOwner, "wacvr-cabinet"),
    };

    /// <summary>The repository an id is reserved for, null for a free id.</summary>
    public static GitHubRepository OfficialOf(string id) => Official.GetValueOrDefault(id);

    public static bool IsOfficial(GitHubRepository source) => source != null && source.Owner.Equals(OfficialOwner, StringComparison.OrdinalIgnoreCase);

    /// <summary>The repository a package was installed from. Updates come from there and from nowhere else. Null for a file.</summary>
    public static GitHubRepository SourceOf(string id) => GitHubRepository.Parse(Config.GetString(SourcePath + id, ""));

    internal static void SetSource(string id, GitHubRepository source)
    {
        if (source == null)
            Config.Remove(SourcePath + id);
        else
            Config.Set(SourcePath + id, source.ToString());
    }

    /// <summary>The address of GitHub, or a server on this PC in tests.</summary>
    internal static GitHubSource GitHub() => new(TestAddress);

    internal static string TestAddress => Config.GetString("packages.github", "");

    /// <summary>The folder "cabinets" beside the program. In the editor it is the one of the setting packages.bundled.</summary>
    private static string BundledFolder => OS.HasFeature("editor") ? Config.GetString("packages.bundled", "")
        : Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? "", "cabinets");

    public static IReadOnlyList<string> BundledFiles()
    {
        string folder = BundledFolder;
        try
        {
            return folder.Length > 0 && Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*" + PackageFile.Extension).OrderBy(f => f, StringComparer.Ordinal).ToArray() : Array.Empty<string>();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            PackageStore.Log($"cannot look into {folder}: {e.Message}", true);
            return Array.Empty<string>();
        }
    }
}
