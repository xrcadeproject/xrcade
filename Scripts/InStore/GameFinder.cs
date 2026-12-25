using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xrcade.Serial;

namespace Xrcade.InStore;

/// <summary>Finds running games from a background thread and loads the hook DLL into them.</summary>
public sealed class GameFinder : IDisposable
{
    public const string DllFileName = "xrcade_relay_hook.dll";
    private const int SearchMs = 100, MaxAttempts = 50;
    /// <summary>A game older than this has asked for its address before the hook came.</summary>
    private const double LateSeconds = 3;

    /// <param name="Late">The game keeps the address it had, until it is started again.</param>
    public sealed record Found(string Program, int ProcessId, long Created, RelayBlock Block, bool Late);

    private readonly string _dll;
    private readonly ushort _machine;
    private readonly bool _alone;
    private readonly Action<string, bool> _log;
    private readonly ManualResetEventSlim _stop = new();
    private readonly object _lock = new();
    private string[] _programs = Array.Empty<string>();
    private readonly List<Found> _found = new();
    private readonly Dictionary<(int, long), int> _attempts = new();
    private readonly HashSet<(int, long)> _late = new();

    public GameFinder(string dll, ushort machine, bool alone, Action<string, bool> log)
    {
        (_dll, _machine, _alone, _log) = (dll, machine, alone, log);
        new Thread(Run) { IsBackground = true, Name = "XRCade relay" }.Start();
    }

    /// <summary>Names of the programs to look for.</summary>
    public void Watch(IEnumerable<string> programs)
    {
        string[] names = programs.Select(SerialHookNames.NormalizeExe).Where(n => n.Length > 0).Distinct().ToArray();
        lock (_lock)
            _programs = names;
    }

    /// <summary>The games that run now, one per program.</summary>
    public Found[] Games { get { lock (_lock) return _found.ToArray(); } }

    private void Run()
    {
        while (!_stop.Wait(SearchMs))
        {
            try
            {
                Search();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                _log(e.Message, true);
            }
        }
        lock (_lock)
        {
            foreach (var game in _found)
            {
                game.Block.EndBeat();
                game.Block.Dispose();
            }
            _found.Clear();
        }
        _stop.Dispose();
    }

    private void Search()
    {
        string[] programs;
        lock (_lock)
            programs = _programs;
        var running = programs.Length == 0 ? new() : SerialHookInjector.Find(programs);
        lock (_lock)
        {
            foreach (var gone in _found.Where(f => !running.Any(r => r.Pid == f.ProcessId && r.CreationTime == f.Created)).ToArray())
            {
                _found.Remove(gone);
                // The game may still run and only be no longer looked for.
                gone.Block.EndBeat();
                gone.Block.Dispose();
            }
        }
        foreach (var process in running)
        {
            bool taken;
            lock (_lock)
                taken = _found.Any(f => f.Program == process.Exe);
            if (!taken && _attempts.GetValueOrDefault((process.Pid, process.CreationTime)) < MaxAttempts)
                Attach(process);
        }
    }

    private void Attach(SerialHookInjector.GameProcess process)
    {
        var block = new RelayBlock(process.Pid, _machine, _alone);
        double age = SerialHookInjector.AgeSeconds(process.CreationTime);
        bool there = block.Ready;
        var outcome = there ? SerialHookInjector.Outcome.AlreadyLoaded : SerialHookInjector.Inject(process.Pid, _dll, out _);
        if (block.Ready)
        {
            var key = (process.Pid, process.CreationTime);
            bool late = there ? _late.Contains(key) : age > LateSeconds;
            if (!there)
                _log(FormattableString.Invariant($"relay hook loaded into {process.Exe} (pid {process.Pid}), {age:0.0} s after it started"), false);
            if (late && _late.Add(key))
                _log($"{process.Exe} was running already: start it again to link it", true);
            lock (_lock)
                _found.Add(new Found(process.Exe, process.Pid, process.CreationTime, block, late));
            return;
        }
        block.Dispose();
        if (outcome == SerialHookInjector.Outcome.NotReady)
            return;
        int attempts = _attempts[(process.Pid, process.CreationTime)] = outcome == SerialHookInjector.Outcome.Unsupported
            ? MaxAttempts : _attempts.GetValueOrDefault((process.Pid, process.CreationTime)) + 1;
        if (attempts == MaxAttempts)
            _log($"{process.Exe} cannot be linked: the relay hook could not be loaded", true);
    }

    public void Dispose() => _stop.Set();
}
