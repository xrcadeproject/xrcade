using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using Xrcade.Sound;

namespace RoomSoundTests;

internal sealed unsafe class SharedSoundBlock : IDisposable
{
    public const uint StateClosed = 0;
    public const uint StateStopped = 1;
    public const uint StateRunning = 2;

    private const int StreamSerialOffset = 0;
    private const int StreamStateOffset = 4;
    private const int StreamRateOffset = 8;
    private const int StreamChannelsOffset = 12;
    private const int StreamFlagsOffset = 16;
    private const int StreamPaddingOffset = 20;
    private const int StreamWrittenOffset = 24;
    private const int StreamLastWriteOffset = 32;
    private const int StreamRingOffset = RoomSoundLayout.StreamHeaderSize;

    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private byte* _base;
    private bool _disposed;

    public int Pid { get; }

    public SharedSoundBlock(int pid)
    {
        Pid = pid;
#pragma warning disable CA1416 // Windows-only test helper
        _file = MemoryMappedFile.CreateOrOpen(NameFor(pid), RoomSoundLayout.BlockSize,
            MemoryMappedFileAccess.ReadWrite);
        _view = _file.CreateViewAccessor(0, RoomSoundLayout.BlockSize, MemoryMappedFileAccess.ReadWrite);
        byte* pointer = null;
        _view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        _base = pointer + _view.PointerOffset;
#pragma warning restore CA1416
        InitializeHeader();
    }

    public static string NameFor(int pid) => $"Local\\xrcade-sound-{pid}";

    public void InitializeHeader()
    {
        WriteUInt32(0, RoomSoundLayout.Magic);
        WriteUInt32(4, RoomSoundLayout.Version);
        WriteUInt32(8, (uint)RoomSoundLayout.BlockSize);
        WriteUInt32(12, 0);
        WriteUInt64(16, 0);
        for (int slot = 0; slot < RoomSoundLayout.MaxStreams; slot++)
            ResetStream(slot, 0, 0, StateClosed);
    }

    public void SetHeaderMagic(uint value) => WriteUInt32(0, value);
    public void SetHeaderVersion(uint value) => WriteUInt32(4, value);
    public void SetHeaderSize(uint value) => WriteUInt32(8, value);
    public void SetHeaderCommand(uint value) => WriteUInt32(12, value);
    public void SetHeaderHeartbeat(ulong value) => WriteUInt64(16, value);

    public void ResetStream(int slot, uint serial, uint rate, uint state = StateRunning,
        uint flags = 0, uint paddingFrames = 0)
    {
        byte* stream = StreamPointer(slot);
        *(uint*)(stream + StreamSerialOffset) = serial;
        *(uint*)(stream + StreamStateOffset) = state;
        *(uint*)(stream + StreamRateOffset) = rate;
        *(uint*)(stream + StreamChannelsOffset) = 2;
        *(uint*)(stream + StreamFlagsOffset) = flags;
        *(uint*)(stream + StreamPaddingOffset) = paddingFrames;
        Thread.MemoryBarrier();
        *(ulong*)(stream + StreamWrittenOffset) = 0;
        *(ulong*)(stream + StreamLastWriteOffset) = 0;
    }

    public void SetStreamState(int slot, uint state)
    {
        *(uint*)(StreamPointer(slot) + StreamStateOffset) = state;
        Thread.MemoryBarrier();
    }

    public void SetStreamRate(int slot, uint rate)
    {
        *(uint*)(StreamPointer(slot) + StreamRateOffset) = rate;
        Thread.MemoryBarrier();
    }

    public void SetStreamChannels(int slot, uint channels)
    {
        *(uint*)(StreamPointer(slot) + StreamChannelsOffset) = channels;
        Thread.MemoryBarrier();
    }

    public void SetStreamFlags(int slot, uint flags)
    {
        *(uint*)(StreamPointer(slot) + StreamFlagsOffset) = flags;
        Thread.MemoryBarrier();
    }

    public void SetStreamPadding(int slot, uint paddingFrames)
    {
        *(uint*)(StreamPointer(slot) + StreamPaddingOffset) = paddingFrames;
        Thread.MemoryBarrier();
    }

    public void SetWritten(int slot, ulong written)
    {
        byte* stream = StreamPointer(slot);
        *(ulong*)(stream + StreamWrittenOffset) = written;
        *(ulong*)(stream + StreamLastWriteOffset) = (ulong)Stopwatch.GetTimestamp();
        Thread.MemoryBarrier();
    }

    public ulong GetWritten(int slot) => *(ulong*)(StreamPointer(slot) + StreamWrittenOffset);
    public uint GetSerial(int slot) => *(uint*)(StreamPointer(slot) + StreamSerialOffset);
    public uint GetState(int slot) => *(uint*)(StreamPointer(slot) + StreamStateOffset);

    public void Publish(int slot, float[] stereo, int sourceFrameOffset, int frames, out long publishQpc)
    {
        if (frames <= 0)
        {
            publishQpc = Stopwatch.GetTimestamp();
            return;
        }
        if (stereo == null || sourceFrameOffset < 0 || (long)(sourceFrameOffset + frames) * 2 > stereo.Length)
            throw new ArgumentException("the source buffer is too small");

        byte* stream = StreamPointer(slot);
        ulong written = *(ulong*)(stream + StreamWrittenOffset);
        ulong ringMask = RoomSoundLayout.RingFrames - 1;
        int ringIndex = (int)(written & ringMask);
        int first = Math.Min(frames, RoomSoundLayout.RingFrames - ringIndex);
        float* ring = (float*)(stream + StreamRingOffset);

        fixed (float* source = stereo)
        {
            Buffer.MemoryCopy(source + sourceFrameOffset * 2, ring + ringIndex * 2,
                (long)first * 8, (long)first * 8);
            if (frames > first)
            {
                Buffer.MemoryCopy(source + (sourceFrameOffset + first) * 2, ring,
                    (long)(frames - first) * 8, (long)(frames - first) * 8);
            }
        }

        long qpc = Stopwatch.GetTimestamp();
        Thread.MemoryBarrier();
        *(ulong*)(stream + StreamLastWriteOffset) = (ulong)qpc;
        Thread.MemoryBarrier();
        *(ulong*)(stream + StreamWrittenOffset) = written + (ulong)frames;
        Thread.MemoryBarrier();
        publishQpc = Stopwatch.GetTimestamp();
    }

    public ulong Checksum()
    {
        const ulong offsetBasis = 14695981039346656037UL;
        const ulong prime = 1099511628211UL;
        ulong hash = offsetBasis;
        ReadOnlySpan<byte> bytes = new ReadOnlySpan<byte>(_base, RoomSoundLayout.BlockSize);
        for (int i = 0; i < bytes.Length; i++)
        {
            hash ^= bytes[i];
            hash *= prime;
        }
        return hash;
    }

    public float ReadFloat(int slot, int ringFrame, int channel)
    {
        ulong index = (ulong)((ringFrame & (RoomSoundLayout.RingFrames - 1)) * 2 + channel);
        return ((float*)(StreamPointer(slot) + StreamRingOffset))[index];
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_base != null)
        {
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _base = null;
        }
        _view.Dispose();
        _file.Dispose();
    }

    private byte* StreamPointer(int slot)
    {
        if (slot < 0 || slot >= RoomSoundLayout.MaxStreams)
            throw new ArgumentOutOfRangeException(nameof(slot));
        return _base + RoomSoundLayout.HeaderSize + slot * RoomSoundLayout.StreamSize;
    }

    private void WriteUInt32(int offset, uint value) => *(uint*)(_base + offset) = value;
    private void WriteUInt64(int offset, ulong value) => *(ulong*)(_base + offset) = value;
}
