using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace Xrcade.Sound;

public enum SoundStreamState : uint
{
    Closed = 0,
    Stopped = 1,
    Running = 2,
}

[Flags]
public enum SoundStreamFlags : uint
{
    None = 0,
    Exclusive = 1,
    Guessed = 2,
    SilencedNow = 4,
}

/// <summary>One stream of the sound hook (layout: native/sound_hook/src/sound_block.h).</summary>
public readonly record struct SoundStreamInfo(
    int Slot,
    uint Serial,
    SoundStreamState State,
    uint Rate,
    uint Channels,
    SoundStreamFlags Flags,
    uint PaddingFrames,
    ulong Written,
    ulong LastWriteQpc)
{
    public bool IsFree => Serial == 0;
    public bool IsRunning => State == SoundStreamState.Running;
    public bool Exclusive => (Flags & SoundStreamFlags.Exclusive) != 0;
    public bool Guessed => (Flags & SoundStreamFlags.Guessed) != 0;
    public bool SilencedNow => (Flags & SoundStreamFlags.SilencedNow) != 0;
}

/// <summary>
/// Godot-free reader of the shared memory of one game's sound hook
/// (<c>Local\xrcade-sound-&lt;pid&gt;</c>, layout in <c>native/sound_hook/src/sound_block.h</c>).
/// Any number of readers can copy the ring without blocking the game.
/// </summary>
public sealed unsafe class SoundBlock : IDisposable
{
    public const uint Magic = 0x444E5358u; // "XSND" in little-endian bytes
    public const uint Version = 1u;
    public const uint CommandPlay = 0u;
    public const uint CommandSilent = 1u;
    public const int HeaderSize = 24;
    public const int MaxStreams = 4;
    public const int StreamHeaderSize = 40;
    public const int RingFrames = 32768;
    public const int RingChannels = 2;
    public const int StreamSize = StreamHeaderSize + RingFrames * RingChannels * sizeof(float);
    public const int BlockSize = HeaderSize + MaxStreams * StreamSize;

    public const uint FlagExclusive = 1u;
    public const uint FlagGuessed = 2u;
    public const uint FlagSilencedNow = 4u;

    private const int MagicAt = 0, VersionAt = 4, SizeAt = 8, CommandAt = 12, HeartbeatAt = 16, StreamsAt = 24;
    private const int SerialAt = 0, StateAt = 4, RateAt = 8, ChannelsAt = 12, FlagsAt = 16,
        PaddingAt = 20, WrittenAt = 24, LastWriteAt = 32, RingAt = 40;

    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private readonly long _capacity;
    private readonly byte* _base;
    private bool _disposed;

    public int ProcessId { get; }

    public static string MapName(int pid) => $@"Local\xrcade-sound-{pid}";

    private SoundBlock(int pid, MemoryMappedFile map, MemoryMappedViewAccessor view, byte* pointer)
    {
        ProcessId = pid;
        _map = map;
        _view = view;
        _capacity = view.Capacity;
        _base = pointer;
    }

#pragma warning disable CA1416 // XRCade only runs on Windows
    /// <summary>The block of process <paramref name="pid"/>, or null when the hook is not loaded there.</summary>
    public static SoundBlock Open(int pid)
    {
        if (pid <= 0) return null;
        MemoryMappedFile map = null;
        MemoryMappedViewAccessor view = null;
        try
        {
            map = MemoryMappedFile.OpenExisting(MapName(pid), MemoryMappedFileRights.ReadWrite);
            view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
            if (view.Capacity < HeaderSize)
            {
                view.Dispose();
                map.Dispose();
                return null;
            }
            byte* pointer = null;
            view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
            byte* basePointer = pointer + view.PointerOffset;
            return new SoundBlock(pid, map, view, basePointer);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        view?.Dispose();
        map?.Dispose();
        return null;
    }
#pragma warning restore CA1416

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _view.SafeMemoryMappedViewHandle.ReleasePointer();
        _view.Dispose();
        _map.Dispose();
    }

    private void EnsureOpen()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(SoundBlock));
    }

    public uint HeaderMagic
    {
        get { EnsureOpen(); return Volatile.Read(ref *(uint*)(_base + MagicAt)); }
    }

    public uint HeaderVersion
    {
        get { EnsureOpen(); return Volatile.Read(ref *(uint*)(_base + VersionAt)); }
    }

    public uint HeaderSizeField
    {
        get { EnsureOpen(); return Volatile.Read(ref *(uint*)(_base + SizeAt)); }
    }

    public bool MagicOk => !_disposed && HeaderMagic == Magic;
    public bool VersionOk => !_disposed && HeaderVersion == Version;
    public bool SizeOk => !_disposed && _capacity >= BlockSize && HeaderSizeField == BlockSize;

    /// <summary>Magic, version and size match this layout and the mapping is large enough.</summary>
    public bool Valid => MagicOk && VersionOk && SizeOk;

    public uint Command
    {
        get { EnsureOpen(); return Volatile.Read(ref *(uint*)(_base + CommandAt)); }
    }

    public ulong HeartbeatMs
    {
        get { EnsureOpen(); return Volatile.Read(ref *(ulong*)(_base + HeartbeatAt)); }
    }

    public void WriteCommand(uint command)
    {
        EnsureOpen();
        Interlocked.Exchange(ref *(uint*)(_base + CommandAt), command);
    }

    public void WriteHeartbeat(ulong nowMs)
    {
        EnsureOpen();
        Interlocked.Exchange(ref *(ulong*)(_base + HeartbeatAt), nowMs);
    }

    /// <summary>Reads one stream slot. Free slots have <see cref="SoundStreamInfo.Serial"/> 0.</summary>
    public bool TryReadStream(int slot, out SoundStreamInfo info)
    {
        info = default;
        if (_disposed || slot < 0 || slot >= MaxStreams || _capacity < BlockSize) return false;
        byte* stream = _base + StreamsAt + (long)slot * StreamSize;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            uint serial = Volatile.Read(ref *(uint*)(stream + SerialAt));
            if (serial == 0)
            {
                info = new SoundStreamInfo(slot, 0, SoundStreamState.Closed, 0, 0, SoundStreamFlags.None, 0, 0, 0);
                return true;
            }
            Thread.MemoryBarrier();
            uint state = Volatile.Read(ref *(uint*)(stream + StateAt));
            uint rate = Volatile.Read(ref *(uint*)(stream + RateAt));
            uint channels = Volatile.Read(ref *(uint*)(stream + ChannelsAt));
            uint flags = Volatile.Read(ref *(uint*)(stream + FlagsAt));
            uint padding = Volatile.Read(ref *(uint*)(stream + PaddingAt));
            ulong written = Volatile.Read(ref *(ulong*)(stream + WrittenAt));
            ulong lastWrite = Volatile.Read(ref *(ulong*)(stream + LastWriteAt));
            Thread.MemoryBarrier();
            if (Volatile.Read(ref *(uint*)(stream + SerialAt)) != serial) continue;
            info = new SoundStreamInfo(slot, serial, (SoundStreamState)state, rate, channels,
                (SoundStreamFlags)flags, padding, written, lastWrite);
            return true;
        }
        return false;
    }

    /// <summary>The streams that currently occupy a slot (serial not 0).</summary>
    public SoundStreamInfo[] ReadStreams()
    {
        EnsureOpen();
        if (!Valid) return Array.Empty<SoundStreamInfo>();
        var result = new SoundStreamInfo[MaxStreams];
        int count = ReadStreams(result);
        if (count != result.Length) Array.Resize(ref result, count);
        return result;
    }

    /// <summary>Reads the occupied streams into <paramref name="destination"/> without allocating.</summary>
    public int ReadStreams(Span<SoundStreamInfo> destination)
    {
        EnsureOpen();
        if (!Valid || destination.Length == 0) return 0;
        int count = 0;
        for (int slot = 0; slot < MaxStreams && count < destination.Length; slot++)
        {
            if (TryReadStream(slot, out var info) && info.Serial != 0)
                destination[count++] = info;
        }
        return count;
    }

    /// <summary>Frames ever written to the stream; 0 when the slot has no live stream.</summary>
    public ulong Written(int slot)
    {
        EnsureOpen();
        if (slot < 0 || slot >= MaxStreams || _capacity < BlockSize) return 0;
        byte* stream = _base + StreamsAt + (long)slot * StreamSize;
        if (Volatile.Read(ref *(uint*)(stream + SerialAt)) == 0) return 0;
        return Volatile.Read(ref *(ulong*)(stream + WrittenAt));
    }

    /// <summary>
    /// Copies the stereo frames that start at absolute stream frame <paramref name="startFrame"/> into
    /// <paramref name="stereo"/> (interleaved left, right). Returns the number of frames copied. Frames
    /// that have already left the ring or were never written are skipped.
    /// </summary>
    public int ReadFrames(int slot, long startFrame, Span<float> stereo)
    {
        EnsureOpen();
        if (slot < 0 || slot >= MaxStreams || _capacity < BlockSize || stereo.Length < 2) return 0;
        byte* stream = _base + StreamsAt + (long)slot * StreamSize;
        if (Volatile.Read(ref *(uint*)(stream + SerialAt)) == 0) return 0;
        ulong writtenValue = Volatile.Read(ref *(ulong*)(stream + WrittenAt));
        Thread.MemoryBarrier();
        long end = (long)writtenValue;
        if (end <= 0 || startFrame >= end) return 0;
        long oldest = Math.Max(0, end - RingFrames);
        long from = Math.Max(startFrame, oldest);
        if (from >= end) return 0;
        int frames = (int)Math.Min(stereo.Length / 2, end - from);
        if (frames <= 0) return 0;

        float* ring = (float*)(stream + RingAt);
        fixed (float* destination = stereo)
        {
            int copied = 0;
            while (copied < frames)
            {
                int ringIndex = (int)((from + copied) & (RingFrames - 1));
                int part = Math.Min(frames - copied, RingFrames - ringIndex);
                Buffer.MemoryCopy(ring + (long)ringIndex * 2, destination + (long)copied * 2,
                    (long)part * 2 * sizeof(float), (long)part * 2 * sizeof(float));
                copied += part;
            }
        }
        return frames;
    }

    /// <summary>
    /// Copies up to <paramref name="stereo"/>.Length / 2 newest frames. <paramref name="firstFrame"/>
    /// is the absolute stream frame of the first copied frame.
    /// </summary>
    public int ReadLatest(int slot, Span<float> stereo, out long firstFrame)
    {
        firstFrame = 0;
        EnsureOpen();
        if (slot < 0 || slot >= MaxStreams || _capacity < BlockSize || stereo.Length < 2) return 0;
        byte* stream = _base + StreamsAt + (long)slot * StreamSize;
        if (Volatile.Read(ref *(uint*)(stream + SerialAt)) == 0) return 0;
        long end = (long)Volatile.Read(ref *(ulong*)(stream + WrittenAt));
        int want = (int)Math.Min(stereo.Length / 2, Math.Min(end, RingFrames));
        if (want <= 0) return 0;
        firstFrame = end - want;
        return ReadFrames(slot, firstFrame, stereo[..(want * 2)]);
    }
}
