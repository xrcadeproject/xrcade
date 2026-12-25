using System;
using System.Collections.Generic;
using System.IO;

namespace Xrcade.Play;

/// <summary>What a player holds at one cabinet: touched cells of both panels and the buttons, one bit each.</summary>
public readonly record struct CabinetInput(ulong TouchP1, ulong TouchP2, ulong Buttons);

/// <summary>
/// Sends the last few changes with every packet, so that a tap arrives even when the packets around it
/// are lost. No waiting for a repeat, as a reliable channel would.
/// </summary>
public sealed class InputSender
{
    public const int Kept = 6;
    /// <summary>The state is repeated at this pace while nothing changes.</summary>
    public const double RepeatSeconds = 0.02, IdleRepeatSeconds = 0.25;

    private readonly CabinetInput[] _last = new CabinetInput[Kept];
    private uint _number;
    private double _sinceSent = 1;
    private int _repeats;

    /// <summary>True: call <see cref="Write"/> now.</summary>
    public bool Update(CabinetInput now, double delta)
    {
        _sinceSent += delta;
        bool changed = now != _last[_number % Kept];
        if (changed)
        {
            _last[++_number % Kept] = now;
            _repeats = 0;
        }
        bool busy = _repeats < Kept || now != default;
        if (!changed && _sinceSent < (busy ? RepeatSeconds : IdleRepeatSeconds))
            return false;
        _repeats++;
        _sinceSent = 0;
        return true;
    }

    public void Write(BinaryWriter to)
    {
        to.Write(_number);
        int count = (int)Math.Min(_number + 1, Kept);
        to.Write((byte)count);
        for (uint i = 0; i < count; i++)
        {
            var input = _last[(_number - i) % Kept];
            to.Write(input.TouchP1);
            to.Write(input.TouchP2);
            to.Write(input.Buttons);
        }
    }
}

/// <summary>The receiving side of <see cref="InputSender"/>.</summary>
public sealed class InputReceiver
{
    /// <summary>Everything is released when nothing was heard for this long.</summary>
    public const double SilentSeconds = 1;

    private readonly Queue<CabinetInput> _waiting = new();
    private uint _number;
    private bool _any;
    private double _silent;
    private CabinetInput _newest;

    public CabinetInput Now { get; private set; }

    public void Read(BinaryReader from)
    {
        uint number = from.ReadUInt32();
        int count = Math.Min((int)from.ReadByte(), InputSender.Kept);
        Span<CabinetInput> states = stackalloc CabinetInput[InputSender.Kept];
        for (int i = 0; i < count; i++)
            states[i] = new CabinetInput(from.ReadUInt64(), from.ReadUInt64(), from.ReadUInt64());
        _silent = 0;
        int isNew = !_any ? 1 : (int)(number - _number);
        if (isNew <= 0 || count == 0)
            return;
        for (int i = Math.Min(isNew, count) - 1; i >= 0; i--)
            _waiting.Enqueue(states[i]);
        _any = true;
        _number = number;
        _newest = states[0];
    }

    /// <summary>
    /// Call once per frame. Changes that arrived together are played one per frame, so that a short tap is
    /// not swallowed; when they pile up the older ones that change nothing for the game are left out.
    /// </summary>
    public CabinetInput Next(double delta)
    {
        _silent += delta;
        if (_silent > SilentSeconds)
        {
            _waiting.Clear();
            _any = false;
            return Now = default;
        }
        while (_waiting.Count > InputSender.Kept)
            _waiting.Dequeue();
        if (_waiting.Count > 0)
            Now = _waiting.Dequeue();
        else if (_any)
            Now = _newest;
        return Now;
    }
}
