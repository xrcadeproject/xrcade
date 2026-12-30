using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Xrcade.Serial;

#pragma warning disable CA1416 // XRCade only runs on Windows

namespace Xrcade.Sound;

/// <summary>
/// Loads <c>xrcade_sound_hook.dll</c> into game processes, keeps their shared memory alive with a
/// heartbeat every 100 ms and asks for silence. All waiting work runs on background threads, so a
/// caller never waits for a paused or slow game. Any thread may call every member.
/// </summary>
public sealed class SoundHookService : IDisposable
{
    public const string DllFileName = "xrcade_sound_hook.dll";
    public const int HeartbeatIntervalMs = 100;
    public const int HeartbeatFreshMs = 500;

    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int StillActive = 259;

    private sealed class Target
    {
        public int Pid;
        public readonly object Gate = new();
        public readonly ManualResetEventSlim StopEvent = new(false);
        public SoundBlock Block;
        public uint Command;
        public string Problem = "";
        public volatile bool Stop;
        public Thread Heartbeat;
        public bool InjectionStarted;
        public long InjectedAtMs;
    }

    private readonly object _gate = new();
    private readonly Dictionary<int, Target> _targets = new();
    private readonly string _dllPath;
    private volatile string _problem = "";
    private bool _disposed;

    public SoundHookService(string dllPath = null)
    {
        _dllPath = ResolveDll(dllPath);
    }

    /// <summary>Path of the DLL this service loads into games.</summary>
    public string DllPath => _dllPath;

    /// <summary>What keeps the sound hook back, one sentence; "" while all is well.</summary>
    public string Problem
    {
        get
        {
            string own = _problem;
            if (own.Length > 0) return own;
            Target[] targets;
            lock (_gate)
            {
                if (_targets.Count == 0) return "";
                targets = new Target[_targets.Count];
                _targets.Values.CopyTo(targets, 0);
            }
            foreach (Target target in targets)
            {
                lock (target.Gate)
                    if (target.Problem.Length > 0) return target.Problem;
            }
            return "";
        }
    }

    /// <summary>
    /// Finds the hook DLL beside XRCade, in the working directory, or in the repository's
    /// <c>native/sound_hook/bin/</c>. An explicit path is returned as given (made absolute).
    /// </summary>
    public static string ResolveDll(string dllPath = null)
    {
        if (!string.IsNullOrWhiteSpace(dllPath)) return Path.GetFullPath(dllPath);
        string beside = Path.Combine(AppContext.BaseDirectory, DllFileName);
        if (File.Exists(beside)) return beside;
        string here = Path.Combine(Environment.CurrentDirectory, DllFileName);
        if (File.Exists(here)) return here;
        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            var directory = new DirectoryInfo(start);
            for (int level = 0; level < 6 && directory != null; level++, directory = directory.Parent)
            {
                string candidate = Path.Combine(directory.FullName, "native", "sound_hook", "bin", DllFileName);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return beside;
    }

    /// <summary>
    /// Starts following <paramref name="processId"/>: opens a block that is already there or loads the
    /// DLL on a background thread. Returns at once; false when the process id is unusable or the DLL
    /// is missing. Check <see cref="Problem"/> and <see cref="Streams"/> for the outcome.
    /// </summary>
    public bool Attach(int processId)
    {
        if (_disposed || processId <= 0) return false;
        if (!File.Exists(_dllPath))
        {
            _problem = $"{DllFileName} not found at {_dllPath}. Build it with native/sound_hook/build.ps1 or put it next to the XRCade executable";
            return false;
        }
        _problem = "";

        SoundBlock existing = SoundBlock.Open(processId);
        Target target;
        bool created = false;
        lock (_gate)
        {
            if (_disposed)
            {
                existing?.Dispose();
                return false;
            }
            if (!_targets.TryGetValue(processId, out target))
            {
                target = new Target { Pid = processId };
                _targets[processId] = target;
                created = true;
            }
        }
        lock (target.Gate)
        {
            if (target.Block == null && existing != null)
            {
                target.Block = existing;
                existing = null;
            }
            WriteBeat(target);
        }
        existing?.Dispose();
        if (created)
        {
            target.Heartbeat = new Thread(() => HeartbeatLoop(target))
            {
                IsBackground = true,
                Name = $"XRCade sound hook {processId}",
            };
            target.Heartbeat.Start();
        }
        return true;
    }

    /// <summary>
    /// Asks the hook of <paramref name="processId"/> to play silence (true) or the game again (false).
    /// The command is written at once when the block is open, and kept for the next heartbeat.
    /// Returns true when the command was written now.
    /// </summary>
    public bool Silence(int processId, bool on)
    {
        if (_disposed) return false;
        Target target;
        lock (_gate)
        {
            if (!_targets.TryGetValue(processId, out target)) return false;
        }
        uint command = on ? SoundBlock.CommandSilent : SoundBlock.CommandPlay;
        lock (target.Gate)
        {
            target.Command = command;
            if (target.Block == null)
            {
                SoundBlock opened = SoundBlock.Open(processId);
                if (opened != null && opened.Valid)
                    target.Block = opened;
                else
                    opened?.Dispose();
            }
            if (target.Block == null || !target.Block.Valid) return false;
            target.Block.WriteCommand(command);
            target.Block.WriteHeartbeat((ulong)Environment.TickCount64);
            return true;
        }
    }

    /// <summary>The streams the hook of <paramref name="processId"/> has open now; empty when not attached.</summary>
    public SoundStreamInfo[] Streams(int processId)
    {
        if (_disposed || processId <= 0) return Array.Empty<SoundStreamInfo>();
        Target target;
        lock (_gate)
            _targets.TryGetValue(processId, out target);
        if (target != null)
        {
            lock (target.Gate)
            {
                if (target.Block != null)
                    return target.Block.Valid ? target.Block.ReadStreams() : Array.Empty<SoundStreamInfo>();
            }
        }
        using SoundBlock block = SoundBlock.Open(processId);
        return block != null && block.Valid ? block.ReadStreams() : Array.Empty<SoundStreamInfo>();
    }

    /// <summary>Reads the streams into a caller buffer without allocating; returns the count.</summary>
    public int ReadStreams(int processId, Span<SoundStreamInfo> destination)
    {
        if (_disposed || processId <= 0 || destination.Length == 0) return 0;
        Target target;
        lock (_gate)
            _targets.TryGetValue(processId, out target);
        if (target != null)
        {
            lock (target.Gate)
            {
                if (target.Block != null)
                    return target.Block.Valid ? target.Block.ReadStreams(destination) : 0;
            }
        }
        using SoundBlock block = SoundBlock.Open(processId);
        return block != null && block.Valid ? block.ReadStreams(destination) : 0;
    }

    /// <summary>Whether the hook of <paramref name="processId"/> has created its shared memory block.</summary>
    public bool IsConnected(int processId)
    {
        if (_disposed || processId <= 0) return false;
        Target target;
        lock (_gate)
            _targets.TryGetValue(processId, out target);
        if (target == null) return false;
        lock (target.Gate)
            return target.Block != null && target.Block.Valid;
    }

    /// <summary>The problem of one followed process, empty while its hook is fine.</summary>
    public string ProblemOf(int processId)
    {
        if (_disposed || processId <= 0) return "";
        Target target;
        lock (_gate)
            _targets.TryGetValue(processId, out target);
        if (target == null) return _problem;
        lock (target.Gate)
            return target.Problem;
    }

    /// <summary>Copies the process ids this service follows into <paramref name="destination"/>.</summary>
    public int CopyProcessIds(Span<int> destination)
    {
        if (_disposed || destination.Length == 0) return 0;
        lock (_gate)
        {
            int count = 0;
            foreach (int pid in _targets.Keys)
            {
                if (count >= destination.Length) break;
                destination[count++] = pid;
            }
            return count;
        }
    }

    /// <summary>Stops following one process and lets its game be heard again at once.</summary>
    public void Detach(int processId)
    {
        Target target;
        lock (_gate)
        {
            if (!_targets.Remove(processId, out target)) return;
        }
        StopTarget(target);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Target[] targets;
        lock (_gate)
        {
            targets = new Target[_targets.Count];
            _targets.Values.CopyTo(targets, 0);
            _targets.Clear();
        }
        foreach (Target target in targets)
            StopTarget(target);
    }

    private static void StopTarget(Target target)
    {
        target.Stop = true;
        target.StopEvent.Set();
        Thread heartbeat = target.Heartbeat;
        if (heartbeat != null && heartbeat != Thread.CurrentThread)
            heartbeat.Join(1000);
        lock (target.Gate)
        {
            if (target.Block != null)
            {
                if (target.Block.Valid)
                {
                    target.Block.WriteCommand(SoundBlock.CommandPlay);
                    target.Block.WriteHeartbeat(0);
                }
                target.Block.Dispose();
                target.Block = null;
            }
        }
    }

    private static void WriteBeat(Target target)
    {
        if (target.Block == null || !target.Block.Valid) return;
        target.Block.WriteCommand(target.Command);
        target.Block.WriteHeartbeat((ulong)Environment.TickCount64);
    }

    private void HeartbeatLoop(Target target)
    {
        try
        {
            while (!target.Stop && !_disposed)
            {
                SoundBlock open = null;
                lock (target.Gate)
                {
                    if (target.Block != null && !target.Block.Valid)
                    {
                        if (target.Block.MagicOk && (!target.Block.VersionOk || !target.Block.SizeOk))
                        {
                            target.Problem = "the sound hook in the game uses another shared-memory layout. Restart the game";
                            target.Block.Dispose();
                            target.Block = null;
                        }
                    }
                    if (target.Block != null && target.Block.Valid)
                    {
                        WriteBeat(target);
                        target.Problem = "";
                    }
                    else if (target.Block == null && !target.Stop)
                    {
                        open = SoundBlock.Open(target.Pid);
                    }
                }
                if (open != null)
                {
                    bool keep = false;
                    lock (target.Gate)
                    {
                        if (!target.Stop && target.Block == null)
                        {
                            if (open.Valid)
                            {
                                target.Block = open;
                                open = null;
                                WriteBeat(target);
                                target.Problem = "";
                                keep = true;
                            }
                            else if (open.MagicOk && (!open.VersionOk || !open.SizeOk))
                            {
                                target.Problem = "the sound hook in the game uses another shared-memory layout. Restart the game";
                            }
                            else
                            {
                                target.Block = open;
                                open = null;
                                keep = true;
                            }
                        }
                    }
                    if (!keep) open?.Dispose();
                }

                bool needBlock;
                lock (target.Gate)
                    needBlock = target.Block == null;
                if (needBlock)
                    Follow(target);
                target.StopEvent.Wait(HeartbeatIntervalMs);
            }
        }
        catch (Exception e)
        {
            lock (target.Gate)
                target.Problem = $"sound hook service failed: {e.Message}";
        }
    }

    private void Follow(Target target)
    {
        bool alive;
        lock (target.Gate)
        {
            if (target.Problem.Length > 0) return;
            if (target.InjectionStarted)
            {
                if (target.InjectedAtMs > 0 && Environment.TickCount64 - target.InjectedAtMs > 5000
                        && target.Block == null)
                    target.Problem = "the sound hook is loaded in the game but gives no shared memory";
                return;
            }
            alive = IsAlive(target.Pid);
            if (!alive)
            {
                target.Problem = "the game process ended";
                return;
            }
            target.InjectionStarted = true;
        }

        var thread = new Thread(() => InjectionLoop(target))
        {
            IsBackground = true,
            Name = $"XRCade sound hook injector {target.Pid}",
        };
        thread.Start();
    }

    private void InjectionLoop(Target target)
    {
        int softFailures = 0;
        while (!target.Stop && !_disposed)
        {
            SerialHookInjector.Outcome outcome = SerialHookInjector.Inject(target.Pid, _dllPath, out string message);
            if (outcome is SerialHookInjector.Outcome.Injected or SerialHookInjector.Outcome.AlreadyLoaded)
            {
                lock (target.Gate)
                    target.InjectedAtMs = Environment.TickCount64;
                return;
            }
            if (outcome == SerialHookInjector.Outcome.NotReady)
            {
                if (target.StopEvent.Wait(200)) return;
                continue;
            }
            if (outcome == SerialHookInjector.Outcome.Failed && message.Contains("15 s", StringComparison.Ordinal)
                    && softFailures < 20)
            {
                softFailures++;
                if (target.StopEvent.Wait(500)) return;
                continue;
            }
            string problem = outcome == SerialHookInjector.Outcome.Unsupported
                ? "the game is 32-bit; the sound hook is 64-bit only"
                : $"sound hook injection failed: {message}";
            lock (target.Gate)
                target.Problem = problem;
            return;
        }
    }

    private static bool IsAlive(int pid)
    {
        IntPtr process = OpenProcess(ProcessQueryLimitedInformation, false, pid);
        if (process == IntPtr.Zero)
        {
            // ERROR_INVALID_PARAMETER means there is no process with this id.
            return Marshal.GetLastWin32Error() != 87;
        }
        try
        {
            return !GetExitCodeProcess(process, out int code) || code == StillActive;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(IntPtr process, out int exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}

#pragma warning restore CA1416
