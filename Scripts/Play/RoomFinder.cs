using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace Xrcade.Play;

/// <summary>A room another XRCade announces on the local network.</summary>
public sealed record FoundRoom(Guid Id, IPAddress Address, int Port, int Protocol, string Host);

/// <summary>
/// Announces a room on the local network and hears of others, with small UDP broadcasts. Works on its
/// own thread; every member can be used from any thread.
/// </summary>
public sealed class RoomFinder : IDisposable
{
    public const int Port = 47630;
    private const uint Magic = 0x4D525258; // "XRRM"
    private const int ForgetMs = 3500, AnnounceMs = 1000, NetworksMs = 10000;

    private readonly object _lock = new();
    private readonly Dictionary<Guid, (FoundRoom Room, long HeardAt)> _rooms = new();
    private readonly Thread _thread;
    private volatile bool _running = true;
    private volatile byte[] _announcement;
    private Guid _own;

    /// <summary>Why nothing can be found, or "".</summary>
    public string Problem { get; private set; } = "";

    public RoomFinder()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "XRCade room finder" };
        _thread.Start();
    }

    /// <summary>Rooms heard in the last seconds, without the own one, in the same order on every PC.</summary>
    public IReadOnlyList<FoundRoom> Rooms
    {
        get
        {
            lock (_lock)
                return _rooms.Values.Where(r => Environment.TickCount64 - r.HeardAt < ForgetMs && r.Room.Id != _own)
                    .Select(r => r.Room).OrderBy(r => r.Id).ToList();
        }
    }

    public void Announce(FoundRoom room)
    {
        lock (_lock)
            _own = room.Id;
        _announcement = Write(room);
    }

    public void StopAnnouncing() => _announcement = null;

    public static byte[] Write(FoundRoom room)
    {
        using var stream = new MemoryStream();
        using var to = new BinaryWriter(stream);
        to.Write(Magic);
        to.Write((byte)room.Protocol);
        to.Write(room.Id.ToByteArray());
        to.Write((ushort)room.Port);
        to.Write(room.Host.Length > 40 ? room.Host[..40] : room.Host);
        return stream.ToArray();
    }

    public static FoundRoom Read(byte[] data, IPAddress sender)
    {
        try
        {
            using var from = new BinaryReader(new MemoryStream(data));
            if (from.ReadUInt32() != Magic)
                return null;
            int protocol = from.ReadByte();
            var id = new Guid(from.ReadBytes(16));
            int port = from.ReadUInt16();
            string host = from.ReadString();
            return new FoundRoom(id, sender, port, protocol, host.Length > 40 ? host[..40] : host);
        }
        catch (Exception e) when (e is IOException or ArgumentException or FormatException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _running = false;
        _thread.Join(500);
    }

    private void Run()
    {
        List<IPEndPoint> networks = new();
        long nextAnnounce = 0, nextNetworks = 0;
        while (_running)
        {
            try
            {
                using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                // Two XRCades on one PC both hear the broadcasts.
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                socket.EnableBroadcast = true;
                socket.ReceiveTimeout = 100;
                socket.Bind(new IPEndPoint(IPAddress.Any, Port));
                Problem = "";
                var buffer = new byte[256];
                while (_running)
                {
                    long now = Environment.TickCount64;
                    if (now >= nextNetworks)
                    {
                        nextNetworks = now + NetworksMs;
                        networks = Networks();
                    }
                    if (_announcement is { } announcement && now >= nextAnnounce)
                    {
                        nextAnnounce = now + AnnounceMs;
                        foreach (var network in networks)
                        {
                            try { socket.SendTo(announcement, network); }
                            catch (SocketException) { } // that network just went away
                        }
                    }
                    Hear(socket, buffer);
                }
            }
            catch (Exception e) when (e is SocketException or NetworkInformationException)
            {
                Problem = e.Message;
                Thread.Sleep(1000);
            }
        }
    }

    private void Hear(Socket socket, byte[] buffer)
    {
        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        int length;
        try { length = socket.ReceiveFrom(buffer, ref from); }
        catch (SocketException e) when (e.SocketErrorCode is SocketError.TimedOut or SocketError.ConnectionReset or SocketError.MessageSize) { return; }
        if (Read(buffer[..length], ((IPEndPoint)from).Address) is not { } room)
            return;
        lock (_lock)
        {
            // A PC with several networks is heard more than once: keep the first way while it works.
            if (!_rooms.TryGetValue(room.Id, out var known) || known.Room.Address.Equals(room.Address)
                || Environment.TickCount64 - known.HeardAt > ForgetMs)
                _rooms[room.Id] = (room, Environment.TickCount64);
        }
    }

    private static List<IPEndPoint> Networks()
    {
        var found = new List<IPEndPoint>();
        foreach (var network in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (network.OperationalStatus != OperationalStatus.Up || network.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;
            foreach (var address in network.GetIPProperties().UnicastAddresses)
            {
                if (address.Address.AddressFamily != AddressFamily.InterNetwork || address.PrefixLength is < 8 or > 30)
                    continue;
                byte[] ip = address.Address.GetAddressBytes(), mask = address.IPv4Mask.GetAddressBytes();
                for (int i = 0; i < 4; i++)
                    ip[i] |= (byte)~mask[i];
                found.Add(new IPEndPoint(new IPAddress(ip), Port));
            }
        }
        return found;
    }
}
