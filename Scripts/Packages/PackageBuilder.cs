using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Xrcade.Packages;

/// <summary>
/// Makes a package file from mods/&lt;id&gt; in a project folder: scenes and scripts as they are, pictures,
/// models and sounds as the files Godot imported. Free of Godot types.
/// </summary>
public static partial class PackageBuilder
{
    /// <summary>Folders of XRCade that are part of every build. mods, tests and docs are not.</summary>
    private static readonly string[] SharedFolders = { "addons", "Environments", "Fonts", "Images", "Models", "Scenes", "Scripts", "Themes" };

    /// <summary>Files Godot has to import first. Without their .import file they would not load.</summary>
    private static readonly HashSet<string> NeedImport = new(StringComparer.Ordinal)
    {
        "png", "jpg", "jpeg", "webp", "svg", "wav", "ogg", "mp3", "ttf", "otf", "glb", "gltf", "blend", "fbx", "obj", "dae", "exr", "hdr", "tga", "bmp", "dds", "ktx",
    };

    private static readonly HashSet<string> Refused = new(StringComparer.Ordinal) { "cs", "dll", "exe", "gdextension", "so", "bat", "cmd", "ps1", "vbs", "js", "lnk" };

    /// <summary>Folders of a repository that players do not need.</summary>
    private static readonly HashSet<string> LeftOut = new(StringComparer.OrdinalIgnoreCase) { "source", "tests", "tools" };

    [GeneratedRegex("\"(?:res://)([^\"\\n]*)\"")]
    private static partial Regex ResourcePath();

    [GeneratedRegex(@"^\s*(?:@\w+(?:\([^)]*\))?\s*)*class_name\s+(\w+)", RegexOptions.Multiline)]
    private static partial Regex ClassName();

    [GeneratedRegex("(?<!\\w)path(?:\\.\\w+)?=\"res://([^\"]*)\"")]
    private static partial Regex ImportedPath();

    /// <param name="notes">Files that were left out.</param>
    /// <returns>What is wrong. Empty: the package was written.</returns>
    public static List<string> Build(string projectFolder, string id, string outFile, PackageRules rules, out List<string> notes)
    {
        var errors = new List<string>();
        notes = new List<string>();
        if (!PackageManifest.IsId(id))
        {
            errors.Add($"'{id}' is not an id. Use a-z, 0-9, - and _, a letter first");
            return errors;
        }
        string source = Path.Combine(projectFolder, "mods", id);
        if (!File.Exists(Path.Combine(source, PackageManifest.FileName)))
        {
            errors.Add($"mods/{id}/{PackageManifest.FileName} does not exist");
            return errors;
        }
        foreach (string folder in Directory.EnumerateDirectories(source).Select(Path.GetFileName).Where(LeftOut.Contains))
            notes.Add($"mods/{id}/{folder}/ was left out");
        var files = Collect(projectFolder, source, errors, notes);
        CheckReferences(projectFolder, id, files, errors);
        if (errors.Count > 0)
            return errors;

        string draft = outFile + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outFile)));
            using (var zip = new ZipArchive(File.Create(draft), ZipArchiveMode.Create))
            {
                foreach (string file in files)
                    zip.CreateEntryFromFile(Path.Combine(projectFolder, file), file, CompressionLevel.Optimal);
            }
            errors.AddRange(PackageFile.Inspect(draft, rules).Errors);
            if (errors.Count == 0)
                File.Move(draft, outFile, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            errors.Add($"The package cannot be written: {e.Message}");
        }
        finally
        {
            File.Delete(draft);
        }
        return errors;
    }

    /// <summary>Writes the package and the <see cref="PackageRelease.FileName"/> that describes it into a folder.</summary>
    public static List<string> BuildRelease(string projectFolder, string id, string outFolder, PackageRules rules, out List<string> notes)
    {
        string file = Path.Combine(outFolder, id + PackageFile.Extension);
        var errors = Build(projectFolder, id, file, rules, out notes);
        if (errors.Count > 0)
            return errors;
        try
        {
            var manifest = PackageFile.Inspect(file, rules).Manifest;
            using var stream = File.OpenRead(file);
            var release = new PackageRelease(manifest.Kind, id, manifest.Name, manifest.Author, manifest.Version, manifest.MinApi, manifest.Description,
                Path.GetFileName(file), Convert.ToHexString(SHA256.HashData(stream)), stream.Length);
            File.WriteAllText(Path.Combine(outFolder, PackageRelease.FileName), release.ToJson());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            errors.Add($"{PackageRelease.FileName} cannot be written: {e.Message}");
        }
        return errors;
    }

    private static SortedSet<string> Collect(string projectFolder, string source, List<string> errors, List<string> notes)
    {
        var files = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string path in Walk(source).Where(p => !LeftOut.Contains(Path.GetRelativePath(source, p).Split('/', '\\') is { Length: > 1 } parts ? parts[0] : "")))
        {
            string name = Path.GetRelativePath(projectFolder, path).Replace('\\', '/');
            string type = PackageFile.ExtensionOf(name);
            if (type == "import")
                continue; // comes with the file it belongs to
            if (Refused.Contains(type))
            {
                errors.Add(type == "cs" ? $"{name}: C# cannot be part of a package, use GDScript" : $"{name}: files of this type are not allowed");
                continue;
            }
            string import = path + ".import";
            if (File.Exists(import))
            {
                var results = ImportedPath().Matches(File.ReadAllText(import)).Select(m => m.Groups[1].Value).ToList();
                if (results.Count > 0)
                {
                    files.Add(name + ".import");
                    foreach (string result in results)
                    {
                        if (File.Exists(Path.Combine(projectFolder, result)))
                            files.Add(result);
                        else
                            errors.Add($"{name} is not imported yet. Open the project in Godot once");
                    }
                    continue;
                }
                // "Keep file" in the import settings: the scene reads the file itself.
            }
            else if (NeedImport.Contains(type))
            {
                errors.Add($"{name} is not imported yet. Open the project in Godot once");
                continue;
            }
            if (PackageFile.IsAllowedType(name))
                files.Add(name);
            else
                notes.Add($"{name} was left out");
        }
        return files;
    }

    private static IEnumerable<string> Walk(string folder)
    {
        if (File.Exists(Path.Combine(folder, ".gdignore")))
            yield break;
        foreach (string file in Directory.EnumerateFiles(folder))
        {
            if (Path.GetFileName(file)[0] is not ('.' or '~'))
                yield return file;
        }
        foreach (string inner in Directory.EnumerateDirectories(folder))
        {
            if (Path.GetFileName(inner)[0] == '.')
                continue;
            foreach (string file in Walk(inner))
                yield return file;
        }
    }

    /// <summary>Things that work in the project but not at the player.</summary>
    private static void CheckReferences(string projectFolder, string id, SortedSet<string> files, List<string> errors)
    {
        string own = PackageManifest.FolderOf(id);
        foreach (string file in files.Where(f => PackageFile.ExtensionOf(f) is "tscn" or "tres" or "gd" or "gdshader" or "gdshaderinc").ToList())
        {
            string text = File.ReadAllText(Path.Combine(projectFolder, file));
            if (file.EndsWith(".gd", StringComparison.Ordinal) && ClassName().Match(text) is { Success: true } named)
                errors.Add($"{file}: class_name {named.Groups[1].Value} is unknown in a finished XRCade. Use const {named.Groups[1].Value} = preload(\"res://{file}\") where it is needed");
            foreach (string target in ResourcePath().Matches(text).Select(m => m.Groups[1].Value).Distinct())
            {
                // A script may put a path together from parts.
                if (target.Length == 0 || target.EndsWith('/') || target.Contains('%') || target.Contains('{'))
                    continue;
                string path = target.Split("::")[0];
                if (path.StartsWith(own, StringComparison.Ordinal))
                {
                    if (!files.Contains(path) && !files.Contains(path + ".import"))
                        errors.Add($"{file} uses {path}, which {(path.Split('/') is { Length: > 3 } parts && LeftOut.Contains(parts[2]) ? "is left out of packages" : "does not exist")}");
                }
                else if (!SharedFolders.Contains(path.Split('/')[0]) || !File.Exists(Path.Combine(projectFolder, path)))
                {
                    errors.Add($"{file} uses {path}, which is not part of XRCade. Move it to {own}");
                }
            }
        }
    }
}
