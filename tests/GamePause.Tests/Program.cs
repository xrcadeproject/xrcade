using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using GamePauseTests;
using Xrcade.Cabinets;

if (args.Length >= 2 && args[0] == "--game")
    return GameChild.RunGame(args[1]);
if (args.Length >= 2 && args[0] == "--pause-host")
    return GameChild.RunPauseHost(args[1]);
if (args.Length >= 1 && args[0] == "--exit")
    return 0;

var total = Stopwatch.StartNew();
var checkGate = new object();
int failed = 0;
const int WatchdogMs = 90000;
const int CasesTimeoutMs = 60000;
var caseGate = new object();
var runningCases = new List<string>();
var trackedGate = new object();
var tracked = new List<(int Pid, ulong Creation)>();
var sharedBlocks = new List<SharedBlock>();
var done = new ManualResetEventSlim(false);

void EnterCase(string name)
{
    lock (caseGate)
        runningCases.Add(name);
}

void LeaveCase(string name)
{
    lock (caseGate)
    {
        int index = runningCases.LastIndexOf(name);
        if (index >= 0)
            runningCases.RemoveAt(index);
    }
}

string RunningCaseNames()
{
    lock (caseGate)
    {
        IEnumerable<string> names = runningCases.Distinct();
        string joined = string.Join(", ", names);
        return joined.Length == 0 ? "finishing" : joined;
    }
}

void TrackPid(int pid)
{
    if (pid <= 0 || !ProcessTools.TryCreationTime(pid, out ulong creation))
        return;
    lock (trackedGate)
        tracked.Add((pid, creation));
}

void TrackShared(SharedBlock shared)
{
    lock (trackedGate)
        sharedBlocks.Add(shared);
}

void KillTracked()
{
    var processes = new List<(int Pid, ulong Creation)>();
    var blocks = new List<SharedBlock>();
    lock (trackedGate)
    {
        processes.AddRange(tracked);
        blocks.AddRange(sharedBlocks);
    }
    foreach (SharedBlock block in blocks)
    {
        if (block.TryReadGameIdentity(out int pid, out ulong creation))
            processes.Add((pid, creation));
    }
    foreach ((int pid, ulong creation) in processes)
        ProcessTools.KillIfCreation(pid, creation);
}

void Check(bool ok, string what)
{
    lock (checkGate)
    {
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {what}");
        if (!ok)
            failed++;
    }
}

bool WaitFor(Func<bool> condition, int milliseconds)
{
    var watch = Stopwatch.StartNew();
    while (watch.ElapsedMilliseconds < milliseconds)
    {
        if (condition())
            return true;
        Thread.Sleep(2);
    }
    return condition();
}

bool WaitFrozen(SharedBlock shared, int stableMs, int timeoutMs = 1500)
{
    var watch = Stopwatch.StartNew();
    long counter = shared.Counter, audio = shared.AudioFrames;
    long stableSince = watch.ElapsedMilliseconds;
    while (watch.ElapsedMilliseconds < timeoutMs)
    {
        Thread.Sleep(5);
        long nextCounter = shared.Counter, nextAudio = shared.AudioFrames;
        if (nextCounter != counter || nextAudio != audio)
        {
            counter = nextCounter;
            audio = nextAudio;
            stableSince = watch.ElapsedMilliseconds;
        }
        else if (watch.ElapsedMilliseconds - stableSince >= stableMs)
        {
            return true;
        }
    }
    return false;
}

(Process Game, SharedBlock Shared, string Name) StartGame()
{
    string name = "xrcade-gamepause-" + Guid.NewGuid().ToString("N");
    SharedBlock shared = SharedBlock.Create(name);
    TrackShared(shared);
    Process game = Process.Start(new ProcessStartInfo
    {
        FileName = Environment.ProcessPath,
        Arguments = $"--game {name}",
        UseShellExecute = false,
        CreateNoWindow = true,
    });
    if (game == null)
        throw new InvalidOperationException("test game did not start");
    TrackPid(game.Id);
    return (game, shared, name);
}

void WaitGameReady(SharedBlock shared, int pid)
{
    var watch = Stopwatch.StartNew();
    while (watch.ElapsedMilliseconds < 10000)
    {
        int state = shared.AudioState;
        if (state < 0)
            throw new InvalidOperationException($"WASAPI silence failed: 0x{state:X8}");
        if (shared.Pid == pid && state == 1 && shared.AudioFrames > 0)
            return;
        Thread.Sleep(5);
    }
    throw new TimeoutException("test game did not start counting and playing WASAPI silence");
}

(Process Host, SharedBlock Shared, string Name) StartPauseHost()
{
    string name = "xrcade-gamepause-" + Guid.NewGuid().ToString("N");
    SharedBlock shared = SharedBlock.Create(name);
    TrackShared(shared);
    Process host = Process.Start(new ProcessStartInfo
    {
        FileName = Environment.ProcessPath,
        Arguments = $"--pause-host {name}",
        UseShellExecute = false,
        CreateNoWindow = true,
    });
    if (host == null)
        throw new InvalidOperationException("pause host did not start");
    TrackPid(host.Id);
    return (host, shared, name);
}

void WaitHostPaused(Process host, SharedBlock shared)
{
    var watch = Stopwatch.StartNew();
    while (watch.ElapsedMilliseconds < 10000)
    {
        if (host.HasExited)
            throw new InvalidOperationException($"pause host exited with {host.ExitCode}");
        int state = shared.AudioState;
        if (state < 0)
            throw new InvalidOperationException($"WASAPI silence failed: 0x{state:X8}");
        if (shared.Pid != 0 && state == 1 && shared.HostPaused == 1)
            return;
        Thread.Sleep(5);
    }
    throw new TimeoutException("pause host did not pause its game");
}

void CleanupGame(Process game, SharedBlock shared)
{
    try { GamePause.Continue(game.Id); }
    catch (Exception) { }
    try
    {
        if (!game.HasExited)
            game.Kill();
        game.WaitForExit(2000);
    }
    catch (Exception) { }
    shared.Dispose();
    game.Dispose();
}

void CleanupHost(Process host, SharedBlock shared, int gamePid, ulong gameCreation)
{
    try
    {
        if (!host.HasExited)
            host.Kill();
        host.WaitForExit(2000);
    }
    catch (Exception) { }
    if ((gamePid <= 0 || gameCreation == 0)
        && shared.TryReadGameIdentity(out int trackedPid, out ulong trackedCreation))
    {
        gamePid = trackedPid;
        gameCreation = trackedCreation;
    }
    if (gamePid > 0 && gameCreation != 0)
        ProcessTools.KillIfCreation(gamePid, gameCreation);
    shared.Dispose();
    host.Dispose();
}

void CaseStandsStillAndGoesOn()
{
    (Process game, SharedBlock shared, _) = StartGame();
    try
    {
        WaitGameReady(shared, game.Id);
        long baseline = shared.Counter;
        Check(WaitFor(() => shared.Counter > baseline, 1000), "counter runs before pause");
        string paused = GamePause.Pause(game.Id);
        Check(paused == "", $"Pause accepted ({paused})");
        Check(WaitFor(() => GamePause.IsPaused(game.Id), 2000), "IsPaused is true after Pause");
        Check(WaitFrozen(shared, 150), "counter and WASAPI silence stand still while paused");
        long counter = shared.Counter, audio = shared.AudioFrames;
        string continued = GamePause.Continue(game.Id);
        Check(continued == "", $"Continue accepted ({continued})");
        Check(WaitFor(() => !GamePause.IsPaused(game.Id), 1000), "IsPaused is false after Continue");
        Check(WaitFor(() => shared.Counter > counter && shared.AudioFrames > audio, 1000),
            "counter and WASAPI silence go on after Continue");
    }
    finally
    {
        CleanupGame(game, shared);
    }
}

void CaseDoublePauseBothEnds()
{
    (Process game, SharedBlock shared, _) = StartGame();
    try
    {
        WaitGameReady(shared, game.Id);
        Check(GamePause.Pause(game.Id) == "", "first Pause accepted");
        Check(WaitFor(() => GamePause.IsPaused(game.Id), 2000), "first Pause stops the game");
        Check(WaitFrozen(shared, 120), "game stands still after first Pause");
        long counter = shared.Counter;
        Check(GamePause.Pause(game.Id) == "", "second Pause accepted as a no-op");
        Thread.Sleep(100);
        Check(WaitFrozen(shared, 120), "twice Pause is one stop");
        Check(GamePause.Continue(game.Id) == "", "first Continue accepted");
        Check(WaitFor(() => !GamePause.IsPaused(game.Id) && shared.Counter > counter, 1000),
            "one Continue undoes a double Pause");
        Check(GamePause.Continue(game.Id) == "", "second Continue accepted as a no-op");
        Thread.Sleep(60);
        long after = shared.Counter;
        Check(WaitFor(() => shared.Counter > after && !GamePause.IsPaused(game.Id), 1000),
            "twice Continue leaves the game running");

        Check(GamePause.Pause(game.Id) == "" && GamePause.Pause(game.Id) == "", "rapid double Pause queued");
        Check(WaitFor(() => GamePause.IsPaused(game.Id), 2000), "rapid double Pause stops the game");
        Check(WaitFrozen(shared, 120), "queued double Pause still stands still");
        counter = shared.Counter;
        GamePause.Continue(game.Id);
        Check(WaitFor(() => !GamePause.IsPaused(game.Id) && shared.Counter > counter, 1000),
            "one Continue resumes after queued double Pause");
    }
    finally
    {
        CleanupGame(game, shared);
    }
}

void CaseFastToggles()
{
    (Process game, SharedBlock shared, _) = StartGame();
    try
    {
        WaitGameReady(shared, game.Id);
        var random = new Random(20261229);
        long maxCallMs = 0;
        for (int index = 0; index < 200; index++)
        {
            Thread.Sleep(random.Next(0, 12));
            long started = Stopwatch.GetTimestamp();
            string result = index % 2 == 0 ? GamePause.Pause(game.Id) : GamePause.Continue(game.Id);
            long elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (elapsed > maxCallMs)
                maxCallMs = elapsed;
            if (result.Length > 0)
                Check(false, $"toggle {index} refused: {result}");
        }
        Check(maxCallMs < 50, $"calls return without waiting for the target (longest {maxCallMs} ms)");
        Thread.Sleep(120);
        long before = shared.Counter;
        Thread.Sleep(80);
        Check(!GamePause.IsPaused(game.Id) && shared.Counter > before,
            "200 random toggles end in the last state (running)");

        for (int index = 0; index < 100; index++)
        {
            GamePause.Pause(game.Id);
            GamePause.Continue(game.Id);
        }
        GamePause.Pause(game.Id);
        Check(WaitFor(() => GamePause.IsPaused(game.Id), 2000), "burst of Pause/Continue ending paused holds");
        Check(WaitFrozen(shared, 120), "burst ends with one stop outstanding");
        long frozen = shared.Counter;
        GamePause.Continue(game.Id);
        Check(WaitFor(() => !GamePause.IsPaused(game.Id) && shared.Counter > frozen, 1500),
            "one Continue resumes after the burst");
    }
    finally
    {
        CleanupGame(game, shared);
    }
}

void CaseEndWhileStopped()
{
    (Process host, SharedBlock shared, _) = StartPauseHost();
    int gamePid = 0;
    ulong gameCreation = 0;
    Process guard = null;
    try
    {
        WaitHostPaused(host, shared);
        gamePid = shared.Pid;
        ProcessTools.TryCreationTime(gamePid, out gameCreation);
        Check(ProcessTools.TryFindGuard(host.Id, 2000, out guard), "guard runs while the game is stopped");
        Check(WaitFrozen(shared, 100), "game is stopped before it ends");
        Check(ProcessTools.KillIfCreation(gamePid, gameCreation), "stopped game ends");
        Check(WaitFor(() => shared.HostPaused == 0, 2000), "owner cleans up a game that ended while stopped");
        Check(guard != null && guard.WaitForExit(2000), "guard exits when the game ends");
        gamePid = 0;
    }
    finally
    {
        guard?.Dispose();
        CleanupHost(host, shared, gamePid, gameCreation);
    }
}

void CaseParentKilledHard()
{
    (Process host, SharedBlock shared, _) = StartPauseHost();
    int gamePid = 0;
    ulong gameCreation = 0;
    try
    {
        WaitHostPaused(host, shared);
        gamePid = shared.Pid;
        ProcessTools.TryCreationTime(gamePid, out gameCreation);
        Check(WaitFrozen(shared, 100), "game stands still before the parent is killed");
        long frozen = shared.Counter;
        var watch = Stopwatch.StartNew();
        host.Kill();
        host.WaitForExit(2000);
        bool moved = WaitFor(() => shared.Counter > frozen, 1000);
        long elapsed = watch.ElapsedMilliseconds;
        Check(moved && elapsed < 1000, $"guard continues the game within 1 s of parent death ({elapsed} ms)");
        Check(ProcessTools.IsAlive(gamePid), "guard leaves the game running");
    }
    finally
    {
        CleanupHost(host, shared, gamePid, gameCreation);
    }
}

void CaseGuardKilled()
{
    (Process host, SharedBlock shared, _) = StartPauseHost();
    int gamePid = 0;
    ulong gameCreation = 0;
    Process guard = null;
    try
    {
        WaitHostPaused(host, shared);
        gamePid = shared.Pid;
        ProcessTools.TryCreationTime(gamePid, out gameCreation);
        Check(ProcessTools.TryFindGuard(host.Id, 2000, out guard), "guard found for guard-kill case");
        Check(WaitFrozen(shared, 100), "game stands still before the guard is killed");
        long frozen = shared.Counter;
        long started = Stopwatch.GetTimestamp();
        if (guard != null)
        {
            guard.Kill();
            guard.WaitForExit(2000);
            guard.Dispose();
            guard = null;
        }
        bool moved = WaitFor(() => shared.Counter > frozen, 2000);
        if (moved)
        {
            long elapsed = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Check(true, $"owner notices a dead guard and continues the game ({elapsed} ms)");
        }
        else
        {
            bool replaced = ProcessTools.TryFindGuard(host.Id, 500, out Process next);
            next?.Dispose();
            Check(replaced && shared.HostPaused == 1,
                "owner notices a dead guard and starts a new guard");
        }
    }
    finally
    {
        guard?.Dispose();
        CleanupHost(host, shared, gamePid, gameCreation);
    }
}

void CaseGonePid()
{
    int deadPid = 0;
    for (int attempt = 0; attempt < 5 && deadPid == 0; attempt++)
    {
        using Process exited = Process.Start(new ProcessStartInfo
        {
            FileName = Environment.ProcessPath,
            Arguments = "--exit",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        TrackPid(exited.Id);
        exited.WaitForExit(2000);
        int candidate = exited.Id;
        Thread.Sleep(20);
        if (!ProcessTools.IsAlive(candidate))
            deadPid = candidate;
    }
    Check(deadPid > 0, "a gone process id is available");
    if (deadPid > 0)
    {
        string result = GamePause.Pause(deadPid);
        Check(result.Length > 0, $"gone process id refused ({result})");
        Check(!GamePause.IsPaused(deadPid), "gone process id is not paused");
        Check(GamePause.Continue(deadPid) == "", "Continue of a gone process id is a harmless cleanup");
    }
    string self = GamePause.Pause(Environment.ProcessId);
    Check(self.Length > 0 && !GamePause.IsPaused(Environment.ProcessId), $"XRCade refuses to pause itself ({self})");
    string system = GamePause.Pause(4);
    Check(system.Length > 0 && !GamePause.IsPaused(4), $"process without a readable main module refused ({system})");
}

void CaseContinueAll()
{
    (Process first, SharedBlock firstShared, _) = StartGame();
    (Process second, SharedBlock secondShared, _) = StartGame();
    try
    {
        WaitGameReady(firstShared, first.Id);
        WaitGameReady(secondShared, second.Id);
        Check(GamePause.Pause(first.Id) == "" && GamePause.Pause(second.Id) == "", "pause two games");
        Check(WaitFor(() => GamePause.IsPaused(first.Id) && GamePause.IsPaused(second.Id), 2000),
            "both games stop before ContinueAll");
        Check(WaitFrozen(firstShared, 120) && WaitFrozen(secondShared, 120),
            "both games stand still before ContinueAll");
        long firstCounter = firstShared.Counter, secondCounter = secondShared.Counter;
        Check(GamePause.ContinueAll() == "", "ContinueAll accepted");
        Check(WaitFor(() => !GamePause.IsPaused(first.Id) && !GamePause.IsPaused(second.Id), 1000),
            "ContinueAll resumes both games");
        Check(WaitFor(() => firstShared.Counter > firstCounter && secondShared.Counter > secondCounter, 1000),
            "both games count again after ContinueAll");
    }
    finally
    {
        CleanupGame(first, firstShared);
        CleanupGame(second, secondShared);
    }
}

void CaseGracefulExitContinues()
{
    (Process host, SharedBlock shared, _) = StartPauseHost();
    int gamePid = 0;
    ulong gameCreation = 0;
    Process guard = null;
    try
    {
        WaitHostPaused(host, shared);
        gamePid = shared.Pid;
        ProcessTools.TryCreationTime(gamePid, out gameCreation);
        ProcessTools.TryFindGuard(host.Id, 2000, out guard);
        Check(WaitFrozen(shared, 100), "game stands still before graceful exit");
        long frozen = shared.Counter;
        shared.WriteHostControl(1);
        Check(host.WaitForExit(2000), "pause host exits through ProcessExit");
        Check(WaitFor(() => shared.Counter > frozen, 1000), "ProcessExit continues the game");
        Check(ProcessTools.IsAlive(gamePid), "ProcessExit leaves the game running");
        Check(guard != null && guard.WaitForExit(1000), "guard exits after ProcessExit continues");
    }
    finally
    {
        guard?.Dispose();
        CleanupHost(host, shared, gamePid, gameCreation);
    }
}

void CaseUnhandledExceptionContinues()
{
    (Process host, SharedBlock shared, _) = StartPauseHost();
    int gamePid = 0;
    ulong gameCreation = 0;
    Process guard = null;
    try
    {
        WaitHostPaused(host, shared);
        gamePid = shared.Pid;
        ProcessTools.TryCreationTime(gamePid, out gameCreation);
        ProcessTools.TryFindGuard(host.Id, 2000, out guard);
        Check(WaitFrozen(shared, 100), "game stands still before the unhandled exception");
        long frozen = shared.Counter;
        shared.WriteHostControl(2);
        Check(host.WaitForExit(3000), "pause host ends after the unhandled exception");
        Check(WaitFor(() => shared.Counter > frozen, 1000), "unhandled exception continues the game");
        Check(ProcessTools.IsAlive(gamePid), "unhandled exception leaves the game running");
        Check(guard != null && guard.WaitForExit(1000), "guard exits after an unhandled exception");
    }
    finally
    {
        guard?.Dispose();
        CleanupHost(host, shared, gamePid, gameCreation);
    }
}

void CaseDebuggedProcessRefused()
{
    if (!ProcessTools.TryStartDebugged(out int pid, out IntPtr process, out IntPtr thread))
    {
        Check(true, "debugged process setup unavailable on this host");
        return;
    }
    TrackPid(pid);
    try
    {
        string result = GamePause.Pause(pid);
        Check(result.Length > 0 && !GamePause.IsPaused(pid),
            $"debugged process refused ({result})");
    }
    finally
    {
        ProcessTools.Terminate(process, thread);
    }
}

var cases = new (string Name, Action Run)[]
{
    ("stands still + goes on", CaseStandsStillAndGoesOn),
    ("double pause both ends", CaseDoublePauseBothEnds),
    ("200 fast toggles", CaseFastToggles),
    ("end while stopped", CaseEndWhileStopped),
    ("parent killed hard", CaseParentKilledHard),
    ("guard killed", CaseGuardKilled),
    ("gone and protected ids", CaseGonePid),
    ("graceful exit", CaseGracefulExitContinues),
    ("unhandled exception", CaseUnhandledExceptionContinues),
    ("debugged process", CaseDebuggedProcessRefused),
};

var watchdog = new Thread(() =>
{
    int remaining = WatchdogMs - (int)total.ElapsedMilliseconds;
    if (done.Wait(Math.Max(1, remaining)))
        return;
    Check(false, $"watchdog after {WatchdogMs / 1000} s: {RunningCaseNames()}");
    Console.Out.Flush();
    GamePause.ContinueAll();
    KillTracked();
    Environment.Exit(1);
})
{
    IsBackground = true,
    Name = "watchdog",
};
watchdog.Start();

Task[] running = cases.Select(item => Task.Factory.StartNew(() =>
{
    EnterCase(item.Name);
    try
    {
        item.Run();
    }
    catch (Exception e)
    {
        Check(false, $"{item.Name}: {e}");
    }
    finally
    {
        LeaveCase(item.Name);
    }
}, TaskCreationOptions.LongRunning)).ToArray();

try
{
    bool casesDone = Task.WaitAll(running, CasesTimeoutMs);
    if (!casesDone)
    {
        Check(false, $"cases did not finish within {CasesTimeoutMs / 1000} s: {RunningCaseNames()}");
        Console.Out.Flush();
        GamePause.ContinueAll();
        KillTracked();
        Environment.Exit(1);
    }
    EnterCase("ContinueAll");
    try
    {
        CaseContinueAll();
    }
    catch (Exception e)
    {
        Check(false, $"ContinueAll: {e}");
    }
    finally
    {
        LeaveCase("ContinueAll");
    }
}
finally
{
    GamePause.ContinueAll();
    KillTracked();
    done.Set();
}

total.Stop();
Check(total.ElapsedMilliseconds < 60000, $"whole program under 60 s ({total.ElapsedMilliseconds} ms)");
Console.WriteLine(failed == 0 ? "PASS  all game pause checks" : $"FAIL  {failed}");
return failed == 0 ? 0 : 1;
