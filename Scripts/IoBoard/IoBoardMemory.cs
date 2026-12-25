using System;
using System.IO;
using System.IO.MemoryMappedFiles;

namespace Xrcade.IoBoard;

/// <summary>The payloads the game sends to the board, in the order of the hook's shared memory.</summary>
public enum IoBoardOutput { General = 0, Pwm = 1, Unique = 2 }

/// <summary>
/// Shared memory with the I/O board hook in one process (layout: native/io_hook/src/io_block.h, keep both
/// in step). Not thread safe.
/// </summary>
internal sealed class IoBoardMemory : IDisposable
{
    public enum BoardMode { None = 0, Merge = 1, Virtual = 2 }

    private const uint Magic = 0x4F494758, Version = 1;
    private const int Size = 512, ModeAt = 16, RedirectedAt = 24, WorstScanAt = 28, ReportsAt = 32, SeenAt = 40;
    private const int HeartbeatAt = 64, ButtonsAt = 72, CoinsAt = 80, ClaimsAt = 88, AnalogAt = 96, SpinnersAt = 112;
    private const int OutputSequenceAt = 128, OutputsAt = 136, OutputSize = 64;
    public const int OutputBytes = 62;

    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;
    public int Pid { get; }

    public static string MapName(int pid) => $@"Local\xrcade-io-{pid}";
    /// <summary>Event that must exist while the hook is loaded to allow the virtual board.</summary>
    public static string VirtualName(int pid) => MapName(pid) + "-virtual";

    private IoBoardMemory(int pid, MemoryMappedFile map, MemoryMappedViewAccessor view)
    {
        Pid = pid;
        _map = map;
        _view = view;
    }

#pragma warning disable CA1416 // XRCade only runs on Windows
    /// <summary>Null when the process has no hook, or one of another XRCade version.</summary>
    public static IoBoardMemory Open(int pid)
    {
        MemoryMappedFile map = null;
        MemoryMappedViewAccessor view = null;
        try
        {
            map = MemoryMappedFile.OpenExisting(MapName(pid), MemoryMappedFileRights.ReadWrite);
            view = map.CreateViewAccessor(0, Size, MemoryMappedFileAccess.ReadWrite);
            if (view.ReadUInt32(0) == Magic && view.ReadUInt32(4) == Version && view.ReadUInt32(8) == Size && view.ReadUInt32(12) == pid)
                return new IoBoardMemory(pid, map, view);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        view?.Dispose();
        map?.Dispose();
        return null;
    }
#pragma warning restore CA1416

    public BoardMode Mode => (BoardMode)_view.ReadInt32(ModeAt);
    public long Reports => _view.ReadInt64(ReportsAt);
    public int RedirectedFunctions => _view.ReadInt32(RedirectedAt);
    public int WorstScanUs => _view.ReadInt32(WorstScanAt);
    /// <summary>Buttons of the newest report without (low half) and with (high half) XRCade's part.</summary>
    public ulong SeenButtons => _view.ReadUInt64(SeenAt);

    /// <summary>To be called several times a second: without it the hook releases everything after one second.</summary>
    public void Beat() => _view.Write(HeartbeatAt, Environment.TickCount64);

    public void Release()
    {
        _view.Write(HeartbeatAt, 0L);
        _view.Write(ButtonsAt, 0L);
        _view.Write(ClaimsAt, 0);
    }

    /// <summary>Bits to set (player 1 low, player 2 high) and bits to clear.</summary>
    public void SetButtons(uint set, uint clear) => _view.Write(ButtonsAt, (ulong)clear << 32 | set);

    public void AddCoin(int slot) => _view.Write(CoinsAt + 4 * slot, _view.ReadInt32(CoinsAt + 4 * slot) + 1);

    public void SetAnalog(int channel, ushort value) => _view.Write(AnalogAt + 2 * channel, value);
    public void SetSpinner(int channel, ushort value) => _view.Write(SpinnersAt + 2 * channel, value);
    /// <summary>Bits 0 to 7: analog channels, 8 to 11: spinners.</summary>
    public void SetClaims(int claims) => _view.Write(ClaimsAt, claims);

    public long OutputSequence => _view.ReadInt64(OutputSequenceAt);

    /// <summary>False when the game is just writing; try again.</summary>
    public bool ReadOutput(IoBoardOutput kind, byte[] into)
    {
        long before = OutputSequence;
        if ((before & 1) != 0)
            return false;
        _view.ReadArray(OutputsAt + OutputSize * (int)kind, into, 0, OutputBytes);
        System.Threading.Interlocked.MemoryBarrier();
        return OutputSequence == before;
    }

    public void Dispose()
    {
        _view.Dispose();
        _map.Dispose();
    }
}
