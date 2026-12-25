using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Godot;
using Xrcade.Api;
using Xrcade.Cabinets;
using Xrcade.Settings;
using Xrcade.Worlds;

namespace Xrcade.Packages;

/// <summary>An imported cabinet or room, or one that is made in this project (<see cref="Local"/>).</summary>
/// <param name="Manifest">Null when it could not be read.</param>
/// <param name="Problem">Why it cannot be used, empty when it can.</param>
public sealed record InstalledPackage(string Id, PackageManifest Manifest, string Problem, bool Enabled, bool Local)
{
    public string Name => Manifest?.Name ?? Id;
    public bool Available => Problem.Length == 0 && Enabled;
}

/// <summary>A file the player chose, checked and waiting for a yes. Dispose it when the answer is no.</summary>
public sealed class PackageOffer : IDisposable
{
    public PackageReport Report;
    /// <summary>The package it replaces, null for a new one.</summary>
    public InstalledPackage Replaces;
    internal string Draft = "", Hash = "";

    public void Dispose()
    {
        try { File.Delete(Draft); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// The imported packages, kept in <c>user://packages</c> as <c>&lt;id&gt;.zip</c>. Which ones the player
/// imported is in the settings (<c>packages.installed</c>), so a file that only lies in the folder is
/// never loaded.
///
/// Godot cannot let go of a file it has loaded. An update of a loaded package therefore waits as
/// <c>&lt;id&gt;.update.zip</c> for the next start, and a removed one is deleted then.
/// Call everything but <see cref="Inspect"/> on the main thread.
/// </summary>
public static class PackageStore
{
    public const string Folder = "user://packages";
    public const string Inbox = Folder + "/inbox";
    private const string InstalledPath = "packages.installed.";
    private const string DisabledPath = "packages.disabled.";
    private const string LocalFolder = "res://mods";

    /// <summary>Settings sections of XRCade: a cabinet's id is its section too.</summary>
    private static readonly string[] ReservedIds = { "player", "spectator", "cabinets", "rooms", "world", "packages", "xrcade", "game", "ui", "audio" };

    /// <summary>Raised on the main thread after the list or the state of a package changed.</summary>
    public static event Action Changed;

    private static readonly List<InstalledPackage> Packages = new();
    private static readonly HashSet<string> Mounted = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> MountedHash = new(StringComparer.Ordinal);
    private static readonly HashSet<string> Waiting = new(StringComparer.Ordinal);
    private static bool _loaded;

    public static IReadOnlyList<InstalledPackage> All => Packages;

    public static InstalledPackage Find(string id) => Packages.Find(p => p.Id == id);

    /// <summary>An update of this package is used from the next start on.</summary>
    public static bool NeedsRestart(string id) => Waiting.Contains(id);

    private static string FileOf(string id, string ending = ".zip") => ProjectSettings.GlobalizePath($"{Folder}/{id}{ending}");

    // ---- start -------------------------------------------------------------

    /// <summary>Loads the installed packages. Call once, before a menu or a room is built.</summary>
    public static void LoadAll()
    {
        if (_loaded)
            return;
        _loaded = true;
        try
        {
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(Inbox));
            Tidy();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"cannot use {ProjectSettings.GlobalizePath(Folder)}: {e.Message}", true);
        }
        AddLocal();
        foreach (string id in Config.GetKeys("packages.installed").Where(PackageManifest.IsId).OrderBy(i => i, StringComparer.Ordinal))
        {
            if (Find(id) != null)
            {
                Log($"'{id}': the project's own mods/{id} is used, not the imported package", false);
                continue;
            }
            Packages.Add(LoadInstalled(id));
        }
        Publish();
    }

    private static void Tidy()
    {
        foreach (string draft in Directory.EnumerateFiles(ProjectSettings.GlobalizePath(Folder), "import-*.tmp"))
            File.Delete(draft);
        foreach (string marker in Directory.EnumerateFiles(ProjectSettings.GlobalizePath(Folder), "*.removed"))
        {
            string id = Path.GetFileNameWithoutExtension(marker);
            File.Delete(FileOf(id));
            File.Delete(FileOf(id, ".update.zip"));
            File.Delete(marker);
        }
        foreach (string update in Directory.EnumerateFiles(ProjectSettings.GlobalizePath(Folder), "*.update.zip"))
            File.Move(update, FileOf(Path.GetFileName(update)[..^".update.zip".Length]), true);
    }

    private static InstalledPackage LoadInstalled(string id)
    {
        bool enabled = !Config.GetBool(DisabledPath + id, false);
        // The content was checked at the import.
        var report = PackageFile.Inspect(FileOf(id), Rules(), contents: false);
        string problem = report.Ok ? "" : report.Errors[0];
        if (report.Ok && report.Manifest.Id != id)
            problem = $"The file belongs to '{report.Manifest.Id}'";
        if (problem.Length == 0 && enabled)
            problem = Mount(id, report.Files);
        if (problem.Length > 0)
            Log($"'{id}' cannot be used: {problem}", true);
        return new InstalledPackage(id, report.Manifest, problem, enabled, false);
    }

    /// <summary>Cabinets and rooms below mods/ in the project, so their maker can try them without an export.</summary>
    private static void AddLocal()
    {
        string folder = ProjectSettings.GlobalizePath(LocalFolder);
        if (!OS.HasFeature("editor") || !Path.IsPathRooted(folder) || !Directory.Exists(folder))
            return;
        foreach (string file in Directory.EnumerateDirectories(folder).Select(d => Path.Combine(d, PackageManifest.FileName)).Where(File.Exists).OrderBy(f => f, StringComparer.Ordinal))
        {
            string id = Path.GetFileName(Path.GetDirectoryName(file));
            var manifest = PackageManifest.Parse(File.ReadAllText(file), out var errors, KeyCodes.IsKey);
            if (manifest != null && manifest.Id != id)
                errors.Add($"The id is '{manifest.Id}', but the folder is '{id}'");
            if (manifest != null && BuiltInProblem(id) is string taken)
                errors.Add(taken);
            foreach (string error in errors)
                Log($"mods/{id}: {error}", true);
            if (PackageManifest.IsId(id))
                Packages.Add(new InstalledPackage(id, manifest, errors.FirstOrDefault() ?? "", true, true));
        }
    }

    /// <summary>Id of the cabinet or room made in this project whose main scene this is, "" when it is another scene.</summary>
    internal static string LocalIdOf(string scenePath, PackageKind kind) =>
        Packages.Find(p => p.Local && p.Manifest is { } m && m.Kind == kind && m.ScenePath == scenePath)?.Id ?? "";

    private static string Mount(string id, IReadOnlyList<string> files)
    {
        if (PackageMounter.Mount(FileOf(id), files) is string problem)
            return problem;
        foreach (string file in files)
            Mounted.Add(file);
        MountedHash[id] = Config.GetString(InstalledPath + id, "");
        return "";
    }

    // ---- import ------------------------------------------------------------

    /// <summary>
    /// Checks a file. May run on any thread. The offer works on its own copy, so the file cannot change
    /// between the question and the import.
    /// </summary>
    public static PackageOffer Inspect(string path)
    {
        var offer = new PackageOffer { Draft = ProjectSettings.GlobalizePath($"{Folder}/import-{Guid.NewGuid():N}.tmp") };
        try
        {
            path = path.StartsWith("user://", StringComparison.Ordinal) ? ProjectSettings.GlobalizePath(path) : path;
            if (new FileInfo(path).Length > PackageFile.MaxTotalBytes)
                throw new IOException("it is too large");
            Directory.CreateDirectory(Path.GetDirectoryName(offer.Draft));
            File.Copy(path, offer.Draft);
            using (var stream = File.OpenRead(offer.Draft))
                offer.Hash = Convert.ToHexString(SHA256.HashData(stream));
            offer.Report = PackageFile.Inspect(offer.Draft, Rules());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            offer.Report = new PackageReport(null, false, Array.Empty<string>(), new[] { $"The file cannot be read: {e.Message}" });
        }
        if (!offer.Report.Ok)
        {
            offer.Dispose();
            return offer;
        }
        var manifest = offer.Report.Manifest;
        offer.Replaces = Find(manifest.Id);
        return offer;
    }

    /// <summary>Installs a checked package after the player agreed. Returns what went wrong, empty when nothing did.</summary>
    public static async Task<string> Import(PackageOffer offer)
    {
        if (offer.Report is not { Ok: true, Manifest: { } manifest })
            return "The package has errors";
        string id = manifest.Id;
        bool inUse = MountedHash.TryGetValue(id, out string hash);
        bool same = inUse && hash == offer.Hash;
        try
        {
            if (!same)
                await Task.Run(() => PackageFile.WriteClean(offer.Draft, FileOf(id, inUse ? ".update.zip" : ".zip")));
            else
                File.Delete(FileOf(id, ".update.zip"));
            File.Delete(FileOf(id, ".removed"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return $"The package cannot be saved: {e.Message}";
        }
        finally
        {
            offer.Dispose();
        }
        Config.Set(InstalledPath + id, offer.Hash);
        Config.Remove(DisabledPath + id);
        Config.Flush();

        Waiting.Remove(id);
        string problem = "";
        if (inUse && !same)
            Waiting.Add(id);
        else if (!same)
            problem = Mount(id, offer.Report.Files);
        // The loaded one stays in use until the restart.
        var old = Find(id);
        var package = inUse && !same && old != null ? old with { Enabled = true } : new InstalledPackage(id, manifest, problem, true, false);
        if (old != null)
            Packages[Packages.IndexOf(old)] = package;
        else if (!(inUse && !same))
            Packages.Add(package);
        Log($"'{manifest.Name}' {manifest.Version} by {manifest.Author} imported{(Waiting.Contains(id) ? ", used after a restart" : "")}", false);
        Publish();
        return problem;
    }

    /// <summary>Takes a package out of the menus. Its settings stay, for the case that it comes back.</summary>
    public static void Remove(string id)
    {
        var package = Find(id);
        if (package == null || package.Local)
            return;
        Packages.Remove(package);
        Waiting.Remove(id);
        Config.Remove(InstalledPath + id);
        Config.Remove(DisabledPath + id);
        Config.Flush();
        try
        {
            File.Delete(FileOf(id, ".update.zip"));
            if (MountedHash.ContainsKey(id))
                File.WriteAllText(FileOf(id, ".removed"), "");
            else
                File.Delete(FileOf(id));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"the file of '{id}' cannot be deleted: {e.Message}", true);
        }
        Log($"'{package.Name}' removed", false);
        Publish();
    }

    /// <summary>Hides a package from the menus, or brings it back, without removing it.</summary>
    public static void SetEnabled(string id, bool enabled)
    {
        var package = Find(id);
        if (package == null || package.Local || package.Enabled == enabled)
            return;
        if (enabled)
            Config.Remove(DisabledPath + id);
        else
            Config.Set(DisabledPath + id, true);
        Config.Flush();
        var changed = enabled && !MountedHash.ContainsKey(id) ? LoadInstalled(id) : package with { Enabled = enabled };
        Packages[Packages.IndexOf(package)] = changed;
        Publish();
    }

    /// <summary>A loader could not use the package's scene: the menus show that from now on.</summary>
    public static void ReportFailure(string id, string problem)
    {
        var package = Find(id);
        if (package == null || package.Problem.Length > 0)
            return;
        Packages[Packages.IndexOf(package)] = package with { Problem = problem };
        Log($"'{package.Name}' cannot be used: {problem}", true);
        // The caller is in the middle of loading.
        Callable.From(Publish).CallDeferred();
    }

    /// <summary>Package files the player can import in VR, newest first.</summary>
    public static IReadOnlyList<(string Path, DateTime Changed)> FindFiles(string extension = PackageFile.Extension)
    {
        var folders = new[]
        {
            OS.GetSystemDir(OS.SystemDir.Downloads), OS.GetSystemDir(OS.SystemDir.Desktop), ProjectSettings.GlobalizePath(Inbox),
        };
        var found = new List<(string Path, DateTime Changed)>();
        foreach (string folder in folders.Where(f => !string.IsNullOrEmpty(f)).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (Directory.Exists(folder))
                    found.AddRange(Directory.EnumerateFiles(folder, "*" + extension).Select(f => (f, File.GetLastWriteTime(f))));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log($"cannot look into {folder}: {e.Message}", true);
            }
        }
        return found.OrderByDescending(f => f.Changed).ToList();
    }

    // ---- shared --------------------------------------------------------------

    private static PackageRules Rules() => new()
    {
        ApiVersion = XRCadeApi.CurrentVersion,
        // Files of loaded packages are in res:// too. They can only be in the way of an update of the same
        // package, because every other one has another folder.
        FileExists = file => !Mounted.Contains(file) && Godot.FileAccess.FileExists("res://" + file),
        IdProblem = id => BuiltInProblem(id) ?? (Find(id) is { Local: true } ? $"This project has its own mods/{id}" : null),
        IsKey = KeyCodes.IsKey,
    };

    internal static string BuiltInProblem(string id) =>
        CabinetRegistry.BuiltIn.Any(c => c.Id == id) || WorldRegistry.BuiltIn.Any(w => w.Id == id) || ReservedIds.Contains(id)
            ? $"The id '{id}' belongs to XRCade" : null;

    private static void Publish()
    {
        static Vector3 Offset(PackageManifest m) => new(m.SpawnOffset[0], m.SpawnOffset[1], m.SpawnOffset[2]);
        static Rect2 Area(PackageManifest m) => new(m.WalkArea[0], m.WalkArea[1], m.WalkArea[2], m.WalkArea[3]);
        // One whose manifest is gone is listed with the cabinets, so that it can be removed.
        var shown = Packages.Where(p => p.Enabled).ToList();
        CabinetRegistry.SetPackages(shown.Where(p => p.Manifest is not { Kind: PackageKind.Room }).Select(p => p.Manifest is { } m
            ? new CabinetInfo(m.Id, m.Name, m.ScenePath, m.Width, Offset(m), p.Available ? m.ThumbnailPath : "", p.Available, true)
            : new CabinetInfo(p.Id, p.Id, "", 1f, Vector3.Zero, "", false, true)));
        WorldRegistry.SetPackages(shown.Where(p => p.Manifest is { Kind: PackageKind.Room }).Select(p =>
            new WorldInfo(p.Id, p.Name, p.Manifest.ScenePath, Area(p.Manifest), p.Available ? p.Manifest.ThumbnailPath : "", p.Available, true)));
        Changed?.Invoke();
    }

    internal static void Log(string message, bool warning)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [Packages] {message}";
        if (warning)
            GD.PushWarning(line);
        else
            GD.Print(line);
    }
}
