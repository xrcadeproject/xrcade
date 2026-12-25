using System;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace Xrcade.GameState;

/// <summary>One thing the state hook saw in the game.</summary>
/// <param name="Kind">What happened, as profiles name it, e.g. "file_open".</param>
/// <param name="Text">For "file_open" the path as the game wrote it, with forward slashes.</param>
/// <param name="Time">When it happened, local time.</param>
public readonly record struct GameSignal(string Kind, string Text, DateTime Time);

/// <summary>
/// Reads the shared memory the state hook DLL writes in the game (layout: native/state_hook/src/signal_ring.h,
/// keep both in step). The DLL never waits for the reader: a reader that is too slow loses the oldest signals.
/// </summary>
internal sealed class SignalRing : IDisposable
{
    private const uint Magic = 0x54534758, Version = 1;
    private const int HeaderSize = 64, SlotHeader = 24;

    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private readonly long _slots;
    private readonly int _slotSize;
    private long _read;

    /// <summary>Signals that were overwritten before they could be read.</summary>
    public long Lost { get; private set; }

    /// <summary>False when the DLL loaded but could not install its hooks: no signal will ever come.</summary>
    public bool Hooked => _view.ReadUInt32(20) > 0;

    private SignalRing(MemoryMappedFile map, MemoryMappedViewAccessor view)
    {
        _map = map;
        _view = view;
        _slots = view.ReadUInt32(8);
        _slotSize = (int)view.ReadUInt32(12);
    }

    /// <summary>The ring of process <paramref name="pid"/>, or null while the DLL is not ready there.</summary>
    public static SignalRing Open(int pid)
    {
        MemoryMappedFile map = null;
        MemoryMappedViewAccessor view = null;
        try
        {
#pragma warning disable CA1416 // XRCade only runs on Windows
            map = MemoryMappedFile.OpenExisting($@"Local\xrcade-state-{pid}", MemoryMappedFileRights.Read);
#pragma warning restore CA1416
            view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            if (view.ReadUInt32(0) == Magic && view.ReadUInt32(4) == Version)
                return new SignalRing(map, view);
        }
        catch (System.IO.IOException) { }
        catch (UnauthorizedAccessException) { }
        view?.Dispose();
        map?.Dispose();
        return null;
    }

    /// <summary>Adds the signals since the last call to <paramref name="into"/>, oldest first.</summary>
    public void Read(List<GameSignal> into)
    {
        long next = _view.ReadInt64(24);
        if (next - _read > _slots)
        {
            Lost += next - _slots - _read;
            _read = next - _slots;
        }
        for (; _read < next; _read++)
        {
            long at = HeaderSize + _read % _slots * _slotSize;
            long sequence = _view.ReadInt64(at);
            // Still being written: come back for it next time. Newer: it was overwritten meanwhile.
            if (sequence < _read + 1)
                return;
            ulong time = _view.ReadUInt64(at + 8);
            ushort kind = _view.ReadUInt16(at + 16);
            var text = new char[Math.Min(_view.ReadUInt16(at + 18), (_slotSize - SlotHeader) / 2)];
            _view.ReadArray(at + SlotHeader, text, 0, text.Length);
            if (_view.ReadInt64(at) != _read + 1)
            {
                Lost++;
                continue;
            }
            if (kind == 1)
                into.Add(new GameSignal("file_open", new string(text).Replace('\\', '/'), LocalTime(time)));
        }
    }

    /// <summary>What the hook costs the game: calls, microseconds per call, the slowest call and the busiest 16 ms.</summary>
    public (long Calls, double AverageUs, double WorstCallUs, double WorstFrameUs) Cost()
    {
        double us = 1e6 / System.Diagnostics.Stopwatch.Frequency;
        long calls = _view.ReadInt64(32);
        return (calls, calls == 0 ? 0 : _view.ReadInt64(40) * us / calls, _view.ReadInt64(48) * us, _view.ReadInt64(56) * us);
    }

    private static DateTime LocalTime(ulong interruptTime)
    {
        QueryInterruptTime(out ulong now);
        return DateTime.Now.AddTicks(-(long)(now - Math.Min(now, interruptTime)));
    }

    public void Dispose()
    {
        _view.Dispose();
        _map.Dispose();
    }

    [DllImport("api-ms-win-core-realtime-l1-1-1.dll")]
    private static extern void QueryInterruptTime(out ulong time);
}
