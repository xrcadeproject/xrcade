using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace Xrcade.GameState;

/// <summary>
/// Reads the LED colours that the hook in a game copies into shared memory (<see cref="LedHook"/>).
/// The first read also gives the last frame from before it was opened, for games that send a frame
/// only when a colour changes. No Godot in here.
/// </summary>
public sealed class LedReader : IDisposable
{
    private readonly byte[] _raw = new byte[LedLayout.MaxBytes];
    private MemoryMappedFile _file;
    private MemoryMappedViewAccessor _view;
    private long _seen;

    /// <summary>Connects to the hook in process <paramref name="pid"/>. False (no exception) while there is none.</summary>
    public bool TryOpen(int pid)
    {
        if (_view != null || !OperatingSystem.IsWindows())
            return _view != null;
        try
        {
            _file = MemoryMappedFile.OpenExisting(LedHook.MapName(pid), MemoryMappedFileRights.Read);
            _view = _file.CreateViewAccessor(0, LedHook.Size, MemoryMappedFileAccess.Read);
            if (_view.ReadUInt32(0) == LedHook.Magic && _view.ReadUInt32(4) == LedHook.Version)
                return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Dispose();
        return false;
    }

    /// <summary>
    /// Copies the newest frame into <paramref name="rgba"/> (4 bytes per LED). False when there is none
    /// since the last call, or when it is just being written.
    /// </summary>
    public bool TryRead(LedLayout layout, Span<byte> rgba)
    {
        if (_view == null)
            return false;
        long sequence = _view.ReadInt64(LedHook.SequenceAt);
        if (sequence == _seen || (sequence & 1) != 0)
            return false;
        Thread.MemoryBarrier();
        int bytes = _view.ReadInt32(LedHook.FrameBytesAt);
        _view.ReadArray(LedHook.FrameAt, _raw, 0, layout.Bytes);
        Thread.MemoryBarrier();
        if (_view.ReadInt64(LedHook.SequenceAt) != sequence)
            return false;
        _seen = sequence;
        if (bytes != layout.Bytes)
            return false;
        layout.ToRgba(_raw, rgba);
        return true;
    }

    public void Dispose()
    {
        _view?.Dispose();
        _file?.Dispose();
        _view = null;
        _file = null;
        _seen = 0;
    }
}
