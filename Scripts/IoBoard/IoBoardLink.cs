using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xrcade.Serial;

namespace Xrcade.IoBoard;

/// <summary>
/// The I/O board of one game. A background thread finds the process that reads the board, loads the hook
/// DLL into it and keeps what is held here in its shared memory. Everything may be called from any thread
/// and also while the game is not running: what is still held then applies as soon as it reads its board.
/// </summary>
public sealed class IoBoardLink : IDisposable
{
    public const string DllFileName = "xrcade_io_hook.dll";
    public const int Players = 2, Bits = 16, AnalogChannels = 8, Spinners = 4, CoinSlots = 2;

    /// <param name="GameProgram">Executable of the game.</param>
    /// <param name="IoProgram">Executable that reads the board; empty: find it.</param>
    /// <param name="VirtualBoard">XRCade answers the board itself when the program finds none.</param>
    /// <param name="DllPath">Full path of the hook DLL.</param>
    /// <param name="Log">Called on the link's thread; true: a warning.</param>
    public sealed record Setup(string GameProgram, string IoProgram, bool VirtualBoard, string DllPath, Action<string, bool> Log);

    private const int BeatMs = 100, SearchMs = 250, MaxAttempts = 20;
    /// <summary>Time for a program to show that it reads a board, before the next one is tried.</summary>
    private const long PatienceMs = 1500;
    private const long QuietMs = 20000;

    private readonly Setup _setup;
    private readonly string _game, _ioProgram;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stop = new();

    private readonly object _lock = new();
    private IoBoardMemory _board; // null unless connected
    private bool _disposed;
    private readonly int[] _setHolders = new int[Players * Bits], _clearHolders = new int[Players * Bits];
    private readonly int[] _claimHolders = new int[AnalogChannels + Spinners];
    private readonly ushort[] _values = new ushort[AnalogChannels + Spinners];
    private readonly byte[][] _outputs = { new byte[IoBoardMemory.OutputBytes], new byte[IoBoardMemory.OutputBytes], new byte[IoBoardMemory.OutputBytes] };
    private long _outputSequence;

    public IoBoardLink(Setup setup)
    {
        _setup = setup;
        _game = SerialHookNames.NormalizeExe(setup.GameProgram);
        _ioProgram = SerialHookNames.NormalizeExe(setup.IoProgram);
        _thread = new Thread(Run) { IsBackground = true, Name = "XRCade I/O board" };
        _thread.Start();
    }

    /// <summary>True while a program reads a board that XRCade can press buttons on.</summary>
    public bool IsConnected { get { lock (_lock) return _board != null; } }

    /// <summary>The newest report: buttons as the board or its emulation sent them, and as the program got them.</summary>
    internal (uint Before, uint After, long Reports) Seen
    {
        get
        {
            lock (_lock)
                return _board == null ? default : ((uint)_board.SeenButtons, (uint)(_board.SeenButtons >> 32), _board.Reports);
        }
    }

    /// <summary>Holds a button. Every Press needs its own Release: several parts may hold the same button.</summary>
    /// <param name="player">1 or 2.</param>
    /// <param name="bit">0 to 15.</param>
    /// <param name="activeLow">True for a button that the game sees as pressed when its bit is 0.</param>
    public void Press(int player, int bit, bool activeLow) => Hold(player, bit, activeLow, 1);

    public void Release(int player, int bit, bool activeLow) => Hold(player, bit, activeLow, -1);

    private void Hold(int player, int bit, bool activeLow, int change)
    {
        lock (_lock)
        {
            ref int holders = ref (activeLow ? _clearHolders : _setHolders)[(player - 1) * Bits + bit];
            holders = Math.Max(0, holders + change);
            WriteButtons();
        }
    }

    /// <summary>False when no game reads the board: a coin does not wait for one.</summary>
    /// <param name="slot">1 or 2.</param>
    public bool InsertCoin(int slot)
    {
        lock (_lock)
        {
            _board?.AddCoin(slot - 1);
            return _board != null;
        }
    }

    /// <summary>Takes over an analog channel (0 to 7) or, from 8 on, a spinner. Every Claim needs its own Unclaim.</summary>
    public void Claim(int channel, ushort value)
    {
        lock (_lock)
        {
            _claimHolders[channel]++;
            _values[channel] = value;
            WriteValues();
        }
    }

    public void SetValue(int channel, ushort value)
    {
        lock (_lock)
        {
            _values[channel] = value;
            if (_board != null)
                WriteValue(channel);
        }
    }

    public void Unclaim(int channel)
    {
        lock (_lock)
        {
            _claimHolders[channel] = Math.Max(0, _claimHolders[channel] - 1);
            WriteValues();
        }
    }

    /// <summary>The first four bytes of the general outputs, lowest bit of the first byte first.</summary>
    public uint GeneralOutputs { get { lock (_lock) return BitConverter.ToUInt32(_outputs[0]); } }

    /// <summary>A copy of the newest payload of one kind.</summary>
    public byte GetOutput(IoBoardOutput kind, int index) { lock (_lock) return _outputs[(int)kind][index]; }

    public byte[] GetOutputs(IoBoardOutput kind) { lock (_lock) return (byte[])_outputs[(int)kind].Clone(); }

    public void Dispose()
    {
        lock (_lock)
        {
            // From here on a newer link may use the same program.
            _disposed = true;
            _board?.Release();
            _board = null;
        }
        // Not waited for: loading the DLL into a busy program can take long. The thread cleans up.
        _stop.Set();
    }

    // ---- under _lock -------------------------------------------------------

    private void WriteButtons()
    {
        if (_board == null)
            return;
        uint set = 0, clear = 0;
        for (int i = 0; i < _setHolders.Length; i++)
        {
            if (_setHolders[i] > 0) set |= 1u << i;
            if (_clearHolders[i] > 0) clear |= 1u << i;
        }
        _board.SetButtons(set, clear);
    }

    private void WriteValue(int channel)
    {
        if (channel < AnalogChannels) _board.SetAnalog(channel, _values[channel]);
        else _board.SetSpinner(channel - AnalogChannels, _values[channel]);
    }

    private void WriteValues()
    {
        if (_board == null)
            return;
        int claims = 0;
        for (int i = 0; i < _values.Length; i++)
        {
            if (_claimHolders[i] == 0)
                continue;
            WriteValue(i);
            claims |= 1 << i;
        }
        _board.SetClaims(claims);
    }

    // ---- the link's thread -------------------------------------------------

    private sealed class Attached
    {
        public IoBoardProcesses.Candidate Process;
        public IoBoardMemory Memory;
        public long Since;
        public int Attempts;
        public bool Failed;
    }

    private readonly Dictionary<int, Attached> _tried = new();
    private readonly HashSet<string> _warned = new();
    private Attached _connected;
    private long _gameSince;
    private bool _toldNoBoard;

    private void Run()
    {
        try
        {
            while (!_stop.Wait(_connected != null ? BeatMs : SearchMs))
            {
                try
                {
                    if (_connected != null) KeepUp();
                    else Search();
                }
                catch (Exception e) { WarnOnce(e.Message); }
            }
        }
        finally
        {
            Disconnect();
            foreach (var attached in _tried.Values)
                attached.Memory?.Dispose();
            _tried.Clear();
            _stop.Dispose();
        }
    }

    private void KeepUp()
    {
        bool running = IoBoardProcesses.IsRunning(_connected.Process);
        if (!running || _connected.Memory.Mode == IoBoardMemory.BoardMode.None)
        {
            string exe = _connected.Process.Exe;
            Disconnect();
            Info(running ? $"{exe} closed the I/O board" : $"{exe} ended");
            return;
        }
        lock (_lock)
        {
            if (_disposed)
                return;
            _connected.Memory.Beat();
            ReadOutputs();
        }
    }

    private void ReadOutputs()
    {
        long sequence = _board.OutputSequence;
        if (sequence == _outputSequence || (sequence & 1) != 0)
            return;
        bool whole = true;
        for (int kind = 0; kind < _outputs.Length; kind++)
            whole &= _board.ReadOutput((IoBoardOutput)kind, _outputs[kind]);
        if (whole)
            _outputSequence = sequence;
    }

    private void Disconnect()
    {
        if (_connected == null)
            return;
        lock (_lock)
        {
            _board = null;
            if (!_disposed)
                _connected.Memory.Release();
            foreach (var output in _outputs)
                Array.Clear(output);
            _outputSequence = 0;
        }
        _connected = null;
        _gameSince = 0;
    }

    private void Search()
    {
        var candidates = IoBoardProcesses.Find(_game, _ioProgram);
        foreach (var (pid, attached) in _tried.ToArray())
        {
            // A related program can drop out of the list when the game ends; it is found again with the next one.
            if (IoBoardProcesses.IsRunning(attached.Process))
                continue;
            attached.Memory?.Dispose();
            _tried.Remove(pid);
        }
        if (candidates.Count == 0)
        {
            _gameSince = 0;
            _toldNoBoard = false;
            return;
        }
        long now = Environment.TickCount64;
        if (_gameSince == 0)
            _gameSince = now;

        foreach (var candidate in candidates)
        {
            if (!_tried.TryGetValue(candidate.Pid, out var attached))
                _tried[candidate.Pid] = attached = new Attached { Process = candidate };
            if (attached.Failed)
                continue;
            if (attached.Memory == null && !Attach(attached))
                continue;
            if (attached.Memory.Mode != IoBoardMemory.BoardMode.None)
            {
                Connect(attached);
                return;
            }
            if (now - attached.Since < PatienceMs)
                return;
        }
        if (!_toldNoBoard && now - _gameSince > QuietMs)
        {
            _toldNoBoard = true;
            Warn($"no program that was started with {(_ioProgram.Length > 0 ? _ioProgram : _game)} reads an I/O board; choose the program in the settings if it has one");
        }
    }

    private bool Attach(Attached attached)
    {
        var (pid, exe, created) = attached.Process;
        // Already there when XRCade was restarted.
        attached.Memory = IoBoardMemory.Open(pid);
        if (attached.Memory != null)
        {
            attached.Since = Environment.TickCount64;
            return true;
        }
        if (_ioProgram.Length == 0 && !IoBoardProcesses.CanSearchDevices(pid))
            return false;
        if (!File.Exists(_setup.DllPath))
        {
            WarnOnce($"{DllFileName} not found at {_setup.DllPath}. Build it with native/io_hook/build.ps1 or put it next to the XRCade executable");
            return false;
        }
        using var allowVirtual = _setup.VirtualBoard ? new EventWaitHandle(false, EventResetMode.ManualReset, IoBoardMemory.VirtualName(pid)) : null;
        var outcome = SerialHookInjector.Inject(pid, _setup.DllPath, out string message);
        if (outcome is SerialHookInjector.Outcome.Injected or SerialHookInjector.Outcome.AlreadyLoaded)
        {
            attached.Memory = IoBoardMemory.Open(pid);
            if (attached.Memory != null)
            {
                attached.Since = Environment.TickCount64;
                Info(FormattableString.Invariant($"I/O board hook loaded into {exe} (pid {pid}), {SerialHookInjector.AgeSeconds(created):0.0} s after it started"));
                return true;
            }
            message = outcome == SerialHookInjector.Outcome.AlreadyLoaded
                ? "the hook in the program is from another XRCade version; restart the game"
                : "the hook could not be installed";
            attached.Failed = true;
        }
        else if (outcome == SerialHookInjector.Outcome.Unsupported)
        {
            message = "it is a 32-bit program; the I/O board hook is 64-bit only";
            attached.Failed = true;
        }
        else if (++attached.Attempts >= MaxAttempts)
        {
            attached.Failed = true;
        }
        if (attached.Failed)
            Warn($"{exe} (pid {pid}): {message}");
        return false;
    }

    private void Connect(Attached attached)
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            _connected = attached;
            _board = attached.Memory;
            WriteButtons();
            WriteValues();
            _board.Beat();
            ReadOutputs();
        }
        Info($"{attached.Process.Exe} reads {(attached.Memory.Mode == IoBoardMemory.BoardMode.Virtual ? "XRCade's own I/O board" : "an I/O board")}");
    }

    private void Info(string message) => _setup.Log(message, false);
    private void Warn(string message) => _setup.Log(message, true);

    private void WarnOnce(string message)
    {
        if (_warned.Add(message))
            Warn(message);
    }
}
