using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace Xrcade.Play;

/// <summary>
/// Connections that go directly from PC to PC over the internet (WebRTC data channels). How the two sides get
/// each other's descriptions is up to <see cref="InternetRooms"/>.
/// </summary>
public sealed class WebRoute : IRoute
{
    private readonly ConcurrentQueue<RouteEvent> _events = new();
    private readonly Dictionary<uint, WebLink> _links = new();
    private readonly Action _closing;
    private uint _last;
    private bool _closed;

    public bool IsHost { get; }

    /// <summary><paramref name="closing"/> is called once, when the room is left.</summary>
    public WebRoute(bool host, Action closing = null)
    {
        IsHost = host;
        _closing = closing;
    }

    public int Count => _links.Count;

    /// <summary>A connection that is not there yet. It becomes an event of the route when it opens.</summary>
    public WebLink Add(Func<WebLink> make)
    {
        uint id = ++_last;
        var link = make();
        _links[id] = link;
        link.Start(what => _events.Enqueue(new RouteEvent(what.Kind, id, what.Data)));
        return link;
    }

    /// <summary>Gives up one that has not opened.</summary>
    public void Remove(WebLink link)
    {
        foreach (var (id, _) in _links.Where(l => l.Value == link).ToArray())
            Drop(id);
    }

    /// <summary>There will be no connection. For the one who joins.</summary>
    public void Fail() => _events.Enqueue(new RouteEvent(RouteEventKind.Closed, 0));

    public bool Next(out RouteEvent what)
    {
        while (!_closed && _events.TryDequeue(out what))
        {
            // Nothing more from a connection that was dropped here.
            if (what.Connection != 0 && !_links.ContainsKey(what.Connection))
                continue;
            if (what.Kind == RouteEventKind.Closed)
                Drop(what.Connection);
            return true;
        }
        what = default;
        return false;
    }

    public void Send(uint connection, ReadOnlySpan<byte> message, bool reliable)
    {
        if (_links.TryGetValue(connection, out var link))
            link.Send(message, reliable);
    }

    public void Drop(uint connection)
    {
        if (_links.Remove(connection, out var link))
            link.Dispose();
    }

    public void Close()
    {
        if (_closed)
            return;
        _closed = true;
        foreach (var link in _links.Values)
            link.Dispose();
        _links.Clear();
        _closing?.Invoke();
    }
}
