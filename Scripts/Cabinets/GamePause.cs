using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace Xrcade.Cabinets;

/// <summary>
/// Stops and continues a whole game program, with a small guard that resumes it if XRCade ends.
/// Calls return at once; one background queue applies the last wish of each process in order.
/// </summary>
public static class GamePause
{
    private const uint PROCESS_SUSPEND_RESUME = 0x0800;
    private const uint PROCESS_QUERY_INFORMATION = 0x0400;
    private const uint SYNCHRONIZE = 0x00100000;
    private const uint TOKEN_QUERY = 0x0008;
    private const int TokenUser = 1;
    private const uint WaitObject0 = 0;
    private const uint WaitTimeout = 0x102;
    private const int GuardReadyTimeoutMs = 5000;
    private const int GuardPollMs = 5;
    private const int GuardExitWaitMs = 2000;

    private static readonly object QueueLock = new();
    private static readonly object NativeLock = new();
    private static readonly Queue<Wish> Queue = new();
    private static readonly Dictionary<int, long> Latest = new();
    private static readonly Dictionary<int, PausedProcess> Paused = new();
    private static readonly AutoResetEvent Wake = new(false);
    private static readonly string GuardPath = FindGuardPath();
    private static long _sequence;
    private static volatile bool _shuttingDown;

    static GamePause()
    {
        AppDomain.CurrentDomain.ProcessExit += (_, _) => ContinueEverythingNow();
        AppDomain.CurrentDomain.UnhandledException += (_, _) => ContinueEverythingNow();
        var worker = new Thread(Work)
        {
            IsBackground = true,
            Name = "Xrcade game pause",
        };
        worker.Start();
    }

    /// <summary>
    /// Stops the process once its guard is ready. Empty when accepted, or a short reason why not.
    /// </summary>
    public static string Pause(int processId)
    {
        if (_shuttingDown)
            return "XRCade is stopping.";
        if (!TryOpenTarget(processId, out IntPtr handle, out long creation, out string problem))
            return problem;
        CloseHandle(handle);
        if (GuardianIsMissing(GuardPath))
            return "The pause guard is missing.";
        if (EnsurePauseMap(processId, creation) == null)
            return "The pause state cannot be created.";
        lock (QueueLock)
        {
            long sequence = ++_sequence;
            Latest[processId] = sequence;
            Queue.Enqueue(new Wish(processId, true, creation, sequence));
            Wake.Set();
        }
        return "";
    }

    /// <summary>Continues the process if this pause stopped it. Empty when accepted.</summary>
    public static string Continue(int processId)
    {
        if (processId <= 0)
            return "No process id.";
        lock (QueueLock)
        {
            long sequence = ++_sequence;
            Latest[processId] = sequence;
            Queue.Enqueue(new Wish(processId, false, 0, sequence));
            Wake.Set();
        }
        return "";
    }

    /// <summary>Continues every process this pause stopped and drops pending pauses.</summary>
    public static string ContinueAll()
    {
        lock (QueueLock)
        {
            lock (NativeLock)
            {
                var ids = new HashSet<int>(Paused.Keys);
                foreach (int id in Latest.Keys)
                    ids.Add(id);
                if (ids.Count == 0)
                    return "";
                long sequence = ++_sequence;
                foreach (int id in ids)
                {
                    Latest[id] = sequence;
                    Queue.Enqueue(new Wish(id, false, 0, sequence));
                }
                Wake.Set();
            }
        }
        return "";
    }

    /// <summary>Whether the process is stopped by this pause now.</summary>
    public static bool IsPaused(int processId)
    {
        if (processId <= 0)
            return false;
        lock (NativeLock)
        {
            return Paused.TryGetValue(processId, out PausedProcess entry) && entry.Stopped
                && WaitForSingleObject(entry.ProcessHandle, 0) == WaitTimeout;
        }
    }

    private static void Work()
    {
        while (true)
        {
            Wish wish = default;
            bool hasWish = false;
            lock (QueueLock)
            {
                while (Queue.Count > 0)
                {
                    Wish next = Queue.Dequeue();
                    if (Latest.TryGetValue(next.ProcessId, out long latest) && latest != next.Sequence)
                        continue;
                    wish = next;
                    hasWish = true;
                    break;
                }
            }
            if (hasWish)
            {
                try
                {
                    if (wish.Pause)
                        ApplyPause(wish);
                    else
                        ApplyContinue(wish);
                }
                catch (Exception)
                {
                    // A failing target must not stop the queue or leave XRCade holding other games.
                }
                lock (QueueLock)
                {
                    if (Latest.TryGetValue(wish.ProcessId, out long latest) && latest == wish.Sequence)
                        Latest.Remove(wish.ProcessId);
                }
                continue;
            }
            try
            {
                MonitorProcesses();
            }
            catch (Exception)
            {
                // Process handles can disappear between checks; the next pass cleans them.
            }
            Wake.WaitOne(25);
        }
    }

    private static bool IsLatest(Wish wish)
    {
        lock (QueueLock)
            return !_shuttingDown && Latest.TryGetValue(wish.ProcessId, out long latest) && latest == wish.Sequence;
    }

    private static void ApplyPause(Wish wish)
    {
        if (!IsLatest(wish))
            return;
        IntPtr handle = IntPtr.Zero;
        Process guard = null;
        EventWaitHandle readyEvent = null;
        EventWaitHandle exitEvent = null;
        bool adopted = false;
        try
        {
            if (!TryOpenTarget(wish.ProcessId, out handle, out long creation, out _)
                || creation != wish.CreationTime)
                return;

            PausedProcess obsolete = null;
            bool resumeObsolete = false;
            lock (NativeLock)
            {
                if (Paused.TryGetValue(wish.ProcessId, out PausedProcess existing))
                {
                    bool alive = WaitForSingleObject(existing.ProcessHandle, 0) == WaitTimeout;
                    bool guardAlive = existing.Guard != null && !existing.Guard.HasExited;
                    if (alive && existing.CreationTime == creation && guardAlive)
                        return;
                    Paused.Remove(wish.ProcessId);
                    obsolete = existing;
                    resumeObsolete = alive && existing.CreationTime == creation && existing.Stopped;
                }
            }
            if (obsolete != null)
                FinishGuard(ReleaseEntry(obsolete, resume: resumeObsolete));

            if (!IsLatest(wish) || GuardianIsMissing(GuardPath))
                return;

            string readyName = $"Local\\xrcade-game-guard-{Environment.ProcessId}-{wish.ProcessId}-ready";
            string exitName = $"Local\\xrcade-game-guard-{Environment.ProcessId}-{wish.ProcessId}-exit";
            readyEvent = new EventWaitHandle(false, EventResetMode.ManualReset, readyName, out bool readyCreated);
            exitEvent = new EventWaitHandle(false, EventResetMode.ManualReset, exitName, out bool exitCreated);
            if (!readyCreated || !exitCreated)
            {
                if (!exitCreated)
                {
                    try { exitEvent.Set(); }
                    catch (Exception) { }
                }
                return;
            }

            var info = new ProcessStartInfo
            {
                FileName = GuardPath,
                Arguments = FormattableString.Invariant(
                    $"{Environment.ProcessId} {wish.ProcessId} {creation}"),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            guard = Process.Start(info);
            if (guard == null)
                return;

            var watch = Stopwatch.StartNew();
            bool ready = false;
            while (watch.ElapsedMilliseconds < GuardReadyTimeoutMs && IsLatest(wish))
            {
                if (WaitForSingleObject(handle, 0) == WaitObject0 || guard.HasExited)
                    break;
                if (readyEvent.WaitOne(GuardPollMs))
                {
                    ready = true;
                    break;
                }
            }
            if (!ready || !IsLatest(wish) || WaitForSingleObject(handle, 0) == WaitObject0
                || guard.HasExited || !StillPausable(handle))
                return;

            PauseMap map = EnsurePauseMap(wish.ProcessId, creation);
            if (map == null)
                return;
            ReaderWriterLockSlim gate = GateFor(wish.ProcessId);
            if (!gate.TryEnterWriteLock(2000))
                return;
            try
            {
                lock (NativeLock)
                    map.BeginPause();
                var entry = new PausedProcess(wish.ProcessId, creation, handle, guard, readyEvent, exitEvent, map)
                {
                    Stopped = false,
                };
                lock (NativeLock)
                {
                    if (_shuttingDown)
                    {
                        map.CancelPause();
                        return;
                    }
                    // NtSuspendProcess suspends all threads in one kernel pass, so a thread created
                    // while a per-thread walk would race is covered as well.
                    int status = NtSuspendProcess(handle);
                    if (status < 0)
                    {
                        map.CancelPause();
                        return;
                    }
                    entry.Stopped = true;
                    Paused[wish.ProcessId] = entry;
                    adopted = true;
                    handle = IntPtr.Zero;
                    guard = null;
                    readyEvent = null;
                    exitEvent = null;
                }
            }
            finally
            {
                gate.ExitWriteLock();
            }
        }
        finally
        {
            if (!adopted)
            {
                if (exitEvent != null)
                {
                    try { exitEvent.Set(); }
                    catch (Exception) { }
                }
                if (guard != null)
                {
                    FinishGuard(guard);
                    guard = null;
                }
                if (handle != IntPtr.Zero)
                {
                    CloseHandle(handle);
                    handle = IntPtr.Zero;
                }
                readyEvent?.Dispose();
                exitEvent?.Dispose();
            }
        }
    }

    private static void ApplyContinue(Wish wish)
    {
        if (!IsLatest(wish))
            return;
        PausedProcess entry;
        lock (NativeLock)
        {
            if (!Paused.TryGetValue(wish.ProcessId, out entry))
                return;
            Paused.Remove(wish.ProcessId);
        }
        FinishGuard(ReleaseEntry(entry, resume: entry.Stopped));
    }

    private static void MonitorProcesses()
    {
        List<Process> finished = null;
        lock (NativeLock)
        {
            foreach (PausedProcess entry in Paused.Values.ToArray())
            {
                bool gameAlive = WaitForSingleObject(entry.ProcessHandle, 0) == WaitTimeout;
                bool guardAlive = entry.Guard != null && !entry.Guard.HasExited;
                if (gameAlive && guardAlive)
                    continue;
                Paused.Remove(entry.ProcessId);
                Process guard = ReleaseEntry(entry, resume: gameAlive && entry.Stopped);
                if (!gameAlive && entry.Map != null)
                {
                    if (PauseMaps.TryGetValue(entry.ProcessId, out PauseMap current) && current == entry.Map)
                        PauseMaps.Remove(entry.ProcessId);
                    entry.Map.Dispose();
                }
                if (guard != null)
                    (finished ??= new()).Add(guard);
            }
        }
        if (finished != null)
        {
            foreach (Process guard in finished)
                FinishGuard(guard);
        }
    }

    private static void ContinueEverythingNow()
    {
        List<Process> guards = null;
        lock (NativeLock)
        {
            _shuttingDown = true;
            foreach (PausedProcess entry in Paused.Values.ToArray())
            {
                Process guard = ReleaseEntry(entry, resume: entry.Stopped);
                if (guard != null)
                    (guards ??= new()).Add(guard);
            }
            Paused.Clear();
        }
        if (guards != null)
        {
            foreach (Process guard in guards)
                FinishGuard(guard);
        }
    }

    private static Process ReleaseEntry(PausedProcess entry, bool resume)
    {
        if (resume && entry.Stopped)
        {
            lock (NativeLock)
                entry.Map?.EndPause();
            NtResumeProcess(entry.ProcessHandle);
            entry.Stopped = false;
        }
        if (entry.ExitEvent != null)
        {
            try { entry.ExitEvent.Set(); }
            catch (Exception) { }
        }
        entry.ReadyEvent?.Dispose();
        entry.ExitEvent?.Dispose();
        if (entry.ProcessHandle != IntPtr.Zero)
        {
            CloseHandle(entry.ProcessHandle);
            entry.ProcessHandle = IntPtr.Zero;
        }
        Process guard = entry.Guard;
        entry.Guard = null;
        return guard;
    }

    private static void FinishGuard(Process guard)
    {
        if (guard == null)
            return;
        try
        {
            if (!guard.HasExited)
                guard.WaitForExit(GuardExitWaitMs);
        }
        catch (Exception) { }
        guard.Dispose();
    }

    private static bool StillPausable(IntPtr handle)
    {
        return CheckRemoteDebuggerPresent(handle, out bool debugged) && !debugged;
    }

    private static bool TryOpenTarget(int processId, out IntPtr handle, out long creation, out string problem)
    {
        handle = IntPtr.Zero;
        creation = 0;
        problem = "";
        if (processId <= 0)
        {
            problem = "No process id.";
            return false;
        }
        if (processId == Environment.ProcessId)
        {
            problem = "XRCade cannot pause itself.";
            return false;
        }
        handle = OpenProcess(PROCESS_SUSPEND_RESUME | PROCESS_QUERY_INFORMATION | SYNCHRONIZE, false, processId);
        if (handle == IntPtr.Zero)
        {
            int error = Marshal.GetLastWin32Error();
            problem = error == 5 ? "The process cannot be accessed." : "The process is not running.";
            return false;
        }
        try
        {
            if (!GetProcessTimes(handle, out FILETIME created, out _, out _, out _))
            {
                problem = "The process is not running.";
                return false;
            }
            if (WaitForSingleObject(handle, 0) != WaitTimeout)
            {
                problem = "The process is not running.";
                return false;
            }
            creation = (long)(((ulong)created.High << 32) | created.Low);
            if (!ProcessIdToSessionId((uint)processId, out uint session)
                || !ProcessIdToSessionId((uint)Environment.ProcessId, out uint ownSession)
                || session != ownSession)
            {
                problem = "The process is in another session.";
                return false;
            }
            if (!SameUser(handle))
            {
                problem = "The process belongs to another user.";
                return false;
            }
            var image = new StringBuilder(1024);
            uint length = (uint)image.Capacity;
            if (!QueryFullProcessImageNameW(handle, 0, image, ref length) || image.Length == 0)
            {
                problem = "The process's main module cannot be read.";
                return false;
            }
            if (!CheckRemoteDebuggerPresent(handle, out bool debugged))
            {
                problem = "The process cannot be queried.";
                return false;
            }
            if (debugged)
            {
                problem = "The process is being debugged.";
                return false;
            }
            return true;
        }
        finally
        {
            if (problem.Length > 0)
            {
                CloseHandle(handle);
                handle = IntPtr.Zero;
            }
        }
    }

    private static bool SameUser(IntPtr process)
    {
        if (!OpenProcessToken(process, TOKEN_QUERY, out IntPtr targetToken))
            return false;
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, out IntPtr ownToken))
        {
            CloseHandle(targetToken);
            return false;
        }
        IntPtr targetUser = IntPtr.Zero, ownUser = IntPtr.Zero;
        IntPtr targetSid = IntPtr.Zero, ownSid = IntPtr.Zero;
        try
        {
            if (!TokenUserSid(targetToken, out targetUser, out targetSid)
                || !TokenUserSid(ownToken, out ownUser, out ownSid))
                return false;
            return EqualSid(targetSid, ownSid);
        }
        finally
        {
            if (targetUser != IntPtr.Zero)
                Marshal.FreeHGlobal(targetUser);
            if (ownUser != IntPtr.Zero)
                Marshal.FreeHGlobal(ownUser);
            CloseHandle(targetToken);
            CloseHandle(ownToken);
        }
    }

    private static bool TokenUserSid(IntPtr token, out IntPtr allocation, out IntPtr sid)
    {
        allocation = IntPtr.Zero;
        sid = IntPtr.Zero;
        GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out int needed);
        if (needed <= 0)
            return false;
        IntPtr buffer = Marshal.AllocHGlobal(needed);
        if (!GetTokenInformation(token, TokenUser, buffer, needed, out _))
        {
            Marshal.FreeHGlobal(buffer);
            return false;
        }
        allocation = buffer;
        sid = Marshal.ReadIntPtr(buffer);
        if (sid == IntPtr.Zero)
        {
            Marshal.FreeHGlobal(buffer);
            allocation = IntPtr.Zero;
            return false;
        }
        return true;
    }

    private static string FindGuardPath()
    {
        const string name = "xrcade_game_guard.exe";
        var starts = new List<string> { AppContext.BaseDirectory };
        try
        {
            string executable = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(executable))
                starts.Add(Path.GetDirectoryName(executable) ?? "");
        }
        catch (Exception) { }
        try { starts.Add(Directory.GetCurrentDirectory()); }
        catch (Exception) { }
        string assembly = typeof(GamePause).Assembly.Location;
        if (!string.IsNullOrEmpty(assembly))
            starts.Add(Path.GetDirectoryName(assembly) ?? "");
        foreach (string start in starts)
        {
            if (string.IsNullOrEmpty(start))
                continue;
            DirectoryInfo folder;
            try { folder = new DirectoryInfo(start); }
            catch (Exception) { continue; }
            for (int depth = 0; depth < 10 && folder != null; depth++, folder = folder.Parent)
            {
                string beside = Path.Combine(folder.FullName, name);
                if (File.Exists(beside))
                    return beside;
                string staged = Path.Combine(folder.FullName, "native", "game_guard", "bin", name);
                if (File.Exists(staged))
                    return staged;
            }
        }
        return Path.Combine(AppContext.BaseDirectory, name);
    }

    private readonly record struct Wish(int ProcessId, bool Pause, long CreationTime, long Sequence);

    private const uint PauseMagic = 0x32505358; // "XSP2"
    private const int PauseMapSize = 1088;
    private const int ResumeAckTimeoutMs = 1000;
    private const int OffUpdates = 4, OffPaused = 8, OffTotal = 16, OffSince = 24, OffResume = 32, OffAck = 36;

    private static readonly Dictionary<int, PauseMap> PauseMaps = new();
    private static readonly Dictionary<int, ReaderWriterLockSlim> SerialGates = new();
    private static readonly object SerialGateLock = new();
    private static readonly NoopDisposable Noop = new();

    internal static IDisposable EnterSerialWrite(int processId)
    {
        if (processId <= 0)
            return Noop;
        ReaderWriterLockSlim gate;
        lock (SerialGateLock)
        {
            if (!SerialGates.TryGetValue(processId, out gate))
                SerialGates[processId] = gate = new ReaderWriterLockSlim(LockRecursionPolicy.NoRecursion);
        }
        gate.EnterReadLock();
        return new GateGuard(gate);
    }

    internal static bool IsSerialWriteBlocked(int processId, int port)
    {
        if (processId <= 0)
            return false;
        lock (NativeLock)
        {
            return PauseMaps.TryGetValue(processId, out PauseMap map)
                && map.IsBlocked(port, Environment.TickCount64);
        }
    }

    private static ReaderWriterLockSlim GateFor(int processId)
    {
        lock (SerialGateLock)
        {
            if (!SerialGates.TryGetValue(processId, out ReaderWriterLockSlim gate))
                SerialGates[processId] = gate = new ReaderWriterLockSlim(LockRecursionPolicy.NoRecursion);
            return gate;
        }
    }

    private static PauseMap EnsurePauseMap(int processId, long creationTime)
    {
        lock (NativeLock)
        {
            if (PauseMaps.TryGetValue(processId, out PauseMap existing))
            {
                if (existing.CreationTime == creationTime)
                    return existing;
                existing.Dispose();
                PauseMaps.Remove(processId);
            }
            var map = new PauseMap($@"Local\xrcade-game-paused-{processId}", creationTime);
            if (!map.IsValid)
            {
                map.Dispose();
                return null;
            }
            PauseMaps[processId] = map;
            return map;
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class GateGuard : IDisposable
    {
        private ReaderWriterLockSlim _gate;
        public GateGuard(ReaderWriterLockSlim gate) => _gate = gate;
        public void Dispose()
        {
            ReaderWriterLockSlim gate = Interlocked.Exchange(ref _gate, null);
            gate?.ExitReadLock();
        }
    }

    private sealed class PauseMap : IDisposable
    {
        private IntPtr _mapping, _view;
        private long _lastResumeMs = long.MinValue;

        public PauseMap(string name, long creationTime)
        {
            CreationTime = creationTime;
            if (!OperatingSystem.IsWindows())
                return;
            string sddl = $"D:(A;;GA;;;{WindowsIdentity.GetCurrent().User})(A;;GA;;;BA)";
            if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(sddl, 1, out IntPtr sd, IntPtr.Zero))
                return;
            try
            {
                var sa = new SECURITY_ATTRIBUTES
                {
                    nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(),
                    lpSecurityDescriptor = sd,
                };
                _mapping = CreateFileMappingW(new IntPtr(-1), ref sa, 0x4, 0, PauseMapSize, name);
            }
            finally { LocalFree(sd); }
            if (_mapping == IntPtr.Zero)
                return;
            _view = MapViewOfFile(_mapping, 0x2 | 0x4, 0, 0, (UIntPtr)PauseMapSize);
            if (_view == IntPtr.Zero)
            {
                CloseHandle(_mapping);
                _mapping = IntPtr.Zero;
                return;
            }
            if (Marshal.ReadInt32(_view, 0) != unchecked((int)PauseMagic))
            {
                for (int offset = 0; offset < PauseMapSize; offset += 4)
                    Marshal.WriteInt32(_view, offset, 0);
                Marshal.WriteInt32(_view, 0, unchecked((int)PauseMagic));
                return;
            }
            // Reuse a block left behind by an earlier XRCade that stopped while the game was paused.
            long now = Environment.TickCount64;
            _lastResumeMs = now;
            if (Marshal.ReadInt32(_view, OffPaused) != 0)
            {
                BeginUpdate();
                long since = Marshal.ReadInt64(_view, OffSince);
                long total = Marshal.ReadInt64(_view, OffTotal) + Math.Max(0, now - since);
                Marshal.WriteInt64(_view, OffTotal, total);
                Marshal.WriteInt64(_view, OffSince, 0);
                Marshal.WriteInt32(_view, OffPaused, 0);
                Marshal.WriteInt32(_view, OffResume, Marshal.ReadInt32(_view, OffResume) + 1);
                EndUpdate();
            }
        }

        public long CreationTime { get; }
        public bool IsValid => _view != IntPtr.Zero;
        public bool Paused => _view != IntPtr.Zero && Marshal.ReadInt32(_view, OffPaused) != 0;

        public void BeginPause()
        {
            if (_view == IntPtr.Zero)
                return;
            BeginUpdate();
            Marshal.WriteInt64(_view, OffSince, Environment.TickCount64);
            Marshal.WriteInt32(_view, OffPaused, 1);
            EndUpdate();
        }

        public void CancelPause()
        {
            if (_view == IntPtr.Zero)
                return;
            BeginUpdate();
            Marshal.WriteInt32(_view, OffPaused, 0);
            Marshal.WriteInt64(_view, OffSince, 0);
            EndUpdate();
        }

        public void EndPause()
        {
            if (_view == IntPtr.Zero)
                return;
            long now = Environment.TickCount64;
            BeginUpdate();
            long since = Marshal.ReadInt64(_view, OffSince);
            long total = Marshal.ReadInt64(_view, OffTotal) + Math.Max(0, now - since);
            Marshal.WriteInt64(_view, OffTotal, total);
            Marshal.WriteInt64(_view, OffSince, 0);
            Marshal.WriteInt32(_view, OffPaused, 0);
            Marshal.WriteInt32(_view, OffResume, Marshal.ReadInt32(_view, OffResume) + 1);
            EndUpdate();
            _lastResumeMs = now;
        }

        public bool IsBlocked(int port, long now)
        {
            if (_view == IntPtr.Zero)
                return false;
            if (Marshal.ReadInt32(_view, OffPaused) != 0)
                return true;
            if (port <= 0 || port > 255)
                return false;
            int seq = Marshal.ReadInt32(_view, OffResume);
            int ack = Marshal.ReadInt32(_view, OffAck + port * 4);
            return seq > ack && _lastResumeMs != long.MinValue && now - _lastResumeMs < ResumeAckTimeoutMs;
        }

        private void BeginUpdate()
        {
            for (int spin = 0; spin < 1000 && Marshal.ReadInt32(_view, OffUpdates) != 0; spin++)
                Thread.Yield();
            Marshal.WriteInt32(_view, OffUpdates, 1);
            Interlocked.MemoryBarrier();
        }

        private void EndUpdate()
        {
            Interlocked.MemoryBarrier();
            Marshal.WriteInt32(_view, OffUpdates, 0);
        }

        public void Dispose()
        {
            if (_view != IntPtr.Zero)
            {
                UnmapViewOfFile(_view);
                _view = IntPtr.Zero;
            }
            if (_mapping != IntPtr.Zero)
            {
                CloseHandle(_mapping);
                _mapping = IntPtr.Zero;
            }
        }
    }

    private sealed class PausedProcess
    {
        public PausedProcess(int processId, long creationTime, IntPtr processHandle, Process guard,
            EventWaitHandle readyEvent, EventWaitHandle exitEvent, PauseMap pauseMap)
        {
            ProcessId = processId;
            CreationTime = creationTime;
            ProcessHandle = processHandle;
            Guard = guard;
            ReadyEvent = readyEvent;
            ExitEvent = exitEvent;
            Map = pauseMap;
            Stopped = false;
        }

        public int ProcessId { get; }
        public long CreationTime { get; }
        public IntPtr ProcessHandle { get; set; }
        public Process Guard { get; set; }
        public EventWaitHandle ReadyEvent { get; }
        public EventWaitHandle ExitEvent { get; }
        public PauseMap Map { get; }
        public bool Stopped { get; set; }
    }

    private static bool GuardianIsMissing(string path) => path.Length == 0 || !File.Exists(path);

    [StructLayout(LayoutKind.Sequential)]
    private struct FILETIME
    {
        public uint Low;
        public uint High;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public int bInheritHandle;
    }

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(IntPtr processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(IntPtr processHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr process, out FILETIME creation, out FILETIME exit,
        out FILETIME kernel, out FILETIME user);

    [DllImport("kernel32.dll")]
    private static extern bool ProcessIdToSessionId(uint processId, out uint sessionId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CheckRemoteDebuggerPresent(IntPtr process, [MarshalAs(UnmanagedType.Bool)] out bool debugged);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileMappingW(IntPtr file, ref SECURITY_ATTRIBUTES attributes, uint protect,
        uint sizeHigh, uint sizeLow, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr MapViewOfFile(IntPtr mapping, uint access, uint offsetHigh,
        uint offsetLow, UIntPtr size);

    [DllImport("kernel32.dll")]
    private static extern bool UnmapViewOfFile(IntPtr view);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl,
        uint revision, out IntPtr sd, IntPtr size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr pointer);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int informationClass, IntPtr information,
        int informationLength, out int returnLength);

    [DllImport("advapi32.dll")]
    private static extern bool EqualSid(IntPtr first, IntPtr second);
}
