using System;
using System.Collections.Concurrent;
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
    /// <summary>The game sent bytes.</summary>
    [Signal] public delegate void data_receivedEventHandler(byte[] data);
    /// <summary>The game opened the port.</summary>
    [Signal] public delegate void openedEventHandler();
    /// <summary>The game closed the port or ended.</summary>
    [Signal] public delegate void closedEventHandler();

    /// <summary>The port's name in the game, "COM1" to "COM255".</summary>
    [Export] public string PortName { get => _endpoint.GamePort; set => _endpoint.GamePort = value; }
    /// <summary>Informative for a game's port: the game sets the rate itself.</summary>
    [Export] public int BaudRate { get => _endpoint.BaudRate; set => _endpoint.BaudRate = value; }
    /// <summary>Executable name to use in place of the cabinet's game, for test scenes.</summary>
    [Export] public string GameProgramOverride { get; set; } = "";

    private const int ReadWaitMs = 50;
    private const int MaxWaitingWrites = 1024;

    private readonly SerialEndpoint _endpoint = new();
    private readonly ConcurrentQueue<byte[]> _received = new();
    private ISerialChannel _channel;
    private BlockingCollection<byte[]> _toSend;
    private volatile bool _running;
    private bool _open, _warnedFull;

    /// <summary>The game has the port open.</summary>
    public bool IsOpen => _open;

    /// <summary>Sends bytes to the game. Never waits. They are dropped while the game has the port closed.</summary>
    public void Send(byte[] data)
    {
        if (_toSend == null || data == null || data.Length == 0 || _channel is not { IsOpen: true })
            return;
        if (_toSend.TryAdd((byte[])data.Clone()) || _warnedFull)
            return;
        _warnedFull = true;
        XRCadeApi.Write(this, $"{Name}: the game does not read {PortName}, bytes are dropped", true);
    }

    public override void _EnterTree()
    {
        Config.Changed += OnConfigChanged;
        FollowGame();
        try
        {
            _channel = SerialChannels.Create(_endpoint);
            _channel.ReadTimeout = ReadWaitMs;
            _channel.Open();
        }
        catch (Exception e)
        {
            XRCadeApi.Write(this, $"{Name}: {PortName} cannot be used: {e.Message}", true);
            _channel?.Dispose();
            _channel = null;
            return;
        }
        _toSend = new BlockingCollection<byte[]>(MaxWaitingWrites);
        _running = true;
        var channel = _channel;
        var toSend = _toSend;
        new Thread(() => Read(channel)) { IsBackground = true, Name = $"Package serial {PortName} read" }.Start();
        new Thread(() => Write(channel, toSend)) { IsBackground = true, Name = $"Package serial {PortName} write" }.Start();
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        _running = false;
        _toSend?.CompleteAdding();
        _toSend = null;
        _channel?.Dispose();
        _channel = null;
        _received.Clear();
        SetOpen(false);
    }

    public override void _Process(double delta)
    {
        if (_channel == null)
            return;
        bool open = _channel.IsOpen;
        if (open)
            SetOpen(true);
        while (_received.TryDequeue(out byte[] data))
            EmitSignal(SignalName.data_received, data);
        if (!open)
            SetOpen(false);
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

    private void Read(ISerialChannel channel)
    {
        byte[] buffer = new byte[4096];
        while (_running && channel == _channel)
        {
            int count;
            try { count = channel.Read(buffer, 0, buffer.Length); }
            catch (Exception) { return; } // disposed
            if (count > 0)
                _received.Enqueue(buffer[..count]);
            else if (!channel.IsOpen)
                Thread.Sleep(ReadWaitMs); // a closed channel may answer at once
        }
    }

    private static void Write(ISerialChannel channel, BlockingCollection<byte[]> toSend)
    {
        try
        {
            foreach (byte[] data in toSend.GetConsumingEnumerable())
                channel.Write(data, 0, data.Length);
        }
        catch (Exception) { } // disposed
        finally { toSend.Dispose(); }
    }
}
