using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using DataChannelDotnet;
using DataChannelDotnet.Bindings;
using DataChannelDotnet.Data;
using DataChannelDotnet.Impl;

namespace Xrcade.Play;

/// <summary>
/// One direct connection to another PC. One side makes an offer, the other an answer to it, each a text with the
/// addresses under which the PC may be reached. Encrypted; the texts hold the fingerprint of the key.
/// </summary>
public sealed class WebLink : IDisposable
{
    /// <summary>Servers that only tell a PC its address on the internet.</summary>
    public static string[] AddressServers = { "stun:stun.cloudflare.com:3478", "stun:stun.l.google.com:19302" };

    private const int MostBytes = 512 * 1024;
    // A picture in one go overruns the small buffers on the way. A lost packet costs seconds of speed.
    private const int PieceBytes = 4096, MostAtOnce = 2 * PieceBytes;
    private const double BytesPerSecond = 100e6 / 8;
    private const byte LastPiece = 0, MorePieces = 1;
    // Small messages that may get lost travel as packets of a media track. A data channel slows down for
    // seconds after every loss, for them too.
    private const int MostPacketBytes = 1150, PacketHeader = 12, PacketType = 96;
    private const double GatherSeconds = 5, KnockSeconds = 20;
    // A router forgets a waiting connection after about 30 s, and so does the library.
    private const int MostKnocks = 60;

    private readonly RtcPeerConnection _peer;
    private readonly string _remote;
    private readonly bool _offers, _patient;
    private readonly ushort _port;
    private readonly CancellationTokenSource _end = new();
    private readonly object _lock = new();
    private readonly BlockingCollection<byte[]> _waiting = new();
    private readonly MemoryStream _pieces = new();
    private IRtcDataChannel _reliable, _quick;
    private IRtcTrack _packets;
    private byte[] _packet = new byte[PacketHeader + MostPacketBytes];
    private ushort _packetNumber;
    private Action<RouteEvent> _tell;
    private bool _open, _over;

    private static readonly ConcurrentDictionary<Task, bool> Closing = new();

    static WebLink()
    {
        // With the library's own 1 MB, a way of 80 ms there and back carries less than 50 Mbit/s.
        const int buffer = 4 << 20;
        RtcTools.SetSctpSettings(new rtcSctpSettings { recvBufferSize = buffer, sendBufferSize = buffer });
    }

    private WebLink(string remote, bool patient)
    {
        _remote = remote;
        _offers = remote == null;
        _patient = patient;
        _port = patient && !_offers ? FreePort() : (ushort)0;
        _peer = Make(AddressServers);
    }

    /// <summary>
    /// The side that begins. <paramref name="patient"/>: the answer comes by hand and may take minutes.
    /// </summary>
    public static WebLink Offer(bool patient = false) => new(null, patient);

    public static WebLink Answer(string offer, bool patient = false) => new(offer, patient);

    /// <summary>The own text once it is complete, null when the connection could not be prepared.</summary>
    public Task<string> Text { get; private set; }

    private RtcPeerConnection Make(string[] servers) => new(new RtcPeerConfiguration
    {
        IceServers = servers, MaxMessageSize = MostBytes, EnableIceUdpMux = _port != 0, PortRangeBegin = _port, PortRangeEnd = _port,
    });

    private static ushort FreePort()
    {
        using var probe = new UdpClient(0, AddressFamily.InterNetwork);
        return (ushort)((IPEndPoint)probe.Client.LocalEndPoint).Port;
    }

    internal void Start(Action<RouteEvent> tell)
    {
        _tell = tell;
        _peer.OnConnectionStateChange += (_, state) =>
        {
            if (state is rtcState.RTC_DISCONNECTED or rtcState.RTC_FAILED or rtcState.RTC_CLOSED)
                End();
        };
        if (_offers)
        {
            Take(_peer.CreateTrack(new RtcCreateTrackArgs
            {
                Codec = rtcCodec.RTC_CODEC_H264, Direction = rtcDirection.RTC_DIRECTION_SENDRECV, PayloadType = PacketType,
                Ssrc = 1, Mid = "packets", Name = "xrcade", Msid = "xrcade", TrackId = "packets",
            }));
            Take(_peer.CreateDataChannel(new RtcCreateDataChannelArgs { Label = "reliable", Protocol = RtcDataChannelProtocol.Binary }));
            Take(_peer.CreateDataChannel(new RtcCreateDataChannelArgs
            {
                Label = "quick", Protocol = RtcDataChannelProtocol.Binary, Unordered = true, Unreliable = true, MaxRetransmits = 0,
            }));
        }
        else
        {
            _peer.OnTrack += (_, track) => Take(track);
            _peer.OnDataChannel += (_, channel) => Take(channel);
        }
        Text = Prepare();
    }

    private async Task<string> Prepare()
    {
        try
        {
            if (!_offers)
                _peer.SetRemoteDescription(new RtcDescription { Sdp = _remote, Type = RtcDescriptionType.Offer });
            var clock = Stopwatch.StartNew();
            while (_peer.GatheringState != rtcGatheringState.RTC_GATHERING_COMPLETE && clock.Elapsed.TotalSeconds < GatherSeconds)
                await Task.Delay(20, _end.Token);
            string text = _peer.LocalDescription;
            if (_patient && !_offers)
                _ = Track(Knock());
            // The side that waits must not start the encryption: it would give up after 30 s.
            return _patient && _offers ? text.Replace("a=setup:actpass", "a=setup:active") : text;
        }
        catch (Exception)
        {
            End();
            return null;
        }
    }

    /// <summary>The other side's answer to an offer. False when it is not one.</summary>
    public bool Accept(string answer)
    {
        try
        {
            _peer.SetRemoteDescription(new RtcDescription { Sdp = answer, Type = RtcDescriptionType.Answer });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// While the answer is carried over by hand: keeps the own router open for the other side, with a second
    /// connection on the same port, and keeps the library from giving up, with addresses nobody has.
    /// </summary>
    private async Task Knock()
    {
        RtcPeerConnection second = null;
        try
        {
            for (int i = 0; i < MostKnocks && !_open; i++)
            {
                if (_peer.IceState == rtcIceState.RTC_ICE_CHECKING)
                {
                    lock (_lock)
                    {
                        if (_over)
                            return;
                        // 192.0.2.0/24 is reserved for documentation.
                        _peer.AddRemoteCandidate(new RtcCandidate { Content = $"candidate:{100 + i} 1 UDP 1000 192.0.2.{1 + i} 9 typ host", Mid = "0" });
                    }
                    await Close(second);
                    second = Make(Array.Empty<string>());
                    second.SetRemoteDescription(new RtcDescription { Sdp = _remote, Type = RtcDescriptionType.Offer });
                }
                else
                {
                    await Close(second);
                    second = null;
                }
                await Task.Delay(TimeSpan.FromSeconds(KnockSeconds), _end.Token);
            }
        }
        catch (Exception)
        {
            // Without it the connection may still work, on routers that remember longer.
        }
        finally
        {
            await Close(second);
        }
    }

    private void Take(IRtcTrack track)
    {
        track.OnOpen += _ => Look();
        track.OnBinaryReceivedSafe += (_, packet) =>
        {
            // Control packets of the media protocol come here too.
            if (packet.Data.Length > PacketHeader && (packet.Data[1] & 0x7f) == PacketType)
                _tell(new RouteEvent(RouteEventKind.Message, 0, packet.Data[PacketHeader..].ToArray()));
        };
        lock (_lock)
            _packets = track;
        Look();
    }

    private void Take(IRtcDataChannel channel)
    {
        channel.OnOpen += _ => Look();
        channel.OnClose += _ => End();
        channel.OnBinaryReceivedSafe += (_, message) =>
        {
            Look();
            if (channel.Label == "reliable")
                Join(message.Data);
            else
                _tell(new RouteEvent(RouteEventKind.Message, 0, message.Data.ToArray()));
        };
        lock (_lock)
        {
            if (channel.Label == "reliable")
                _reliable = channel;
            else
                _quick = channel;
        }
        Look();
    }

    private void Look()
    {
        lock (_lock)
        {
            if (_open || _over || _reliable?.IsOpen != true || _quick?.IsOpen != true || _packets?.IsOpen != true)
                return;
            _open = true;
            _tell(new RouteEvent(RouteEventKind.Opened, 0));
        }
        new Thread(SendPieces) { IsBackground = true, Name = "Internet room" }.Start();
    }

    private void Join(ReadOnlySpan<byte> piece)
    {
        if (piece.Length == 0 || _pieces.Length + piece.Length > MostBytes)
        {
            End();
            return;
        }
        _pieces.Write(piece[1..]);
        if (piece[0] != LastPiece)
            return;
        _tell(new RouteEvent(RouteEventKind.Message, 0, _pieces.ToArray()));
        _pieces.SetLength(0);
    }

    /// <summary>Sends the reliable messages at an even pace, on a thread of its own.</summary>
    private void SendPieces()
    {
        var clock = Stopwatch.StartNew();
        double last = 0, allowed = MostAtOnce;
        var piece = new byte[PieceBytes + 1];
        try
        {
            foreach (byte[] message in _waiting.GetConsumingEnumerable(_end.Token))
            {
                for (int at = 0; at < message.Length; at += PieceBytes)
                {
                    int length = Math.Min(PieceBytes, message.Length - at);
                    while (true)
                    {
                        double now = clock.Elapsed.TotalSeconds;
                        allowed = Math.Min(MostAtOnce, allowed + (now - last) * BytesPerSecond);
                        last = now;
                        if (allowed >= length)
                            break;
                        Thread.Sleep(1);
                    }
                    allowed -= length;
                    piece[0] = at + length < message.Length ? MorePieces : LastPiece;
                    message.AsSpan(at, length).CopyTo(piece.AsSpan(1));
                    _reliable.Send(piece.AsSpan(0, length + 1));
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            // Without one of the pieces the two sides no longer agree.
            End();
        }
    }

    private void End()
    {
        lock (_lock)
        {
            if (_over)
                return;
            _over = true;
        }
        _tell(new RouteEvent(RouteEventKind.Closed, 0));
    }

    public void Send(ReadOnlySpan<byte> message, bool reliable)
    {
        if (!_open || _over)
            return;
        if (reliable)
        {
            _waiting.Add(message.ToArray());
            return;
        }
        try
        {
            if (message.Length > MostPacketBytes)
            {
                _quick.Send(message);
                return;
            }
            _packet[0] = 0x80;
            _packet[1] = PacketType;
            BinaryPrimitives.WriteUInt16BigEndian(_packet.AsSpan(2), ++_packetNumber);
            BinaryPrimitives.WriteUInt32BigEndian(_packet.AsSpan(4), (uint)Environment.TickCount);
            BinaryPrimitives.WriteUInt32BigEndian(_packet.AsSpan(8), 1);
            message.CopyTo(_packet.AsSpan(PacketHeader));
            _packets.Write(_packet.AsSpan(0, PacketHeader + message.Length));
        }
        catch (Exception)
        {
            // A lost one is normal here.
        }
    }

    public void Dispose()
    {
        lock (_lock)
            _over = true;
        _end.Cancel();
        Close(_peer);
    }

    /// <summary>The library waits for its callbacks here, up to 3 s, so not on the calling thread.</summary>
    private static Task Close(RtcPeerConnection peer) => peer == null ? Task.CompletedTask : Track(Task.Run(peer.Dispose));

    private static Task Track(Task task)
    {
        Closing[task] = true;
        task.ContinueWith(done => Closing.TryRemove(done, out _), TaskScheduler.Default);
        return task;
    }

    /// <summary>Before the program ends. The library crashes when that happens while a connection or one of its own threads is not done.</summary>
    public static void WaitForAll()
    {
        Task.WaitAll(Closing.Keys.ToArray(), 5000);
        RtcTools.Cleanup();
    }
}
