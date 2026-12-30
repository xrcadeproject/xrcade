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
/// <param name="Source">The repository it came from, null for a file.</param>
public sealed record InstalledPackage(string Id, PackageManifest Manifest, string Problem, bool Enabled, bool Local, GitHubRepository Source = null)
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
    /// <summary>The repository it was loaded from, null for a file.</summary>
    public GitHubRepository Source;
    /// <summary>It is a file that would take the place of a package from a repository, which ends its updates.</summary>
    public bool DropsSource => Replaces?.Source != null && Source == null;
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
/// <c>&lt;id&gt;.update.zip</c> for the next start, and a removed one is deleted then. The version before an update
/// stays as <c>&lt;id&gt;.previous.zip</c> until the new one has been loaded once: when that fails, it comes back.
/// Call everything but <see cref="Inspect"/> on the main thread.
/// </summary>
public static class PackageStore
{
    public const string Folder = "user://packages";
    public const string Inbox = Folder + "/inbox";
    private const string InstalledPath = "packages.installed.";
    private const string DisabledPath = "packages.disabled.";
    /// <summary>What the guard found in the installed file, so that it reads every file only once.</summary>
    private const string CheckedPath = "packages.checked.";
    /// <summary>"waiting" until an update is loaded for the first time, "started" while that happens.</summary>
    private const string TrialPath = "packages.trial.";
    /// <summary>Hash of the version before an update.</summary>
    private const string PreviousPath = "packages.previous.";
    /// <summary>Version that did not work.</summary>
    private const string FailedPath = "packages.failed.";
    /// <summary>The player removed one that comes with XRCade.</summary>
    private const string RemovedPath = "packages.removed.";
    /// <summary>The version before an update is in use, under its own name until the next start.</summary>
    private const string BackPath = "packages.back.";
    private const string PreviousEnding = ".previous.zip", UpdateEnding = ".update.zip";
    private const string LocalFolder = "res://mods";

    /// <summary>Settings sections of XRCade: a cabinet's id is its section too.</summary>
    private static readonly string[] ReservedIds = { "player", "spectator", "cabinets", "rooms", "world", "packages", "xrcade", "game", "ui", "audio" };

    /// <summary>Raised on the main thread after the list or the state of a package changed.</summary>
    public static event Action Changed;

    private static readonly List<InstalledPackage> Packages = new();
    private static readonly HashSet<string> Mounted = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string> MountedHash = new(StringComparer.Ordinal);
    /// <summary>Updates that wait for the next start, with their version.</summary>
    private static readonly Dictionary<string, string> Waiting = new(StringComparer.Ordinal);
    private static bool _loaded;

    public static IReadOnlyList<InstalledPackage> All => Packages;

    public static InstalledPackage Find(string id) => Packages.Find(p => p.Id == id);

    /// <summary>An update of this package is used from the next start on.</summary>
    public static bool NeedsRestart(string id) => Waiting.ContainsKey(id);

    /// <summary>The version that is installed, or waits for the next start. "" when there is none.</summary>
    public static string VersionOf(string id) => Waiting.GetValueOrDefault(id) ?? Find(id)?.Manifest?.Version ?? "";

    /// <summary>This version was installed and did not work.</summary>
    internal static bool HasFailed(string id, string version) => Config.GetString(FailedPath + id, "") == version;

    /// <summary>What a package could do when it was checked, null when that is not known.</summary>
    internal static PackageReport CheckedReport(string id) => ReadChecked(id, null);

    private static string FileOf(string id, string ending = ".zip") => ProjectSettings.GlobalizePath($"{Folder}/{id}{ending}");

    private static string InstalledFile(string id) => FileOf(id, Config.Has(BackPath + id) ? PreviousEnding : ".zip");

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
        AddBundled();
        var ids = Config.GetKeys("packages.installed").Where(PackageManifest.IsId).OrderBy(i => i, StringComparer.Ordinal).ToList();
        foreach (string id in ids.Where(i => Find(i) != null))
            Log($"'{id}': the project's own mods/{id} is used, not the imported package", false);
        ids.RemoveAll(i => Find(i) != null);
        ids.RemoveAll(GoBackAfterCrash);
        // Reading and hashing can run side by side, loading cannot.
        var checks = ids.ToDictionary(i => i, i =>
        {
            string file = InstalledFile(i), known = Config.GetString(CheckedPath + i, "");
            return Task.Run(() => Check(file, known));
        });
        foreach (string id in ids)
            Packages.Add(LoadInstalled(id, checks[id].GetAwaiter().GetResult()));
        Config.Flush();
        Publish();
    }

    private static void Tidy()
    {
        foreach (string draft in Directory.EnumerateFiles(ProjectSettings.GlobalizePath(Folder)).Where(IsLeftOver).ToList())
            File.Delete(draft);
        foreach (string marker in Directory.EnumerateFiles(ProjectSettings.GlobalizePath(Folder), "*.removed"))
        {
            string id = Path.GetFileNameWithoutExtension(marker);
            foreach (string ending in new[] { ".zip", UpdateEnding, PreviousEnding })
                File.Delete(FileOf(id, ending));
            File.Delete(marker);
        }
        foreach (string id in Config.GetKeys("packages.back").Where(PackageManifest.IsId))
        {
            if (File.Exists(FileOf(id, PreviousEnding)))
                File.Move(FileOf(id, PreviousEnding), FileOf(id), true);
            Config.Remove(BackPath + id);
        }
        foreach (string update in Directory.EnumerateFiles(ProjectSettings.GlobalizePath(Folder), "*" + UpdateEnding))
            PutInPlace(Path.GetFileName(update)[..^UpdateEnding.Length], update);
    }

    private static bool IsLeftOver(string file) => Path.GetExtension(file) is ".tmp" or ".part" or PackageFile.Extension;

    /// <summary>Makes a checked file the installed one. The one before is kept until this one has been loaded.</summary>
    private static void PutInPlace(string id, string file)
    {
        if (File.Exists(FileOf(id)) && Config.Has(PreviousPath + id))
        {
            File.Move(FileOf(id), FileOf(id, PreviousEnding), true);
            Config.Set(TrialPath + id, "waiting");
        }
        File.Move(file, FileOf(id), true);
    }

    /// <summary>Installs what comes with XRCade when it is missing or newer than the installed one.</summary>
    private static void AddBundled()
    {
        foreach (string file in PackageOrigins.BundledFiles())
        {
            var quick = PackageFile.Inspect(file, Rules(), contents: false);
            if (quick.Manifest is not { } manifest || !quick.Ok)
            {
                Log($"{Path.GetFileName(file)}: {PackageFile.Shorten(quick.Errors)}", true);
                continue;
            }
            string id = manifest.Id;
            if (Find(id) != null || Config.Has(RemovedPath + id) || HasFailed(id, manifest.Version))
                continue;
            bool installed = Config.Has(InstalledPath + id) && File.Exists(FileOf(id));
            if (installed && PackageOrigins.OfficialOf(id) == null && PackageOrigins.SourceOf(id) != null)
                continue;
            if (installed && PackageFile.Inspect(FileOf(id), Rules(), contents: false).Manifest is { } old && !PackageCatalog.IsNewer(manifest.Version, old.Version))
                continue;
            string draft = FileOf(id, UpdateEnding);
            try
            {
                string hash = HashOf(file);
                PackageFile.WriteClean(file, draft);
                RememberPrevious(id, installed);
                Config.Set(InstalledPath + id, hash);
                PackageOrigins.SetSource(id, PackageOrigins.OfficialOf(id));
                PutInPlace(id, draft);
                Log($"'{manifest.Name}' {manifest.Version} installed, it comes with XRCade", false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Log($"{Path.GetFileName(file)} cannot be installed: {e.Message}", true);
            }
        }
    }

    private static void RememberPrevious(string id, bool installed)
    {
        if (installed && !Config.Has(PreviousPath + id))
            Config.Set(PreviousPath + id, Config.GetString(InstalledPath + id, ""));
        else if (!installed)
            Config.Remove(PreviousPath + id);
    }

    private static string HashOf(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // ---- the check of installed files ------------------------------------------

    private static string CheckedKey(string hash) => $"{ScriptGuard.Version}.{XRCadeApi.CurrentVersion}.{hash}";

    /// <summary>Reads an installed file. The guard looks into it only when it is not the one it has seen before. Runs on any thread.</summary>
    /// <param name="known">What is saved about the file that was checked last.</param>
    private static (PackageReport Report, string Key) Check(string file, string known)
    {
        try
        {
            string key = CheckedKey(HashOf(file));
            bool seen = known.StartsWith(key + " ", StringComparison.Ordinal);
            return (PackageFile.Inspect(file, Rules(), contents: !seen), seen ? "" : key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (new PackageReport(null, false, Array.Empty<string>(), new[] { $"The file cannot be read: {e.Message}" }), "");
        }
    }

    // "<guard version>.<API version>.<SHA-256> <abilities> <has scripts>"
    private static void SaveChecked(string id, string key, PackageReport report) =>
        Config.Set(CheckedPath + id, $"{key} {(int)report.Abilities} {(report.HasScripts ? 1 : 0)}");

    private static PackageReport ReadChecked(string id, PackageManifest manifest)
    {
        string[] parts = Config.GetString(CheckedPath + id, "").Split(' ');
        return parts.Length == 3 && int.TryParse(parts[1], out int abilities)
            ? new PackageReport(manifest, parts[2] == "1", Array.Empty<string>(), Array.Empty<string>()) { Abilities = (PackageAbilities)abilities } : null;
    }

    private static InstalledPackage LoadInstalled(string id) => LoadInstalled(id, Check(InstalledFile(id), Config.GetString(CheckedPath + id, "")));

    private static InstalledPackage LoadInstalled(string id, (PackageReport Report, string Key) check)
    {
        bool enabled = !Config.GetBool(DisabledPath + id, false);
        var report = check.Report;
        string problem = report.Ok ? "" : report.Errors[0];
        if (report.Ok && report.Manifest.Id != id)
            problem = $"The file belongs to '{report.Manifest.Id}'";
        if (problem.Length == 0 && check.Key.Length > 0)
            SaveChecked(id, check.Key, report);
        bool trial = Config.Has(TrialPath + id);
        if (problem.Length == 0 && enabled)
            problem = trial ? Try(id, report) : Mount(id, report.Files);
        if (problem.Length > 0 && trial && GoBack(id, report.Manifest?.Version ?? "", problem) is { } old)
            return old;
        if (problem.Length > 0)
            Log($"'{id}' cannot be used: {(report.Ok ? problem : string.Join("; ", report.Errors))}", true);
        return new InstalledPackage(id, report.Manifest, problem, enabled, false, PackageOrigins.SourceOf(id));
    }

    // ---- updates that do not work ------------------------------------------------

    /// <summary>Loads an update for the first time, with everything that can fail in it.</summary>
    private static string Try(string id, PackageReport report)
    {
        // Should XRCade end in the middle of it, the next start knows why.
        Config.Set(TrialPath + id, "started");
        Config.Flush();
        string problem = Mount(id, report.Files);
        if (problem.Length == 0)
            problem = SceneProblem(report);
        if (problem.Length > 0)
            return problem;
        EndTrial(id);
        try { File.Delete(FileOf(id, PreviousEnding)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return "";
    }

    private static string SceneProblem(PackageReport report)
    {
        foreach (string script in report.Files.Where(f => PackageFile.ExtensionOf(f) == "gd"))
        {
            if (ResourceLoader.Load("res://" + script) is not Script loaded || !loaded.CanInstantiate() && !loaded.IsAbstract())
                return $"{script} has an error";
        }
        return Loading.KeptScenes.Keep(ResourceLoader.Load(report.Manifest.ScenePath)) is PackedScene scene && scene.CanInstantiate() ? "" : "The scene cannot be loaded";
    }

    private static void EndTrial(string id)
    {
        Config.Remove(TrialPath + id);
        Config.Remove(PreviousPath + id);
    }

    private static bool GoBackAfterCrash(string id)
    {
        if (Config.GetString(TrialPath + id, "") != "started")
            return false;
        string version = PackageFile.Inspect(FileOf(id), Rules(), contents: false).Manifest?.Version ?? "";
        if (GoBack(id, version, "XRCade ended while it was loaded") is not { } old)
        {
            EndTrial(id);
            return false;
        }
        Packages.Add(old);
        return true;
    }

    /// <summary>Uses the version before the update again. Null when there is none.</summary>
    private static InstalledPackage GoBack(string id, string version, string problem)
    {
        string previous = FileOf(id, PreviousEnding), hash = Config.GetString(PreviousPath + id, "");
        EndTrial(id);
        if (!File.Exists(previous) || hash.Length == 0)
            return null;
        try
        {
            // Godot holds on to a file it has loaded.
            if (MountedHash.ContainsKey(id))
                Config.Set(BackPath + id, true);
            else
                File.Move(previous, FileOf(id), true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log($"'{id}': the version before the update cannot be used: {e.Message}", true);
            return null;
        }
        Config.Set(InstalledPath + id, hash);
        Config.Set(FailedPath + id, version);
        Config.Remove(CheckedPath + id);
        var old = LoadInstalled(id);
        Log($"'{old.Name}' {version} did not work: {problem}. {old.Manifest?.Version} is used again", true);
        UpdateChecker.Tell($"{old.Name} {version} did not work, {old.Manifest?.Version} is used again");
        return old;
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
        // After a failed update its files are there already.
        if (PackageMounter.Mount(InstalledFile(id), files, MountedHash.ContainsKey(id)) is string problem)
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
    /// <param name="source">The repository it was loaded from, null for a file of the player.</param>
    /// <param name="release">What that repository says about the file.</param>
    public static PackageOffer Inspect(string path, GitHubRepository source = null, PackageRelease release = null)
    {
        var offer = new PackageOffer { Source = source, Draft = ProjectSettings.GlobalizePath($"{Folder}/import-{Guid.NewGuid():N}.tmp") };
        try
        {
            path = path.StartsWith("user://", StringComparison.Ordinal) ? ProjectSettings.GlobalizePath(path) : path;
            if (new FileInfo(path).Length > PackageFile.MaxTotalBytes)
                throw new IOException("it is too large");
            Directory.CreateDirectory(Path.GetDirectoryName(offer.Draft));
            File.Copy(path, offer.Draft);
            offer.Hash = HashOf(offer.Draft);
            offer.Report = PackageFile.Inspect(offer.Draft, Rules());
            if (offer.Report.Ok && OriginProblem(offer, release) is string problem)
                offer.Report = offer.Report with { Errors = new[] { problem } };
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

    /// <summary>Whether it may come from there. An id belongs to the repository it was installed from.</summary>
    private static string OriginProblem(PackageOffer offer, PackageRelease release)
    {
        var manifest = offer.Report.Manifest;
        string id = manifest.Id;
        if (release?.Mismatch(manifest) is string different)
            return $"The package has another {different} than its {PackageRelease.FileName} says";
        if (PackageOrigins.OfficialOf(id) is { } official && !official.IsSame(offer.Source))
        {
            string bundled = offer.Source == null ? PackageOrigins.BundledFiles().FirstOrDefault(f => new FileInfo(f).Length == new FileInfo(offer.Draft).Length && HashOf(f) == offer.Hash) : null;
            if (bundled == null)
                return $"'{id}' only comes from github.com/{official}";
            offer.Source = official;
        }
        if (Find(id) is not { } old)
            return null;
        if (old.Source != null && offer.Source != null && !old.Source.IsSame(offer.Source))
            return $"{old.Name} is installed from {old.Source}. Remove it first";
        string installed = VersionOf(id);
        return installed.Length > 0 && PackageCatalog.IsNewer(installed, manifest.Version) ? $"{old.Name} {installed} is installed, which is newer. Remove it first to go back" : null;
    }

    /// <summary>Installs a checked package after the player agreed. Returns what went wrong, empty when nothing did.</summary>
    public static async Task<string> Import(PackageOffer offer)
    {
        if (offer.Report is not { Ok: true, Manifest: { } manifest })
            return "The package has errors";
        string id = manifest.Id;
        bool inUse = MountedHash.TryGetValue(id, out string hash);
        bool same = inUse && hash == offer.Hash;
        string update = FileOf(id, UpdateEnding), key = "";
        // Asked for again after it was taken out in the same session: the file is still there.
        bool installed = Find(id) != null && File.Exists(FileOf(id));
        try
        {
            if (!same)
            {
                key = await Task.Run(() =>
                {
                    PackageFile.WriteClean(offer.Draft, update);
                    return CheckedKey(HashOf(update));
                });
                RememberPrevious(id, installed);
                if (!inUse)
                    PutInPlace(id, update);
            }
            else
            {
                File.Delete(update);
                EndTrial(id);
            }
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
        Config.Remove(RemovedPath + id);
        Config.Remove(FailedPath + id);
        PackageOrigins.SetSource(id, offer.Source);
        if (key.Length > 0)
            SaveChecked(id, key, offer.Report);
        Config.Flush();

        Waiting.Remove(id);
        string problem = "";
        if (inUse && !same)
            Waiting[id] = manifest.Version;
        else if (!same && Config.Has(TrialPath + id))
            problem = Try(id, offer.Report);
        else if (!same)
            problem = Mount(id, offer.Report.Files);
        // The loaded one stays in use until the restart.
        var old = Find(id);
        var package = inUse && !same && old != null ? old with { Enabled = true, Source = offer.Source } : new InstalledPackage(id, manifest, problem, true, false, offer.Source);
        if (problem.Length > 0 && GoBack(id, manifest.Version, problem) is { } before)
            package = before;
        if (old != null)
            Packages[Packages.IndexOf(old)] = package;
        else if (!(inUse && !same))
            Packages.Add(package);
        Log($"'{manifest.Name}' {manifest.Version} by {manifest.Author} {(offer.Source == null ? "" : $"from {offer.Source} ")}imported{(Waiting.ContainsKey(id) ? ", used after a restart" : "")}", false);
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
        foreach (string path in new[] { InstalledPath, DisabledPath, CheckedPath, TrialPath, PreviousPath, FailedPath, BackPath, UpdateChecker.AutoPath, UpdateChecker.ChannelPath })
            Config.Remove(path + id);
        PackageOrigins.SetSource(id, null);
        if (PackageOrigins.OfficialOf(id) != null)
            Config.Set(RemovedPath + id, true);
        Config.Flush();
        try
        {
            File.Delete(FileOf(id, UpdateEnding));
            File.Delete(FileOf(id, PreviousEnding));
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
        // One the player removed can come back without the internet.
        if (extension == PackageFile.Extension)
            found.AddRange(PackageOrigins.BundledFiles().Where(f => !Packages.Exists(p => Path.GetFileNameWithoutExtension(f) == p.Id)).Select(f => (f, File.GetLastWriteTime(f))));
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
        Guard = () => PackageApi.Rules,
    };

    /// <summary>Why nobody can use this id for a package. Ids of official packages are free for those, see <see cref="PackageOrigins"/>.</summary>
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
