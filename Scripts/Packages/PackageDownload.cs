using System;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Xrcade.Packages;

/// <summary>Loads a file whose size and SHA-256 are known before. Free of Godot types.</summary>
internal static class PackageDownload
{
    private const double SilentSeconds = 30;

    public static HttpClient NewClient(bool redirects)
    {
        // Redirects from https to http are never followed by .NET.
        var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = redirects, UseCookies = false }) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("XRCade");
        return client;
    }

    /// <summary>The file is there only when it is exactly the expected one.</summary>
    /// <param name="open">Asks for the file.</param>
    /// <param name="otherwise">Told when the SHA-256 is another one.</param>
    /// <exception cref="IOException">It did not work. The message is for the player.</exception>
    public static async Task Save(Func<CancellationToken, Task<HttpResponseMessage>> open, string path, long size, string sha256, string otherwise,
        IProgress<double> progress, CancellationToken end)
    {
        string draft = path + ".part";
        try
        {
            using var silence = CancellationTokenSource.CreateLinkedTokenSource(end);
            silence.CancelAfter(TimeSpan.FromSeconds(SilentSeconds));
            using (var answer = await open(silence.Token))
            {
                answer.EnsureSuccessStatusCode();
                using var file = File.Create(draft);
                await Copy(answer, file, size, "The file is larger than the list says", bytes =>
                {
                    silence.CancelAfter(TimeSpan.FromSeconds(SilentSeconds));
                    progress?.Report(bytes / (double)size);
                }, silence.Token);
            }
            string hash;
            using (var file = File.OpenRead(draft))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(file, end));
            if (!hash.Equals(sha256, StringComparison.OrdinalIgnoreCase))
                throw new IOException(otherwise);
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

    public static async Task Copy(HttpResponseMessage from, Stream to, long most, string tooLarge, Action<long> arrived, CancellationToken end)
    {
        using var stream = await from.Content.ReadAsStreamAsync(end);
        var piece = new byte[1 << 16];
        long all = 0;
        for (int read; (read = await stream.ReadAsync(piece, end)) > 0;)
        {
            if ((all += read) > most)
                throw new IOException(tooLarge);
            await to.WriteAsync(piece.AsMemory(0, read), end);
            arrived?.Invoke(all);
        }
    }
}
