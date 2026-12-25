using System;
using System.Collections.Generic;

namespace Xrcade.WashingMachine;

/// <summary>
/// The touch panel's side of its serial protocol. The game sends six byte commands such as "{STAT}";
/// the panel answers the settings and, once started, reports all areas in nine byte packets.
/// Has no Godot types, so tests can run it. One instance per panel; calls must not overlap.
/// </summary>
public sealed class WasherTouchProtocol
{
    private const int CommandLength = 6;
    private const byte CommandStart = (byte)'{', CommandEnd = (byte)'}';
    private readonly byte[] _command = new byte[CommandLength];
    private int _length;

    /// <summary>True after the game asked for touch reports.</summary>
    public bool Scanning { get; set; }

    /// <summary>Takes any slice of the incoming stream and returns the bytes to send back.</summary>
    public byte[] Receive(ReadOnlySpan<byte> data)
    {
        var reply = new List<byte>();
        foreach (byte b in data)
        {
            if (b == CommandStart)
                _length = 0;
            else if (_length == 0)
                continue;
            _command[_length++] = b;
            if (_length < CommandLength)
                continue;
            _length = 0;
            if (b == CommandEnd)
                Execute(reply);
        }
        return reply.ToArray();
    }

    private void Execute(List<byte> reply)
    {
        switch ((char)_command[3])
        {
            case 'E': // {RSET}
            case 'L': // {HALT}
                Scanning = false;
                break;
            case 'A': // {STAT}
                Scanning = true;
                break;
            case 'r': // ratio of one area
            case 'k': // sensitivity of one area
                reply.Add((byte)'(');
                reply.AddRange(_command[1..5]);
                reply.Add((byte)')');
                break;
        }
    }
}
