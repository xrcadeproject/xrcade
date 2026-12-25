using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

/// <summary>
/// Keys go to the window in front, whichever it is. This keeps a cabinet from starting programs with them:
/// no shortcut that opens the Start menu or another window, and nothing for a window that takes commands.
/// </summary>
internal static class KeyGuard
{
    /// <summary>Whether Ctrl or Alt is down. Replaceable for tests.</summary>
    internal static Func<bool> ShortcutHeld = () => IsDown(VirtualKeyCode.CONTROL) || IsDown(VirtualKeyCode.MENU);
    /// <summary>File name and class of the window in front. Replaceable for tests.</summary>
    internal static Func<(string Program, string Class)> Front = LookAtFront;

    private static readonly string[] CommandPrograms =
    {
        "cmd.exe", "powershell.exe", "pwsh.exe", "conhost.exe", "openconsole.exe", "windowsterminal.exe", "wt.exe",
        "startmenuexperiencehost.exe", "searchhost.exe", "searchapp.exe", "searchui.exe", "taskmgr.exe", "regedit.exe",
    };
    private static readonly string[] CommandClasses = { "ConsoleWindowClass", "CASCADIA_HOSTING_WINDOW_CLASS", "Shell_TrayWnd" };

    public static bool Allows(VirtualKeyCode key)
    {
        if (key is VirtualKeyCode.LWIN or VirtualKeyCode.RWIN or VirtualKeyCode.APPS or VirtualKeyCode.SLEEP
            or >= VirtualKeyCode.BROWSER_BACK and <= VirtualKeyCode.BROWSER_HOME
            or >= VirtualKeyCode.LAUNCH_MAIL and <= VirtualKeyCode.LAUNCH_APP2)
            return false;
        if ((key is VirtualKeyCode.ESCAPE or VirtualKeyCode.TAB or VirtualKeyCode.DELETE) && ShortcutHeld())
            return false;
        var (program, type) = Front();
        return !IsCommandWindow(program, type);
    }

    internal static bool IsCommandWindow(string program, string type) =>
        Array.Exists(CommandPrograms, p => p.Equals(program, StringComparison.OrdinalIgnoreCase))
        || Array.IndexOf(CommandClasses, type) >= 0
        // The "Run" window.
        || type == "#32770" && program.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);

    private static bool IsDown(VirtualKeyCode key) => GetAsyncKeyState((int)key) < 0;

    private static (string, string) LookAtFront()
    {
        IntPtr window = GetForegroundWindow();
        if (window == IntPtr.Zero)
            return ("", "");
        var type = new StringBuilder(256);
        GetClassNameW(window, type, type.Capacity);
        GetWindowThreadProcessId(window, out uint id);
        const uint queryLimited = 0x1000;
        IntPtr process = OpenProcess(queryLimited, false, id);
        if (process == IntPtr.Zero)
            return ("", type.ToString());
        var path = new StringBuilder(1024);
        uint length = (uint)path.Capacity;
        bool known = QueryFullProcessImageNameW(process, 0, path, ref length);
        CloseHandle(process);
        return (known ? Path.GetFileName(path.ToString()) : "", type.ToString());
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr window, StringBuilder name, int length);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder path, ref uint length);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
