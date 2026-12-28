using System;
using System.ComponentModel;
using System.Diagnostics;
using Xrcade.Serial;

namespace Xrcade.Cabinets;

/// <summary>
/// Ends a game: asks its window to close, as the X of the window does, and ends the program when it does not.
/// Only the game itself. The batch file that started it goes on and can close its helpers.
/// </summary>
public static class GameStop
{
    private const int AskedMs = 4000, EndedMs = 5000;
    private const int AccessDenied = 5;

    /// <summary>Why the game still runs, empty when it does not. Takes seconds: call it from another thread.</summary>
    /// <param name="program">Name of the game's program, e.g. "game.exe".</param>
    public static string Run(string program)
    {
        string exe = SerialHookNames.NormalizeExe(program);
        if (exe.Length == 0)
            return "No game chosen";
        foreach (var game in SerialHookInjector.Find(new[] { exe }))
        {
            try
            {
                using var process = Process.GetProcessById(game.Pid);
                if (process.CloseMainWindow() && process.WaitForExit(AskedMs))
                    continue;
                process.Kill();
                if (!process.WaitForExit(EndedMs))
                    return "The game does not stop. Close it on the PC";
            }
            catch (Win32Exception e) when (e.NativeErrorCode == AccessDenied) { return "The game runs as administrator. Close it on the PC"; }
            catch (Win32Exception e) { return e.Message; }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { } // it ended meanwhile
        }
        return "";
    }
}
