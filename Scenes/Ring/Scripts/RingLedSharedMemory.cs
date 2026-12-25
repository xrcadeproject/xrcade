using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;
using Xrcade.GameState;

namespace Xrcade.Cabinets.Ring;

/// <summary>
/// Reads the ring's LED colours from the shared memory that XRCade's hook in the game fills with every
/// frame the game sends to its LED driver, and sorts them by touch cell. No Godot in here.
/// </summary>
public sealed class RingLedSharedMemory : IDisposable
{
    public const int LedCount = 480;
    public const int LedBytes = LedCount * 4;

    private readonly byte[] _raw = new byte[LedLayout.MaxBytes];
    private MemoryMappedFile _file;
    private MemoryMappedViewAccessor _view;
    private long _seen;

    public bool IsOpen => _view != null;

    /// <summary>Connects to the hook in process <paramref name="pid"/>. False (no exception) while there is none.</summary>
    public bool TryOpen(int pid)
    {
        if (IsOpen || !OperatingSystem.IsWindows())
            return IsOpen;
        try
        {
            _file = MemoryMappedFile.OpenExisting(LedHook.MapName(pid), MemoryMappedFileRights.Read);
            _view = _file.CreateViewAccessor(0, LedHook.Size, MemoryMappedFileAccess.Read);
            if (_view.ReadUInt32(0) == LedHook.Magic && _view.ReadUInt32(4) == LedHook.Version)
            {
                // What is in there may be old: only frames from now on count.
                _seen = _view.ReadInt64(LedHook.SequenceAt);
                return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Dispose();
        return false;
    }

    /// <summary>
    /// Copies the newest frame into <paramref name="rgba"/> (4 bytes per LED). False when none arrived
    /// since the last call, or when it is just being written.
    /// </summary>
    public bool ReadFrame(LedLayout layout, Span<byte> rgba)
    {
        if (_view == null || rgba.Length < layout.Count * 4)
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

    /// <summary>
    /// Sorts the 480 game LEDs into two colors per touch cell: entry (cell - 1) * 2 is the LED at the
    /// cell's outer edge (towards the player), the next one the LED at its inner edge (towards the
    /// screen). LED order: per half 30 columns, each 8 LEDs from the outer to the inner edge of the ring.
    /// </summary>
    public static void ToCellColors(ReadOnlySpan<byte> rgba, Span<(byte R, byte G, byte B)> leds)
    {
        if (rgba.Length < LedBytes || leds.Length < LedCount)
            throw new ArgumentException("need 1920 LED bytes and room for 480 colors");
        int index = 0;
        for (int column = 0; column < 30; column++)
        {
            for (int ring = 0; ring < 4; ring++)
            {
                CopyPair(rgba, index * 2, leds, 119 - column - ring * 30);
                CopyPair(rgba, (index + 120) * 2, leds, 210 + column - ring * 30);
                index++;
            }
        }
    }

    private static void CopyPair(ReadOnlySpan<byte> rgba, int led, Span<(byte R, byte G, byte B)> leds, int cell)
    {
        for (int i = 0; i < 2; i++)
        {
            int at = (led + i) * 4;
            leds[cell * 2 + i] = (rgba[at], rgba[at + 1], rgba[at + 2]);
        }
    }

    public void Dispose()
    {
        _view?.Dispose();
        _file?.Dispose();
        _view = null;
        _file = null;
    }
}
