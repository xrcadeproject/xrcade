using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Xrcade.Packages;

/// <summary>Something the official list offers. <see cref="Type"/> is "cabinet", "room" or "avatar".</summary>
public sealed record CatalogEntry(string Type, string Id, string Name, string Author, string Version, int MinApi, string Description, Uri Url, string Sha256, long Size);

/// <summary>
/// The official list of cabinets, rooms and avatars, a JSON file in XRCade's repository (see catalog/README.md).
/// Nothing is contacted before the player opens it. Free of Godot types, see tests/Packages.Tests.
/// </summary>
public static class PackageCatalog
{
    public const string Address = "https://raw.githubusercontent.com/xrcadeproject/xrcade/main/catalog/list.json";
    public const int CurrentFormat = 1;
    private const int MostBytes = 4 << 20, MostEntries = 5000, LongestText = 200;
    private const double ListSeconds = 15, SilentSeconds = 30;
    public static readonly string[] Types = { "cabinet", "room", "avatar" };

    private static readonly HttpClient Http = NewClient();

    private static HttpClient NewClient()
    {
        // Redirects from https to http are not followed.
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("XRCade");
        return client;
    }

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
            await Copy(answer, text, MostBytes, null, end.Token);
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
        var entry = new CatalogEntry(type, Text("id"), Text("name"), Text("author"), Text("version"), (int)Math.Clamp(Number("min_api"), 1, int.MaxValue), Text("description"), url, sha, Number("size"));
        wrong = !Types.Contains(type) ? "the type is unknown"
            : !PackageManifest.IsId(entry.Id) ? "the id is wrong"
            : entry.Name.Length is 0 or > PackageManifest.MaxName || entry.Author.Length is 0 or > PackageManifest.MaxName ? "name or author is missing or too long"
            : !System.Version.TryParse(entry.Version.Contains('.') ? entry.Version : entry.Version + ".0", out _) ? "the version is wrong"
            : !IsAllowed(url) ? "the url must start with https://"
            : sha.Length != 64 || !sha.All(char.IsAsciiHexDigit) ? "sha256 needs 64 hexadecimal characters"
            : entry.Size is <= 0 or > PackageFile.MaxTotalBytes ? "the size is wrong" : "";
        return wrong.Length == 0 ? entry : null;
    }

    private static string OneLine(string text) => new string(text.Take(LongestText).Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();

    /// <summary>Whether the list has something newer than the version that is installed.</summary>
    public static bool IsNewer(string offered, string installed)
    {
        static Version Parse(string text) => System.Version.TryParse(text.Contains('.') ? text : text + ".0", out var version) ? version : new Version(0, 0);
        return Parse(offered) > Parse(installed);
    }

    /// <summary>Loads the file of an entry. It is there only when it is exactly the one in the list.</summary>
    /// <exception cref="IOException">It did not work. The message is for the player.</exception>
    public static async Task Download(CatalogEntry entry, string path, IProgress<double> progress, CancellationToken end)
    {
        string draft = path + ".part";
        try
        {
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(end);
            silence.CancelAfter(TimeSpan.FromSeconds(SilentSeconds));
            using (var answer = await Http.GetAsync(entry.Url, HttpCompletionOption.ResponseHeadersRead, silence.Token))
            {
                answer.EnsureSuccessStatusCode();
                using var file = File.Create(draft);
                await Copy(answer, file, entry.Size, bytes =>
                {
                    silence.CancelAfter(TimeSpan.FromSeconds(SilentSeconds));
                    progress?.Report(bytes / (double)entry.Size);
                }, silence.Token);
            }
            string hash;
            using (var file = File.OpenRead(draft))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(file, end));
            if (hash != entry.Sha256)
                throw new IOException("The file is not the one in the list");
            File.Move(draft, path, true);
        }
        catch (Exception e) when (e is HttpRequestException || e is OperationCanceledException && !end.IsCancellationRequested)
        {
            throw new IOException("The file cannot be downloaded", e);
        }
        finally
        {
            File.Delete(draft);
        }
    }

    private static async Task Copy(HttpResponseMessage from, Stream to, long most, Action<long> arrived, CancellationToken end)
    {
        using var stream = await from.Content.ReadAsStreamAsync(end);
        var piece = new byte[1 << 16];
        long all = 0;
        for (int read; (read = await stream.ReadAsync(piece, end)) > 0;)
        {
            if ((all += read) > most)
                throw new IOException("The file is larger than the list says");
            await to.WriteAsync(piece.AsMemory(0, read), end);
            arrived?.Invoke(all);
        }
    }
}
