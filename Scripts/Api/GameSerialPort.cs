using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Serial;
using Xrcade.Settings;

namespace Xrcade.Api;

/// <summary>
/// The cabinet's end of a serial port that the game opens: a touch panel, an LED board, a card reader.
/// No COM port is needed on the PC. Reads and writes on its own threads, signals come on the main thread.
/// </summary>
[GlobalClass]
public partial class GameSerialPort : Node
{
    /// <summary>The game sent bytes. Not sent with a <see cref="Responder"/>, which gets them itself.</summary>
    [Signal] public delegate void data_receivedEventHandler(byte[] data);
    /// <summary>A value that <see cref="Responder"/> handed over with <see cref="Post"/>.</summary>
    [Signal] public delegate void postedEventHandler(Variant value);
    /// <summary>The game opened the port.</summary>
    [Signal] public delegate void openedEventHandler();
    /// <summary>The game closed the port or ended, or this node leaves the tree. <see cref="SessionNote"/> can still be set then.</summary>
    [Signal] public delegate void closedEventHandler();

    /// <summary>The port's name in the game, "COM1" to "COM255".</summary>
    [Export] public string PortName { get => _endpoint.GamePort; set => _endpoint.GamePort = value; }
    /// <summary>Informative for a game's port: the game sets the rate itself.</summary>
    [Export] public int BaudRate { get => _endpoint.BaudRate; set => _endpoint.BaudRate = value; }
    /// <summary>Executable name to use in place of the cabinet's game, for test scenes.</summary>
    [Export] public string GameProgramOverride { get; set; } = "";
    /// <summary>Use this in place of <see cref="PortName"/> and <see cref="BaudRate"/>, for a real or virtual COM port of the PC.</summary>
    [Export] public SerialEndpoint Endpoint { get => _endpoint; set => _endpoint = value ?? new SerialEndpoint(); }

    /// <summary>
    /// Values the game has to find in its .ini file so that it opens this port, as "Section/Key=Value"
    /// entries such as "Input/FakePanel=0". The file itself is never changed. A malformed entry is
    /// logged once and ignored.
    /// </summary>
    [Export] public string[] RequiredGameSettings
    {
        get => _requiredGameSettings;
        set
        {
            _requiredGameSettings = value ?? Array.Empty<string>();
            if (_channel is { } channel) channel.RequiredGameSettings = _requiredGameSettings;
        }
    }

    private const int ReadWaitMs = 50;
    private const int MaxWaitingWrites = 1024;
    private const int StopWaitMs = 500;
    private const int FailedWaitMs = 1000;

    private SerialEndpoint _endpoint = new();
    private string[] _requiredGameSettings = Array.Empty<string>();
    private enum Event { Opened, Closed, Data, Posted }
    private readonly ConcurrentQueue<(Event What, Variant Value)> _events = new();
    private int _telling;
    // Writing can take as long as a slow line needs, so the main thread only ever takes the other lock.
    private readonly object _writeLock = new(), _repeatLock = new();
    private ISerialChannel _channel;
    private BlockingCollection<byte[]> _toSend;
    private Thread _reader;
    private ManualResetEventSlim _stopReading;
    private volatile bool _running;
    private bool _open, _warnedFull;
    private Callable _responder;
    private volatile bool _responds;

    // Guarded by _repeatLock.
    private byte[] _repeated = Array.Empty<byte>();
    private int _repeatMs;
    private bool _repeating, _repeatedChanged;

    /// <summary>The game has the port open.</summary>
    public bool IsOpen => _open;

    /// <summary>
    /// Answers the game at once, for devices whose setup is many questions: gets the bytes that arrived and returns
    /// the bytes to send. It also gets an empty array each time the game opens the port. It runs on another thread, so it may
    /// only use its own data and this node's <see cref="Send"/>, <see cref="Post"/>, <see cref="SetRepeated"/>,
    /// <see cref="Repeating"/> and <see cref="SessionNote"/>. Set it in _enter_tree, so nothing is missed.
    /// </summary>
    public Callable Responder
    {
        get => _responder;
        set
        {
            _responder = value;
            _responds = value.Target != null || value.Delegate != null;
        }
    }

    /// <summary>Text that is kept for the running game, also when XRCade is restarted. "" when there is none or the port is closed.</summary>
    public string SessionNote
    {
        get => _channel?.SessionNote ?? "";
        set
        {
            if (_channel is { } channel)
                channel.SessionNote = string.IsNullOrEmpty(value) ? null : value;
        }
    }

    /// <summary>Sends the bytes of <see cref="SetRepeated"/> over and over. Goes off when the game closes the port.</summary>
    public bool Repeating
    {
        get { lock (_repeatLock) return _repeating; }
        set
        {
            lock (_repeatLock)
            {
                if (_repeating == value)
                    return;
                _repeating = _repeatedChanged = value;
            }
            Wake();
        }
    }

    /// <summary>
    /// For devices that report all the time: what to send every <paramref name="everyMs"/> milliseconds while
    /// <see cref="Repeating"/> is on. Other bytes than before are sent at once.
    /// </summary>
    public void SetRepeated(byte[] data, int everyMs)
    {
        lock (_repeatLock)
        {
            _repeatMs = Math.Max(1, everyMs);
            if (data == null || data.AsSpan().SequenceEqual(_repeated))
                return;
            _repeated = (byte[])data.Clone();
            _repeatedChanged = true;
            if (!_repeating)
                return;
        }
        Wake();
    }

    /// <summary>Hands a value from <see cref="Responder"/> to the main thread, which gets it with the signal posted.</summary>
    public void Post(Variant value) => Tell(Event.Posted, value);

    /// <summary>Sends bytes to the game. Never waits. They are dropped while the game has the port closed.</summary>
    public void Send(byte[] data)
    {
        if (_toSend is not { } toSend || data == null || data.Length == 0 || _channel is not { IsOpen: true })
            return;
        if (TryAdd(toSend, (byte[])data.Clone()) || _warnedFull)
            return;
        _warnedFull = true;
        XRCadeApi.Write(this, $"{Name}: the game does not read {_endpoint}, bytes are dropped", true);
    }

    private void Wake()
    {
        if (_toSend is { } toSend)
            TryAdd(toSend, Array.Empty<byte>());
    }

    private static bool TryAdd(BlockingCollection<byte[]> toSend, byte[] data)
    {
        try { return toSend.TryAdd(data); }
        catch (InvalidOperationException) { return true; } // the node leaves the tree
    }

    public override void _EnterTree()
    {
        Config.Changed += OnConfigChanged;
        FollowGame();
        try
        {
            _channel = SerialChannels.Create(_endpoint);
            _channel.RequiredGameSettings = _requiredGameSettings;
            _channel.ReadTimeout = ReadWaitMs;
            _channel.Open();
        }
        catch (Exception e)
        {
            XRCadeApi.Write(this, $"{Name}: {_endpoint} cannot be used: {e.Message}", true);
            _channel?.Dispose();
            _channel = null;
            return;
        }
        _toSend = new BlockingCollection<byte[]>(MaxWaitingWrites);
        _running = true;
        var channel = _channel;
        var toSend = _toSend;
        var stop = _stopReading = new ManualResetEventSlim(false);
        _reader = new Thread(() => Read(channel, stop)) { IsBackground = true, Name = $"Package serial {_endpoint} read" };
        _reader.Start();
        new Thread(() => Write(channel, toSend)) { IsBackground = true, Name = $"Package serial {_endpoint} write" }.Start();
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        SetOpen(false);
        _running = false;
        _stopReading?.Set();
        _toSend?.CompleteAdding();
        _toSend = null;
        _channel?.Dispose();
        // The responder belongs to the cabinet, which is freed next.
        _reader?.Join(StopWaitMs);
        _reader = null;
        _stopReading = null;
        _channel = null;
        _events.Clear();
    }

    // Nothing runs each frame: a cabinet has several ports, and they are quiet most of the time.
    private void Tell(Event what, Variant value = default)
    {
        _events.Enqueue((what, value));
        if (Interlocked.Exchange(ref _telling, 1) == 0)
            CallDeferred(MethodName.TellMainThread);
    }

    private void TellMainThread()
    {
        Volatile.Write(ref _telling, 0);
        while (_channel != null && _events.TryDequeue(out var next))
        {
            if (next.What is Event.Data or Event.Posted)
                EmitSignal(next.What == Event.Data ? SignalName.data_received : SignalName.posted, next.Value);
            else
                SetOpen(next.What == Event.Opened);
        }
    }

    private void SetOpen(bool open)
    {
        if (open == _open)
            return;
        _open = open;
        _warnedFull = false;
        EmitSignal(open ? SignalName.opened : SignalName.closed);
    }

    private void OnConfigChanged(string path)
    {
        string id = CabinetContext.IdOf(this);
        if (id.Length > 0 && path.StartsWith(id, StringComparison.Ordinal))
            FollowGame();
    }

    private void FollowGame()
    {
        _endpoint.GameProcess = GameProgramOverride.Length > 0 ? GameProgramOverride : CabinetContext.ProgramOf(this);
        string id = CabinetContext.IdOf(this);
        _endpoint.ExperimentalBaudOverride = id.Length == 0 ? 0 : GameProgram.BaudOverrideOf(id);
    }

    private void Read(ISerialChannel channel, ManualResetEventSlim stop)
    {
        byte[] buffer = new byte[4096];
        bool connected = false, greeted = false;
        while (_running && channel == _channel)
        {
            try
            {
                int count = channel.Read(buffer, 0, buffer.Length);
                if (channel.IsOpen != connected)
                {
                    connected = !connected;
                    greeted = false;
                    Repeating = false;
                    Tell(connected ? Event.Opened : Event.Closed);
                }
                if (connected && _responds && !greeted)
                {
                    greeted = true;
                    Respond(channel, Array.Empty<byte>());
                }
                if (count > 0)
                {
                    if (_responds)
                        Respond(channel, buffer[..count]);
                    else
                        Tell(Event.Data, buffer[..count]);
                }
                else if (!connected)
                {
                    if (stop.Wait(ReadWaitMs)) // a closed channel may answer at once
                        break;
                }
            }
            catch (Exception e)
            {
                if (_running)
                    XRCadeApi.Write(null, $"{_endpoint}: reading failed: {e.Message}", true);
                if (stop.Wait(FailedWaitMs))
                    break;
            }
        }
    }

    private void Respond(ISerialChannel channel, byte[] data)
    {
        if (!_responds || !_running)
            return;
        using Variant argument = data;
        // What it turns on with Repeating has to come after its answer.
        lock (_writeLock)
        {
            using Variant answer = _responder.Call(argument);
            if (answer.VariantType == Variant.Type.PackedByteArray && answer.AsByteArray() is { Length: > 0 } reply)
                channel.Write(reply, 0, reply.Length);
        }
    }

    private void Write(ISerialChannel channel, BlockingCollection<byte[]> toSend)
    {
        long sentAt = 0;
        try
        {
            while (!toSend.IsCompleted)
            {
                int wait;
                lock (_writeLock)
                {
                    byte[] repeated = NextRepeated(ref sentAt, out wait);
                    if (repeated != null)
                        channel.Write(repeated, 0, repeated.Length);
                }
                if (!toSend.TryTake(out byte[] data, wait) || data.Length == 0)
                    continue;
                lock (_writeLock)
                    channel.Write(data, 0, data.Length);
            }
        }
        catch (Exception) { } // disposed
        finally { toSend.Dispose(); }
    }

    /// <summary>Null while there is nothing to send yet; then how long to wait.</summary>
    private byte[] NextRepeated(ref long sentAt, out int waitMs)
    {
        lock (_repeatLock)
        {
            waitMs = Timeout.Infinite;
            if (!_repeating || _repeated.Length == 0)
                return null;
            int left = _repeatedChanged ? 0 : (int)Math.Ceiling(_repeatMs - Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds);
            waitMs = left > 0 ? left : _repeatMs;
            if (left > 0)
                return null;
            _repeatedChanged = false;
            sentAt = Stopwatch.GetTimestamp();
            return _repeated;
        }
    }
}
