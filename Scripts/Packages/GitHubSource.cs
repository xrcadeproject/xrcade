using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Xrcade.Packages;

/// <summary>A repository on GitHub. GitHub does not care about upper and lower case in the name.</summary>
public sealed partial record GitHubRepository(string Owner, string Name)
{
    [GeneratedRegex(@"\A(?:(?:https?://)?(?:www\.)?github\.com/)?(?<owner>[a-z0-9](?:[a-z0-9-]{0,38}))/(?<name>[a-z0-9._-]{1,100}?)(?:\.git)?(?:/(?:(?:releases|tree)(?:/[^\s?#]*)?)?)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    /// <summary>Reads an address of github.com or "owner/repository". Null for everything else.</summary>
    public static GitHubRepository Parse(string text)
    {
        var match = Pattern().Match(text?.Trim() ?? "");
        string owner = match.Groups["owner"].Value, name = match.Groups["name"].Value;
        return !match.Success || name is "." or ".." || owner.Equals("github.com", StringComparison.OrdinalIgnoreCase) ? null : new GitHubRepository(owner, name);
    }

    public bool IsSame(GitHubRepository other) => other != null && ToString().Equals(other.ToString(), StringComparison.OrdinalIgnoreCase);

    public override string ToString() => $"{Owner}/{Name}";
}

/// <summary>Release versions only, or preview versions with the tag "preview" too.</summary>
public enum UpdateChannel { Release, Preview }

/// <summary>
/// Finds and loads the newest release of a repository. Only github.com and *.githubusercontent.com are contacted, and the
/// address of every redirect is checked too. Free of Godot types, see tests/Packages.Tests.
/// </summary>
public sealed class GitHubSource
{
    private const int MostHops = 5;
    private const double InfoSeconds = 15;
    private const string Host = "github.com", FileHost = ".githubusercontent.com", TestFiles = "/files/";
    private static readonly HttpClient Http = PackageDownload.NewClient(false);

    private readonly Uri _base = new("https://github.com");
    private readonly bool _test;

    /// <param name="testAddress">Stands in for github.com in tests. Only an address of this PC counts, "" for GitHub.</param>
    public GitHubSource(string testAddress = "")
    {
        if (!string.IsNullOrEmpty(testAddress) && Uri.TryCreate(testAddress, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttp && address.IsLoopback)
            (_base, _test) = (address, true);
    }

    private const string AppRepository = "xrcadeproject/xrcade";

    /// <summary>What the newest release offers.</summary>
    /// <exception cref="IOException">There is nothing to use. The message is for the player.</exception>
    public Task<PackageRelease> Latest(GitHubRepository from, CancellationToken end = default) => Latest(from, UpdateChannel.Release, end);

    /// <summary>What the newest release of a channel offers. Preview takes the higher of the stable release and the pre-release tagged "preview".</summary>
    /// <exception cref="IOException">There is nothing to use. The message is for the player.</exception>
    public Task<PackageRelease> Latest(GitHubRepository from, UpdateChannel channel, CancellationToken end = default) =>
        Newest(from, channel, PackageRelease.FileName, PackageRelease.MaxBytes, PackageRelease.Parse, release => release.Version, end);

    /// <summary>What XRCade itself offers on a channel.</summary>
    /// <exception cref="IOException">There is nothing to use. The message is for the player.</exception>
    public Task<AppRelease> LatestApp(UpdateChannel channel, CancellationToken end = default) =>
        Newest(GitHubRepository.Parse(AppRepository), channel, AppRelease.FileName, AppRelease.MaxBytes, AppRelease.Parse, release => release.Version, end);

    private async Task<T> Newest<T>(GitHubRepository from, UpdateChannel channel, string file, int maxBytes, Func<string, T> parse, Func<T, string> versionOf,
        CancellationToken end)
    {
        using var late = CancellationTokenSource.CreateLinkedTokenSource(end);
        late.CancelAfter(TimeSpan.FromSeconds(InfoSeconds));
        try
        {
            var (stable, stableHops, stableMissing) = await Load(from, "latest/download", file, maxBytes, parse, late.Token);
            if (channel == UpdateChannel.Release)
            {
                if (!stableMissing)
                    return stable;
                throw new IOException(stableHops > 0 ? $"The newest release of {from} has no {file}, so it is not made for XRCade" : await WhyNothing(from, late.Token));
            }
            var (preview, previewHops, previewMissing) = await Load(from, "download/preview", file, maxBytes, parse, late.Token);
            if (previewMissing)
            {
                if (previewHops > 0)
                    throw new IOException($"The preview release of {from} has no {file}, so it is not made for XRCade");
                if (!stableMissing)
                    return stable;
                throw new IOException(stableHops > 0 ? $"The newest release of {from} has no {file}, so it is not made for XRCade" : await WhyNothing(from, late.Token));
            }
            return stableMissing || PackageCatalog.IsNewer(versionOf(preview), versionOf(stable)) ? preview : stable;
        }
        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException && !end.IsCancellationRequested)
        {
            throw new IOException("GitHub cannot be reached", e);
        }
    }

    private async Task<(T Release, int Hops, bool Missing)> Load<T>(GitHubRepository from, string folder, string file, int maxBytes, Func<string, T> parse, CancellationToken end)
    {
        var (answer, hops) = await Get(from, $"/{from}/releases/{folder}/{file}", end);
        using (answer)
        {
            if (answer.StatusCode == HttpStatusCode.NotFound)
                return (default, hops, true);
            Check(answer);
            using var text = new MemoryStream();
            await PackageDownload.Copy(answer, text, maxBytes, $"The {file} of this release is too large", null, end);
            return (parse(Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length)), hops, false);
        }
    }

    /// <summary>Loads the package of a release. The file is there only when it is exactly the one the release names.</summary>
    /// <exception cref="IOException">It did not work. The message is for the player.</exception>
    public Task Download(GitHubRepository from, PackageRelease release, string path, IProgress<double> progress, CancellationToken end = default) =>
        PackageDownload.Save(async stop =>
        {
            var (answer, _) = await Get(from, $"/{from}/releases/download/v{release.Version}/{release.File}", stop);
            if (answer.StatusCode == HttpStatusCode.NotFound)
            {
                answer.Dispose();
                throw new IOException($"The release v{release.Version} of {from} has no {release.File}");
            }
            return answer;
        }, path, release.Size, release.Sha256, "The file is not the one the release names. Try again later", progress, end);

    // GitHub answers the same for no repository and no release.
    private async Task<string> WhyNothing(GitHubRepository from, CancellationToken end)
    {
        var (page, _) = await Get(from, "/" + from, end);
        using (page)
            return page.StatusCode == HttpStatusCode.NotFound ? $"There is no repository {from}, or it is private" : $"{from} has no release yet";
    }

    private static void Check(HttpResponseMessage answer)
    {
        if (answer.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden)
            throw new IOException("GitHub is busy. Try again later");
        answer.EnsureSuccessStatusCode();
    }

    private async Task<(HttpResponseMessage Answer, int Hops)> Get(GitHubRepository from, string path, CancellationToken end)
    {
        var address = new Uri(_base, path);
        for (int hop = 0; ; hop++)
        {
            CheckAddress(from, address);
            var answer = await Http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, end);
            if ((int)answer.StatusCode is not (301 or 302 or 303 or 307 or 308))
                return (answer, hop);
            var next = answer.Headers.Location;
            answer.Dispose();
            if (next == null || hop >= MostHops)
                throw new IOException("GitHub sent XRCade in a circle. Try again later");
            address = new Uri(address, next);
        }
    }

    private void CheckAddress(GitHubRepository from, Uri address)
    {
        bool main = _test ? address.Authority == _base.Authority && !address.AbsolutePath.StartsWith(TestFiles, StringComparison.Ordinal)
            : address.Host.Equals(Host, StringComparison.OrdinalIgnoreCase);
        bool files = _test ? address.Authority == _base.Authority && !main : address.Host.EndsWith(FileHost, StringComparison.OrdinalIgnoreCase);
        if (address.Scheme != _base.Scheme || !(main || files) || !_test && !address.IsDefaultPort || address.UserInfo.Length > 0)
            throw new IOException($"GitHub sent XRCade to {address.Host}, which is not allowed");
        string[] parts = address.AbsolutePath.Split('/');
        if (main && (parts.Length < 3 || !new GitHubRepository(parts[1], parts[2]).IsSame(from)))
            throw new IOException(parts.Length < 3 || parts[1].Length == 0 || parts[2].Length == 0 ? $"{from} cannot be opened" : $"{from} has moved to {parts[1]}/{parts[2]}. Remove it and add it from there");
    }
}
