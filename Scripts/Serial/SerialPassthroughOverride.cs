using System;

namespace Xrcade.Serial;

/// <summary>
/// Experimental: runs one real COM port of a game (a port XRCade does not serve) at another baud rate
/// than the game sets. The game still reads back its own rate and gets the same results from every
/// call. If the driver rejects the rate, the port stays at the game's rate and the hook's log says so.
///
/// Create the object before the game opens the port; ports without one are never touched. A new
/// <see cref="Baud"/> applies when the game next sets its line settings (normally each time it opens
/// the port), because switching a real line mid-transfer would garble bytes. Use
/// <see cref="SerialEndpoint.ExperimentalBaudOverride"/> for ports XRCade serves itself.
/// </summary>
public sealed class SerialPassthroughOverride : IDisposable
{
    private readonly object _lock = new();
    private readonly string _port;
    private string _exe = "";
    private int _baud;
    private SharedBaud _shared;
    private bool _disposed;

    /// <param name="gameProcess">Executable of the game, e.g. "game.exe"; may be empty for now.</param>
    /// <param name="gamePort">Real port the game opens, "COM1" to "COM255".</param>
    /// <param name="baud">Rate for the driver, 0 = the game's own rate.</param>
    public SerialPassthroughOverride(string gameProcess, string gamePort, int baud = 0)
    {
        _port = SerialHookNames.NormalizePort(gamePort) ??
                throw new ArgumentException($"'{gamePort}' is not a COM port name (COM1 to COM255)", nameof(gamePort));
        Baud = baud;
        GameProcess = gameProcess;
    }

    public string GamePort => _port;

    /// <summary>May change at any time; empty = idle.</summary>
    public string GameProcess
    {
        get { lock (_lock) return _exe; }
        set
        {
            var exe = SerialHookNames.NormalizeExe(value);
            lock (_lock)
            {
                if (_disposed || exe == _exe) return;
                Release();
                _exe = exe;
                if (exe.Length == 0) return;
                try
                {
                    _shared = new SharedBaud(SerialHookNames.RealBaudName(exe, _port)) { Value = _baud };
                }
                catch (Exception e)
                {
                    SerialLog.Warning($"{exe}:{_port}: cannot publish the baud override, it has no effect: {e.Message}");
                    return;
                }
                SerialHookService.Watch(exe);
            }
        }
    }

    /// <summary>Rate for the real driver, 0 = off. The driver decides which rates are possible.</summary>
    public int Baud
    {
        get { lock (_lock) return _baud; }
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            lock (_lock)
            {
                _baud = value;
                if (_shared != null) _shared.Value = value;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            Release();
            _disposed = true;
        }
    }

    private void Release()
    {
        if (_shared == null) return;
        // The game may hold on to the shared memory: leave "off" in it.
        _shared.Value = 0;
        _shared.Dispose();
        _shared = null;
        SerialHookService.Unwatch(_exe);
    }
}
