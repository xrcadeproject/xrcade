using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Xrcade.Serial;

/// <summary>
/// One line of text per game port that outlives XRCade, valid only for the very process that was
/// connected when it was written. Kept in %TEMP%\xrcade_serial_sessions.
/// </summary>
internal static class GameSessionNote
{
    /// <summary>"pid start-time" of the program at the other end of the pipe, or null.</summary>
    public static string IdentifyClient(SafePipeHandle pipe)
    {
        try
        {
            if (!OperatingSystem.IsWindows() || !GetNamedPipeClientProcessId(pipe, out uint pid)) return null;
            using var process = Process.GetProcessById((int)pid);
            return $"{pid} {process.StartTime.ToUniversalTime().Ticks}";
        }
        catch (Exception) { return null; } // the game just ended, or its start time is not readable
    }

    public static string Read(string exe, string port, string client)
    {
        if (client == null) return null;
        try
        {
            var lines = File.ReadAllLines(PathOf(exe, port));
            return lines.Length == 2 && lines[0] == client ? lines[1] : null;
        }
        catch (Exception) { return null; } // nothing saved
    }

    public static void Write(string exe, string port, string client, string note)
    {
        try
        {
            var path = PathOf(exe, port);
            if (note == null)
            {
                File.Delete(path);
                return;
            }
            if (client == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllLines(path, new[] { client, note });
        }
        catch (Exception e) { SerialLog.Warning($"{exe}:{port}: cannot save the session note: {e.Message}"); }
    }

    private static string PathOf(string exe, string port) =>
        Path.Combine(Path.GetTempPath(), "xrcade_serial_sessions", $"{exe}-{port}.txt");

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint clientProcessId);
}
