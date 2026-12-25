using System;
using System.Collections.Generic;
using System.IO.MemoryMappedFiles;

namespace Xrcade.InStore;

/// <summary>A port the game listens at.</summary>
public readonly record struct GamePort(bool Tcp, ushort Number);

/// <summary>
/// Shared memory with the hook DLL in one game (layout: native/src/relay_block.h, keep both in step).
/// Made before the DLL is loaded, found again when XRCade was restarted.
/// </summary>
public sealed class RelayBlock : IDisposable
{
    private const uint Magic = 0x4C525258, Version = 1;
    private const int VersionAt = 4, MachineAt = 8, AloneAt = 12, BeatAt = 16, ChangedAt = 24, ReadsAt = 28, SentAt = 32, ReceivedAt = 40;
    private const int PortsAt = 64, PortBytes = 16, Ports = 32, Size = PortsAt + Ports * PortBytes;

    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    private uint _changed = uint.MaxValue;

#pragma warning disable CA1416 // XRCade only runs on Windows
    /// <param name="alone">The game listens at an address that only it has, for two games on one PC.</param>
    public RelayBlock(int processId, ushort machine, bool alone)
    {
        _map = MemoryMappedFile.CreateOrOpen($@"Local\xrcade-relay-{processId}", Size);
        _view = _map.CreateViewAccessor(0, Size);
        if (_view.ReadUInt32(MachineAt) != 0)
            return;
        _view.Write(VersionAt, Version);
        _view.Write(AloneAt, alone ? 1u : 0u);
        _view.Write(MachineAt, (uint)machine);
    }
#pragma warning restore CA1416

    /// <summary>The DLL is loaded and works.</summary>
    public bool Ready => _view.ReadUInt32(0) == Magic && _view.ReadUInt32(VersionAt) == Version;
    /// <summary>The number the game got when it was started, which may be older than the setting.</summary>
    public ushort Machine => (ushort)_view.ReadUInt32(MachineAt);
    /// <summary>How often the game asked for its own address since the DLL was loaded.</summary>
    public uint AddressReads => _view.ReadUInt32(ReadsAt);
    public long Sent => _view.ReadInt64(SentAt);
    public long Received => _view.ReadInt64(ReceivedAt);

    /// <summary>Call often while the game is linked: without it broadcasts go to the real network again.</summary>
    public void Beat() => _view.Write(BeatAt, Environment.TickCount64);
    public void EndBeat() => _view.Write(BeatAt, 0L);

    /// <summary>True with the ports when they are different from the last time.</summary>
    public bool TryReadPorts(HashSet<GamePort> ports)
    {
        uint changed = _view.ReadUInt32(ChangedAt);
        if (changed == _changed)
            return false;
        _changed = changed;
        ports.Clear();
        for (int at = PortsAt; at < Size; at += PortBytes)
        {
            if (_view.ReadUInt64(at + 8) != 0)
                ports.Add(new GamePort(_view.ReadUInt32(at + 4) != 0, (ushort)_view.ReadUInt32(at)));
        }
        return true;
    }

    public void Dispose()
    {
        _view.Dispose();
        _map.Dispose();
    }
}
