using System;

namespace Xrcade.Serial;

/// <summary>
/// A byte stream that looks like a serial port to cabinet I/O code (touch panels, LED boards, card readers...).
/// Cabinet scripts talk to the game only through this interface, so they do not care whether the bytes travel
/// through the in-process serial hook (default) or a real/virtual COM port (legacy com0com setups).
/// </summary>
public interface ISerialChannel : IDisposable
{
    /// <summary>Human-readable name for logs, e.g. "game.exe:COM3" or "COM5".</summary>
    string Name { get; }

    /// <summary>True while the game side is connected and bytes can flow.</summary>
    bool IsOpen { get; }

    /// <summary>Bytes received from the game and not read yet.</summary>
    int BytesToRead { get; }

    /// <summary>Milliseconds Read/ReadByte wait for data before giving up. -1 waits forever.</summary>
    int ReadTimeout { get; set; }

    /// <summary>Starts the channel. Does not throw if the game is not running yet; IsOpen turns true once it connects.</summary>
    void Open();

    void Close();

    /// <summary>Reads up to count bytes. Waits up to ReadTimeout for the first byte; returns 0 on timeout or when closed.</summary>
    int Read(byte[] buffer, int offset, int count);

    /// <summary>Reads one byte, or returns -1 on timeout or when closed.</summary>
    int ReadByte();

    /// <summary>Sends bytes to the game. Silently drops them while the game is not connected.</summary>
    void Write(byte[] buffer, int offset, int count);

    /// <summary>
    /// A line of text remembered for the game process that is connected now, also after XRCade was
    /// restarted; null when there is none. A game sets its devices up once, so a device keeps here what
    /// it needs to carry on with a game that is already past that.
    /// </summary>
    string SessionNote { get => null; set { } }

    /// <summary>
    /// Values the game has to find in its .ini file so that it opens this port, as "Section/Key=Value"
    /// entries such as "Input/FakePanel=0". The file itself is never changed. Channels that do not
    /// serve a game process ignore the list.
    /// </summary>
    string[] RequiredGameSettings { get => Array.Empty<string>(); set { } }
}
