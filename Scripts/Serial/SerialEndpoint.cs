using System;
using Godot;

namespace Xrcade.Serial;

/// <summary>How a cabinet serial device reaches the game.</summary>
public enum SerialTransport
{
    /// <summary>Hook the game process and hand it this port directly (no external software).</summary>
    Hook,
    /// <summary>Open a real or virtual COM port on this PC (legacy com0com pair).</summary>
    ComPort,
}

/// <summary>
/// Describes one serial device of a cabinet: which game process and which COM port the game opens,
/// plus the legacy COM port to use when Transport is ComPort. Edit it in the inspector.
///
/// Channels made by <see cref="SerialChannels.Create"/> follow later changes of
/// <see cref="GameProcess"/>, <see cref="GamePort"/> and <see cref="ExperimentalBaudOverride"/>. Transport, LegacyPort and
/// BaudRate are read once, when the channel is created.
/// </summary>
[GlobalClass]
public partial class SerialEndpoint : Resource
{
    private string _gameProcess = "";
    private string _gamePort = "COM3";
    private int _experimentalBaudOverride;

    /// <summary>Raised after a setting that open channels follow has changed.</summary>
    public event Action SettingsChanged;

    [Export] public SerialTransport Transport = SerialTransport.Hook;

    /// <summary>
    /// Executable of the game that opens the port, e.g. "game.exe". May be empty (the port then
    /// stays idle) and may change at any time.
    /// </summary>
    [Export]
    public string GameProcess
    {
        get => _gameProcess;
        set => Set(ref _gameProcess, value ?? "");
    }

    /// <summary>Port name as the game opens it, "COM1" to "COM255".</summary>
    [Export]
    public string GamePort
    {
        get => _gamePort;
        set => Set(ref _gamePort, value ?? "");
    }

    /// <summary>Port this side opens when Transport is ComPort, e.g. "COM5" (the other end of a com0com pair).</summary>
    [Export] public string LegacyPort = "";

    /// <summary>Rate for LegacyPort. A hooked port needs none: it takes whatever the game sets.</summary>
    [Export] public int BaudRate = 115200;

    /// <summary>
    /// Experimental, 0 = off. Hook: paces the otherwise unlimited line at this baud rate; the game
    /// keeps reading the rate it set itself. ComPort: opens LegacyPort at this rate, or at BaudRate
    /// if the driver refuses. May change at any time.
    /// </summary>
    [Export]
    public int ExperimentalBaudOverride
    {
        get => _experimentalBaudOverride;
        set => Set(ref _experimentalBaudOverride, value);
    }

    public override string ToString() =>
        Transport == SerialTransport.Hook ? $"{GameProcess}:{GamePort}" : LegacyPort;

    private void Set<T>(ref T field, T value)
    {
        if (Equals(field, value)) return;
        field = value;
        SettingsChanged?.Invoke();
    }
}
