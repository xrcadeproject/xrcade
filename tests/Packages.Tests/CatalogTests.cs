using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xrcade.Packages;

/// <summary>The official list: what is accepted, and downloads from a server on this PC.</summary>
static class CatalogTests
{
    private static string Entry(string url, string sha, long size, string more = "") =>
        $$"""{ "type": "room", "id": "cellar", "name": "Cellar", "author": "Someone", "version": "1.2", "min_api": 3, "url": "{{url}}", "sha256": "{{sha}}", "size": {{size}}{{more}} }""";

    private static string List(params string[] entries) => $$"""{ "format": 1, "packages": [{{string.Join(", ", entries)}}] }""";

    private static string Repository()
    {
        string at = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(at, "project.godot")))
            at = Path.GetDirectoryName(at) ?? throw new DirectoryNotFoundException("run it inside the repository");
        return at;
    }

    private static string Problem(Func<Task> what)
    {
        try
        {
            what().GetAwaiter().GetResult();
            return "";
        }
        catch (IOException e)
        {
            return e.Message;
        }
    }

    public static void Run(Action<bool, string> check, string folder)
    {
        PackageCatalog.Parse(File.ReadAllText(Path.Combine(Repository(), "catalog/list.json")), out var wrong);
        check(wrong.Count == 0, "catalog/list.json is fine " + string.Join(" | ", wrong));

        string sha = new('a', 64);
        foreach (var (entry, expected) in new[]
        {
            (Entry("http://example.org/a", sha, 5), "https"), (Entry("file:///c:/a", sha, 5), "https"), (Entry("https://example.org/a", "abc", 5), "sha256"),
            (Entry("https://example.org/a", sha, 0), "size"), (Entry("https://example.org/a", sha, 5L << 40), "size"), ("3", "object"),
            (Entry("https://example.org/a", sha, 5).Replace("room", "game"), "type"), (Entry("https://example.org/a", sha, 5).Replace("\"cellar\"", "\"../x\""), "id"),
            (Entry("https://example.org/a", sha, 5).Replace("1.2", "new"), "version"), (Entry("https://example.org/a", sha, 5).Replace("Someone", ""), "author"),
        })
            check(PackageCatalog.Parse(List(entry), out var why).Count == 0 && why.Single().Contains(expected), $"catalog refuses: {expected}");
        string good = Entry("https://example.org/a", sha, 5, ", \"description\": \"two\\nlines\"");
        var found = PackageCatalog.Parse(List(good, good, "null"), out var left);
        check(found.Count == 1 && left.Count == 2 && found[0].Description == "two lines", "catalog keeps the good entry");
        check(PackageCatalog.IsNewer("1.10", "1.9.3") && !PackageCatalog.IsNewer("2", "2") && PackageCatalog.IsNewer("3", "2.9") && !PackageCatalog.IsNewer("1.0.0", "1.0"), "versions are compared as numbers");
        check(PackageManifest.IsVersion("1.1.0-preview.3") && PackageManifest.IsVersion("1.0.0") && !PackageManifest.IsVersion("1.1.0-beta.1")
            && !PackageManifest.IsVersion("1.1.0-preview") && !PackageManifest.IsVersion("1.1.0-preview.1234567890"), "versions accept only -preview.N");
        check(PackageCatalog.IsNewer("1.0.1-preview.2", "1.0.0") && PackageCatalog.IsNewer("1.0.1-preview.10", "1.0.1-preview.2")
            && PackageCatalog.IsNewer("1.0.1", "1.0.1-preview.10") && PackageCatalog.IsNewer("1.1.0-preview.1", "1.0.1"), "preview versions are ordered");

        const string own = """{ "type": "cabinet", "id": "neon", "name": "Neon", "author": "Someone", "min_api": 3, "github": "someone/neon" }""";
        check(PackageCatalog.Parse(List(own), out _).Single().Source?.ToString() == "someone/neon", "catalog takes a repository");
        foreach (var (entry, expected) in new[]
        {
            (own.Replace("someone/neon", "https://example.org/a/b"), "owner/repository"), (own.Replace("\"min_api\"", "\"version\": \"1\", \"min_api\""), "no version"), (own.Replace("cabinet", "avatar"), "avatar"),
        })
            check(PackageCatalog.Parse(List(entry), out var why).Count == 0 && why.Single().Contains(expected), $"catalog refuses a repository: {expected}");

        byte[] file = RandomNumberGenerator.GetBytes(300_000);
        string hash = Convert.ToHexString(SHA256.HashData(file)).ToLowerInvariant();
        using var server = new HttpListener();
        string address = "";
        for (int port = 47700; address.Length == 0; port++)
        {
            try
            {
                server.Prefixes.Clear();
                server.Prefixes.Add($"http://127.0.0.1:{port}/");
                server.Start();
                address = $"http://127.0.0.1:{port}/";
            }
            catch (HttpListenerException) when (port < 47720)
            {
            }
        }
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                var request = await server.GetContextAsync();
                byte[] answer = request.Request.Url.AbsolutePath switch
                {
                    "/list" => Encoding.UTF8.GetBytes(List(Entry(address + "file", hash, file.Length))), "/file" => file, "/broken" => new byte[] { 1 }, _ => null,
                };
                request.Response.StatusCode = answer == null ? 404 : 200;
                request.Response.Close(answer ?? Array.Empty<byte>(), true);
            }
        });
        var entryHere = PackageCatalog.Load(address + "list").GetAwaiter().GetResult().Single();
        string path = Path.Combine(folder, "download.xrcade");
        check(Problem(() => PackageCatalog.Download(entryHere, path, null, CancellationToken.None)) == "" && File.ReadAllBytes(path).SequenceEqual(file), "a file is downloaded");
        File.Delete(path);
        foreach (var (entry, expected) in new[]
        {
            (entryHere with { Sha256 = sha.ToUpperInvariant() }, "not the one"), (entryHere with { Size = 1000 }, "larger"), (entryHere with { Url = new Uri(address + "none") }, "cannot be downloaded"),
        })
            check(Problem(() => PackageCatalog.Download(entry, path, null, CancellationToken.None)).Contains(expected) && !File.Exists(path) && !File.Exists(path + ".part"), $"a download is refused: {expected}");
        check(Problem(() => PackageCatalog.Load(address + "broken")).Contains("damaged") && Problem(() => PackageCatalog.Load(address + "none")).Contains("reached")
            && Problem(() => PackageCatalog.Load("http://example.org/list")).Contains("wrong"), "problems with the list are told");
        server.Stop();
    }
}
