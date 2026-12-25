using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;

namespace Xrcade.GameState;

/// <summary>Reads the notes of a running game on a thread of its own, as its <see cref="NoteSpec"/> says.</summary>
public sealed class NoteReader : IDisposable
{
    private const int IntervalMs = 5, SearchIntervalMs = 500;

    private readonly ProcessMemory _memory;
    private readonly INoteSource _source;
    private readonly Action<string, bool> _log;
    private readonly NoteScan _scan = new();
    private readonly ManualResetEventSlim _stop = new();
    private readonly Thread _thread;
    private volatile LiveNote[] _due = Array.Empty<LiveNote>();

    /// <summary>The notes the game waits for right now. A new array whenever they changed.</summary>
    public LiveNote[] Due => _due;

    /// <param name="log">Called on the reader's thread; true: a warning.</param>
    /// <exception cref="Win32Exception">The game's memory cannot be read.</exception>
    public NoteReader(int processId, NoteSpec spec, Action<string, bool> log)
    {
        _log = log;
        _memory = new ProcessMemory(processId);
        _source = spec switch
        {
            ScriptNoteSpec script => new ScriptNotes(script, _memory),
            ObjectNoteSpec objects => new ObjectNotes(objects, _memory),
            _ => throw new ArgumentException("unknown kind of notes", nameof(spec)),
        };
        _thread = new Thread(Run) { IsBackground = true, Name = "XRCade game notes" };
        _thread.Start();
    }

    private void Run()
    {
        bool seen = false;
        var clock = Stopwatch.StartNew();
        double spent = 0;
        long rounds = 0;
        int wait = 0;
        while (!_stop.Wait(wait))
        {
            double from = clock.Elapsed.TotalMilliseconds;
            try { _scan.Update(_source, from); }
            catch (Exception e)
            {
                _log($"the notes cannot be read: {e.Message}", true);
                break;
            }
            _due = _scan.Due;
            if (!seen && _due.Length > 0)
            {
                seen = true;
                _log("reading the notes of the game", false);
            }
            if (_scan.HasSong)
            {
                spent += clock.Elapsed.TotalMilliseconds - from;
                rounds++;
            }
            wait = _scan.HasSong ? IntervalMs : SearchIntervalMs;
        }
        _due = Array.Empty<LiveNote>();
        if (rounds > 0)
            _log(FormattableString.Invariant($"notes read {rounds} times, {spent / rounds:0.00} ms on average"), false);
    }

    public void Dispose()
    {
        _stop.Set();
        if (!_thread.Join(1000))
            return;
        _stop.Dispose();
        _memory.Dispose();
    }
}
