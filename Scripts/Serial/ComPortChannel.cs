using System;
using System.IO;
using System.IO.Ports;

namespace Xrcade.Serial;

/// <summary>ISerialChannel over a real or virtual (com0com) COM port.</summary>
public sealed class ComPortChannel : ISerialChannel
{
    private readonly SerialPort _port;
    private readonly int _baudRate;
    private int _readTimeout = 100;
    private int _baudOverride;

    public ComPortChannel(string portName, int baudRate)
    {
        _baudRate = baudRate;
        _port = new SerialPort(portName, baudRate) { ReadTimeout = _readTimeout };
    }

    /// <summary>Raised once, when the channel is disposed.</summary>
    public event Action Disposed;

    public string Name => _port.PortName;
    public bool IsOpen => _port.IsOpen;
    internal int CurrentBaudRate => _port.BaudRate;
    public int BytesToRead => _port.IsOpen ? _port.BytesToRead : 0;

    public int ReadTimeout
    {
        get => _readTimeout;
        set { _readTimeout = value; _port.ReadTimeout = value < 0 ? SerialPort.InfiniteTimeout : value; }
    }

    /// <summary>
    /// Experimental: baud rate to use instead of the configured one, 0 = off. If the driver refuses
    /// it, the configured rate is used. Changing it on an open port switches the line at once; bytes
    /// in transit at that moment may arrive garbled, as on any serial line.
    /// </summary>
    public int ExperimentalBaudOverride
    {
        get => _baudOverride;
        set
        {
            if (value == _baudOverride) return;
            _baudOverride = value;
            if (!_port.IsOpen) return;
            try { WithFallback(baud => _port.BaudRate = baud); }
            catch (Exception e) { SerialLog.Warning($"{Name}: could not change the baud rate: {e.Message}"); }
        }
    }

    /// <summary>Ignored: this transport opens the port on the PC directly.</summary>
    public string[] RequiredGameSettings { get => Array.Empty<string>(); set { } }

    public void Open()
    {
        try
        {
            WithFallback(baud =>
            {
                _port.BaudRate = baud;
                _port.Open();
            });
        }
        catch (Exception e) { SerialLog.Warning($"{Name}: could not open serial port: {e.Message}"); }
    }

    private void WithFallback(Action<int> apply)
    {
        int used = ApplyBaud(_baudRate, _baudOverride, apply, Name);
        if (used != _baudRate) SerialLog.Info($"{Name}: experimental baud override: {used} instead of {_baudRate}");
    }

    /// <summary>
    /// Runs <paramref name="apply"/> with the override, or with the configured rate when there is no
    /// override or it is refused. Returns the rate that worked. A missing or busy port is not a refused rate.
    /// </summary>
    internal static int ApplyBaud(int configured, int wanted, Action<int> apply, string name)
    {
        if (wanted > 0 && wanted != configured)
        {
            try
            {
                apply(wanted);
                return wanted;
            }
            catch (Exception e) when (e is not (FileNotFoundException or UnauthorizedAccessException))
            {
                SerialLog.Warning($"{name}: experimental baud rate {wanted} was refused ({e.Message}); using {configured}");
            }
        }
        apply(configured);
        return configured;
    }

    public void Close()
    {
        try { if (_port.IsOpen) _port.Close(); } catch (Exception) { }
    }

    public int Read(byte[] buffer, int offset, int count)
    {
        if (!_port.IsOpen) return 0;
        try { return _port.Read(buffer, offset, count); }
        catch (TimeoutException) { return 0; }
        catch (Exception) { return 0; }
    }

    public int ReadByte()
    {
        if (!_port.IsOpen) return -1;
        try { return _port.ReadByte(); }
        catch (Exception) { return -1; }
    }

    public void Write(byte[] buffer, int offset, int count)
    {
        if (!_port.IsOpen) return;
        try { _port.Write(buffer, offset, count); } catch (Exception) { }
    }

    public void Dispose()
    {
        Close();
        _port.Dispose();
        System.Threading.Interlocked.Exchange(ref Disposed, null)?.Invoke();
    }
}
