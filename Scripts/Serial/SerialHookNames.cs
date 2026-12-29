using System;

namespace Xrcade.Serial;

/// <summary>
/// Object names shared with the hook DLL (native/serial_hook/src/names.cpp). Keep both in sync.
/// For game "game.exe" and port COM3:
///   claim event  Local\xrcade-serial-game.exe-COM3   exists while XRCade serves the port
///   pipe         \\.\pipe\xrcade-serial-game.exe-COM3  carries the bytes
/// </summary>
public static class SerialHookNames
{
    /// <summary>Lower-case executable file name, with ".exe" added when missing.</summary>
    public static string NormalizeExe(string gameProcess)
    {
        var exe = (gameProcess ?? "").Trim().Replace('/', '\\');
        int slash = exe.LastIndexOf('\\');
        if (slash >= 0) exe = exe[(slash + 1)..];
        exe = exe.ToLowerInvariant();
        if (exe.Length > 0 && !exe.EndsWith(".exe", StringComparison.Ordinal)) exe += ".exe";
        return exe;
    }

    /// <summary>"COM3" for "com3", "\\.\COM3" or "COM3:"; null when it is not a COM port name.</summary>
    public static string NormalizePort(string port)
    {
        var p = (port ?? "").Trim().ToUpperInvariant();
        if (p.StartsWith(@"\\.\", StringComparison.Ordinal) || p.StartsWith(@"\\?\", StringComparison.Ordinal)) p = p[4..];
        if (p.EndsWith(':')) p = p[..^1];
        if (!p.StartsWith("COM", StringComparison.Ordinal) || !int.TryParse(p[3..], out int n) || n < 1 || n > 255 ||
            p.Length > 6 || p[3] == '0')
            return null;
        return "COM" + n;
    }

    /// <summary>Pipe name as passed to NamedPipeServerStream (without the \\.\pipe\ prefix).</summary>
    public static string PipeName(string exe, string port) => $"xrcade-serial-{exe}-{port}";

    public static string ClaimName(string exe, string port) => $@"Local\xrcade-serial-{exe}-{port}";

    /// <summary>Event that exists while the game should see English numbers (<see cref="GameNumberFormat"/>).</summary>
    public static string NumberFormatName(string exe) => $@"Local\xrcade-number-format-{exe}";

    /// <summary>Shared memory with the experimental baud override of a port XRCade serves.</summary>
    public static string BaudName(string exe, string port) => ClaimName(exe, port) + "-baud";

    /// <summary>The same for a port that stays on real hardware (<see cref="SerialPassthroughOverride"/>).</summary>
    public static string RealBaudName(string exe, string port) => ClaimName(exe, port) + "-realbaud";

    /// <summary>Shared memory with the .ini values the game must find for a port XRCade serves.</summary>
    public static string SettingsName(string exe, string port) => ClaimName(exe, port) + "-settings";
}
