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
    internal const string ChannelPath = "packages.channel.";
    private const string LastPath = "packages.last_check";
    private const int WaitSeconds = 8, TestWaitSeconds = 1;
    private const long DaySeconds = 24 * 60 * 60;

    public static readonly BoolSetting Setting = new() { Path = "packages.check_updates", Label = "Check for updates", Default = true };
    public static readonly ChoiceSetting ChannelSetting = new()
    {
        Path = "updates.channel", Label = "Update channel", Options = new[] { "Release", "Preview" }, Values = new[] { "release", "preview" }, Default = 0,
    };

    /// <summary>What is found, or what a check is doing, has changed.</summary>
    public static event Action Changed;
    /// <summary>There is something to tell in one line, see <see cref="TakeNews"/>.</summary>
    public static event Action News;

    private static readonly Dictionary<string, PackageRelease> Found = new(StringComparer.Ordinal);
    private static readonly List<string> Lines = new();
    private static readonly Dictionary<string, Task<string>> Running = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, int> Epochs = new(StringComparer.Ordinal);
    private static int _appEpoch;
    private static UpdateChannel _lastGlobal;

    /// <summary>The newer version of XRCade itself, null when none is known.</summary>
    public static string AppUpdate { get; private set; }

    static UpdateChecker()
    {
        _lastGlobal = ChannelSetting.Value == 1 ? UpdateChannel.Preview : UpdateChannel.Release;
        Config.Changed += OnConfigChanged;
    }

    /// <summary>The channel of XRCade itself, and the default of every package.</summary>
    public static UpdateChannel Channel => ChannelSetting.Value == 1 ? UpdateChannel.Preview : UpdateChannel.Release;

    /// <summary>The channel of one package: its own choice, else the one of XRCade.</summary>
    public static UpdateChannel ChannelOf(string id) => ParseChannel(Config.GetString(ChannelPath + id, "")) ?? Channel;

    public static void SetChannel(string id, UpdateChannel channel) =>
        Config.Set(ChannelPath + id, channel == UpdateChannel.Preview ? "preview" : "release");

    private static UpdateChannel? ParseChannel(string text) => text switch
    {
        "release" => UpdateChannel.Release, "preview" => UpdateChannel.Preview, _ => null,
    };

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

    // Whether XRCade may look for updates by itself. Tests run in the project or without a window. They must not contact GitHub.
    private static bool MayAsk => Setting.Value && (PackageOrigins.TestAddress.Length > 0 || !OS.HasFeature("editor") && DisplayServer.GetName() != "headless");

    /// <summary>The daily check. Call once after <see cref="PackageStore.LoadAll"/>.</summary>
    public static async void Start()
    {
        if (!MayAsk)
            return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        long last = long.TryParse(Config.GetString(LastPath, ""), out long saved) ? saved : 0;
        // A clock that was wrong must not stop the check for years.
        if (last <= now && now - last < DaySeconds)
            return;
        await Task.Delay(TimeSpan.FromSeconds(PackageOrigins.TestAddress.Length > 0 ? TestWaitSeconds : WaitSeconds));
        if (XRCadeApi.Instance == null || !Setting.Value)
            return;
        Config.Set(LastPath, now.ToString());
        await CheckApp();
        foreach (string id in PackagesFromGitHub())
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
        int epoch = Epochs.GetValueOrDefault(id);
        var check = Ask(id, package, source, ChannelOf(id), epoch);
        Running[id] = check;
        Changed?.Invoke();
        string problem;
        try
        {
            problem = await check;
        }
        finally
        {
            if (Running.TryGetValue(id, out var current) && ReferenceEquals(current, check))
                Running.Remove(id);
            Changed?.Invoke();
        }
        // The channel was changed meanwhile. Only the answer for the new one counts.
        return epoch == Epochs.GetValueOrDefault(id) ? problem : await Check(id);
    }

    private static async Task<string> Ask(string id, InstalledPackage package, GitHubRepository source, UpdateChannel channel, int epoch)
    {
        try
        {
            var hub = PackageOrigins.GitHub();
            var release = await Task.Run(() => hub.Latest(source, channel));
            if (epoch != Epochs.GetValueOrDefault(id))
                return "";
            if (release.Id != id)
                return $"{source} now has another package, '{release.Id}'";
            if (PackageStore.Find(id)?.Source is not { } still || !still.IsSame(source) || !PackageCatalog.IsNewer(release.Version, PackageStore.VersionOf(id)))
            {
                Found.Remove(id);
                return "";
            }
            if (release.MinApi > XRCadeApi.CurrentVersion)
                return $"{package.Name} {release.Version} needs a newer XRCade";
            if (epoch != Epochs.GetValueOrDefault(id))
                return "";
            Found[id] = release;
            // One that did not work is not tried again by itself.
            if (IsAutomatic(id) && !PackageStore.HasFailed(id, release.Version))
                await Update(package, source, release, epoch);
            return "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
    }

    private static async Task Update(InstalledPackage package, GitHubRepository source, PackageRelease release, int epoch)
    {
        using var offer = await Fetch(source, release, null, CancellationToken.None);
        if (epoch != Epochs.GetValueOrDefault(package.Id))
            return;
        if (!offer.Report.Ok)
        {
            PackageStore.Log($"'{package.Name}' {release.Version} refused: {string.Join("; ", offer.Report.Errors)}", true);
            Found.Remove(package.Id);
            Tell($"{package.Name} {release.Version} was refused, the log says why");
            return;
        }
        if (AddsAbilities(offer) || !IsAutomatic(package.Id) || PackageStore.Find(package.Id)?.Source is not { } still || !still.IsSame(source)
            || epoch != Epochs.GetValueOrDefault(package.Id))
            return;
        string problem = await PackageStore.Import(offer);
        if (problem.Length == 0)
            Tell($"{package.Name} {release.Version} {(PackageStore.NeedsRestart(package.Id) ? "is used after the next start" : "is installed")}");
    }

    private static async Task CheckApp()
    {
        int epoch = _appEpoch;
        try
        {
            var (hub, channel) = (PackageOrigins.GitHub(), Channel);
            var release = await Task.Run(() => hub.LatestApp(channel));
            if (epoch != _appEpoch)
                return;
            string current = ProjectSettings.GetSetting("application/config/version", "").AsString();
            string found = current.Length > 0 && PackageCatalog.IsNewer(release.Version, current) ? release.Version : null;
            SetAppUpdate(found);
            if (found != null)
                Tell($"XRCade {found} is available");
        }
        catch (IOException e)
        {
            PackageStore.Log($"no check for updates of XRCade: {e.Message}", false);
        }
    }

    private static void SetAppUpdate(string version)
    {
        if (AppUpdate == version)
            return;
        AppUpdate = version;
        Changed?.Invoke();
    }

    private static void OnConfigChanged(string path)
    {
        if (path == ChannelSetting.Path || path == "updates")
        {
            var was = _lastGlobal;
            _lastGlobal = Channel;
            if (was == _lastGlobal)
                return;
            _appEpoch++;
            SetAppUpdate(null);
            bool ask = MayAsk;
            if (ask)
                _ = CheckApp();
            foreach (string id in PackagesFromGitHub().Where(id => !Config.Has(ChannelPath + id)))
                Again(id, ask);
        }
        else if (path.StartsWith(ChannelPath, StringComparison.Ordinal))
            Again(path[ChannelPath.Length..], true);
    }

    // Called while the choice is written: the old check may still run, its result is dropped.
    private static void Again(string id, bool ask)
    {
        Epochs[id] = Epochs.GetValueOrDefault(id) + 1;
        Found.Remove(id);
        Running.Remove(id);
        Changed?.Invoke();
        if (ask)
            _ = Check(id);
    }

    private static List<string> PackagesFromGitHub() =>
        PackageStore.All.Where(p => p is { Local: false, Enabled: true, Source: not null }).Select(p => p.Id).ToList();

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
