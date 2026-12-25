using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Xrcade.GameState;

/// <summary>Reads the memory of a running program. It is opened for reading only, nothing is ever written.</summary>
public sealed partial class ProcessMemory : IDisposable
{
    private const uint ReadAccess = 0x0010 | 0x0400; // PROCESS_VM_READ | PROCESS_QUERY_INFORMATION

    public int ProcessId { get; }

    private readonly SafeProcessHandle _handle;

    /// <exception cref="Win32Exception">The program cannot be read, for example because it runs as administrator.</exception>
    public ProcessMemory(int processId)
    {
        ProcessId = processId;
        _handle = OpenProcess(ReadAccess, false, processId);
        if (_handle.IsInvalid)
            throw new Win32Exception();
    }

    /// <summary>Address and size of a loaded DLL or of the program itself; (0, 0) when it is not loaded.</summary>
    public (long Start, int Size) Module(string name)
    {
        try
        {
            using var process = Process.GetProcessById(ProcessId);
            var module = process.Modules.Cast<ProcessModule>()
                .FirstOrDefault(m => string.Equals(m.ModuleName, name, StringComparison.OrdinalIgnoreCase));
            return module == null ? (0, 0) : (module.BaseAddress, module.ModuleMemorySize);
        }
        // It just ended, or is only starting.
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { return (0, 0); }
    }

    /// <summary>False when part of the range cannot be read; the buffer is then not usable.</summary>
    public unsafe bool TryRead(long address, Span<byte> into)
    {
        if (address < 0x10000)
            return false;
        fixed (byte* buffer = into)
            return ReadProcessMemory(_handle, (nint)address, buffer, into.Length, out nint read) && read == into.Length;
    }

    /// <summary>The value at an address, zero when it cannot be read.</summary>
    public T Read<T>(long address) where T : unmanaged
    {
        Span<byte> bytes = stackalloc byte[Unsafe.SizeOf<T>()];
        return TryRead(address, bytes) ? MemoryMarshal.Read<T>(bytes) : default;
    }

    public long Pointer(long address) => Read<long>(address);

    /// <summary>ASCII text up to its zero byte; "" when it cannot be read or is longer than the limit.</summary>
    public string Text(long address, int limit = 128)
    {
        Span<byte> bytes = stackalloc byte[limit];
        // The text may end just before memory that cannot be read.
        int length = Math.Min(limit, 0x1000 - (int)(address & 0xFFF));
        if (!TryRead(address, bytes[..length]) || (bytes[..length].IndexOf((byte)0) < 0 && !TryRead(address, bytes)))
            return "";
        int end = bytes.IndexOf((byte)0);
        return end < 0 ? "" : Encoding.ASCII.GetString(bytes[..end]);
    }

    public void Dispose() => _handle.Dispose();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool ReadProcessMemory(SafeProcessHandle process, nint address, byte* buffer, nint size, out nint read);
}
