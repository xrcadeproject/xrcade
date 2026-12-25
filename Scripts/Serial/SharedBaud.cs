using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Xrcade.Serial;

/// <summary>
/// Shared memory that tells the hook DLL the experimental baud override of one port
/// (native/serial_hook/src/baud_config.h). It exists as long as this object; the DLL sees changes at once.
/// </summary>
internal sealed class SharedBaud : IDisposable
{
    /// <summary>Range the DLL accepts for pacing a served port.</summary>
    public const int MinPaced = 50, MaxPaced = 20_000_000;

    private const uint Magic = 0x31425358; // "XSB1"
    private IntPtr _mapping, _view;

    public SharedBaud(string name)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        // Like the pipe: readable by the game whether or not it or XRCade runs elevated.
        string sddl = $"D:(A;;GA;;;{WindowsIdentity.GetCurrent().User})(A;;GA;;;BA)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out var sd, IntPtr.Zero)) throw new Win32Exception();
        try
        {
            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = sd };
            _mapping = CreateFileMappingW(new IntPtr(-1), ref sa, PAGE_READWRITE, 0, 8, name);
            if (_mapping == IntPtr.Zero) throw new Win32Exception();
        }
        finally { LocalFree(sd); }
        _view = MapViewOfFile(_mapping, FILE_MAP_WRITE, 0, 0, 8);
        if (_view == IntPtr.Zero)
        {
            var e = new Win32Exception();
            CloseHandle(_mapping);
            throw e;
        }
        Marshal.WriteInt32(_view, 0, unchecked((int)Magic));
    }

    /// <summary>The override, 0 = off.</summary>
    public int Value
    {
        set { if (_view != IntPtr.Zero) Marshal.WriteInt32(_view, 4, value); }
    }

    public void Dispose()
    {
        if (_view == IntPtr.Zero) return;
        UnmapViewOfFile(_view);
        CloseHandle(_mapping);
        _view = _mapping = IntPtr.Zero;
    }

    private const uint PAGE_READWRITE = 0x4, FILE_MAP_WRITE = 0x2;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl, uint revision, out IntPtr sd, IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateFileMappingW(IntPtr file, ref SECURITY_ATTRIBUTES sa, uint protect, uint sizeHigh, uint sizeLow, string name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr MapViewOfFile(IntPtr mapping, uint access, uint offsetHigh, uint offsetLow, UIntPtr size);
    [DllImport("kernel32.dll")] private static extern bool UnmapViewOfFile(IntPtr view);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr p);
}
