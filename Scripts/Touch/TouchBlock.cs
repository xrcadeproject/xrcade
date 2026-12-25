using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace Xrcade.Touch;

/// <summary>The contact table the touch hook DLL reads (layout: native/touch_hook/src/touch_block.h, keep both in step).</summary>
internal sealed class TouchBlock : IDisposable
{
    public const int Slots = 40;
    private const uint Magic = 0x48544F58, Version = 1;
    private const int HookedAt = 8, SequenceAt = 12, HeartbeatAt = 16, WindowAt = 20, WayAt = 24, WaitingAt = 28,
        FramesAt = 32, CoalescedAt = 36, ErrorsAt = 40;
    private const int SlotsAt = 128, SlotSize = 32, Size = SlotsAt + Slots * SlotSize;

    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private readonly EventWaitHandle _changed;
    private uint _heartbeat;

    private TouchBlock(MemoryMappedFile map, MemoryMappedViewAccessor view, EventWaitHandle changed)
    {
        (_map, _view, _changed) = (map, view, changed);
        _heartbeat = view.ReadUInt32(HeartbeatAt);
    }

#pragma warning disable CA1416 // XRCade only runs on Windows
    /// <summary>The table of process <paramref name="pid"/>, or null when its hook has none.</summary>
    public static TouchBlock Open(int pid)
    {
        MemoryMappedFile map = null;
        MemoryMappedViewAccessor view = null;
        try
        {
            map = MemoryMappedFile.OpenExisting($@"Local\xrcade-touch-{pid}", MemoryMappedFileRights.ReadWrite);
            view = map.CreateViewAccessor(0, Size, MemoryMappedFileAccess.ReadWrite);
            if (view.ReadUInt32(0) == Magic && view.ReadUInt32(4) == Version)
                return new TouchBlock(map, view, EventWaitHandle.OpenExisting($@"Local\xrcade-touch-{pid}-changed"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException) { }
        view?.Dispose();
        map?.Dispose();
        return null;
    }
#pragma warning restore CA1416

    public uint Hooked => _view.ReadUInt32(HookedAt);
    public bool HasWindow => _view.ReadUInt32(WindowAt) != 0;
    /// <summary>How the last contact was sent.</summary>
    public TouchMode Way => (TouchMode)_view.ReadUInt32(WayAt);
    public uint Waiting => _view.ReadUInt32(WaitingAt);
    public uint Frames => _view.ReadUInt32(FramesAt);
    public uint Coalesced => _view.ReadUInt32(CoalescedAt);
    public uint Errors => _view.ReadUInt32(ErrorsAt);

    public uint DownsOf(int slot) => _view.ReadUInt32(SlotsAt + slot * SlotSize);

    public void Beat()
    {
        if (++_heartbeat == 0)
            _heartbeat = 1;
        _view.Write(HeartbeatAt, _heartbeat);
        _changed.Set();
    }

    /// <summary>Lifts every contact at once.</summary>
    public void Leave()
    {
        _view.Write(HeartbeatAt, 0u);
        _changed.Set();
    }

    public void BeginWrite()
    {
        _view.Write(SequenceAt, _view.ReadUInt32(SequenceAt) | 1);
        Interlocked.MemoryBarrier();
    }

    public void Write(int slot, uint downs, bool down, float x, float y, float size, TouchMode mode)
    {
        int at = SlotsAt + slot * SlotSize;
        _view.Write(at, downs);
        _view.Write(at + 4, down ? 1u : 0u);
        _view.Write(at + 8, x);
        _view.Write(at + 12, y);
        _view.Write(at + 16, size);
        _view.Write(at + 20, (uint)mode);
    }

    public void EndWrite()
    {
        Interlocked.MemoryBarrier();
        _view.Write(SequenceAt, _view.ReadUInt32(SequenceAt) + 1);
        _changed.Set();
    }

    public void Dispose()
    {
        _changed.Dispose();
        _view.Dispose();
        _map.Dispose();
    }
}
