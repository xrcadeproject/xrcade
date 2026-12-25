using Godot;
using Xrcade.Serial;
using Xrcade.WashingMachine;
using System;
using System.Threading;

/// <summary>One player's touch panel: answers the game's setup and reports the touched areas.</summary>
public partial class WasherTouchSerial : Node
{
    /// <summary>Touch panel port: Hook transport into the game's COM3 (P1) / COM4 (P2), legacy com0com COM5 / COM6.</summary>
    [Export]
    public SerialEndpoint Endpoint;

    private const string ScanningNote = "scanning";
    /// <summary>The real panel reports all the time. A change is sent at once, the rest at this pace.</summary>
    private const int ReportIntervalMs = 20;
    private const int HeaderLength = 1;

    private readonly WasherTouchProtocol protocol = new();
    private readonly byte[] report = { (byte)'(', 0, 0, 0, 0, 0, 0, 0, (byte)')' };
    private readonly byte[] local = new byte[sizeof(ulong)], remote = new byte[sizeof(ulong)];
    private readonly object reportLock = new();
    private readonly AutoResetEvent touchChanged = new(false);
    private ISerialChannel serial;
    private Thread thread;
    private volatile bool running = true;

    public override void _Ready()
    {
        if (Endpoint == null)
        {
            GD.PushWarning($"{Name}: no serial Endpoint set, touch input is disabled");
            return;
        }
        try
        {
            serial = SerialChannels.Create(Endpoint);
            serial.ReadTimeout = 0;
            serial.Open();
        }
        catch (Exception ex)
        {
            GD.PushWarning($"{Endpoint}: Failed to Open Serial Ports: {ex.Message}");
            return;
        }
        thread = new Thread(Run) { IsBackground = true, Name = $"Touch {Endpoint}" };
        thread.Start();
    }

    public override void _ExitTree()
    {
        running = false;
        touchChanged.Set();
        thread?.Join(500);
        serial?.Dispose();
    }

    public void ChangeTouch(TouchArea area, bool touched)
    {
        int bit = (int)area;
        lock (reportLock)
        {
            ref byte cell = ref local[bit / 8];
            byte mask = (byte)(1 << (bit % 8));
            cell = touched ? (byte)(cell | mask) : (byte)(cell & ~mask);
            UpdateReport();
        }
        touchChanged.Set();
    }

    /// <summary>Cells the player at this PC touches, one bit per <see cref="TouchArea"/>.</summary>
    public ulong Touched
    {
        get { lock (reportLock) return BitConverter.ToUInt64(local); }
    }

    /// <summary>Everything the game is told: the own touches and those of the others.</summary>
    public ulong Reported
    {
        get { lock (reportLock) return BitConverter.ToUInt64(local) & ReportedCells | BitConverter.ToUInt64(remote); }
    }

    /// <summary>Cells that players on other PCs touch. They count together with the own ones.</summary>
    public void SetTouchedByOthers(ulong cells)
    {
        lock (reportLock)
        {
            if (BitConverter.ToUInt64(remote) == cells)
                return;
            BitConverter.TryWriteBytes(remote, cells & ReportedCells);
            UpdateReport();
        }
        touchChanged.Set();
    }

    // Five cells per byte, seven bytes.
    private const ulong ReportedCells = 0x1F1F1F1F1F1F1F;

    private void UpdateReport()
    {
        for (int i = 0; i < report.Length - 2; i++)
            report[HeaderLength + i] = (byte)(local[i] | remote[i]);
    }

    private void Run()
    {
        var incoming = new byte[64];
        var outgoing = new byte[report.Length];
        bool connected = false;
        ulong lastReport = 0;
        while (running)
        {
            try
            {
                if (serial.IsOpen != connected)
                {
                    connected = !connected;
                    // The game starts the panel once. If it did so before XRCade was restarted, go on reporting.
                    protocol.Scanning = connected && serial.SessionNote == ScanningNote;
                }
                if (connected && serial.BytesToRead > 0)
                    Answer(incoming.AsSpan(0, serial.Read(incoming, 0, incoming.Length)));

                bool changed = touchChanged.WaitOne(1);
                if (!connected || !protocol.Scanning)
                    continue;
                ulong now = Time.GetTicksMsec();
                if (!changed && now - lastReport < ReportIntervalMs)
                    continue;
                lastReport = now;
                lock (reportLock)
                    report.CopyTo(outgoing, 0);
                serial.Write(outgoing, 0, outgoing.Length);
            }
            catch (Exception ex) when (running)
            {
                // An unhandled exception on this thread would end XRCade.
                GD.PushWarning($"{Endpoint}: touch serial failed: {ex.Message}");
                Thread.Sleep(1000);
            }
            catch (Exception)
            {
                return;
            }
        }
    }

    private void Answer(ReadOnlySpan<byte> data)
    {
        bool before = protocol.Scanning;
        byte[] reply = protocol.Receive(data);
        if (reply.Length > 0)
            serial.Write(reply, 0, reply.Length);
        if (protocol.Scanning != before)
            serial.SessionNote = protocol.Scanning ? ScanningNote : null;
    }

    public enum TouchArea
    {
        A1 = 0, A2 = 1, A3 = 2, A4 = 3, A5 = 4, 
        A6 = 8, A7 = 9, A8 = 10, B1 = 11, B2 = 12, 
        B3 = 16, B4 = 17, B5 = 18, B6 = 19, B7 = 20, 
        B8 = 24, C1 = 25, C2 = 26, D1 = 27, D2 = 28, 
        D3 = 32, D4 = 33, D5 = 34, D6 = 35, D7 = 36, 
        D8 = 40, E1 = 41, E2 = 42, E3 = 43, E4 = 44, 
        E5 = 48, E6 = 49, E7 = 50, E8 = 51,
    }
}
