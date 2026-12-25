using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;

namespace Xrcade.InStore;

/// <summary>
/// Stands in for the machines of the other players on this PC. For each of them it listens at the ports
/// that machine's game has open, passes on what arrives, and delivers here what comes back. It knows
/// nothing about any game's messages. Everything is used on one thread; <see cref="Update"/> never waits.
/// </summary>
public sealed class GameRelay : IDisposable
{
    private enum Kind : byte { Ports = 1, Datagram, Open, Data, End, Broken }

    /// <summary>Sends a message to a player, 0 for all. Unreliable ones may get lost, as in a network.</summary>
    public delegate void Sender(int player, bool reliable, Action<BinaryWriter> write);

    private const ushort Everyone = 0xFFFE;
    private const int MostBytes = 16 * 1024, MostWaiting = 4 * 1024 * 1024;
    private const int IgnoreUnreachable = unchecked((int)0x9800000C); // SIO_UDP_CONNRESET

    private sealed class Machine
    {
        public int Player;
        public ushort Number;
        public IPAddress Here;
        public readonly HashSet<GamePort> Ports = new();
        /// <summary>By port: what this machine sends from, and where the game here reaches it.</summary>
        public readonly Dictionary<ushort, Socket> Datagrams = new();
        public readonly Dictionary<ushort, Socket> Listeners = new();
    }

    private sealed class Line
    {
        public Machine Machine;
        public bool Mine;
        public uint Number;
        public Socket Socket;
        public bool Connecting, EndSent, EndCame, Closed;
        public readonly Queue<byte[]> Waiting = new();
        public int WaitingBytes, FirstAt;
    }

    private readonly Sender _send;
    private readonly Action<string> _log;
    private readonly ushort _own;
    private readonly HashSet<GamePort> _ports = new();
    /// <summary>Where the game sent from, also without a port of its own: answers go there.</summary>
    private readonly HashSet<ushort> _askedFrom = new();
    private readonly Dictionary<int, Machine> _machines = new();
    private readonly Dictionary<ushort, Socket> _broadcasts = new();
    private readonly Dictionary<(int Player, bool Mine, uint Number), Line> _lines = new();
    private readonly byte[] _buffer = new byte[64 * 1024];
    private uint _nextLine;

    /// <param name="own">Machine number of the game on this PC.</param>
    public GameRelay(ushort own, Sender send, Action<string> log) { (_own, _send, _log) = (own, send, log); }

    /// <summary>Players whose game is linked with the one here.</summary>
    public IEnumerable<int> Players => _machines.Values.Where(m => m.Ports.Count > 0).Select(m => m.Player);
    /// <summary>Another machine has the same number: one of the two needs a new one.</summary>
    public bool SameNumber { get; private set; }

    private IPAddress Loopback(ushort machine) => new(new byte[] { 127, (byte)(128 + (_own & 127)), (byte)(machine >> 8), (byte)machine });
    private IPAddress Game => new(new byte[] { 127, 77, (byte)(_own >> 8), (byte)_own });

    // ---- who is there ---------------------------------------------------------

    /// <summary>The game here opened or closed ports.</summary>
    public void SetPorts(IEnumerable<GamePort> ports)
    {
        _ports.Clear();
        _ports.UnionWith(ports);
        SendPorts(0);
        ListenForBroadcasts();
    }

    /// <summary>Tells a player about the game here, for example one who just came.</summary>
    public void Introduce(int player) => SendPorts(player);

    private void SendPorts(int player) => _send(player, true, w =>
    {
        w.Write((byte)Kind.Ports);
        w.Write(_own);
        w.Write((byte)_ports.Count);
        foreach (var port in _ports)
        {
            w.Write(port.Tcp);
            w.Write(port.Number);
        }
    });

    private void TakePorts(int player, BinaryReader from)
    {
        ushort number = from.ReadUInt16();
        SameNumber = number == _own;
        if (SameNumber || number is 0 or >= Everyone)
        {
            Remove(player);
            return;
        }
        if (_machines.TryGetValue(player, out var machine) && machine.Number != number)
        {
            Remove(player);
            machine = null;
        }
        bool isNew = machine == null;
        machine ??= _machines[player] = new Machine { Player = player, Number = number, Here = Loopback(number) };
        machine.Ports.Clear();
        for (int i = from.ReadByte(); i > 0; i--)
        {
            bool tcp = from.ReadBoolean();
            machine.Ports.Add(new GamePort(tcp, from.ReadUInt16()));
        }
        foreach (var port in machine.Ports)
        {
            if (port.Tcp && !machine.Listeners.ContainsKey(port.Number) && Bind(SocketType.Stream, machine.Here, port.Number) is { } listener)
            {
                listener.Listen(16);
                machine.Listeners[port.Number] = listener;
            }
            else if (!port.Tcp)
            {
                DatagramsOf(machine, port.Number);
            }
        }
        foreach (ushort closed in machine.Listeners.Keys.Where(p => !machine.Ports.Contains(new GamePort(true, p))).ToArray())
        {
            machine.Listeners.Remove(closed, out var listener);
            listener.Dispose();
        }
        ListenForBroadcasts();
        if (isNew)
            SendPorts(player);
    }

    private void ListenForBroadcasts()
    {
        foreach (var port in _ports.Concat(_machines.Values.SelectMany(m => m.Ports)))
        {
            if (!port.Tcp && !_broadcasts.ContainsKey(port.Number) && Bind(SocketType.Dgram, Loopback(Everyone), port.Number) is { } socket)
                _broadcasts[port.Number] = socket;
        }
    }

    public void Remove(int player)
    {
        if (!_machines.Remove(player, out var machine))
            return;
        foreach (var line in _lines.Values.Where(l => l.Machine == machine).ToArray())
            Close(line);
        foreach (var socket in machine.Datagrams.Values.Concat(machine.Listeners.Values))
            socket?.Dispose();
    }

    private Socket Bind(SocketType type, IPAddress address, ushort port)
    {
        var socket = new Socket(AddressFamily.InterNetwork, type, type == SocketType.Stream ? ProtocolType.Tcp : ProtocolType.Udp) { Blocking = false };
        try
        {
            if (type == SocketType.Dgram)
                socket.IOControl(IgnoreUnreachable, new byte[4], null);
            socket.Bind(new IPEndPoint(address, port));
            return socket;
        }
        catch (SocketException e)
        {
            _log($"port {port} at {address} cannot be opened: {e.SocketErrorCode}");
            socket.Dispose();
            return null;
        }
    }

    private Socket DatagramsOf(Machine machine, ushort port)
    {
        if (!machine.Datagrams.TryGetValue(port, out var socket))
            machine.Datagrams[port] = socket = Bind(SocketType.Dgram, machine.Here, port);
        return socket;
    }

    // ---- passing on -------------------------------------------------------------

    public void Update()
    {
        foreach (var (port, socket) in _broadcasts)
            PassOn(socket, 0, port);
        foreach (var machine in _machines.Values)
        {
            foreach (var (port, socket) in machine.Datagrams)
                PassOn(socket, machine.Player, port);
            foreach (var (port, listener) in machine.Listeners)
            {
                while (listener.Poll(0, SelectMode.SelectRead))
                    Accept(machine, port, listener);
            }
        }
        foreach (var line in _lines.Values.ToArray())
            Work(line);
    }

    private void PassOn(Socket socket, int player, ushort port)
    {
        while (socket?.Available > 0)
        {
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            int bytes;
            try
            {
                bytes = socket.ReceiveFrom(_buffer, ref from);
            }
            catch (SocketException)
            {
                return;
            }
            ushort source = (ushort)((IPEndPoint)from).Port;
            _askedFrom.Add(source);
            _send(player, false, w =>
            {
                w.Write((byte)Kind.Datagram);
                w.Write(source);
                w.Write(port);
                w.Write((ushort)bytes);
                w.Write(_buffer, 0, bytes);
            });
        }
    }

    private void Accept(Machine machine, ushort port, Socket listener)
    {
        Socket socket;
        try
        {
            socket = listener.Accept();
        }
        catch (SocketException)
        {
            return;
        }
        var line = Add(machine, true, ++_nextLine, socket);
        SendLine(line, Kind.Open, w => w.Write(port));
    }

    private Line Add(Machine machine, bool mine, uint number, Socket socket)
    {
        socket.Blocking = false;
        socket.NoDelay = true;
        return _lines[(machine.Player, mine, number)] = new Line { Machine = machine, Mine = mine, Number = number, Socket = socket };
    }

    // The other side counts its own lines, so the message says whose number it is.
    private void SendLine(Line line, Kind kind, Action<BinaryWriter> more = null) => _send(line.Machine.Player, true, w =>
    {
        w.Write((byte)kind);
        w.Write(line.Mine);
        w.Write(line.Number);
        more?.Invoke(w);
    });

    private void Work(Line line)
    {
        try
        {
            if (line.Connecting)
            {
                if (line.Socket.Poll(0, SelectMode.SelectError))
                    throw new SocketException((int)SocketError.ConnectionRefused);
                if (!line.Socket.Poll(0, SelectMode.SelectWrite))
                    return;
                line.Connecting = false;
            }
            Write(line);
            while (!line.EndSent && line.Socket.Poll(0, SelectMode.SelectRead))
            {
                int bytes = line.Socket.Receive(_buffer, MostBytes, SocketFlags.None);
                if (bytes == 0)
                {
                    line.EndSent = true;
                    SendLine(line, Kind.End);
                    break;
                }
                SendLine(line, Kind.Data, w =>
                {
                    w.Write((ushort)bytes);
                    w.Write(_buffer, 0, bytes);
                });
            }
            if (line.EndSent && line.EndCame && line.Waiting.Count == 0)
                Close(line);
        }
        catch (SocketException)
        {
            SendLine(line, Kind.Broken);
            Break(line);
        }
    }

    private static void Write(Line line)
    {
        while (line.Waiting.TryPeek(out var piece))
        {
            int sent = line.Socket.Send(piece, line.FirstAt, piece.Length - line.FirstAt, SocketFlags.None, out var error);
            if (error == SocketError.WouldBlock)
                return;
            if (error != SocketError.Success)
                throw new SocketException((int)error);
            line.FirstAt += sent;
            if (line.FirstAt < piece.Length)
                return;
            line.WaitingBytes -= piece.Length;
            line.FirstAt = 0;
            line.Waiting.Dequeue();
        }
        if (line.EndCame && !line.Closed)
        {
            line.Closed = true;
            line.Socket.Shutdown(SocketShutdown.Send);
        }
    }

    private void Close(Line line)
    {
        _lines.Remove((line.Machine.Player, line.Mine, line.Number));
        line.Socket.Dispose();
    }

    // The game notices a lost connection as it would in a network.
    private void Break(Line line)
    {
        line.Socket.LingerState = new LingerOption(true, 0);
        Close(line);
    }

    // ---- delivering ----------------------------------------------------------------

    public void Take(int player, BinaryReader from)
    {
        var kind = (Kind)from.ReadByte();
        if (kind == Kind.Ports)
        {
            TakePorts(player, from);
            return;
        }
        if (!_machines.TryGetValue(player, out var machine))
            return;
        if (kind == Kind.Datagram)
        {
            ushort source = from.ReadUInt16(), port = from.ReadUInt16();
            byte[] data = from.ReadBytes(from.ReadUInt16());
            if (_ports.Count > 0 || _askedFrom.Contains(port))
                Deliver(DatagramsOf(machine, source), data, port);
            return;
        }
        bool mine = !from.ReadBoolean();
        uint number = from.ReadUInt32();
        if (kind == Kind.Open)
        {
            Connect(machine, number, from.ReadUInt16());
            return;
        }
        if (!_lines.TryGetValue((player, mine, number), out var line))
            return;
        switch (kind)
        {
            case Kind.Data:
                byte[] piece = from.ReadBytes(from.ReadUInt16());
                line.Waiting.Enqueue(piece);
                if ((line.WaitingBytes += piece.Length) > MostWaiting)
                {
                    SendLine(line, Kind.Broken);
                    Break(line);
                }
                break;
            case Kind.End:
                line.EndCame = true;
                break;
            case Kind.Broken:
                Break(line);
                break;
        }
    }

    private void Deliver(Socket socket, byte[] data, ushort port)
    {
        try
        {
            socket?.SendTo(data, new IPEndPoint(Game, port));
        }
        catch (SocketException) { } // as lost in a network
    }

    private void Connect(Machine machine, uint number, ushort port)
    {
        // Only what the game itself has opened to its network.
        var socket = _ports.Contains(new GamePort(true, port)) ? Bind(SocketType.Stream, machine.Here, 0) : null;
        if (socket == null)
        {
            _send(machine.Player, true, w =>
            {
                w.Write((byte)Kind.Broken);
                w.Write(false);
                w.Write(number);
            });
            return;
        }
        var line = Add(machine, false, number, socket);
        line.Connecting = true;
        try
        {
            socket.Connect(new IPEndPoint(Game, port));
        }
        catch (SocketException e) when (e.SocketErrorCode == SocketError.WouldBlock) { }
        catch (SocketException)
        {
            SendLine(line, Kind.Broken);
            Break(line);
        }
    }

    public void Dispose()
    {
        foreach (int player in _machines.Keys.ToArray())
            Remove(player);
        foreach (var socket in _broadcasts.Values)
            socket.Dispose();
        _broadcasts.Clear();
    }
}
