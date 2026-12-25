using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Xrcade.Serial;

/// <summary>
/// Loads the serial hook DLL into every game process that an open <see cref="HookedSerialChannel"/>
/// serves (and every <see cref="SerialPassthroughOverride"/>), once per process instance.
///
/// Games open their COM ports during start-up, and the hook only sees ports opened after it was
/// loaded. So a background thread polls for the game every <see cref="PollIntervalMs"/> and injects
/// as soon as the new process has kernel32 mapped (typically within 50–100 ms of its start, long
/// before games normally open ports). If XRCade starts after the game, the hook is loaded
/// late: ports the game already opened stay on whatever they were (a missing real port usually
/// means the game shows an I/O error), and a warning suggests restarting the game.
/// </summary>
public static partial class SerialHookService
{
    public const string DllFileName = "xrcade_serial_hook.dll";

    /// <summary>How often to look for new game processes.</summary>
    public static int PollIntervalMs { get; set; } = 50;

    /// <summary>A game older than this when the hook is loaded probably opened its ports already.</summary>
    public static double LateInjectionSeconds { get; set; } = 5;

    /// <summary>
    /// Full path of the hook DLL. Default: the XRCADE_SERIAL_HOOK_DLL environment variable, then next to
    /// the XRCade executable (exported builds), then native/serial_hook/bin in the project (editor).
    /// </summary>
    public static string DllPath
    {
        get { lock (Lock) return _dllPath ??= FindDll(); }
        set { lock (Lock) _dllPath = value; }
    }

    /// <summary>Raised on a background thread after the hook was loaded into a process (exe, pid).</summary>
    public static event Action<string, int> Hooked;

    private static readonly object Lock = new();
    private static readonly Dictionary<string, int> Watched = new(); // exe -> number of channels
    private static readonly Dictionary<int, ProcessState> Seen = new(); // pid -> state
    private static Thread _thread;
    private static string _dllPath;
    private static bool _warnedMissingDll;

    private sealed class ProcessState
    {
        public long CreationTime;
        public volatile bool Done;
        public volatile bool Busy; // an injection attempt is running
        public int Attempts;
    }

    /// <summary>Starts watching for <paramref name="gameProcess"/> (reference counted).</summary>
    public static void Watch(string gameProcess)
    {
        var exe = SerialHookNames.NormalizeExe(gameProcess);
        if (exe.Length == 0) return;
        _ = DllPath; // resolve on the caller's (main) thread: the default lookup may use engine APIs
        lock (Lock)
        {
            Watched[exe] = Watched.GetValueOrDefault(exe) + 1;
            if (_thread == null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "XRCade serial hook watcher" };
                _thread.Start();
            }
            Monitor.PulseAll(Lock);
        }
    }

    /// <summary>Stops watching once every channel of <paramref name="gameProcess"/> is closed.</summary>
    public static void Unwatch(string gameProcess)
    {
        var exe = SerialHookNames.NormalizeExe(gameProcess);
        lock (Lock)
        {
            if (!Watched.TryGetValue(exe, out int n)) return;
            if (n <= 1) Watched.Remove(exe);
            else Watched[exe] = n - 1;
            Monitor.PulseAll(Lock);
        }
    }

    private static void Run()
    {
        while (true)
        {
            HashSet<string> exes;
            lock (Lock)
            {
                if (Watched.Count == 0)
                {
                    _thread = null;
                    return;
                }
                exes = new HashSet<string>(Watched.Keys);
            }
            try { Poll(exes); }
            catch (Exception e) { SerialLog.Warning($"Serial hook watcher: {e.Message}"); }
            lock (Lock) Monitor.Wait(Lock, PollIntervalMs);
        }
    }

    private static void Poll(HashSet<string> exes)
    {
        var running = SerialHookInjector.Find(exes);
        var alive = new HashSet<int>();
        foreach (var game in running)
        {
            alive.Add(game.Pid);
            if (Seen.TryGetValue(game.Pid, out var state) && state.CreationTime == game.CreationTime && state.Done) continue;
            if (state == null || state.CreationTime != game.CreationTime)
                Seen[game.Pid] = state = new ProcessState { CreationTime = game.CreationTime };
            if (state.Busy) continue;
            // One game that is slow to take the DLL must not delay the others.
            state.Busy = true;
            var target = state;
            Task.Run(() =>
            {
                try { TryInject(game, target); }
                catch (Exception e) { SerialLog.Warning($"Serial hook: {game.Exe} (pid {game.Pid}): {e.Message}"); }
                finally { target.Busy = false; }
            });
        }
        foreach (var pid in new List<int>(Seen.Keys))
            if (!alive.Contains(pid)) Seen.Remove(pid);
    }

    private static void TryInject(SerialHookInjector.GameProcess game, ProcessState state)
    {
        var dll = DllPath;
        if (string.IsNullOrEmpty(dll) || !File.Exists(dll))
        {
            if (!_warnedMissingDll)
            {
                _warnedMissingDll = true;
                SerialLog.Warning($"Serial hook DLL not found ({(string.IsNullOrEmpty(dll) ? DllFileName : dll)}); " +
                                  "games will not get XRCade's serial ports. Build it with native/serial_hook/build.ps1 " +
                                  "or put it next to the XRCade executable.");
            }
            return;
        }

        state.Attempts++;
        var outcome = SerialHookInjector.Inject(game.Pid, dll, out var message);
        double age = SerialHookInjector.AgeSeconds(game.CreationTime);
        switch (outcome)
        {
            case SerialHookInjector.Outcome.NotReady:
                if (state.Attempts < 200) return; // ~10 s at 50 ms
                SerialLog.Warning($"Serial hook: {game.Exe} (pid {game.Pid}) did not finish starting; giving up.");
                break;
            case SerialHookInjector.Outcome.Injected:
                SerialLog.Info($"Serial hook loaded into {game.Exe} (pid {game.Pid}) {age:0.00} s after it started.");
                if (age > LateInjectionSeconds)
                    SerialLog.Warning($"{game.Exe} was already running for {age:0} s: serial ports it opened before " +
                                      "now still go to the real ports. Restart the game if its I/O does not work.");
                Hooked?.Invoke(game.Exe, game.Pid);
                break;
            case SerialHookInjector.Outcome.AlreadyLoaded:
                SerialLog.Info($"Serial hook already loaded in {game.Exe} (pid {game.Pid}).");
                Hooked?.Invoke(game.Exe, game.Pid);
                break;
            case SerialHookInjector.Outcome.Failed:
                if (state.Attempts < 20) return; // e.g. access denied for a moment while the process starts
                SerialLog.Warning($"Serial hook: could not hook {game.Exe} (pid {game.Pid}): {message}");
                break;
            case SerialHookInjector.Outcome.Unsupported:
                SerialLog.Warning($"Serial hook: {game.Exe} (pid {game.Pid}): {message}");
                break;
        }
        state.Done = true;
    }

    private static string FindDll()
    {
        var env = Environment.GetEnvironmentVariable("XRCADE_SERIAL_HOOK_DLL");
        if (!string.IsNullOrEmpty(env)) return Path.GetFullPath(env);
        string path = null;
        FindDefaultDll(ref path);
        return path;
    }

    /// <summary>Engine-specific default location (SerialHookService.Godot.cs).</summary>
    static partial void FindDefaultDll(ref string path);
}
