using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Xrcade.Packages;

/// <summary>
/// Something the official list offers. <see cref="Type"/> is "cabinet", "room" or "avatar". One with a <see cref="Source"/> has
/// no version, address, hash or size: its newest release has them.
/// </summary>
public sealed record CatalogEntry(string Type, string Id, string Name, string Author, string Version, int MinApi, string Description, Uri Url, string Sha256, long Size,
    GitHubRepository Source = null);

/// <summary>
/// The official list of cabinets, rooms and avatars, a JSON file in XRCade's repository (see catalog/README.md).
/// Nothing is contacted before the player opens it. Free of Godot types, see tests/Packages.Tests.
/// </summary>
public static class PackageCatalog
{
    public const string Address = "https://raw.githubusercontent.com/xrcadeproject/xrcade/main/catalog/list.json";
    public const int CurrentFormat = 1;
    private const int MostBytes = 4 << 20, MostEntries = 5000, LongestText = 200;
    private const double ListSeconds = 15;
    public static readonly string[] Types = { "cabinet", "room", "avatar" };

    private static readonly HttpClient Http = PackageDownload.NewClient(true);

    /// <summary>Only encrypted addresses, and this PC for tests.</summary>
    public static bool IsAllowed(Uri address) => address is { IsAbsoluteUri: true } && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp && address.IsLoopback);

    /// <exception cref="IOException">The list cannot be loaded. The message is for the player.</exception>
    public static async Task<IReadOnlyList<CatalogEntry>> Load(string address = Address)
    {
        try
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var from) || !IsAllowed(from))
                throw new IOException("The address of the list is wrong");
            using var end = new CancellationTokenSource(TimeSpan.FromSeconds(ListSeconds));
            using var answer = await Http.GetAsync(from, HttpCompletionOption.ResponseHeadersRead, end.Token);
            answer.EnsureSuccessStatusCode();
            using var text = new MemoryStream();
            await PackageDownload.Copy(answer, text, MostBytes, "The list is too large", null, end.Token);
            return Parse(System.Text.Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length), out _);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            throw new IOException("The list cannot be reached", e);
        }
        catch (JsonException e)
        {
            throw new IOException("The list is damaged", e);
        }
    }

    /// <summary>The usable entries. The others are left out, with the reason in <paramref name="problems"/>.</summary>
    public static IReadOnlyList<CatalogEntry> Parse(string json, out List<string> problems)
    {
        problems = new List<string>();
        var entries = new List<CatalogEntry>();
        using var document = JsonDocument.Parse(json.TrimStart('\uFEFF'));
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("format", out var format)
            || !document.RootElement.TryGetProperty("packages", out var list) || list.ValueKind != JsonValueKind.Array)
            throw new JsonException("no list");
        if (format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out int number) || number != CurrentFormat)
            throw new IOException("The list needs a newer XRCade");
        int at = 0;
        foreach (var item in list.EnumerateArray().Take(MostEntries))
        {
            at++;
            if (Read(item, out string wrong) is not { } entry)
                problems.Add($"entry {at}: {wrong}");
            else if (entries.Any(e => e.Type == entry.Type && e.Id == entry.Id))
                problems.Add($"entry {at}: '{entry.Id}' is there twice");
            else
                entries.Add(entry);
        }
        return entries;
    }

    private static CatalogEntry Read(JsonElement item, out string wrong)
    {
        string Text(string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? OneLine(value.GetString()) : "";
        long Number(string name) => item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number) ? number : 0;
        wrong = "it is not an object";
        if (item.ValueKind != JsonValueKind.Object)
            return null;
        string type = Text("type"), sha = Text("sha256").ToUpperInvariant();
        Uri.TryCreate(Text("url"), UriKind.Absolute, out var url);
        var entry = new CatalogEntry(type, Text("id"), Text("name"), Text("author"), Text("version"), (int)Math.Clamp(Number("min_api"), 1, int.MaxValue), Text("description"), url, sha, Number("size"),
            GitHubRepository.Parse(Text("github")));
        wrong = !Types.Contains(type) ? "the type is unknown"
            : !PackageManifest.IsId(entry.Id) ? "the id is wrong"
            : entry.Name.Length is 0 or > PackageManifest.MaxName || entry.Author.Length is 0 or > PackageManifest.MaxName ? "name or author is missing or too long"
            : item.TryGetProperty("github", out _) ? type == "avatar" ? "an avatar cannot have a github" : entry.Source == null ? "github must be owner/repository"
                : new[] { "version", "url", "sha256", "size" }.Any(f => item.TryGetProperty(f, out _)) ? "with github there is no version, url, sha256 or size" : ""
            : !System.Version.TryParse(entry.Version.Contains('.') ? entry.Version : entry.Version + ".0", out _) ? "the version is wrong"
            : !IsAllowed(url) ? "the url must start with https://"
            : sha.Length != 64 || !sha.All(char.IsAsciiHexDigit) ? "sha256 needs 64 hexadecimal characters"
            : entry.Size is <= 0 or > PackageFile.MaxTotalBytes ? "the size is wrong" : "";
        return wrong.Length == 0 ? entry : null;
    }

    private static string OneLine(string text) => new string(text.Take(LongestText).Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();

    /// <summary>Whether the list has something newer than the version that is installed.</summary>
    public static bool IsNewer(string offered, string installed) => Compare(offered, installed) > 0;

    // A preview of a version comes before the version itself, previews order by their number.
    private static int Compare(string offered, string installed)
    {
        var (a, b) = (Parts(offered), Parts(installed));
        int numbers = a.Number.CompareTo(b.Number);
        if (numbers != 0)
            return numbers;
        return a.Preview == b.Preview ? a.PreviewNumber.CompareTo(b.PreviewNumber) : a.Preview ? -1 : 1;
    }

    private static (Version Number, bool Preview, int PreviewNumber) Parts(string text)
    {
        bool preview = false;
        int previewNumber = 0;
        int suffix = text.IndexOf("-preview.", StringComparison.Ordinal);
        if (suffix >= 0)
        {
            preview = true;
            int.TryParse(text[(suffix + "-preview.".Length)..], out previewNumber);
            text = text[..suffix];
        }
        Version number = System.Version.TryParse(text.Contains('.') ? text : text + ".0", out var v)
            ? new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision)) : new Version(0, 0, 0, 0);
        return (number, preview, previewNumber);
    }

    /// <summary>Loads the file of an entry. It is there only when it is exactly the one in the list.</summary>
    /// <exception cref="IOException">It did not work. The message is for the player.</exception>
    public static Task Download(CatalogEntry entry, string path, IProgress<double> progress, CancellationToken end) =>
        PackageDownload.Save(stop => Http.GetAsync(entry.Url, HttpCompletionOption.ResponseHeadersRead, stop), path, entry.Size, entry.Sha256,
            "The file is not the one in the list", progress, end);
}
