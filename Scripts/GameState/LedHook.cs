using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Text;
using System.Threading;

namespace Xrcade.GameState;

/// <summary>
/// Tells the state hook DLL in a game which LED function to follow. The frames then arrive in shared
/// memory (layout: native/state_hook/src/led_block.h, keep both in step).
/// </summary>
internal sealed class LedHook : IDisposable
{
    public enum State { Idle = 0, Waiting = 1, Hooked = 2, NoFunction = 3, Failed = 4, BadBuffer = 5 }

    public const uint Magic = 0x444C4758, Version = 1;
    public const int SequenceAt = 16, FrameBytesAt = 24, FrameAt = 512, Size = FrameAt + LedLayout.MaxBytes;
    public const int StandinAt = 468;
    private const int StateAt = 12, FeaturesAt = 28, CallsAt = 32, TotalTicksAt = 40, WorstTicksAt = 48;
    private const int ArgumentAt = 64, OffsetAt = 68, BytesAt = 72, WhenValueAt = 76, ModuleAt = 80, FunctionAt = 208;
    private const int OpenResultAt = 336, OpenFunctionAt = 340;
    private const uint FeatureWhen = 1, FeatureOpen = 2;
    public const int MaxModule = 63, MaxFunction = 127;

    private readonly int _pid;
    private readonly MemoryMappedFile _map;
    private readonly MemoryMappedViewAccessor _view;

    public static string MapName(int pid) => $@"Local\xrcade-leds-{pid}";

    private LedHook(int pid, MemoryMappedFile map, MemoryMappedViewAccessor view)
    {
        _pid = pid;
        _map = map;
        _view = view;
    }

#pragma warning disable CA1416 // XRCade only runs on Windows
    /// <summary>The LED block of process <paramref name="pid"/>, or null when its hook has none.</summary>
    public static LedHook Open(int pid)
    {
        MemoryMappedFile map = null;
        MemoryMappedViewAccessor view = null;
        try
        {
            map = MemoryMappedFile.OpenExisting(MapName(pid), MemoryMappedFileRights.ReadWrite);
            view = map.CreateViewAccessor(0, Size, MemoryMappedFileAccess.ReadWrite);
            if (view.ReadUInt32(0) == Magic && view.ReadUInt32(4) == Version)
                return new LedHook(pid, map, view);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        view?.Dispose();
        map?.Dispose();
        return null;
    }

    public State Current => (State)_view.ReadInt32(StateAt);

    /// <summary>True while the game has no LED board and the hook answers in its place.</summary>
    public bool Standin => _view.ReadInt32(StandinAt) != 0;

    /// <summary>True when the DLL knows the "open" part of the layout.</summary>
    public bool SupportsOpen => Has(FeatureOpen);

    /// <summary>False for a layout with keys the DLL of an older XRCade does not know.</summary>
    public bool Supports(LedLayout layout) =>
        (layout.When == null || Has(FeatureWhen)) && (layout.Open == null || Has(FeatureOpen));

    /// <summary>
    /// Asks for the frames of <paramref name="layout"/>. False when the game's hook already follows
    /// another function: it stays there until the game ends.
    /// </summary>
    public bool Request(LedLayout layout)
    {
        byte[] module = Fixed(Encoding.Unicode.GetBytes(layout.Module), (MaxModule + 1) * 2);
        byte[] function = Fixed(Encoding.ASCII.GetBytes(layout.Function), MaxFunction + 1);
        byte[] openFunction = Fixed(Encoding.ASCII.GetBytes(layout.Open?.Function ?? ""), MaxFunction + 1);
        if (Current is State.Hooked or State.BadBuffer)
        {
            if (!(Holds(ModuleAt, module) && Holds(FunctionAt, function)))
                return false;
            if (layout.Open != null && (_view.ReadByte(ArgumentAt + 3) & 1) != 0 && !Holds(OpenFunctionAt, openFunction))
                return false;
        }
        var when = layout.When;
        // An older DLL reads this as one number and refuses it when there is a condition.
        int argument = when == null ? layout.Argument - 1 : layout.Argument - 1 | when.Argument << 8 | when.Bits << 16;
        _view.Write(ArgumentAt, layout.Open == null ? argument : argument | 1 << 24);
        _view.Write(WhenValueAt, when?.Value ?? 0);
        _view.Write(OffsetAt, layout.Offset);
        _view.Write(BytesAt, layout.Bytes);
        _view.WriteArray(ModuleAt, module, 0, module.Length);
        _view.WriteArray(FunctionAt, function, 0, function.Length);
        _view.Write(OpenResultAt, layout.Open?.Result ?? 0);
        _view.WriteArray(OpenFunctionAt, openFunction, 0, openFunction.Length);
        using var requested = EventWaitHandle.OpenExisting(MapName(_pid) + "-request");
        requested.Set();
        return true;
    }
#pragma warning restore CA1416

    /// <summary>What the copy costs the game: frames, microseconds per frame and the slowest one.</summary>
    public (long Calls, double AverageUs, double WorstUs) Cost()
    {
        double us = 1e6 / System.Diagnostics.Stopwatch.Frequency;
        long calls = _view.ReadInt64(CallsAt);
        return (calls, calls == 0 ? 0 : _view.ReadInt64(TotalTicksAt) * us / calls, _view.ReadInt64(WorstTicksAt) * us);
    }

    private static byte[] Fixed(byte[] text, int size)
    {
        Array.Resize(ref text, size);
        return text;
    }

    private bool Has(uint feature) => (_view.ReadUInt32(FeaturesAt) & feature) != 0;

    private bool Holds(int at, byte[] expected)
    {
        var now = new byte[expected.Length];
        _view.ReadArray(at, now, 0, now.Length);
        return now.AsSpan().SequenceEqual(expected);
    }

    public void Dispose()
    {
        _view.Dispose();
        _map.Dispose();
    }
}
