using System;
using System.Collections.Generic;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Linq;
using System.Threading;

namespace Xrcade.GameState;

/// <summary>One call as the DLL copied it. <paramref name="Data"/> and <paramref name="Lengths"/> are reused.</summary>
internal readonly record struct WatchEvent(ulong Id, byte[] Data, ushort[] Lengths);

/// <summary>
/// Tells the state hook DLL in a game which functions to watch and reads their calls from shared
/// memory (layout: native/state_hook/src/watch_block.h, keep both in step). The DLL never waits for the
/// reader: calls that are not read in time are overwritten and counted as lost. Use from one thread.
/// </summary>
internal sealed class WatchHook : IDisposable
{
    public const uint Magic = 0x57574758, Version = 2;
    public const int MaxWatches = 32, RingSlots = 1024;
    private const int RequestSequenceAt = 16, RequestCountAt = 24, NextAt = 32, CallsAt = 40, StatusAt = 64,
        RequestsAt = 576, LatestAt = 12288, RingAt = 144384, RequestSize = 288, EventSize = 4128, DataAt = 32, DataBytes = 4096;
    public const int Size = RingAt + RingSlots * EventSize;
    private const int AbandonedMs = 100;

    // What every reader in this process asked of one game: the DLL takes the list as a whole.
    private static readonly Dictionary<int, Dictionary<WatchHook, WatchSpec[]>> Wanted = new();

    private sealed class Count
    {
        public long First, Last, Received;
        public long Lost => Math.Max(0, Last - First + 1 - Received);
    }

    private readonly int _pid;
    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte[] _data = new byte[DataBytes];
    private readonly ushort[] _lengths = new ushort[WatchSpec.MaxArguments];
    private readonly long[] _seen = new long[MaxWatches];
    private readonly Dictionary<ulong, Count> _counts = new();
    private long _read, _stuck = -1, _stuckSince;

    public static string MapName(int pid) => $@"Local\xrcade-watch-{pid}";

    private WatchHook(int pid, MemoryMappedFile map, MemoryMappedViewAccessor view)
    {
        _pid = pid;
        _map = map;
        _view = view;
        // Only calls from now on count.
        _read = view.ReadInt64(NextAt);
        for (int i = 0; i < MaxWatches; i++)
            _seen[i] = view.ReadInt64(LatestAt + i * EventSize) + 1 & ~1L;
    }

#pragma warning disable CA1416 // XRCade only runs on Windows
    /// <summary>The watch block of process <paramref name="pid"/>, or null when its hook has none.</summary>
    public static WatchHook Open(int pid)
    {
        MemoryMappedFile map = null;
        MemoryMappedViewAccessor view = null;
        try
        {
            map = MemoryMappedFile.OpenExisting(MapName(pid), MemoryMappedFileRights.ReadWrite);
            view = map.CreateViewAccessor(0, Size, MemoryMappedFileAccess.ReadWrite);
            if (view.ReadUInt32(0) == Magic && view.ReadUInt32(4) == Version)
                return new WatchHook(pid, map, view);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        view?.Dispose();
        map?.Dispose();
        return null;
    }

    /// <summary>Replaces what this reader wants. False when the game's list is full and some are left out.</summary>
    public bool Request(IReadOnlyCollection<WatchSpec> watches)
    {
        lock (Wanted)
        {
            if (!Wanted.TryGetValue(_pid, out var readers))
                Wanted[_pid] = readers = new();
            readers[this] = watches.ToArray();
            return Write(readers);
        }
    }

    private bool Write(Dictionary<WatchHook, WatchSpec[]> readers)
    {
        var all = readers.Values.SelectMany(w => w).DistinctBy(w => w.Id).ToArray();
        long sequence = _view.ReadInt64(RequestSequenceAt) | 1;
        _view.Write(RequestSequenceAt, sequence);
        Thread.MemoryBarrier();
        int count = Math.Min(all.Length, MaxWatches);
        var entry = new byte[RequestSize];
        for (int i = 0; i < count; i++)
        {
            Fill(entry, all[i]);
            _view.WriteArray(RequestsAt + i * RequestSize, entry, 0, entry.Length);
        }
        _view.Write(RequestCountAt, count);
        Thread.MemoryBarrier();
        _view.Write(RequestSequenceAt, sequence + 1);
        using var requested = EventWaitHandle.OpenExisting(MapName(_pid) + "-request");
        requested.Set();
        return all.Length <= MaxWatches;
    }
#pragma warning restore CA1416

    private static void Fill(byte[] entry, WatchSpec watch)
    {
        Array.Clear(entry);
        var to = entry.AsSpan();
        BitConverter.TryWriteBytes(to, watch.Id);
        to[8] = (byte)watch.Arguments.Count;
        to[9] = (byte)(watch.When?.Argument ?? 0);
        to[10] = (byte)(watch.When?.Bits ?? 0);
        to[11] = (byte)(watch.LatestOnly ? 1 : 0);
        BitConverter.TryWriteBytes(to[12..], watch.When?.Value ?? 0);
        for (int i = 0; i < watch.Arguments.Count; i++)
        {
            var a = watch.Arguments[i];
            to[16 + i * 4] = (byte)(a.Index - 1);
            to[17 + i * 4] = (byte)a.Type;
            BitConverter.TryWriteBytes(to[(18 + i * 4)..], (ushort)a.Size);
        }
        System.Text.Encoding.Unicode.GetBytes(watch.Module, to.Slice(32, 126));
        System.Text.Encoding.ASCII.GetBytes(watch.Function, to.Slice(160, 127));
    }

    /// <summary>What the DLL says about a watch; Idle while it has not taken it up.</summary>
    public LedHook.State StateOf(ulong id)
    {
        for (int i = 0; i < MaxWatches; i++)
        {
            if (_view.ReadUInt64(StatusAt + i * 16) == id)
                return (LedHook.State)_view.ReadInt32(StatusAt + i * 16 + 8);
        }
        return LedHook.State.Idle;
    }

    /// <summary>Calls of a watch with "keep": "all" that were overwritten or dropped before they were read.</summary>
    public long Lost(ulong id) => _counts.TryGetValue(id, out var count) ? count.Lost : 0;

    /// <summary>Hands over the calls since the last time, oldest first.</summary>
    public void Read(Action<WatchEvent> take)
    {
        long next = _view.ReadInt64(NextAt);
        if (next - _read > RingSlots)
            _read = next - RingSlots;
        while (_read < next)
        {
            long at = RingAt + _read % RingSlots * EventSize;
            long sequence = _view.ReadInt64(at);
            if (sequence == _read + 1)
                Take(at, sequence, take, counted: true);
            else if (Math.Abs(sequence) <= _read + 1)
            {
                // Still being written: come back for it, unless its writer gave up.
                if (_stuck != _read)
                    (_stuck, _stuckSince) = (_read, Environment.TickCount64);
                if (Environment.TickCount64 - _stuckSince < AbandonedMs)
                    break;
            }
            _read++;
        }
        for (int i = 0; i < MaxWatches; i++)
        {
            long at = LatestAt + i * EventSize;
            long sequence = _view.ReadInt64(at);
            if (sequence != _seen[i] && (sequence & 1) == 0 && Take(at, sequence, take, counted: false))
                _seen[i] = sequence;
        }
    }

    // False when the slot changed while it was read.
    private bool Take(long at, long sequence, Action<WatchEvent> take, bool counted)
    {
        Thread.MemoryBarrier();
        ulong id = _view.ReadUInt64(at + 8);
        long number = _view.ReadInt64(at + 16);
        _view.ReadArray(at + 24, _lengths, 0, _lengths.Length);
        int bytes = 0;
        foreach (ushort length in _lengths)
            bytes += length == 0xFFFF ? 0 : length;
        _view.ReadArray(at + DataAt, _data, 0, Math.Min(bytes, DataBytes));
        Thread.MemoryBarrier();
        if (_view.ReadInt64(at) != sequence)
            return false;
        if (counted)
        {
            if (!_counts.TryGetValue(id, out var count))
                _counts[id] = count = new Count { First = number, Last = number };
            count.First = Math.Min(count.First, number);
            count.Last = Math.Max(count.Last, number);
            count.Received++;
        }
        take(new WatchEvent(id, _data, _lengths));
        return true;
    }

    /// <summary>What watching costs the game: calls copied, microseconds per call and the slowest one.</summary>
    public (long Calls, double AverageUs, double WorstUs) Cost()
    {
        double us = 1e6 / System.Diagnostics.Stopwatch.Frequency;
        long calls = _view.ReadInt64(CallsAt);
        return (calls, calls == 0 ? 0 : _view.ReadInt64(CallsAt + 8) * us / calls, _view.ReadInt64(CallsAt + 16) * us);
    }

    public void Dispose()
    {
        lock (Wanted)
        {
            if (Wanted.TryGetValue(_pid, out var readers) && readers.Remove(this))
            {
                // The last one leaves its list: the DLL goes on writing into its ring, where nothing grows.
                if (readers.Count == 0)
                    Wanted.Remove(_pid);
                else
                {
                    try { Write(readers); }
                    catch (Exception e) when (e is IOException or WaitHandleCannotBeOpenedException or UnauthorizedAccessException) { }
                }
            }
        }
        _view.Dispose();
        _map.Dispose();
    }
}
