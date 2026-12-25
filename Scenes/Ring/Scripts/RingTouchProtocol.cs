using System;
using System.Collections.Generic;
using System.Text;
using Xrcade.Serial;

namespace Xrcade.Cabinets.Ring;

/// <summary>
/// One side (120 cells) of the Ring touch ring, speaking the touch board serial protocol to the game.
/// Pure C# (no Godot types) so it can be tested with a fake channel.
///
/// The game opens two ports, one per half of the ring. Each side answers the game's setup commands
/// (sync/unit board versions, three "read" blocks, two unknown setting requests) and, once the game sends
/// START_AUTO_SCAN, streams 36-byte touch packets:
/// <code>
/// [0]      0x81 header
/// [1..24]  touch bits, 5 cells per byte in bits 0-4 (cell index i: byte 1 + i / 5, bit i % 5)
/// [25..33] unused (0)
/// [34]     loop counter (always 0, which the game accepts)
/// [35]     checksum
/// </code>
/// Every checksum is the XOR of all previous bytes of the message with bit 7 cleared.
/// </summary>
public sealed class RingTouchProtocol
{
    public const int CellsPerSide = 120;
    public const int TouchPacketLength = 36;

    public const byte CmdGetSyncBoardVer = 0xA0;
    public const byte CmdNextRead = 0x72;
    public const byte CmdGetUnitBoardVer = 0xA8;
    public const byte CmdMystery1 = 0xA2;
    public const byte CmdMystery2 = 0x94;
    public const byte CmdStartAutoScan = 0xC9;
    public const byte CmdBeginWrite = 0x77;
    public const byte CmdNextWrite = 0x20;
    public const byte CmdBad = 0x9A;
    public const byte TouchHeader = 0x81;

    private const string SyncBoardVersion = "190523";
    private const string UnitBoardVersion = "190514";
    // Calibration/settings blocks the game reads with NEXT_READ.
    private const string Read1 = "    0    0    1    2    3    4    5   15   15   15   15   15   15   11   11   11";
    private const string Read2 = "   11   11   11  128  103  103  115  138  127  103  105  111  126  113   95  100";
    private const string Read3 = "  101  115   98   86   76   67   68   48  117    0   82  154    0    6   35    4";

    private readonly ISerialChannel _channel;
    private readonly byte _sideLetter;
    private readonly byte[] _touch = new byte[TouchPacketLength];
    private readonly object _touchLock = new();
    private readonly Action<string> _log;
    private volatile bool _scanning;
    private bool _started; // had a command of the game, or carried on with a running one
    private const string ScanningNote = "scanning";

    /// <param name="channel">Port of this side.</param>
    /// <param name="sideLetter">'R' for the right half (game port COM3), 'L' for the left half (COM4).</param>
    /// <param name="log">Optional log sink.</param>
    public RingTouchProtocol(ISerialChannel channel, char sideLetter, Action<string> log = null)
    {
        _channel = channel ?? throw new ArgumentNullException(nameof(channel));
        if (sideLetter != 'R' && sideLetter != 'L')
            throw new ArgumentOutOfRangeException(nameof(sideLetter), "Side must be 'R' or 'L'");
        _sideLetter = (byte)sideLetter;
        _log = log;
    }

    public ISerialChannel Channel => _channel;

    /// <summary>True after the game started auto scan: touch packets are being sent.</summary>
    public bool Scanning => _scanning;

    /// <summary>Sets a cell of this side, index 0..119. Thread-safe.</summary>
    public void SetCell(int index, bool pressed)
    {
        if ((uint)index >= CellsPerSide)
            throw new ArgumentOutOfRangeException(nameof(index));
        int byteIndex = 1 + index / 5;
        byte mask = (byte)(1 << (index % 5));
        lock (_touchLock)
        {
            if (pressed) _touch[byteIndex] |= mask;
            else _touch[byteIndex] &= (byte)~mask;
        }
    }

    /// <summary>The touch packet for the current cell state.</summary>
    public byte[] BuildTouchPacket()
    {
        var packet = new byte[TouchPacketLength];
        lock (_touchLock)
            Buffer.BlockCopy(_touch, 0, packet, 0, TouchPacketLength);
        packet[0] = TouchHeader;
        packet[34] = 0;
        packet[35] = Checksum(packet.AsSpan(0, TouchPacketLength - 1));
        return packet;
    }

    /// <summary>Sends the current touch state if the game has started auto scan. Returns true if sent.</summary>
    public bool SendTouch()
    {
        if (!_channel.IsOpen)
            return false;
        CarryOn();
        if (!_scanning)
            return false;
        var packet = BuildTouchPacket();
        _channel.Write(packet, 0, packet.Length);
        return true;
    }

    /// <summary>
    /// Reads one command from the game, if any, and answers it. Returns true if a byte was consumed.
    /// The first byte is the command and the bytes already waiting behind it are its payload.
    /// </summary>
    public bool Poll()
    {
        if (!_channel.IsOpen || _channel.BytesToRead <= 0)
            return false;
        int cmd = _channel.ReadByte();
        if (cmd < 0)
            return false;

        var data = new List<byte>(16);
        ReadAvailable(data);
        // NEXT_READ needs its third payload byte to know which block to send; wait for it if it is late.
        if (cmd == CmdNextRead)
        {
            for (int tries = 0; data.Count < 3 && tries < 3; tries++)
            {
                int b = _channel.ReadByte();
                if (b < 0) break;
                data.Add((byte)b);
                ReadAvailable(data);
            }
        }
        HandleCommand((byte)cmd, data.ToArray());
        return true;
    }

    // The game asks for touch data once, when it starts. If it did so before XRCade was restarted,
    // nothing more will come: go on sending.
    private void CarryOn()
    {
        if (_started) return;
        _started = true;
        if (_channel.SessionNote != ScanningNote) return;
        _scanning = true;
        Log("game is already scanning");
    }

    private void SetScanning(bool scanning)
    {
        _started = true;
        if (scanning == _scanning) return;
        _scanning = scanning;
        _channel.SessionNote = scanning ? ScanningNote : null;
    }

    private void ReadAvailable(List<byte> data)
    {
        int n = _channel.BytesToRead;
        if (n <= 0) return;
        var buf = new byte[n];
        int read = _channel.Read(buf, 0, n);
        for (int i = 0; i < read; i++) data.Add(buf[i]);
    }

    /// <summary>Answers one command. Returns the bytes written to the game, or null if none.</summary>
    public byte[] HandleCommand(byte cmd, ReadOnlySpan<byte> data)
    {
        byte[] response = null;
        switch (cmd)
        {
            case CmdGetSyncBoardVer:
                SetScanning(false);
                response = Message(cmd, Ascii(SyncBoardVersion));
                Log("get sync board version");
                break;
            case CmdNextRead:
                SetScanning(false);
                byte block = data.Length > 2 ? data[2] : (byte)0;
                string text = block switch { 0x30 => Read1, 0x31 => Read2, 0x33 => Read3, _ => null };
                if (text != null)
                {
                    var bytes = Ascii(text);
                    response = new byte[bytes.Length + 1];
                    bytes.CopyTo(response, 0);
                    response[^1] = Checksum(bytes);
                }
                Log($"next read 0x{block:X2}");
                break;
            case CmdGetUnitBoardVer:
                SetScanning(false);
                var payload = new List<byte>(Ascii(SyncBoardVersion)) { _sideLetter };
                for (int i = 0; i < 6; i++) payload.AddRange(Ascii(UnitBoardVersion));
                response = Message(cmd, payload.ToArray());
                Log("get unit board version");
                break;
            case CmdMystery1:
                SetScanning(false);
                response = Message(cmd, new byte[] { 0x3F });
                break;
            case CmdMystery2:
                SetScanning(false);
                response = Message(cmd, new byte[] { 0x00 });
                break;
            case CmdStartAutoScan:
                response = Message(cmd, new byte[] { 0x00 });
                SetScanning(true);
                Log("start auto scan");
                break;
            case CmdBeginWrite:
            case CmdNextWrite:
                break;
            case CmdBad:
                SetScanning(false);
                Log("game reported a bad packet");
                break;
        }
        if (response != null && _channel.IsOpen)
            _channel.Write(response, 0, response.Length);
        return response;
    }

    /// <summary>XOR of all bytes with bit 7 cleared.</summary>
    public static byte Checksum(ReadOnlySpan<byte> data)
    {
        byte x = 0;
        foreach (var b in data) x ^= b;
        return (byte)(x & 0x7F);
    }

    private static byte[] Message(byte cmd, byte[] payload)
    {
        var msg = new byte[payload.Length + 2];
        msg[0] = cmd;
        payload.CopyTo(msg, 1);
        msg[^1] = Checksum(msg.AsSpan(0, msg.Length - 1));
        return msg;
    }

    private static byte[] Ascii(string s) => Encoding.ASCII.GetBytes(s);

    private void Log(string message) => _log?.Invoke($"{_channel.Name} ({(char)_sideLetter}): {message}");
}
