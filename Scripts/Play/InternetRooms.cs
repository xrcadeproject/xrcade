using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Xrcade.Play;

/// <summary>A room in the list for everybody.</summary>
public sealed record OpenRoom(string Code, string Name, int Players, string[] Cabinets, bool Locked);

/// <summary>A room that did not let the player in, because the password is missing or wrong.</summary>
public sealed record LockedRoom(string Code, string Address, bool Wrong);

/// <summary>
/// Opens and joins rooms over the internet: with a code of eight digits, for which a small service introduces the
/// PCs to each other, or with an invitation and a reply that the players send each other. Nothing is contacted
/// before the player opens or joins a room. Used on the main thread; <see cref="Update"/> brings results there.
/// </summary>
public sealed class InternetRooms : IDisposable
{
    public const int CodeLength = 8;
    /// <summary>How long joining may take: with a code, and while a reply is on its way.</summary>
    public const double CodeSeconds = 45, ReplySeconds = 20 * 60;
    private const int MostGuests = 7, MostInvitations = 7;

    private readonly Func<string> _address;
    private readonly Dictionary<string, RoomService> _services = new();
    private readonly int _version;
    private readonly Func<string> _name;
    private readonly ConcurrentQueue<Action> _results = new();
    private readonly Dictionary<Guid, WebLink> _invited = new();
    private RoomService _service;
    private WebRoute _route;
    private CancellationTokenSource _end = new();

    /// <param name="address">The room service of the player, asked whenever a room is opened, joined or looked for.</param>
    public InternetRooms(Func<string> address, int version, Func<string> name)
    {
        _address = address;
        _version = version;
        _name = name;
    }

    /// <summary>Something below is different now.</summary>
    public event Action Changed;
    /// <summary>The service of the room the player is in or opens. A changed setting only counts for the next one.</summary>
    public string Address { get; private set; } = "";
    /// <summary>The code of the own room, "" while there is none.</summary>
    public string Code { get; private set; } = "";
    /// <summary>How the own room shows in the list of open rooms, null when strangers must not find it.</summary>
    public OpenRoom Listing
    {
        get => _listing;
        set => _listing = value;
    }
    private volatile OpenRoom _listing;

    /// <summary>What guests with the code need besides, "" for nothing. Counts for whoever comes next.</summary>
    public string Password
    {
        get => _password;
        set => _password = value;
    }
    private volatile string _password = "";

    /// <summary>The room that wants a password from the player, null when none does.</summary>
    public LockedRoom Locked { get; private set; }

    /// <summary>What does not work, "" when all is well. Stays after a failed attempt to join.</summary>
    public string Problem { get; private set; } = "";
    /// <summary>The reply that has to go back to the friend, "" when there is none.</summary>
    public string Reply { get; private set; } = "";
    /// <summary>Waiting for the reply to an invitation.</summary>
    public bool AwaitsReply => _invited.Count > 0;

    public static string Pretty(string code) => code.Length == CodeLength ? $"{code[..4]} {code[4..]}" : code;

    public void Update()
    {
        while (_results.TryDequeue(out var result))
            result();
    }

    // ---- the one who opens ------------------------------------------------------

    public IRoute Open()
    {
        var route = Begin(true, _address());
        _ = KeepRoom(route, _end.Token);
        return route;
    }

    /// <summary>Makes an invitation for one friend. The text arrives a moment later, null when it failed.</summary>
    public void Invite(Action<string> ready)
    {
        if (_route is not { IsHost: true } route)
            return;
        if (route.Count >= MostGuests + MostInvitations)
        {
            foreach (var old in _invited.Values)
                route.Remove(old);
            _invited.Clear();
        }
        var id = Guid.NewGuid();
        var link = route.Add(() => WebLink.Offer(patient: true));
        Then(link.Text, text =>
        {
            if (text == null)
            {
                route.Remove(link);
                ready(null);
                return;
            }
            _invited[id] = link;
            ready(new Invitation(InvitationKind.Invitation, _version, id, _name(), text).ToText());
            Changed?.Invoke();
        });
    }

    /// <summary>What a friend sent back. "" when it is used, otherwise what is wrong with it.</summary>
    public string TakeReply(string text)
    {
        if (Invitation.Read(text) is not { } reply)
            return "No reply on the clipboard";
        if (reply.Kind != InvitationKind.Reply)
            return "This is an invitation, not a reply";
        if (!_invited.Remove(reply.Id, out var link))
            return "This reply belongs to another invitation";
        Changed?.Invoke();
        if (link.Accept(reply.Description))
            return "";
        _route?.Remove(link);
        return "This reply is damaged";
    }

    private async Task KeepRoom(WebRoute route, CancellationToken end)
    {
        var service = _service;
        string code = null, key = null;
        int missed = 0;
        double pause = 2;
        (string Password, string Code, byte[] Key) locked = default;
        while (!end.IsCancellationRequested)
        {
            double rest = 0;
            try
            {
                if (code == null)
                {
                    var room = await service.Call("open", new JsonObject { ["version"] = _version }, end);
                    (code, key) = ((string)room["code"], (string)room["key"]);
                    _key = key;
                    Do(end, () => { Code = code; Problem = ""; });
                }
                var answer = await service.Call("wait", new JsonObject { ["code"] = code, ["key"] = key, ["listed"] = Describe(_listing) }, end);
                var asks = answer["asks"] as JsonArray;
                pause = Math.Clamp((double?)answer["pause"] ?? pause, 1, 30);
                if (missed > 0)
                    Do(end, () => Problem = "");
                missed = 0;
                foreach (var ask in asks ?? new JsonArray())
                {
                    string id = (string)ask["id"], offer = (string)ask["offer"];
                    string room = code, secret = key;
                    // The slow part is not done on the main thread, and only once.
                    string password = _password;
                    if (locked.Password != password || locked.Code != code)
                        locked = (password, code, await Task.Run(() => RoomPassword.KeyOf(password, room), end));
                    if (RoomPassword.Read(offer, locked.Key, out offer))
                        Do(end, () => Answer(route, room, secret, id, offer, end));
                    else
                        _ = Quietly(service.Call("answer", new JsonObject { ["code"] = room, ["key"] = secret, ["id"] = id, ["answer"] = RoomPassword.Refusal }, end));
                }
            }
            catch (RoomServiceException e) when (e.Status == 404 && code != null)
            {
                // The service forgets a room that did not ask for a minute, for example while the PC slept.
                code = null;
                continue;
            }
            catch (RoomServiceException e)
            {
                if (++missed == 3 || code == null)
                    Do(end, () => Problem = e.Status switch
                    {
                        429 => "Too many rooms were opened, no room code",
                        503 => UsedUp,
                        _ => "No room code: the service cannot be reached",
                    });
                if (e.Status == 503)
                    rest = 300;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException)
            {
                missed++;
            }
            // The service says how often it wants to be asked.
            await Task.Delay(TimeSpan.FromSeconds(rest > 0 ? rest : missed > 0 ? Math.Min(30, 3 * missed) : pause), end).ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    private static JsonObject Describe(OpenRoom room) => room == null ? null : new JsonObject
    {
        ["name"] = room.Name, ["players"] = room.Players, ["cabinets"] = new JsonArray(room.Cabinets.Select(c => (JsonNode)c).ToArray()), ["locked"] = room.Locked,
    };

    /// <summary>Rooms that everybody may join. Null when the service cannot be reached.</summary>
    public async Task<IReadOnlyList<OpenRoom>> FindRooms()
    {
        try
        {
            var rooms = (await ServiceAt(_address()).Call("list", new JsonObject { ["version"] = _version }, CancellationToken.None))["rooms"] as JsonArray;
            if (rooms == null)
                return null;
            string mine = Code;
            return rooms.Select(r => new OpenRoom((string)r["code"], (string)r["name"], (int)r["players"],
                (r["cabinets"] as JsonArray ?? new JsonArray()).Select(c => (string)c).ToArray(), (bool?)r["locked"] ?? false)).Where(r => r.Code != mine).ToArray();
        }
        catch (Exception e) when (e is RoomServiceException or InvalidOperationException or FormatException or NullReferenceException)
        {
            return null;
        }
    }

    private volatile string _key;

    private void Answer(WebRoute route, string code, string key, string id, string offer, CancellationToken end)
    {
        if (route.Count - _invited.Count >= MostGuests)
            return;
        var link = route.Add(() => WebLink.Answer(offer));
        Then(link.Text, text =>
        {
            if (text != null)
                _ = Quietly(_service.Call("answer", new JsonObject { ["code"] = code, ["key"] = key, ["id"] = id, ["answer"] = text }, end));
        });
    }

    // ---- the one who joins ------------------------------------------------------

    /// <param name="address">The room service that knows the code, null for the player's own choice.</param>
    /// <param name="password">"" when the player does not know of one. <see cref="Locked"/> tells when the room wants it.</param>
    public IRoute JoinCode(string code, string password = "", string address = null)
    {
        var route = Begin(false, address ?? _address());
        var link = route.Add(() => WebLink.Offer());
        _ = Ask(route, link, code, password, _end.Token);
        return route;
    }

    private async Task Ask(WebRoute route, WebLink link, string code, string password, CancellationToken end)
    {
        var service = _service;
        string problem, address = Address;
        try
        {
            string offer = await link.Text ?? throw new InvalidOperationException();
            offer = RoomPassword.Sign(offer, await Task.Run(() => RoomPassword.KeyOf(password, code), end));
            var ask = await service.Call("ask", new JsonObject { ["code"] = code, ["version"] = _version, ["offer"] = offer }, end);
            for (var until = DateTime.UtcNow.AddSeconds(CodeSeconds); DateTime.UtcNow < until;)
            {
                await Task.Delay(1500, end);
                var result = await service.Call("result", new JsonObject { ["id"] = (string)ask["id"] }, end);
                if (result["answer"] is not { } answer)
                    continue;
                string text = (string)answer;
                Do(end, () =>
                {
                    if (text == RoomPassword.Refusal)
                    {
                        Locked = new LockedRoom(code, address, password.Length > 0);
                        Problem = password.Length > 0 ? "Wrong password" : "This room has a password";
                        route.Fail();
                        return;
                    }
                    Problem = "There is no direct way between the two networks";
                    if (!link.Accept(text))
                        route.Fail();
                });
                return;
            }
            problem = "The room does not answer";
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (RoomServiceException e)
        {
            problem = e.Status switch
            {
                404 => $"There is no room {Pretty(code)} at {RoomAddress.Short(address)}",
                409 => "The room has a different version of XRCade",
                429 => "Too many attempts, try again in ten minutes",
                503 => UsedUp,
                _ => "The service for room codes cannot be reached",
            };
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            problem = "The room cannot be joined";
        }
        Do(end, () =>
        {
            Problem = problem;
            route.Fail();
        });
    }

    /// <summary>Joins with a friend's invitation. Null with a <see cref="Problem"/> when the text is not one.</summary>
    public IRoute JoinInvitation(string text, out string host)
    {
        var invitation = Invitation.Read(text);
        host = invitation?.Name ?? "";
        Problem = invitation == null ? "No code or invitation on the clipboard"
            : invitation.Kind != InvitationKind.Invitation ? "This is a reply, not an invitation"
            : invitation.Version != _version ? $"{host} has a different version of XRCade" : "";
        if (Problem.Length > 0)
        {
            Changed?.Invoke();
            return null;
        }
        var route = Begin(false, _address());
        var link = route.Add(() => WebLink.Answer(invitation.Description, patient: true));
        Then(link.Text, answer =>
        {
            if (answer == null)
            {
                Problem = "This invitation is damaged";
                route.Fail();
                return;
            }
            Problem = "There is no direct way between the two networks";
            Reply = new Invitation(InvitationKind.Reply, _version, invitation.Id, _name(), answer).ToText();
            Changed?.Invoke();
        });
        return route;
    }

    /// <summary>The connection stands, so nothing went wrong.</summary>
    public void Connected()
    {
        Problem = Reply = "";
        Changed?.Invoke();
    }

    private const string UsedUp = "The room service is used up for today. An invitation still works";

    // ---- both -------------------------------------------------------------------

    private RoomService ServiceAt(string address) =>
        _services.TryGetValue(address, out var service) ? service : _services[address] = new RoomService(address);

    private WebRoute Begin(bool host, string address)
    {
        _route?.Close();
        Problem = "";
        Address = address;
        Locked = null;
        _service = ServiceAt(address);
        _end = new CancellationTokenSource();
        WebRoute made = null;
        return _route = made = new WebRoute(host, () => End(made));
    }

    private void End(WebRoute route)
    {
        if (route != _route)
            return;
        _route = null;
        _end.Cancel();
        if (Code.Length > 0)
            _ = Quietly(_service.Call("close", new JsonObject { ["code"] = Code, ["key"] = _key }, CancellationToken.None));
        Code = Reply = "";
        _listing = null;
        _invited.Clear();
        Changed?.Invoke();
    }

    private static async Task Quietly(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception e) when (e is RoomServiceException or OperationCanceledException)
        {
            // The service drops the room or the guest by itself after a minute.
        }
    }

    /// <summary>Runs on the main thread, unless the room has been left by then.</summary>
    private void Do(CancellationToken end, Action what)
    {
        _results.Enqueue(() =>
        {
            if (end.IsCancellationRequested)
                return;
            what();
            Changed?.Invoke();
        });
    }

    private void Then(Task<string> task, Action<string> what)
    {
        var end = _end;
        task.ContinueWith(done => _results.Enqueue(() =>
        {
            if (!end.IsCancellationRequested)
                what(done.Result);
        }), TaskScheduler.Default);
    }

    public void Dispose()
    {
        _route?.Close();
        WebLink.WaitForAll();
        foreach (var service in _services.Values)
            service.Dispose();
    }
}
