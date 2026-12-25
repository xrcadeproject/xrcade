using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace Xrcade.Serial;

/// <summary>Finds game processes and loads the serial hook DLL into them (CreateRemoteThread + LoadLibraryW).</summary>
internal static class SerialHookInjector
{
    public enum Outcome
    {
        /// <summary>The DLL is now loaded.</summary>
        Injected,
        /// <summary>The DLL was loaded before (e.g. XRCade restarted while the game kept running).</summary>
        AlreadyLoaded,
        /// <summary>The process is still starting (kernel32 not mapped yet); try again shortly.</summary>
        NotReady,
        /// <summary>Injection failed; the message says why.</summary>
        Failed,
        /// <summary>The process can never be hooked by this DLL (32-bit).</summary>
        Unsupported,
    }

    public readonly record struct GameProcess(int Pid, string Exe, long CreationTime);

    /// <summary>Running processes whose lower-case executable name is in <paramref name="exeNames"/>.</summary>
    public static List<GameProcess> Find(ICollection<string> exeNames)
    {
        var found = new List<GameProcess>();
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == INVALID_HANDLE_VALUE) return found;
        try
        {
            var pe = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            for (bool ok = Process32FirstW(snap, ref pe); ok; ok = Process32NextW(snap, ref pe))
            {
                var exe = pe.szExeFile.ToLowerInvariant();
                if (exeNames.Contains(exe)) found.Add(new GameProcess((int)pe.th32ProcessID, exe, CreationTime((int)pe.th32ProcessID)));
            }
        }
        finally { CloseHandle(snap); }
        return found;
    }

    /// <summary>Process creation time (FILETIME ticks), 0 when unknown. Tells a restarted game from a reused pid.</summary>
    public static long CreationTime(int pid)
    {
        IntPtr proc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (proc == IntPtr.Zero) return 0;
        try { return GetProcessTimes(proc, out long c, out _, out _, out _) ? c : 0; }
        finally { CloseHandle(proc); }
    }

    public static double AgeSeconds(long creationTime) =>
        creationTime == 0 ? -1 : (DateTime.UtcNow.ToFileTimeUtc() - creationTime) / 1e7;

    /// <summary>Loads <paramref name="dllPath"/> into process <paramref name="pid"/>.</summary>
    public static Outcome Inject(int pid, string dllPath, out string message)
    {
        message = "";
        string dllName = Path.GetFileName(dllPath);
        switch (ModuleState(pid, dllName))
        {
            case Modules.NotReady:
                message = "process still starting";
                return Outcome.NotReady;
            case Modules.HookLoaded:
                return Outcome.AlreadyLoaded;
        }

        IntPtr proc = OpenProcess(PROCESS_CREATE_THREAD | PROCESS_QUERY_INFORMATION | PROCESS_VM_OPERATION |
                                  PROCESS_VM_WRITE | PROCESS_VM_READ, false, pid);
        if (proc == IntPtr.Zero)
        {
            message = $"OpenProcess failed: {LastError()} (run XRCade as administrator if the game runs elevated)";
            return Outcome.Failed;
        }
        IntPtr remote = IntPtr.Zero;
        try
        {
            if (IsWow64Process(proc, out bool wow) && wow)
            {
                message = "the game is a 32-bit process; the serial hook is 64-bit only. Use the ComPort transport (com0com) for this game";
                return Outcome.Unsupported;
            }

            byte[] path = System.Text.Encoding.Unicode.GetBytes(dllPath + "\0");
            remote = VirtualAllocEx(proc, IntPtr.Zero, (UIntPtr)path.Length, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE);
            if (remote == IntPtr.Zero)
            {
                message = $"VirtualAllocEx failed: {LastError()}";
                return Outcome.Failed;
            }
            if (!WriteProcessMemory(proc, remote, path, (UIntPtr)path.Length, out _))
            {
                message = $"WriteProcessMemory failed: {LastError()}";
                return Outcome.Failed;
            }
            // kernel32 is mapped at the same address in every 64-bit process of this boot session.
            IntPtr loadLibrary = GetProcAddress(GetModuleHandleW("kernel32.dll"), "LoadLibraryW");
            IntPtr thread = CreateRemoteThread(proc, IntPtr.Zero, UIntPtr.Zero, loadLibrary, remote, 0, out _);
            if (thread == IntPtr.Zero)
            {
                message = $"CreateRemoteThread failed: {LastError()}";
                return Outcome.Failed;
            }
            try
            {
                if (WaitForSingleObject(thread, 15000) != 0)
                {
                    message = "LoadLibraryW did not return within 15 s";
                    remote = IntPtr.Zero; // the target may still read the string: leak it rather than free it
                    return Outcome.Failed;
                }
            }
            finally { CloseHandle(thread); }
            // The thread exit code is only the low 32 bits of the module handle: check the module list instead.
            if (ModuleState(pid, dllName) == Modules.HookLoaded) return Outcome.Injected;
            message = "LoadLibraryW failed in the game (DLL blocked or missing dependency)";
            return Outcome.Failed;
        }
        finally
        {
            if (remote != IntPtr.Zero) VirtualFreeEx(proc, remote, UIntPtr.Zero, MEM_RELEASE);
            CloseHandle(proc);
        }
    }

    private enum Modules { NotReady, Ready, HookLoaded, Unknown }

    private static Modules ModuleState(int pid, string dllName)
    {
        IntPtr snap = IntPtr.Zero;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE, (uint)pid);
            if (snap != INVALID_HANDLE_VALUE || Marshal.GetLastWin32Error() != ERROR_BAD_LENGTH) break;
        }
        if (snap == INVALID_HANDLE_VALUE)
        {
            // ERROR_PARTIAL_COPY / ERROR_BAD_LENGTH while the game's loader initialises; anything else
            // (access denied...) is reported by OpenProcess below.
            int e = Marshal.GetLastWin32Error();
            return e == ERROR_PARTIAL_COPY || e == ERROR_BAD_LENGTH ? Modules.NotReady : Modules.Unknown;
        }
        try
        {
            bool kernel32 = false;
            var me = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
            for (bool ok = Module32FirstW(snap, ref me); ok; ok = Module32NextW(snap, ref me))
            {
                if (string.Equals(me.szModule, dllName, StringComparison.OrdinalIgnoreCase)) return Modules.HookLoaded;
                if (string.Equals(me.szModule, "kernel32.dll", StringComparison.OrdinalIgnoreCase)) kernel32 = true;
            }
            return kernel32 ? Modules.Ready : Modules.NotReady;
        }
        finally { CloseHandle(snap); }
    }

    private static string LastError()
    {
        int e = Marshal.GetLastWin32Error();
        return $"{new Win32Exception(e).Message} ({e})";
    }

    // ---- Win32 ---------------------------------------------------------------------------------

    private static readonly IntPtr INVALID_HANDLE_VALUE = new(-1);
    private const uint TH32CS_SNAPPROCESS = 0x2, TH32CS_SNAPMODULE = 0x8;
    private const int ERROR_BAD_LENGTH = 24, ERROR_PARTIAL_COPY = 299;
    private const uint PROCESS_CREATE_THREAD = 0x2, PROCESS_VM_OPERATION = 0x8, PROCESS_VM_READ = 0x10,
        PROCESS_VM_WRITE = 0x20, PROCESS_QUERY_INFORMATION = 0x400, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000, PAGE_READWRITE = 0x4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MODULEENTRY32W
    {
        public uint dwSize, th32ModuleID, th32ProcessID, GlblcntUsage, ProccntUsage;
        public IntPtr modBaseAddr;
        public uint modBaseSize;
        public IntPtr hModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szModule;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExePath;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W pe);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W pe);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool Module32FirstW(IntPtr snap, ref MODULEENTRY32W me);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool Module32NextW(IntPtr snap, ref MODULEENTRY32W me);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool IsWow64Process(IntPtr proc, out bool wow64);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessTimes(IntPtr proc, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr VirtualAllocEx(IntPtr proc, IntPtr addr, UIntPtr size, uint type, uint protect);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFreeEx(IntPtr proc, IntPtr addr, UIntPtr size, uint type);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool WriteProcessMemory(IntPtr proc, IntPtr addr, byte[] data, UIntPtr size, out UIntPtr written);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateRemoteThread(IntPtr proc, IntPtr attrs, UIntPtr stack, IntPtr start, IntPtr param, uint flags, out uint tid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
}
