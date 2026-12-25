using System;
using System.Collections.Generic;

namespace Xrcade.WashingMachine;

/// <summary>One frame of the LED board. Command holds the command byte and its data; it is only valid when Intact.</summary>
public readonly record struct WasherLightFrame(byte Target, byte Source, byte[] Command, bool Intact);

/// <summary>
/// Splits the LED board's serial stream into commands: E0, target, source, length, data, checksum,
/// where D0 marks an escaped byte. Has no Godot types, so tests can run it.
/// </summary>
public sealed class WasherLightProtocol
{
    internal const byte Sync = 0xE0, EscapeMark = 0xD0;
    private const int HeaderLength = 3;
    private readonly List<byte> _frame = new();
    private bool _inFrame, _escaped;

    /// <summary>Frames unusable because their checksum was wrong.</summary>
    public int Damaged { get; private set; }

    /// <summary>Adds every complete frame to <paramref name="frames"/>, damaged ones too: the board asks for those again.</summary>
    public void Receive(ReadOnlySpan<byte> data, ICollection<WasherLightFrame> frames)
    {
        foreach (byte raw in data)
        {
            if (raw == Sync)
            {
                _frame.Clear();
                _inFrame = true;
                _escaped = false;
                continue;
            }
            if (!_inFrame)
                continue;
            if (raw == EscapeMark && !_escaped)
            {
                _escaped = true;
                continue;
            }
            _frame.Add(_escaped ? (byte)(raw + 1) : raw);
            _escaped = false;

            if (_frame.Count < HeaderLength || _frame.Count < HeaderLength + _frame[2] + 1)
                continue;
            _inFrame = false;
            byte sum = 0;
            for (int i = 0; i < _frame.Count - 1; i++)
                sum += _frame[i];
            bool intact = sum == _frame[^1];
            if (!intact)
                Damaged++;
            frames.Add(new WasherLightFrame(_frame[0], _frame[1], _frame.GetRange(HeaderLength, _frame[2]).ToArray(), intact));
        }
    }
}
