using System;

namespace Xrcade.Play;

public enum RouteEventKind { Opened, Closed, Message }

/// <summary>Something that happened on a route. A connection is numbered by the route.</summary>
public readonly record struct RouteEvent(RouteEventKind Kind, uint Connection, byte[] Data = null);

/// <summary>
/// Carries whole messages between the opener of a room and the others, in both directions. The one who
/// joins has a single connection. Every member is used on the main thread.
/// </summary>
public interface IRoute
{
    bool IsHost { get; }
    /// <summary>The next event, false when there is none now.</summary>
    bool Next(out RouteEvent what);
    void Send(uint connection, ReadOnlySpan<byte> message, bool reliable);
    void Drop(uint connection);
    void Close();
}
