using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace GamePauseTests;

internal static class ProcessTools
{
    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private const string GuardName = "xrcade_game_guard.exe";

    public static bool TryFindGuard(int parentPid, int waitMs, out Process guard)
    {
        guard = null;
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds <= waitMs)
        {
            foreach (ProcessEntry entry in Snapshot())
            {
                if (entry.ParentPid != parentPid
                    || !entry.Name.Equals(GuardName, StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    Process process = Process.GetProcessById((int)entry.Pid);
                    if (!process.HasExited)
                    {
                        guard = process;
                        return true;
                    }
                    process.Dispose();
                }
                catch (Exception) { }
            }
            Thread.Sleep(5);
        }
        return false;
    }

    public static bool WaitExit(int pid, int waitMs)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return process.WaitForExit(waitMs);
        }
        catch (Exception)
        {
            return true;
        }
    }

    public static bool IsAlive(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static bool TryCreationTime(int pid, out ulong creation)
    {
        creation = 0;
        if (pid <= 0)
            return false;
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero)
            return false;
        try
        {
            return CreationTime(handle, out creation);
        }
        finally { CloseHandle(handle); }
    }

    public static bool KillIfCreation(int pid, ulong creation)
    {
        if (pid <= 0 || creation == 0)
            return false;
        IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | 0x0001 | 0x00100000, false, pid);
        if (handle == IntPtr.Zero)
            return false;
        try
        {
            if (!CreationTime(handle, out ulong actual) || actual != creation)
                return false;
            if (WaitForSingleObject(handle, 0) != 0x102)
                return false;
            if (!TerminateProcess(handle, 1))
                return false;
            WaitForSingleObject(handle, 2000);
            return true;
        }
        catch (Exception) { return false; }
        finally { CloseHandle(handle); }
    }

    public static bool TryStartDebugged(out int pid, out IntPtr process, out IntPtr thread)
    {
        const uint CREATE_NO_WINDOW = 0x08000000;
        const uint DEBUG_ONLY_THIS_PROCESS = 0x00000002;
        pid = 0;
        process = IntPtr.Zero;
        thread = IntPtr.Zero;
        string exe = Environment.ProcessPath;
        var command = new StringBuilder($"\"{exe}\" --exit");
        var startup = new STARTUPINFOW { cb = (uint)Marshal.SizeOf<STARTUPINFOW>() };
        if (!CreateProcessW(exe, command, IntPtr.Zero, IntPtr.Zero, false,
                CREATE_NO_WINDOW | DEBUG_ONLY_THIS_PROCESS, IntPtr.Zero, null, ref startup, out PROCESS_INFORMATION info))
            return false;
        pid = (int)info.dwProcessId;
        process = info.hProcess;
        thread = info.hThread;
        return true;
    }

    public static void Terminate(IntPtr process, IntPtr thread)
    {
        if (process != IntPtr.Zero)
        {
            TerminateProcess(process, 1);
            WaitForSingleObject(process, 2000);
            CloseHandle(process);
        }
        if (thread != IntPtr.Zero)
            CloseHandle(thread);
    }

    private static List<ProcessEntry> Snapshot()
    {
        var result = new List<ProcessEntry>();
        IntPtr snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == new IntPtr(-1))
            return result;
        try
        {
            var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snapshot, ref entry))
            {
                do
                {
                    result.Add(new ProcessEntry(entry.th32ProcessID, entry.th32ParentProcessID, entry.szExeFile));
                } while (Process32NextW(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return result;
    }

    private static bool CreationTime(IntPtr process, out ulong creation)
    {
        creation = 0;
        if (!GetProcessTimes(process, out FILETIME created, out _, out _, out _))
            return false;
        creation = ((ulong)created.High << 32) | created.Low;
        return true;
    }

    private readonly record struct ProcessEntry(uint Pid, uint ParentPid, string Name);

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint Low;
        public uint High;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFOW
    {
        public uint cb;
        public string lpReserved;
        public string lpDesktop;
        public string lpTitle;
        public uint dwX;
        public uint dwY;
        public uint dwXSize;
        public uint dwYSize;
        public uint dwXCountChars;
        public uint dwYCountChars;
        public uint dwFillAttribute;
        public uint dwFlags;
        public ushort wShowWindow;
        public ushort cbReserved2;
        public IntPtr lpReserved2;
        public IntPtr hStdInput;
        public IntPtr hStdOutput;
        public IntPtr hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess;
        public IntPtr hThread;
        public uint dwProcessId;
        public uint dwThreadId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32W entry);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessW(string applicationName, StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint creationFlags,
        IntPtr environment, string currentDirectory, ref STARTUPINFOW startup, out PROCESS_INFORMATION info);

    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(IntPtr process, uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr process, out FILETIME creation, out FILETIME exit,
        out FILETIME kernel, out FILETIME user);
}
