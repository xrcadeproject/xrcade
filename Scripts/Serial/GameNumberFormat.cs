using System;
using System.Threading;

namespace Xrcade.Serial;

/// <summary>
/// While this object exists, a game that starts sees the English number format ("1.5") whatever
/// Windows is set to (native/serial_hook/src/number_format.cpp). Create it before the game's serial
/// ports are opened, so that it is there when the hook is loaded.
/// </summary>
public sealed class GameNumberFormat : IDisposable
{
    private readonly EventWaitHandle _claim;

    public GameNumberFormat(string gameProcess)
    {
        Exe = SerialHookNames.NormalizeExe(gameProcess);
        if (Exe.Length > 0)
            _claim = HookedSerialChannel.CreateClaim(SerialHookNames.NumberFormatName(Exe), out _);
    }

    public string Exe { get; }

    public void Dispose() => _claim?.Dispose();
}
