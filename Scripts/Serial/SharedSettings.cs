using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Xrcade.Serial;

/// <summary>
/// Shared memory that tells the hook DLL the .ini values a served port needs
/// (native/serial_hook/src/settings_text.h): UTF-8 "Section/Key=Value\n" lines, 4096 bytes, zero
/// terminated. It exists as long as this object, before the claim event.
/// </summary>
internal sealed class SharedSettings : IDisposable
{
    public const int Size = 4096;

    private IntPtr _mapping, _view;

    public SharedSettings(string name)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        // Like the pipe: readable by the game whether or not it or XRCade runs elevated.
        string sddl = $"D:(A;;GA;;;{WindowsIdentity.GetCurrent().User})(A;;GA;;;BA)";
        if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out var sd, IntPtr.Zero)) throw new Win32Exception();
        try
        {
            var sa = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), lpSecurityDescriptor = sd };
            _mapping = CreateFileMappingW(new IntPtr(-1), ref sa, PAGE_READWRITE, 0, Size, name);
            if (_mapping == IntPtr.Zero) throw new Win32Exception();
        }
        finally { LocalFree(sd); }
        _view = MapViewOfFile(_mapping, FILE_MAP_WRITE, 0, 0, (UIntPtr)Size);
        if (_view == IntPtr.Zero)
        {
            var e = new Win32Exception();
            CloseHandle(_mapping);
            throw e;
        }
        Marshal.WriteByte(_view, 0, 0);
    }

    public void Write(string[] entries)
    {
        if (_view == IntPtr.Zero) return;
        int used = 0;
        foreach (var entry in entries ?? Array.Empty<string>())
        {
            if (string.IsNullOrEmpty(entry) || entry.Contains('\n') || entry.Contains('\r')) continue;
            var line = Encoding.UTF8.GetBytes(entry + "\n");
            if (used + line.Length > Size - 1) break;
            Marshal.Copy(line, 0, _view + used, line.Length);
            used += line.Length;
        }
        Marshal.WriteByte(_view, used, 0);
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
