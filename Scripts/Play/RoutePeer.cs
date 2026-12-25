using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using Godot;

namespace Xrcade.Play;

/// <summary>Lets Godot's multiplayer run over any <see cref="IRoute"/>, for example one over the internet.</summary>
public partial class RoutePeer : MultiplayerPeerExtension
{
    private const uint Greeting = 0x31435258; // "XRC1"
    private const int MostBytes = 400_000; // below WebLink's limit of 512 KiB for one message

    private readonly record struct Incoming(int From, byte Lane, byte[] Data);

    private readonly IRoute _route;
    private readonly Dictionary<uint, int> _peers = new();
    private readonly Dictionary<int, uint> _connections = new();
    private readonly Queue<Incoming> _incoming = new();
    private readonly int _id;
    private ConnectionStatus _status;
    private int _target, _channel;
    private TransferModeEnum _mode = TransferModeEnum.Reliable;
    private bool _refuse;

    public RoutePeer() { }

    public RoutePeer(IRoute route)
    {
        _route = route;
        _id = route.IsHost ? 1 : Random.Shared.Next(2, int.MaxValue);
        _status = route.IsHost ? ConnectionStatus.Connected : ConnectionStatus.Connecting;
    }

    public override void _Poll()
    {
        while (_status != ConnectionStatus.Disconnected && _route.Next(out var what))
        {
            switch (what.Kind)
            {
                case RouteEventKind.Opened when !_route.IsHost:
                    Greet(what.Connection, _id);
                    break;
                case RouteEventKind.Message when _peers.TryGetValue(what.Connection, out int peer):
                    if (what.Data.Length > 1)
                        _incoming.Enqueue(new Incoming(peer, what.Data[0], what.Data[1..]));
                    break;
                case RouteEventKind.Message:
                    TakeGreeting(what.Connection, what.Data);
                    break;
                case RouteEventKind.Closed:
                    Lose(what.Connection);
                    break;
            }
        }
    }

    // The first message in each direction: the guest says its number, the host confirms with its own.
    private void Greet(uint connection, int id)
    {
        Span<byte> hello = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(hello, Greeting);
        BinaryPrimitives.WriteInt32LittleEndian(hello[4..], id);
        _route.Send(connection, hello, true);
    }

    private void TakeGreeting(uint connection, byte[] data)
    {
        int id = data.Length == 8 ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)) : 0;
        bool good = data.Length == 8 && BinaryPrimitives.ReadUInt32LittleEndian(data) == Greeting
            && (_route.IsHost ? id > 1 && !_refuse && !_connections.ContainsKey(id) : id == 1);
        if (!good)
        {
            _route.Drop(connection);
            Lose(connection);
            return;
        }
        _peers[connection] = id;
        _connections[id] = connection;
        if (_route.IsHost)
            Greet(connection, 1);
        else
            _status = ConnectionStatus.Connected;
        EmitSignal(MultiplayerPeer.SignalName.PeerConnected, id);
    }

    private void Lose(uint connection)
    {
        if (_peers.Remove(connection, out int peer))
        {
            _connections.Remove(peer);
            EmitSignal(MultiplayerPeer.SignalName.PeerDisconnected, peer);
        }
        if (!_route.IsHost)
            _status = ConnectionStatus.Disconnected;
    }

    public override Error _PutPacketScript(byte[] buffer)
    {
        if (_status != ConnectionStatus.Connected)
            return Error.Unconfigured;
        if (buffer.Length > MostBytes)
            return Error.InvalidParameter;
        var message = new byte[buffer.Length + 1];
        message[0] = (byte)((int)_mode | _channel << 2);
        buffer.CopyTo(message, 1);
        bool reliable = _mode == TransferModeEnum.Reliable;
        if (_target > 0)
        {
            if (!_connections.TryGetValue(_target, out uint connection))
                return Error.InvalidParameter;
            _route.Send(connection, message, reliable);
            return Error.Ok;
        }
        foreach (var (peer, connection) in _connections)
        {
            if (peer != -_target)
                _route.Send(connection, message, reliable);
        }
        return Error.Ok;
    }

    public override byte[] _GetPacketScript() => _incoming.TryDequeue(out var packet) ? packet.Data : Array.Empty<byte>();
    public override int _GetAvailablePacketCount() => _incoming.Count;
    public override int _GetPacketPeer() => _incoming.TryPeek(out var packet) ? packet.From : 0;
    public override TransferModeEnum _GetPacketMode() => _incoming.TryPeek(out var packet) ? (TransferModeEnum)(packet.Lane & 3) : TransferModeEnum.Reliable;
    public override int _GetPacketChannel() => _incoming.TryPeek(out var packet) ? packet.Lane >> 2 : 0;
    public override int _GetMaxPacketSize() => MostBytes;
    public override void _SetTargetPeer(int peer) => _target = peer;
    public override void _SetTransferChannel(int channel) => _channel = Math.Clamp(channel, 0, 63);
    public override int _GetTransferChannel() => _channel;
    public override void _SetTransferMode(TransferModeEnum mode) => _mode = mode;
    public override TransferModeEnum _GetTransferMode() => _mode;
    public override bool _IsServer() => _id == 1;
    public override bool _IsServerRelaySupported() => true;
    public override int _GetUniqueId() => _id;
    public override ConnectionStatus _GetConnectionStatus() => _status;
    public override void _SetRefuseNewConnections(bool enable) => _refuse = enable;
    public override bool _IsRefusingNewConnections() => _refuse;

    public override void _DisconnectPeer(int peer, bool force)
    {
        if (!_connections.TryGetValue(peer, out uint connection))
            return;
        _route.Drop(connection);
        if (force)
        {
            _peers.Remove(connection);
            _connections.Remove(peer);
        }
        else
        {
            Lose(connection);
        }
    }

    public override void _Close()
    {
        _route?.Close();
        _status = ConnectionStatus.Disconnected;
        _peers.Clear();
        _connections.Clear();
        _incoming.Clear();
    }
}
