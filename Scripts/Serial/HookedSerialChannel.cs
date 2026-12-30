using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Xrcade.Cabinets;

namespace Xrcade.Serial;

/// <summary>
/// ISerialChannel for a COM port inside a hooked game process. XRCade claims the port with a named
/// event and serves it through a named pipe; the hook DLL in the game connects the game's COM port
/// handle to that pipe (see <see cref="SerialHookNames"/>). The game may start, stop and restart at
/// any time: IsOpen follows the connection and the pipe server keeps accepting new connections.
/// The game process may be empty (the channel stays idle) and may change while the channel is open.
/// </summary>
public sealed class HookedSerialChannel : ISerialChannel
{
    private const int BufferSize = 64 * 1024;
    private const int WriteTimeoutMs = 1000;
    // The connected game, one listener for its next connection, and connections being torn down
    // while a game reopens its port in quick succession.
    private const int MaxInstances = 16;

    private readonly object _rxLock = new();
    private readonly byte[] _rx = new byte[BufferSize];
    private int _rxHead, _rxCount;
    private readonly object _writeLock = new();

    private readonly object _stateLock = new(); // Open, Close and SetTarget
    private string _exe;
    private string _port; // null when it is not a COM port name
    private Session _session; // set while a port is claimed
    private volatile string _name;
    private volatile bool _open;
    private NamedPipeServerStream _pipe; // set while the game is connected
    private volatile int _pipePid;
    private byte[] _pausedLatest;
    private bool _warnedOverflow;
    private int _baudOverride;
    private string[] _requiredGameSettings = Array.Empty<string>();

    /// <summary>One claimed port of one game process, from Open/SetTarget until the next change.</summary>
    private sealed class Session
    {
        public string Exe, Port;
        public EventWaitHandle Claim;
        public SharedBaud Baud;
        public SharedSettings Settings;
        public CancellationTokenSource Cts;
        public Thread Thread;
        public Thread PauseThread;
    }

    public HookedSerialChannel(string gameProcess, string gamePort) => ApplyTarget(gameProcess, gamePort);

    /// <summary>Raised once, when the channel is disposed.</summary>
    public event Action Disposed;

    public string Name => _name;

    public bool IsOpen => Volatile.Read(ref _pipe) is { IsConnected: true };

    private int PortNumber => _port != null && _port.Length > 3 && int.TryParse(_port.AsSpan(3), out int number) ? number : 0;

    public int BytesToRead
    {
        get { lock (_rxLock) return _rxCount; }
    }

    public int ReadTimeout { get; set; } = 100;

    public string SessionNote
    {
        get => _open && Volatile.Read(ref _pipe) is { } pipe
            ? GameSessionNote.Read(_exe, _port, GameSessionNote.IdentifyClient(pipe.SafePipeHandle)) : null;
        set
        {
            if (_open && Volatile.Read(ref _pipe) is { } pipe)
                GameSessionNote.Write(_exe, _port, GameSessionNote.IdentifyClient(pipe.SafePipeHandle), value);
        }
    }

    /// <summary>
    /// Experimental: paces the line at this baud rate in both directions, 0 = off (the default). A
    /// hooked port has no baud limit of its own: without an override bytes pass as fast as both
    /// sides move them, whatever rate the game sets. The game never sees the override. Changes
    /// apply at once, also while the game runs; no bytes are lost or reordered.
    /// Rates outside <see cref="SharedBaud.MinPaced"/>..<see cref="SharedBaud.MaxPaced"/> are ignored
    /// with a warning.
    /// </summary>
    public int ExperimentalBaudOverride
    {
        get => Volatile.Read(ref _baudOverride);
        set
        {
            lock (_stateLock)
            {
                if (value != 0 && (value < SharedBaud.MinPaced || value > SharedBaud.MaxPaced))
                {
                    SerialLog.Warning($"{Name}: experimental baud override {value} is out of range " +
                                      $"({SharedBaud.MinPaced}-{SharedBaud.MaxPaced}); the line stays unpaced");
                    value = 0;
                }
                if (value == _baudOverride) return;
                Volatile.Write(ref _baudOverride, value);
                if (_session?.Baud != null) _session.Baud.Value = value;
                SerialLog.Info(value == 0
                    ? $"{Name}: experimental baud override off"
                    : $"{Name}: experimental baud override: line paced at {value} baud");
            }
        }
    }

    /// <summary>
    /// Values the game has to find in its .ini file so that it opens this port, as "Section/Key=Value"
    /// entries such as "Input/FakePanel=0". The file itself is never changed. A malformed entry is
    /// logged once and ignored.
    /// </summary>
    public string[] RequiredGameSettings
    {
        get => _requiredGameSettings;
        set
        {
            var valid = ValidateSettings(value);
            lock (_stateLock)
            {
                _requiredGameSettings = valid;
                _session?.Settings?.Write(_requiredGameSettings);
            }
        }
    }

    private string[] ValidateSettings(string[] entries)
    {
        if (entries == null || entries.Length == 0) return Array.Empty<string>();
        var valid = new List<string>(entries.Length);
        foreach (var raw in entries)
        {
            var entry = raw ?? "";
            if (!IsSettingEntry(entry))
            {
                var shown = entry.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\0", "\\0");
                SerialLog.Warning($"{Name}: required game setting '{shown}' is malformed (want Section/Key=Value); ignored");
                continue;
            }
            valid.Add(entry);
        }
        return valid.Count == 0 ? Array.Empty<string>() : valid.ToArray();
    }

    private static bool IsSettingEntry(string entry)
    {
        if (entry.Length == 0 || entry.Contains('\r') || entry.Contains('\n') || entry.Contains('\0')) return false;
        int slash = entry.IndexOf('/');
        if (slash <= 0) return false;
        return entry.IndexOf('=', slash + 1) > slash + 1;
    }

    /// <summary>
    /// Serves another game process or port from now on. An empty process leaves the channel idle.
    /// Readers keep waiting across the change; bytes of the previous game are discarded.
    /// </summary>
    public void SetTarget(string gameProcess, string gamePort)
    {
        lock (_stateLock)
        {
            if (!ApplyTarget(gameProcess, gamePort) || !_open) return;
            StopSession();
            StartSession();
        }
    }

    public void Open()
    {
        lock (_stateLock)
        {
            if (_open) return;
            _open = true;
            StartSession();
        }
    }

    public void Close()
    {
        lock (_stateLock)
        {
            if (!_open) return;
            _open = false;
            StopSession();
        }
        lock (_rxLock) Monitor.PulseAll(_rxLock);
    }

    // True when the target really changed ("Game" and "game.exe" are the same).
    private bool ApplyTarget(string gameProcess, string gamePort)
    {
        var exe = SerialHookNames.NormalizeExe(gameProcess);
        var port = SerialHookNames.NormalizePort(gamePort);
        var name = $"{(exe.Length > 0 ? exe : "(no game)")}:{port ?? gamePort}";
        if (name == _name) return false;
        _exe = exe;
        _port = port;
        _name = name;
        return true;
    }

    private void StartSession()
    {
        if (_port == null)
        {
            SerialLog.Warning($"{Name}: not a COM port name (use COM1 to COM255); the port stays idle");
            return;
        }
        if (_exe.Length == 0)
        {
            SerialLog.Info($"{Name}: no game process set; the port stays idle until one is set");
            return;
        }
        var s = new Session { Exe = _exe, Port = _port };
        bool createdNew;
        try
        {
            // Before the claim: the hook reads the settings as soon as it serves the port.
            s.Settings = new SharedSettings(SerialHookNames.SettingsName(s.Exe, s.Port));
            s.Settings.Write(_requiredGameSettings);
        }
        catch (Exception e)
        {
            SerialLog.Warning($"{Name}: cannot publish the required game settings, they have no effect: {e.Message}");
        }
        try
        {
            // Before the claim: the hook reads the override as soon as it sees the port claimed.
            s.Baud = new SharedBaud(SerialHookNames.BaudName(s.Exe, s.Port)) { Value = _baudOverride };
        }
        catch (Exception e)
        {
            SerialLog.Warning($"{Name}: cannot publish the baud override, it has no effect: {e.Message}");
        }
        try
        {
            s.Claim = CreateClaim(SerialHookNames.ClaimName(s.Exe, s.Port), out createdNew);
        }
        catch (Exception e)
        {
            SerialLog.Warning($"{Name}: cannot claim the port: {e.Message}");
            s.Baud?.Dispose();
            s.Settings?.Dispose();
            return;
        }
        if (!createdNew)
            SerialLog.Warning($"{Name}: another channel already serves this port; the game connects to only one of them");
        s.Cts = new CancellationTokenSource();
        s.Thread = new Thread(() => ServeLoop(s, Name)) { IsBackground = true, Name = $"Serial {Name}" };
        s.PauseThread = new Thread(() => FlushPausedLoop(s)) { IsBackground = true, Name = $"Serial {Name} pause" };
        _session = s;
        s.Thread.Start();
        s.PauseThread.Start();
        SerialHookService.Watch(s.Exe);
        SerialLog.Info($"{Name}: waiting for the game");
    }

    private void StopSession()
    {
        var s = _session;
        if (s == null) return;
        _session = null;
        SerialHookService.Unwatch(s.Exe);
        s.Claim.Dispose(); // first, so the hook does not reconnect
        s.Baud?.Dispose();
        s.Settings?.Dispose();
        s.Cts.Cancel();
        s.Thread.Join(1000);
        s.PauseThread?.Join(1000);
        lock (_writeLock)
        {
            NamedPipeServerStream pipe = Interlocked.Exchange(ref _pipe, null);
            _pipePid = 0;
            _pausedLatest = null;
            try { pipe?.Dispose(); } catch (Exception) { }
        }
        lock (_rxLock) _rxHead = _rxCount = 0;
        // Cts is not disposed: a reader thread may still look at its token.
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        if (count <= 0) return 0;
        lock (_rxLock)
        {
            if (!WaitForData()) return 0;
            int n = Math.Min(count, _rxCount);
            int first = Math.Min(n, _rx.Length - _rxHead);
            Buffer.BlockCopy(_rx, _rxHead, buffer, offset, first);
            Buffer.BlockCopy(_rx, 0, buffer, offset + first, n - first);
            _rxHead = (_rxHead + n) % _rx.Length;
            _rxCount -= n;
            return n;
        }
    }

    public int ReadByte()
    {
        lock (_rxLock)
        {
            if (!WaitForData()) return -1;
            int b = _rx[_rxHead];
            _rxHead = (_rxHead + 1) % _rx.Length;
            _rxCount--;
            return b;
        }
    }

    public void Write(byte[] buffer, int offset, int count)
    {
        if (buffer == null || count <= 0)
            return;
        if (Volatile.Read(ref _pipe) == null)
            return;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            NamedPipeServerStream pipe = Volatile.Read(ref _pipe);
            if (pipe == null)
                return;
            int pid = _pipePid;
            using (GamePause.EnterSerialWrite(pid))
            {
                lock (_writeLock)
                {
                    if (Volatile.Read(ref _pipe) != pipe || _pipePid != pid)
                        continue;
                    int port = PortNumber;
                    if (GamePause.IsSerialWriteBlocked(pid, port))
                    {
                        _pausedLatest = buffer.AsSpan(offset, count).ToArray();
                        return;
                    }
                    FlushPausedLocked(pipe, pid, port);
                    WriteToPipeLocked(pipe, buffer, offset, count, pid, port);
                    return;
                }
            }
        }
    }

    private void FlushPausedLocked(NamedPipeServerStream pipe, int pid, int port)
    {
        if (_pausedLatest == null)
            return;
        byte[] latest = _pausedLatest;
        _pausedLatest = null;
        if (Volatile.Read(ref _pipe) != pipe)
            return;
        WriteToPipeLocked(pipe, latest, 0, latest.Length, pid, port);
    }

    private void WriteToPipeLocked(NamedPipeServerStream pipe, byte[] buffer, int offset, int count, int pid, int port)
    {
        try
        {
            if (!WaitWritten(pipe.WriteAsync(buffer, offset, count), count, pid, port))
            {
                SerialLog.Warning($"{Name}: the game stopped reading; dropping the connection");
                pipe.Dispose();
            }
        }
        catch (Exception) { } // disconnected meanwhile; the serve loop notices
    }

    private void FlushPausedLoop(Session session)
    {
        CancellationToken ct = session.Cts.Token;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe = Volatile.Read(ref _pipe);
            int pid = _pipePid;
            bool pending;
            lock (_writeLock)
                pending = _pausedLatest != null;
            if (pipe != null && pid > 0 && pending)
            {
                using (GamePause.EnterSerialWrite(pid))
                {
                    int port = PortNumber;
                    if (!GamePause.IsSerialWriteBlocked(pid, port))
                    {
                        lock (_writeLock)
                        {
                            if (Volatile.Read(ref _pipe) == pipe && _pipePid == pid)
                                FlushPausedLocked(pipe, pid, port);
                        }
                    }
                }
            }
            ct.WaitHandle.WaitOne(pending ? 10 : 100);
        }
    }

    // A paced line takes bytes no faster than its baud rate, so once its buffers are full the caller
    // waits like on a real port, at most for the time the bytes ahead of it need.
    private bool WaitWritten(Task written, int count, int pid, int port)
    {
        var active = Stopwatch.StartNew();
        bool paused = false;
        while (true)
        {
            if (written.Wait(50))
            {
                active.Stop();
                return true;
            }
            bool blocked = GamePause.IsPaused(pid) || GamePause.IsSerialWriteBlocked(pid, port);
            if (blocked && !paused)
            {
                active.Stop();
                paused = true;
            }
            else if (!blocked && paused)
            {
                active.Start();
                paused = false;
            }
            if (paused)
                continue;
            int baud = ExperimentalBaudOverride;
            double limit = WriteTimeoutMs + (baud == 0 ? 0 : (2.0 * BufferSize + count) * 12 * 1000 / baud);
            if (active.ElapsedMilliseconds >= limit) return false;
        }
    }

    public void Dispose()
    {
        Close();
        Interlocked.Exchange(ref Disposed, null)?.Invoke();
    }

    // Waits (with _rxLock held) until bytes are buffered; false on timeout or close.
    private bool WaitForData()
    {
        int timeout = ReadTimeout;
        long deadline = Environment.TickCount64 + timeout;
        while (_rxCount == 0)
        {
            if (!_open || timeout == 0) return false;
            if (timeout < 0)
            {
                Monitor.Wait(_rxLock);
                continue;
            }
            long left = deadline - Environment.TickCount64;
            if (left <= 0 || !Monitor.Wait(_rxLock, (int)left) && _rxCount == 0) return false;
        }
        return true;
    }

    // Keeps one pipe instance listening at all times, also while the game is connected, so a game
    // that reopens its port (or restarts) reconnects at once. The newest connection wins.
    private void ServeLoop(Session session, string label)
    {
        var ct = session.Cts.Token;
        var name = SerialHookNames.PipeName(session.Exe, session.Port);
        bool warnedCreate = false;
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = CreatePipe(name);
            }
            catch (Exception e)
            {
                if (!warnedCreate) SerialLog.Warning($"{label}: cannot create pipe {name}: {e.Message}; retrying");
                warnedCreate = true;
                ct.WaitHandle.WaitOne(1000);
                continue;
            }
            try
            {
                pipe.WaitForConnectionAsync(ct).GetAwaiter().GetResult();
            }
            catch (Exception)
            {
                pipe.Dispose();
                continue; // cancelled, or the client vanished before we saw it
            }
            NamedPipeServerStream previous;
            lock (_writeLock)
            {
                previous = Interlocked.Exchange(ref _pipe, pipe);
                _pipePid = ClientProcessId(pipe);
                _pausedLatest = null;
            }
            if (previous != null)
            {
                SerialLog.Info($"{label}: game reconnected");
                try { previous.Dispose(); } catch (Exception) { }
            }
            else
            {
                SerialLog.Info($"{label}: game connected");
            }
            lock (_rxLock) _rxHead = _rxCount = 0; // a fresh game session
            new Thread(() => ReadLoop(pipe, label, ct)) { IsBackground = true, Name = $"Serial {label} reader" }.Start();
        }
    }

    private void ReadLoop(NamedPipeServerStream pipe, string label, CancellationToken ct)
    {
        var buf = new byte[4096];
        try
        {
            while (true)
            {
                int n = pipe.ReadAsync(buf, 0, buf.Length, ct).GetAwaiter().GetResult();
                if (n == 0) break;
                Received(pipe, buf, n);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (Exception e) { SerialLog.Warning($"{label}: {e.Message}"); }
        bool wasCurrent;
        lock (_writeLock)
        {
            wasCurrent = Interlocked.CompareExchange(ref _pipe, null, pipe) == pipe;
            if (wasCurrent)
            {
                _pipePid = 0;
                _pausedLatest = null;
            }
        }
        try { pipe.Dispose(); } catch (Exception) { }
        if (wasCurrent && !ct.IsCancellationRequested) SerialLog.Info($"{label}: game disconnected");
    }

    private void Received(NamedPipeServerStream pipe, byte[] data, int n)
    {
        lock (_rxLock)
        {
            if (Volatile.Read(ref _pipe) != pipe) return; // a leftover of the previous connection
            int free = _rx.Length - _rxCount;
            if (n > free)
            {
                if (!_warnedOverflow) SerialLog.Warning($"{Name}: receive buffer full, dropping {n - free} bytes");
                _warnedOverflow = true;
                n = free;
            }
            for (int i = 0; i < n; i++) _rx[(_rxHead + _rxCount + i) % _rx.Length] = data[i];
            _rxCount += n;
            Monitor.PulseAll(_rxLock);
        }
    }

    // The game may run elevated or not, independently of XRCade: grant the user and administrators
    // access explicitly instead of relying on the token's default DACL (which leaves out the user
    // when XRCade is elevated).
    private static NamedPipeServerStream CreatePipe(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            var security = new PipeSecurity();
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl,
                AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                PipeAccessRights.FullControl, AccessControlType.Allow));
            return NamedPipeServerStreamAcl.Create(name, PipeDirection.InOut, MaxInstances, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, BufferSize, BufferSize, security);
        }
        return new NamedPipeServerStream(name, PipeDirection.InOut, MaxInstances, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, BufferSize, BufferSize);
    }

    private static int ClientProcessId(NamedPipeServerStream pipe)
    {
        try
        {
            return OperatingSystem.IsWindows() && GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid)
                ? (int)pid : 0;
        }
        catch (Exception) { return 0; }
    }

    internal static EventWaitHandle CreateClaim(string name, out bool createdNew)
    {
        if (OperatingSystem.IsWindows())
        {
            var security = new EventWaitHandleSecurity();
            security.AddAccessRule(new EventWaitHandleAccessRule(WindowsIdentity.GetCurrent().User,
                EventWaitHandleRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new EventWaitHandleAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                EventWaitHandleRights.FullControl, AccessControlType.Allow));
            return EventWaitHandleAcl.Create(false, EventResetMode.ManualReset, name, out createdNew, security);
        }
        return new EventWaitHandle(false, EventResetMode.ManualReset, name, out createdNew);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);
}
