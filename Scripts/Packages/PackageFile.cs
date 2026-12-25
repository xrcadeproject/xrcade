using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Xrcade.Packages;

/// <summary>What the running XRCade knows that a package has to fit to.</summary>
public sealed class PackageRules
{
    public int ApiVersion = 1;
    /// <summary>Whether XRCade has a file of this name, e.g. "Scenes/Main/main.tscn".</summary>
    public Func<string, bool> FileExists = _ => false;
    /// <summary>Why an id cannot be used, null when it can.</summary>
    public Func<string, string> IdProblem = _ => null;
    public Func<string, bool> IsKey;
}

/// <summary>Result of <see cref="PackageFile.Inspect"/>.</summary>
public sealed record PackageReport(PackageManifest Manifest, bool HasScripts, IReadOnlyList<string> Files, IReadOnlyList<string> Errors)
{
    public bool Ok => Errors.Count == 0;
}

/// <summary>
/// Checks a package file (a zip) before Godot sees it. Nothing is unpacked to disk. Free of Godot
/// types, so tests/Packages.Tests can check it without the engine.
/// </summary>
public static partial class PackageFile
{
    public const string Extension = ".xrcade";
    public const string ImportedFolder = ".godot/imported/";
    public const int MaxEntries = 5000;
    public const long MaxFileBytes = 512L << 20;
    public const long MaxTotalBytes = 1024L << 20;
    private const long MaxManifestBytes = 256 << 10;
    /// <summary>Scenes and scripts are read into memory to look for scripts.</summary>
    private const long MaxTextBytes = 64L << 20;
    private const int MaxErrors = 12;

    /// <summary>
    /// Everything a scene can be made of. A list of what is allowed, because no list of what is
    /// harmful would ever be complete.
    /// </summary>
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        // scenes, resources, scripts
        "tscn", "scn", "tres", "res", "gd", "gdc", "gdshader", "gdshaderinc", "uid", "import", "remap",
        // results of Godot's importers
        "ctex", "ctex3d", "ctexarray", "ccube", "ccubearray", "mesh", "sample", "oggvorbisstr", "mp3str", "fontdata", "translation", "image", "anim",
        // plain data
        "json", "txt", "md", "csv", "png", "jpg", "jpeg", "webp", "svg", "wav", "ogg", "mp3", "ttf", "otf", "ogv",
    };

    private static readonly HashSet<string> TextResources = new(StringComparer.Ordinal) { "tscn", "tres", "import", "remap" };
    private static readonly HashSet<string> BinaryResources = new(StringComparer.Ordinal) { "scn", "res", "mesh", "anim" };

    // A text in quotes that names a file outside of res://.
    [GeneratedRegex("\"(user://|file:|[A-Za-z]:[\\\\/]|\\\\\\\\|//)", RegexOptions.IgnoreCase)]
    private static partial Regex OutsidePath();

    // Only the key "path": importers have settings such as "import_script/path".
    [GeneratedRegex("(?<![\\w/])(?:\"\\s*)?path(?:\\.\\w+)?(?:\\s*\")?\\s*=\\s*[&^]?\"([^\"]*)\"")]
    private static partial Regex RemapPath();

    /// <summary>Why a path inside a package is refused, null when it is fine.</summary>
    public static string NameProblem(string path)
    {
        if (string.IsNullOrEmpty(path))
            return "a file has no name";
        if (path.Length > 240)
            return $"'{path[..40]}...' is too long";
        if (path[0] == '/' || path.Contains(':') || path.Contains('\\'))
            return $"'{path}' is not a path inside the package";
        foreach (string part in path.Split('/'))
        {
            if (part is "" or "." or "..")
                return $"'{path}' is not a path inside the package";
            if (part.EndsWith('.') || part.EndsWith(' ') || part.Any(c => c < ' ' || "*?\"<>|".Contains(c)))
                return $"'{path}' has a name Windows cannot use";
        }
        return null;
    }

    public static string ExtensionOf(string path)
    {
        string name = path[(path.LastIndexOf('/') + 1)..];
        int dot = name.LastIndexOf('.');
        return dot < 0 ? "" : name[(dot + 1)..].ToLowerInvariant();
    }

    public static bool IsAllowedType(string path) => Allowed.Contains(ExtensionOf(path));

    /// <summary>Checks the file. Never throws for a bad file: the report says what is wrong.</summary>
    /// <param name="contents">False: only the list of files and the manifest, for a file that was checked before.</param>
    public static PackageReport Inspect(string zipPath, PackageRules rules, bool contents = true)
    {
        var errors = new List<string>();
        PackageManifest manifest = null;
        bool scripts = false;
        var files = new List<string>();
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            if (CheckNames(zip, errors, files))
            {
                manifest = ReadManifest(zip, rules, errors);
                if (manifest != null)
                {
                    CheckPlaces(files, manifest, rules, errors);
                    if (contents && errors.Count == 0)
                        scripts = CheckContents(zip, manifest, files, errors);
                }
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            errors.Add($"The file cannot be read: {e.Message}");
        }
        if (errors.Count > MaxErrors)
            errors = errors.Take(MaxErrors).Append($"and {errors.Count - MaxErrors} more").ToList();
        return new PackageReport(manifest, scripts, files, errors);
    }

    private static bool CheckNames(ZipArchive zip, List<string> errors, List<string> files)
    {
        if (zip.Entries.Count > MaxEntries)
        {
            errors.Add($"The package has {zip.Entries.Count} files, at most {MaxEntries} are allowed");
            return false;
        }
        long total = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName;
            if (name.EndsWith('/') && entry.Length == 0)
                name = name[..^1];
            else
                files.Add(name);
            if (NameProblem(name) is string problem)
                errors.Add(problem);
            else if (!seen.Add(name))
                errors.Add($"'{name}' is in the package twice");
            if (entry.IsEncrypted)
                errors.Add($"'{name}' has a password");
            if (entry.Length > MaxFileBytes)
                errors.Add($"'{name}' is larger than {MaxFileBytes >> 20} MB");
            total += Math.Max(0, entry.Length);
        }
        if (total > MaxTotalBytes)
            errors.Add($"The package is larger than {MaxTotalBytes >> 20} MB when unpacked");
        return errors.Count == 0;
    }

    private static PackageManifest ReadManifest(ZipArchive zip, PackageRules rules, List<string> errors)
    {
        var found = zip.Entries.Where(e => e.FullName.StartsWith("mods/", StringComparison.Ordinal)
            && e.FullName.EndsWith("/" + PackageManifest.FileName, StringComparison.Ordinal)
            && e.FullName.Count(c => c == '/') == 2).ToList();
        if (found.Count != 1)
        {
            errors.Add(found.Count == 0 ? $"This is not an XRCade package: mods/<id>/{PackageManifest.FileName} is missing"
                : "The package has more than one manifest");
            return null;
        }
        if (found[0].Length > MaxManifestBytes)
        {
            errors.Add($"{PackageManifest.FileName} is too large");
            return null;
        }
        var manifest = PackageManifest.Parse(Encoding.UTF8.GetString(ReadAll(found[0])).TrimStart('\uFEFF'), out var wrong, rules.IsKey);
        errors.AddRange(wrong);
        if (manifest == null)
            return null;
        if (found[0].FullName != manifest.Folder + PackageManifest.FileName)
            errors.Add($"The id is '{manifest.Id}', but the files are in '{Path.GetDirectoryName(found[0].FullName)?.Replace('\\', '/')}'");
        if (manifest.MinApi > rules.ApiVersion)
            errors.Add($"'{manifest.Name}' needs a newer XRCade (API {manifest.MinApi}, this one has {rules.ApiVersion})");
        if (rules.IdProblem(manifest.Id) is string problem)
            errors.Add(problem);
        return manifest;
    }

    private static void CheckPlaces(List<string> files, PackageManifest manifest, PackageRules rules, List<string> errors)
    {
        foreach (string file in files)
        {
            bool imported = file.StartsWith(ImportedFolder, StringComparison.Ordinal) && file.LastIndexOf('/') == ImportedFolder.Length - 1;
            if (!imported && !file.StartsWith(manifest.Folder, StringComparison.Ordinal))
                errors.Add($"'{file}' is outside of {manifest.Folder}");
            else if (!IsAllowedType(file))
                errors.Add($"'{file}': files of this type are not allowed");
            else if (rules.FileExists(file))
                errors.Add($"'{file}' is a file XRCade has already");
        }
        var all = new HashSet<string>(files, StringComparer.Ordinal);
        if (!all.Contains(manifest.Folder + manifest.Scene) && !all.Contains(manifest.Folder + manifest.Scene + ".remap"))
            errors.Add($"The scene '{manifest.Scene}' is not in the package");
        if (manifest.Thumbnail.Length > 0 && !all.Contains(manifest.Folder + manifest.Thumbnail) && !all.Contains(manifest.Folder + manifest.Thumbnail + ".import"))
            errors.Add($"The thumbnail '{manifest.Thumbnail}' is not in the package");
    }

    /// <summary>Reads every file. Returns whether the package contains scripts, true when that cannot be told.</summary>
    private static bool CheckContents(ZipArchive zip, PackageManifest manifest, List<string> files, List<string> errors)
    {
        bool scripts = false;
        var all = new HashSet<string>(files, StringComparer.Ordinal);
        var imported = new HashSet<string>(files.Where(f => f.StartsWith(ImportedFolder, StringComparison.Ordinal)), StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            string name = entry.FullName;
            if (name.EndsWith('/'))
                continue;
            string type = ExtensionOf(name);
            bool text = TextResources.Contains(type);
            byte[] head = new byte[4];
            byte[] body = null;
            using (var stream = entry.Open())
            {
                int got = stream.ReadAtLeast(head, head.Length, false);
                bool resource = Is(head, "RSRC") || Is(head, "RSCC");
                if (Is(head, "MZ") || Is(head, "\u007fELF"))
                    errors.Add($"'{name}' is a program, not a {type} file");
                scripts |= type is "gd" or "gdc" || Is(head, "RSCC") || (BinaryResources.Contains(type) && !resource);
                if ((text || Is(head, "RSRC")) && entry.Length <= MaxTextBytes)
                {
                    using var memory = new MemoryStream((int)entry.Length);
                    memory.Write(head, 0, got);
                    Copy(stream, memory, entry.Length - got, name);
                    body = memory.ToArray();
                }
                else
                {
                    Copy(stream, Stream.Null, entry.Length - got, name);
                    scripts |= text || Is(head, "RSRC");
                }
            }
            if (body == null)
                continue;
            if (!text)
            {
                scripts |= Encoding.Latin1.GetString(body).Contains("script", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            string content = Encoding.UTF8.GetString(body);
            // An escaped text could hide what the next checks look for.
            scripts |= content.Contains("GDScript", StringComparison.OrdinalIgnoreCase) || content.Contains("script/source", StringComparison.OrdinalIgnoreCase)
                || content.Contains("\\u", StringComparison.OrdinalIgnoreCase);
            if (type is "import" or "remap")
            {
                foreach (Match match in RemapPath().Matches(content))
                {
                    string target = match.Groups[1].Value;
                    string inside = target.StartsWith("res://", StringComparison.Ordinal) ? target[6..] : target;
                    imported.Remove(inside);
                    if (!all.Contains(inside))
                        errors.Add($"'{name}' refers to '{target}', which is not in the package");
                }
            }
            else if (OutsidePath().Match(content) is { Success: true } outside)
            {
                int end = content.IndexOf('"', outside.Index + 1);
                errors.Add($"'{name}' refers to a file outside of the package: {content[(outside.Index + 1)..Math.Min(end < 0 ? content.Length : end, outside.Index + 100)]}");
            }
        }
        foreach (string orphan in imported)
            errors.Add($"'{orphan}' does not belong to a file of the package");
        return scripts;
    }

    /// <summary>
    /// Writes the checked files into a new zip. Godot reads that one, so both see the same list of
    /// files even when the original was made to look different to different programs.
    /// </summary>
    public static void WriteClean(string zipPath, string newPath)
    {
        using var source = ZipFile.OpenRead(zipPath);
        using var target = new ZipArchive(File.Create(newPath), ZipArchiveMode.Create);
        foreach (var entry in source.Entries.Where(e => !e.FullName.EndsWith('/')))
        {
            using var from = entry.Open();
            using var to = target.CreateEntry(entry.FullName, CompressionLevel.Fastest).Open();
            Copy(from, to, entry.Length, entry.FullName);
        }
    }

    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var memory = new MemoryStream();
        Copy(stream, memory, entry.Length, entry.FullName);
        return memory.ToArray();
    }

    // The sizes in a zip are only a claim: stop as soon as there is more.
    private static void Copy(Stream from, Stream to, long expected, string name)
    {
        byte[] buffer = new byte[81920];
        long total = 0;
        for (int n; (n = from.Read(buffer, 0, buffer.Length)) > 0;)
        {
            total += n;
            if (total > expected)
                break;
            to.Write(buffer, 0, n);
        }
        if (total != Math.Max(0, expected))
            throw new InvalidDataException($"'{name}' does not have the size the package says");
    }

    private static bool Is(byte[] head, string magic) => magic.Select((c, i) => head[i] == c).All(same => same);
}
