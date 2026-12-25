using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Xrcade.Api;
using Xrcade.Settings;

namespace Xrcade.Packages;

/// <summary>
/// Looks for new releases of the installed packages in their repositories: at most once a day, a moment after the start, and
/// when the player asks. The network and the files are used on other threads. An update of a loaded package is used from
/// the next start on, see <see cref="PackageStore"/>. Use it on the main thread.
/// </summary>
public static class UpdateChecker
{
    internal const string AutoPath = "packages.auto.";
    private const string LastPath = "packages.last_check";
    private const int WaitSeconds = 8, TestWaitSeconds = 1;
    private const long DaySeconds = 24 * 60 * 60;

    public static readonly BoolSetting Setting = new() { Path = "packages.check_updates", Label = "Check for updates", Default = true };

    /// <summary>What is found, or what a check is doing, has changed.</summary>
    public static event Action Changed;
    /// <summary>There is something to tell in one line, see <see cref="TakeNews"/>.</summary>
    public static event Action News;

    private static readonly Dictionary<string, PackageRelease> Found = new(StringComparer.Ordinal);
    private static readonly List<string> Lines = new();
    private static readonly Dictionary<string, Task<string>> Running = new(StringComparer.Ordinal);

    /// <summary>The newer version of a package, null when none is known.</summary>
    public static PackageRelease UpdateOf(string id) =>
        Found.TryGetValue(id, out var release) && PackageCatalog.IsNewer(release.Version, PackageStore.VersionOf(id)) ? release : null;

    public static bool IsChecking(string id) => Running.ContainsKey(id);

    /// <summary>Whether updates of a package are installed without a question. Official ones are, others when the player wants it.</summary>
    public static bool IsAutomatic(string id) => Config.GetBool(AutoPath + id, PackageOrigins.IsOfficial(PackageOrigins.SourceOf(id)));

    public static void SetAutomatic(string id, bool on) => Config.Set(AutoPath + id, on);

    /// <summary>Lines for the player that no menu has shown yet.</summary>
    public static string TakeNews()
    {
        string all = string.Join(". ", Lines);
        Lines.Clear();
        return all;
    }

    internal static void Tell(string line)
    {
        Lines.Add(line);
        News?.Invoke();
    }

    /// <summary>The daily check. Call once after <see cref="PackageStore.LoadAll"/>.</summary>
    public static async void Start()
    {
        bool test = PackageOrigins.TestAddress.Length > 0;
        // Tests run in the project or without a window. They must not contact GitHub.
        if (!Setting.Value || !test && (OS.HasFeature("editor") || DisplayServer.GetName() == "headless"))
            return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long last = long.TryParse(Config.GetString(LastPath, ""), out long saved) ? saved : 0;
        // A clock that was wrong must not stop the check for years.
        if (last <= now && now - last < DaySeconds)
            return;
        await Task.Delay(TimeSpan.FromSeconds(test ? TestWaitSeconds : WaitSeconds));
        if (XRCadeApi.Instance == null || !Setting.Value)
            return;
        var ids = PackageStore.All.Where(p => p is { Local: false, Enabled: true, Source: not null }).Select(p => p.Id).ToList();
        if (ids.Count == 0)
            return;
        Config.Set(LastPath, now.ToString());
        foreach (string id in ids)
        {
            string problem = await Check(id);
            if (problem.Length > 0)
                PackageStore.Log($"no check for updates of '{id}': {problem}", false);
        }
    }

    /// <summary>Asks the repository of one package. Returns what went wrong, "" when nothing did.</summary>
    public static async Task<string> Check(string id)
    {
        if (Running.TryGetValue(id, out var running))
            return await running;
        if (PackageStore.Find(id) is not { Source: { } source } package)
            return "";
        var check = Ask(id, package, source);
        Running[id] = check;
        Changed?.Invoke();
        try
        {
            return await check;
        }
        finally
        {
            Running.Remove(id);
            Changed?.Invoke();
        }
    }

    private static async Task<string> Ask(string id, InstalledPackage package, GitHubRepository source)
    {
        try
        {
            var hub = PackageOrigins.GitHub();
            var release = await Task.Run(() => hub.Latest(source));
            if (release.Id != id)
                return $"{source} now has another package, '{release.Id}'";
            if (PackageStore.Find(id)?.Source is not { } still || !still.IsSame(source) || !PackageCatalog.IsNewer(release.Version, PackageStore.VersionOf(id)))
            {
                Found.Remove(id);
                return "";
            }
            if (release.MinApi > XRCadeApi.CurrentVersion)
                return $"{package.Name} {release.Version} needs a newer XRCade";
            Found[id] = release;
            // One that did not work is not tried again by itself.
            if (IsAutomatic(id) && !PackageStore.HasFailed(id, release.Version))
                await Update(package, source, release);
            return "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    private static async Task Update(InstalledPackage package, GitHubRepository source, PackageRelease release)
    {
        using var offer = await Fetch(source, release, null, CancellationToken.None);
        if (!offer.Report.Ok)
        {
            PackageStore.Log($"'{package.Name}' {release.Version} refused: {string.Join("; ", offer.Report.Errors)}", true);
            Found.Remove(package.Id);
            Tell($"{package.Name} {release.Version} was refused, the log says why");
            return;
        }
        if (AddsAbilities(offer) || !IsAutomatic(package.Id) || PackageStore.Find(package.Id)?.Source is not { } still || !still.IsSame(source))
            return;
        string problem = await PackageStore.Import(offer);
        if (problem.Length == 0)
            Tell($"{package.Name} {release.Version} {(PackageStore.NeedsRestart(package.Id) ? "is used after the next start" : "is installed")}");
    }

    /// <summary>An update that can do more than the installed version needs a yes from the player.</summary>
    internal static bool AddsAbilities(PackageOffer offer) =>
        PackageStore.CheckedReport(offer.Report.Manifest.Id) is not { } old || offer.Report.HasScripts && !old.HasScripts || (offer.Report.Abilities & ~old.Abilities) != 0;

    /// <summary>Loads the package of a release and checks it. The caller disposes the offer or imports it.</summary>
    /// <exception cref="IOException">It cannot be loaded. The message is for the player.</exception>
    public static async Task<PackageOffer> Fetch(GitHubRepository source, PackageRelease release, IProgress<double> progress, CancellationToken end)
    {
        string path = ProjectSettings.GlobalizePath($"{PackageStore.Folder}/{release.Id}-{Guid.NewGuid():N}{PackageFile.Extension}");
        var hub = PackageOrigins.GitHub();
        return await Task.Run(async () =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            try
            {
                await hub.Download(source, release, path, progress, end);
                return PackageStore.Inspect(path, source, release);
            }
            finally
            {
                File.Delete(path);
            }
        }, CancellationToken.None);
    }
}
