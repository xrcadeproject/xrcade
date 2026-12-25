using System;
using System.Collections.Generic;
using System.Text;

namespace Xrcade.WashingMachine;

/// <summary>
/// The LED board's answers to the game. At startup the game asks which board it is, tests its settings
/// memory and waits for a confirmation of every command; without them it reports the board as faulty.
/// Has no Godot types, so tests can run it. One instance per board; calls must not overlap.
/// </summary>
public sealed class WasherLightBoard
{
    private const byte Ok = 1, ChecksumError = 2, CommandUnknown = 3, ParameterError = 4;
    private const byte FirmwareRevision = 0x90;
    private const ushort FirmwareChecksum = 0xADF7;
    private const byte Reset = 0x10, SetTimeout = 0x11, WriteMemory = 0x7B, ReadMemory = 0x7C, AnswersOn = 0x7D, AnswersOff = 0x7E,
        BoardInfo = 0xF0, BoardStatus = 0xF1, FirmwareSum = 0xF2, ProtocolVersion = 0xF3;
    /// <summary>Commands that only need a confirmation: colours, currents, cabinet levels and updates.</summary>
    private static readonly HashSet<byte> Confirmed = new() { Reset, 0x31, 0x32, 0x33, 0x39, 0x3B, 0x3C, 0x3F, 0x82 };

    private static readonly byte[] Info = [.. Encoding.ASCII.GetBytes("15070-04"), 0xFF, FirmwareRevision];
    private readonly byte[] _memory = new byte[256];
    private byte _timeout;
    private bool _silent;

    /// <summary>The bytes to send back for one received frame; empty when the board stays silent.</summary>
    public byte[] Answer(in WasherLightFrame frame)
    {
        if (!frame.Intact)
            return Pack(frame, ChecksumError, 0, Ok);
        byte[] c = frame.Command;
        if (c.Length == 0)
            return [];
        if (c[0] is AnswersOff or AnswersOn)
            _silent = c[0] == AnswersOff;
        else if (c[0] == Reset)
            _silent = false;
        if (_silent)
            return [];
        switch (c[0])
        {
            case BoardInfo:
                return Pack(frame, Ok, c[0], Ok, Info);
            case BoardStatus:
                return Pack(frame, Ok, c[0], Ok, 0, _timeout, 0, 0);
            case FirmwareSum:
                return Pack(frame, Ok, c[0], Ok, FirmwareChecksum >> 8, FirmwareChecksum & 0xFF);
            case ProtocolVersion:
                return Pack(frame, Ok, c[0], Ok, 1, 1, 0); // application mode, version 1.0
            case SetTimeout when c.Length >= 2:
                _timeout = c[1];
                return Pack(frame, Ok, c[0], Ok, _timeout);
            case WriteMemory when c.Length >= 3:
                _memory[c[1]] = c[2];
                return Pack(frame, Ok, c[0], Ok);
            case ReadMemory when c.Length >= 2:
                return Pack(frame, Ok, c[0], Ok, _memory[c[1]]);
            case SetTimeout or WriteMemory or ReadMemory:
                return Pack(frame, Ok, c[0], ParameterError);
            default:
                return Pack(frame, Ok, c[0], Confirmed.Contains(c[0]) || c[0] == AnswersOn ? Ok : CommandUnknown);
        }
    }

    private static byte[] Pack(in WasherLightFrame to, byte status, byte command, byte report, params byte[] data)
    {
        byte[] plain = [to.Source, to.Target, (byte)(data.Length + 3), status, command, report, .. data];
        var packed = new List<byte>(plain.Length + 4) { WasherLightProtocol.Sync };
        byte sum = 0;
        foreach (byte b in plain)
        {
            sum += b;
            Escape(packed, b);
        }
        Escape(packed, sum);
        return packed.ToArray();
    }

    private static void Escape(List<byte> packed, byte b)
    {
        if (b is WasherLightProtocol.Sync or WasherLightProtocol.EscapeMark)
        {
            packed.Add(WasherLightProtocol.EscapeMark);
            b--;
        }
        packed.Add(b);
    }
}
