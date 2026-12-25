using System;

/// <summary>What <see cref="KeyGuard"/> lets a cabinet press.</summary>
internal static class KeyTests
{
    public static void Run(Action<bool, string, object> check)
    {
        bool shortcut = false;
        var front = ("game.exe", "GameWindow");
        KeyGuard.ShortcutHeld = () => shortcut;
        KeyGuard.Front = () => front;

        foreach (var key in new[] { VirtualKeyCode.RETURN, VirtualKeyCode.F1, VirtualKeyCode.VK_A, VirtualKeyCode.ESCAPE, VirtualKeyCode.TAB, VirtualKeyCode.CONTROL })
            check(KeyGuard.Allows(key), $"keys: {key} goes to a game", null);
        foreach (var key in new[] { VirtualKeyCode.LWIN, VirtualKeyCode.RWIN, VirtualKeyCode.APPS, VirtualKeyCode.LAUNCH_APP1, VirtualKeyCode.BROWSER_HOME, VirtualKeyCode.SLEEP })
            check(!KeyGuard.Allows(key), $"keys: never {key}", null);

        shortcut = true;
        check(!KeyGuard.Allows(VirtualKeyCode.ESCAPE), "keys: Ctrl+Esc cannot open the Start menu", null);
        check(!KeyGuard.Allows(VirtualKeyCode.TAB), "keys: Alt+Tab cannot change the window", null);
        check(KeyGuard.Allows(VirtualKeyCode.VK_A), "keys: other shortcuts work", null);
        shortcut = false;

        foreach (var window in new[]
        {
            ("cmd.exe", "ConsoleWindowClass"), ("WindowsTerminal.exe", "CASCADIA_HOSTING_WINDOW_CLASS"), ("SearchHost.exe", "Windows.UI.Core.CoreWindow"),
            ("StartMenuExperienceHost.exe", ""), ("explorer.exe", "#32770"), ("", "ConsoleWindowClass"),
        })
        {
            front = window;
            check(!KeyGuard.Allows(VirtualKeyCode.RETURN), $"keys: nothing for {window}", null);
        }
        front = ("explorer.exe", "Progman");
        check(KeyGuard.Allows(VirtualKeyCode.RETURN), "keys: the desktop in front does not stop a game in the background", null);
        front = ("other.exe", "#32770");
        check(KeyGuard.Allows(VirtualKeyCode.RETURN), "keys: a dialog of another program", null);
    }
}
