using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Xrcade.Play;

/// <summary>The service said no, or could not be reached (<see cref="Status"/> 0).</summary>
public sealed class RoomServiceException : Exception
{
    public int Status { get; }
    public RoomServiceException(int status, string message) : base(message) => Status = status;
}

/// <summary>
/// The small service that knows which code belongs to which open room, see server/rooms. It passes two short
/// texts on and has no part in the connection afterwards.
/// </summary>
public sealed class RoomService : IDisposable
{
    private const int MostBytes = 256 * 1024;
    private readonly HttpClient _http;

    public RoomService(string address)
    {
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(address.TrimEnd('/') + "/api/"), Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = MostBytes,
        };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("XRCade");
    }

    public async Task<JsonObject> Call(string action, JsonObject body, CancellationToken end)
    {
        try
        {
            using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
            using var answer = await _http.PostAsync(action, content, end);
            if (answer.StatusCode != HttpStatusCode.OK)
                throw new RoomServiceException((int)answer.StatusCode, $"{action}: {(int)answer.StatusCode}");
            return JsonNode.Parse(await answer.Content.ReadAsStringAsync(end)) as JsonObject ?? throw new RoomServiceException(0, $"{action}: no answer");
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException || e is TaskCanceledException && !end.IsCancellationRequested)
        {
            throw new RoomServiceException(0, $"{action}: {e.Message}");
        }
    }

    public void Dispose() => _http.Dispose();
}
