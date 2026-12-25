using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Godot;
using Xrcade.Serial;

namespace Xrcade.Cabinets.Ring;

/// <summary>
/// Feeds the game the state of the 240 touch cells over its two touch serial ports.
/// Cells 1-120 are the left half of the ring (game port COM4), cells 121-240 the right half (COM3),
/// numbered like the hitboxes in the model. Keeps running (touch disabled) if a port can't be opened.
/// </summary>
public partial class RingTouchSerial : Node
{
    public const int CellCount = 240;

    /// <summary>Right half of the ring, cells 121-240. Game port COM3; com0com partner COM5.</summary>
    [Export] public SerialEndpoint RightEndpoint;

    /// <summary>Left half of the ring, cells 1-120. Game port COM4; com0com partner COM6.</summary>
    [Export] public SerialEndpoint LeftEndpoint;

    /// <summary>Resend the touch state at least this often while the game is scanning.</summary>
    [Export(PropertyHint.Range, "0.01,5,0.01,suffix:s")] public float KeepAliveSeconds = 1.0f;

    private readonly List<RingTouchProtocol> _sides = new();
    private RingTouchProtocol _right, _left;
    private Thread _thread;
    private volatile bool _running;
    private readonly AutoResetEvent _changed = new(false);

    public override void _Ready()
    {
        RightEndpoint ??= DefaultEndpoint("COM3", "COM5");
        LeftEndpoint ??= DefaultEndpoint("COM4", "COM6");

        _right = OpenSide(RightEndpoint, 'R');
        _left = OpenSide(LeftEndpoint, 'L');
        if (_sides.Count == 0)
        {
            Log("no touch port could be opened, touch is disabled");
            return;
        }

        _running = true;
        _thread = new Thread(ThreadLoop) { IsBackground = true, Name = "Ring touch serial" };
        _thread.Start();
    }

    public override void _ExitTree()
    {
        _running = false;
        _changed.Set();
        _thread?.Join(500);
        _thread = null;
        foreach (var side in _sides)
        {
            try { side.Channel.Dispose(); } catch (Exception) { }
        }
        _sides.Clear();
    }

    /// <summary>Sets touch cell 1..240 and sends the change to the game.</summary>
    public void SetCell(int cell, bool pressed)
    {
        if (cell < 1 || cell > CellCount)
            return;
        if (cell <= RingTouchProtocol.CellsPerSide)
            _left?.SetCell(cell - 1, pressed);
        else
            _right?.SetCell(cell - 1 - RingTouchProtocol.CellsPerSide, pressed);
        _changed.Set();
    }

    private static SerialEndpoint DefaultEndpoint(string gamePort, string legacyPort) => new()
    {
        Transport = SerialTransport.Hook,
        GameProcess = "",
        GamePort = gamePort,
        LegacyPort = legacyPort,
        BaudRate = 115200,
    };

    private RingTouchProtocol OpenSide(SerialEndpoint endpoint, char side)
    {
        try
        {
            var channel = SerialChannels.Create(endpoint);
            channel.ReadTimeout = 5;
            channel.Open();
            var protocol = new RingTouchProtocol(channel, side, Log);
            _sides.Add(protocol);
            Log($"side {side} on {channel.Name}");
            return protocol;
        }
        catch (Exception e)
        {
            Log($"side {side} ({endpoint}) unavailable: {e.Message}", warning: true);
            return null;
        }
    }

    private void ThreadLoop()
    {
        var keepAlive = Stopwatch.StartNew();
        while (_running)
        {
            bool busy = false;
            foreach (var side in _sides)
            {
                try { busy |= side.Poll(); }
                catch (Exception e) { Log($"{side.Channel.Name}: read failed: {e.Message}", warning: true); }
            }

            bool changed = _changed.WaitOne(busy ? 0 : 2);
            if (changed || keepAlive.Elapsed.TotalSeconds >= KeepAliveSeconds)
            {
                keepAlive.Restart();
                foreach (var side in _sides)
                {
                    try { side.SendTouch(); }
                    catch (Exception e) { Log($"{side.Channel.Name}: write failed: {e.Message}", warning: true); }
                }
            }
        }
    }

    private static void Log(string message) => Log(message, false);

    private static void Log(string message, bool warning)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] Ring touch: {message}";
        if (warning) GD.PushWarning(line);
        else GD.Print(line);
    }
}
