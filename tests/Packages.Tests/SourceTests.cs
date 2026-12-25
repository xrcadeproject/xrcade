using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Xrcade.Packages;

/// <summary>Repositories as a source, against a server on this PC that answers like GitHub.</summary>
internal static class SourceTests
{
    public static void Run(Action<bool, string, object> check, string folder)
    {
        foreach (string text in new[]
        {
            "someone/neon", "github.com/someone/neon", "https://github.com/someone/neon", "http://www.github.com/someone/neon/", "https://github.com/someone/neon.git", " https://github.com/someone/neon/releases ",
            "https://github.com/someone/neon/releases/tag/v1.0.0", "https://github.com/someone/neon/tree/main/part", "HTTPS://GITHUB.COM/someone/neon",
        })
            check(GitHubRepository.Parse(text)?.ToString() == "someone/neon", $"address is read: {text.Trim()}", GitHubRepository.Parse(text));
        foreach (string text in new[]
        {
            "", null, "neon", "https://example.org/someone/neon", "https://github.com/someone", "https://github.com.example.org/someone/neon", "https://example.org/github.com/someone/neon",
            "https://github.com@example.org/someone/neon", "someone/neon/issues", "someone/neon?x=1", "someone/..", "../neon", "someone/ne on", "ftp://github.com/someone/neon", "github.com:444/someone/neon",
            "https://raw.githubusercontent.com/someone/neon", "someone/neon\nother/x",
        })
            check(GitHubRepository.Parse(text) == null, $"address is refused: {text?.Replace('\n', ' ')}", GitHubRepository.Parse(text));

        byte[] file = RandomNumberGenerator.GetBytes(200_000);
        var release = new PackageRelease(PackageKind.Cabinet, "neon", "Neon \"1\"", "Zoë", "1.2.0", 3, "One line", "neon.xrcade", Convert.ToHexString(SHA256.HashData(file)), file.Length);
        check(PackageRelease.Parse(release.ToJson()) == release, "xrcade.json is read as it was written", release.ToJson());
        string json = release.ToJson();
        foreach (var (from, to, expected) in new[]
        {
            ("\"format\": 1", "\"format\": 2", "newer XRCade"), ("\"cabinet\"", "\"avatar\"", "type"), ("\"id\": \"neon\"", "\"id\": \"../x\"", "id"), ("neon.xrcade", "../neon.xrcade", "file"),
            ("1.2.0", "latest", "version"), ("\"size\": 200000", "\"size\": -1", "size"), ("\"min_api\": 3", "\"min_api\": \"3\"", "min_api"), ("One line", "One\\u202eline", "description"), ("{", "[", "damaged"),
        })
            check(Problem(() => Task.FromResult(PackageRelease.Parse(json.Replace(from, to)))).Contains(expected), $"xrcade.json is refused: {expected}", null);

        var answers = new Dictionary<string, (int Status, string To, byte[] Body)>();
        void Page(string path, string text = "x") => answers[path] = (200, null, Encoding.UTF8.GetBytes(text));
        void Moved(string path, string to) => answers[path] = (302, to, null);
        using var server = Listen(out string address);
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                var request = await server.GetContextAsync();
                var (status, to, body) = answers.GetValueOrDefault(request.Request.Url.AbsolutePath, (404, null, null));
                request.Response.StatusCode = status;
                if (to != null)
                    request.Response.RedirectLocation = to;
                request.Response.Close(body ?? Array.Empty<byte>(), true);
            }
        });
        var hub = new GitHubSource(address);
        var neon = new GitHubRepository("someone", "neon");
        const string latest = "/someone/neon/releases/latest/download/xrcade.json", info = "/someone/neon/releases/download/v1.2.0/xrcade.json", package = "/someone/neon/releases/download/v1.2.0/neon.xrcade";
        string path = Path.Combine(folder, "source.xrcade");
        string Latest() => Problem(() => hub.Latest(neon));
        string Download() => Problem(() => hub.Download(neon, release, path, null));
        void Told(string problem, string expected) => check(problem.Contains(expected), $"source tells: {expected}", problem);

        Told(Latest(), "no repository someone/neon");
        Page("/someone/neon");
        Told(Latest(), "no release yet");
        Moved(latest, info);
        Told(Latest(), "has no xrcade.json");
        Moved(info, "/files/1");
        Page("/files/1", json);
        check(hub.Latest(neon).GetAwaiter().GetResult() == release, "source reads the newest release", null);
        Told(Download(), "has no neon.xrcade");
        Moved(package, "/files/2");
        answers["/files/2"] = (200, null, file);
        check(Download() == "" && File.ReadAllBytes(path).SequenceEqual(file), "source loads the package", null);
        File.Delete(path);
        answers["/files/2"] = (200, null, file.Select(b => (byte)~b).ToArray());
        Told(Download(), "not the one the release names");
        answers["/files/2"] = (200, null, file.Append((byte)1).ToArray());
        Told(Download(), "larger");
        check(!File.Exists(path) && !File.Exists(path + ".part"), "nothing is left of a wrong file", null);
        Page("/files/1", new string(' ', PackageRelease.MaxBytes + 1));
        Told(Latest(), "too large");
        Moved(latest, "/other/neon/releases/latest/download/xrcade.json");
        Told(Latest(), "moved to other/neon");
        Moved(latest, "http://127.0.0.2:9/files/1");
        Told(Latest(), "not allowed");
        Moved(latest, "https://example.org/files/1");
        Told(Latest(), "example.org, which is not allowed");
        Moved(latest, latest);
        Told(Latest(), "circle");
        answers[latest] = (429, null, null);
        Told(Latest(), "busy");
        answers[latest] = (500, null, null);
        Told(Latest(), "cannot be reached");
        server.Stop();
        Told(Latest(), "cannot be reached");
        Told(Problem(() => hub.Download(neon, release, path, null)), "cannot be downloaded");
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

    private static HttpListener Listen(out string address)
    {
        const int first = 47730, last = 47760;
        for (int port = first; ; port++)
        {
            var server = new HttpListener();
            address = $"http://127.0.0.1:{port}/";
            server.Prefixes.Add(address);
            try
            {
                server.Start();
                return server;
            }
            catch (HttpListenerException) when (port < last)
            {
            }
        }
    }
}
