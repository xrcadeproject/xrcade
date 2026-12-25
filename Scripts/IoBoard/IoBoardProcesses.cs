using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Xrcade.Serial;

namespace Xrcade.IoBoard;

/// <summary>
/// Finds the processes that may read a game's I/O board. Often that is not the game but a helper that the
/// same batch file started, so programs from the same start count too, and nothing else.
/// </summary>
internal static class IoBoardProcesses
{
    public readonly record struct Entry(int Pid, int Parent, string Exe);
    public readonly record struct Candidate(int Pid, string Exe, long CreationTime);

    /// <summary>Programs that were started further apart do not belong together.</summary>
    private static readonly long SameStart = TimeSpan.FromMinutes(5).Ticks;

    /// <summary>A service often starts some seconds before its game. Until then nothing shows whose service it is.</summary>
    private static readonly long Settled = TimeSpan.FromSeconds(10).Ticks;

    /// <summary>Everything the user starts descends from these, so having them in common says nothing.</summary>
    private static readonly HashSet<string> Desktop = new()
    {
        "explorer.exe", "services.exe", "svchost.exe", "winlogon.exe", "wininit.exe", "userinit.exe", "sihost.exe", "runtimebroker.exe",
    };

    /// <summary>The processes to try, best first. Empty while the game is not running.</summary>
    /// <param name="ioProgram">The user's choice; empty: look for it.</param>
    public static List<Candidate> Find(string game, string ioProgram)
    {
        var all = Snapshot();
        var found = new List<Candidate>();
        if (ioProgram.Length > 0)
        {
            found.AddRange(all.Values.Where(p => p.Exe == ioProgram).Select(ToCandidate).OrderByDescending(c => c.CreationTime));
            return found;
        }
        // A loader may start the game through a short-lived process of the same name: the newest is the game.
        var main = all.Values.Where(p => p.Exe == game).Select(ToCandidate).OrderByDescending(c => c.CreationTime).FirstOrDefault();
        if (main.Pid == 0 || main.CreationTime == 0)
            return found;
        found.Add(main);
        found.AddRange(Related(main, all, new Facts(SerialHookInjector.CreationTime, FolderOf), DateTime.UtcNow.ToFileTimeUtc()));
        return found;
    }

    /// <summary>What Windows tells about a process, each asked once.</summary>
    internal sealed class Facts
    {
        private readonly Func<int, long> _created;
        private readonly Func<int, string> _folder;
        private readonly Dictionary<int, long> _times = new();
        private readonly Dictionary<int, string> _folders = new();

        public Facts(Func<int, long> created, Func<int, string> folder)
        {
            _created = created;
            _folder = folder;
        }

        public long Created(int pid) => _times.TryGetValue(pid, out long time) ? time : _times[pid] = _created(pid);
        public string Folder(int pid) => _folders.TryGetValue(pid, out string folder) ? folder : _folders[pid] = _folder(pid);
    }

    /// <summary>
    /// The helpers that may belong to the game, best first: from its own folder, then from the same start, then
    /// from beside its folder. The last kind may be the helper of another game, see <see cref="OfAnother"/>.
    /// </summary>
    internal static List<Candidate> Related(Candidate main, Dictionary<int, Entry> all, Facts facts, long now)
    {
        var starters = Starters(all, main.Pid, facts);
        string folder = facts.Folder(main.Pid);
        bool Own(int pid) => SameFolder(folder, facts.Folder(pid)) || Starters(all, pid, facts).Overlaps(starters);

        var own = new List<Candidate>();
        var beside = new List<Candidate>();
        foreach (var process in all.Values)
        {
            if (process.Pid == main.Pid || process.Pid == Environment.ProcessId || process.Exe == main.Exe || Desktop.Contains(process.Exe))
                continue;
            long created = facts.Created(process.Pid);
            if (created == 0 || Math.Abs(created - main.CreationTime) > SameStart)
                continue;
            string itsFolder = facts.Folder(process.Pid);
            if (itsFolder.Length == 0 || IsSystem(itsFolder))
                continue;
            var candidate = new Candidate(process.Pid, process.Exe, created);
            if (Own(process.Pid))
                own.Add(candidate);
            else if (SameTree(folder, itsFolder) && now - created >= Settled && !OfAnother(process.Pid, all, facts, Own))
                beside.Add(candidate);
        }
        // One launcher may have started two games: then the nearer folder decides.
        var sorted = own.OrderByDescending(c => SameFolder(folder, facts.Folder(c.Pid)))
            .ThenByDescending(c => CommonLevels(Levels(folder), Levels(facts.Folder(c.Pid))))
            .ThenBy(c => Math.Abs(c.CreationTime - main.CreationTime)).ToList();
        sorted.AddRange(beside.OrderBy(c => Math.Abs(c.CreationTime - main.CreationTime)));
        return sorted;
    }

    /// <summary>
    /// True when a program that is not part of this game runs in the helper's folder or was started together
    /// with the helper. What started the helper, and what the helper started, says nothing.
    /// </summary>
    private static bool OfAnother(int helper, Dictionary<int, Entry> all, Facts facts, Func<int, bool> own)
    {
        var starters = Starters(all, helper, facts);
        string folder = facts.Folder(helper);
        foreach (var other in all.Values)
        {
            if (starters.Contains(other.Pid) || other.Pid == Environment.ProcessId || Desktop.Contains(other.Exe))
                continue;
            string itsFolder = facts.Folder(other.Pid);
            if (itsFolder.Length == 0 || IsSystem(itsFolder))
                continue;
            var itsStarters = Starters(all, other.Pid, facts);
            if (!itsStarters.Contains(helper) && (SameFolder(folder, itsFolder) || itsStarters.Overlaps(starters)) && !own(other.Pid))
                return true;
        }
        return false;
    }

    /// <summary>False once it ended, even if somebody still holds a handle to it.</summary>
    public static bool IsRunning(Candidate process)
    {
        IntPtr handle = OpenProcess(QueryLimited | Synchronize, false, process.Pid);
        if (handle == IntPtr.Zero)
            return false;
        try { return WaitForSingleObject(handle, 0) != 0 && SerialHookInjector.CreationTime(process.Pid) == process.CreationTime; }
        finally { CloseHandle(handle); }
    }

    /// <summary>The process itself and what started it, as far back as the same start goes.</summary>
    private static HashSet<int> Starters(Dictionary<int, Entry> all, int process, Facts facts)
    {
        var chain = new HashSet<int> { process };
        long first = facts.Created(process), time = first;
        int pid = process;
        while (all.TryGetValue(pid, out var entry) && all.TryGetValue(entry.Parent, out var parent)
               && !Desktop.Contains(parent.Exe) && parent.Pid != Environment.ProcessId)
        {
            long started = facts.Created(parent.Pid);
            // A parent that is younger than its child only got the number of the real one.
            if (started == 0 || started > time || first - started > SameStart || !chain.Add(parent.Pid))
                break;
            time = started;
            pid = parent.Pid;
        }
        return chain;
    }

    /// <summary>
    /// True when a helper in the second folder can belong to a game in the first: the same folder, or one
    /// beside or above it inside a folder that is specific enough to be the game's.
    /// </summary>
    internal static bool SameTree(string game, string helper)
    {
        if (game.Length == 0 || helper.Length == 0)
            return false;
        string[] left = Levels(game), right = Levels(helper);
        int common = CommonLevels(left, right);
        if (common == left.Length && common == right.Length)
            return true;
        // Drive and two folders; below the user's own folder and the program folders one more level each.
        int needed = 3;
        if (left.Length > 1 && left[1].Equals("Users", StringComparison.OrdinalIgnoreCase)) needed = 5;
        else if (left.Length > 1 && left[1].StartsWith("Program Files", StringComparison.OrdinalIgnoreCase)) needed = 4;
        return common >= needed && right.Length - common <= 1;
    }

    private static string[] Levels(string folder) => folder.Split('\\', StringSplitOptions.RemoveEmptyEntries);

    private static int CommonLevels(string[] left, string[] right)
    {
        int common = 0;
        while (common < left.Length && common < right.Length && string.Equals(left[common], right[common], StringComparison.OrdinalIgnoreCase))
            common++;
        return common;
    }

    private static bool SameFolder(string left, string right) => left.Length > 0 && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool IsSystem(string folder) =>
        (folder + "\\").StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the process has loaded the Windows DLLs that find USB input devices. Without them it cannot use the board.</summary>
    public static bool CanSearchDevices(int pid)
    {
        IntPtr snap = CreateToolhelp32Snapshot(SnapModules, (uint)pid);
        if (snap == Invalid)
            return false;
        try
        {
            var module = new ModuleEntry { Size = (uint)Marshal.SizeOf<ModuleEntry>() };
            for (bool ok = Module32FirstW(snap, ref module); ok; ok = Module32NextW(snap, ref module))
            {
                if (module.Name.Equals("hid.dll", StringComparison.OrdinalIgnoreCase) || module.Name.Equals("setupapi.dll", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }
        finally { CloseHandle(snap); }
    }

    private static Candidate ToCandidate(Entry entry) => new(entry.Pid, entry.Exe, SerialHookInjector.CreationTime(entry.Pid));

    private static Dictionary<int, Entry> Snapshot()
    {
        var all = new Dictionary<int, Entry>();
        IntPtr snap = CreateToolhelp32Snapshot(SnapProcesses, 0);
        if (snap == Invalid)
            return all;
        try
        {
            var process = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (bool ok = Process32FirstW(snap, ref process); ok; ok = Process32NextW(snap, ref process))
                all[(int)process.Pid] = new Entry((int)process.Pid, (int)process.Parent, process.Exe.ToLowerInvariant());
        }
        finally { CloseHandle(snap); }
        return all;
    }

    internal static string FolderOf(int pid)
    {
        IntPtr process = OpenProcess(QueryLimited, false, pid);
        if (process == IntPtr.Zero)
            return "";
        try
        {
            var path = new StringBuilder(1024);
            int length = path.Capacity;
            return QueryFullProcessImageNameW(process, 0, path, ref length) ? Path.GetDirectoryName(path.ToString()) ?? "" : "";
        }
        finally { CloseHandle(process); }
    }

    // ---- Win32 -------------------------------------------------------------

    private static readonly IntPtr Invalid = new(-1);
    private const uint SnapProcesses = 0x2, SnapModules = 0x8, QueryLimited = 0x1000, Synchronize = 0x100000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Pid;
        public IntPtr Heap;
        public uint Module, Threads, Parent;
        public int Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Exe;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ModuleEntry
    {
        public uint Size, Id, Pid, GlobalUsage, Usage;
        public IntPtr Address;
        public uint Bytes;
        public IntPtr Handle;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snap, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snap, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Module32FirstW(IntPtr snap, ref ModuleEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Module32NextW(IntPtr snap, ref ModuleEntry entry);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder path, ref int length);
}
