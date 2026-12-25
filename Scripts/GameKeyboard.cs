using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

/// <summary>
/// Hands key presses to a game's own window, so that a game which only listens while its window is
/// in front hears them too: in VR any window may be in front. Runs on its own thread, because
/// finding the window takes a few milliseconds.
/// </summary>
internal static class GameKeyboard
{
    private const uint WM_ACTIVATE = 0x006, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101;
    private const int WA_ACTIVE = 1;
    private const long LookAgainMs = 1000;

    private static readonly BlockingCollection<(string Exe, VirtualKeyCode Key, bool Down)> Queue = new();
    private static readonly Dictionary<string, (IntPtr Window, long LookedAt)> Windows = new();
    /// <summary>Keys the window was told are down: these need their "up" even if it is in front by then.</summary>
    private static readonly HashSet<(string Exe, VirtualKeyCode Key)> Down = new();
    private static int _started;

    /// <param name="exe">Executable name, e.g. "game.exe". Empty: no game is chosen, nothing happens.</param>
    public static void Send(string exe, VirtualKeyCode key, bool down)
    {
        if (string.IsNullOrEmpty(exe) || !OperatingSystem.IsWindows())
            return;
        if (Interlocked.Exchange(ref _started, 1) == 0)
            new Thread(Run) { IsBackground = true, Name = "XRCade game keyboard" }.Start();
        Queue.Add((exe, key, down));
    }

    /// <summary>The lParam of WM_KEYDOWN / WM_KEYUP.</summary>
    internal static long KeyData(uint scanCode, bool extended, bool down) =>
        1 | ((long)scanCode << 16) | (extended ? 1L << 24 : 0) | (down ? 0 : 0xC0000000L);

    /// <summary>Keys that a keyboard sends with the "extended" flag, which tells them from the numpad.</summary>
    internal static bool IsExtended(VirtualKeyCode key) =>
        key is >= VirtualKeyCode.PRIOR and <= VirtualKeyCode.DOWN or VirtualKeyCode.INSERT or VirtualKeyCode.DELETE
            or VirtualKeyCode.DIVIDE or VirtualKeyCode.RCONTROL or VirtualKeyCode.RMENU;

    private static void Run()
    {
        foreach (var (exe, key, down) in Queue.GetConsumingEnumerable())
        {
            IntPtr window = Window(exe);
            if (window == IntPtr.Zero)
            {
                Down.Remove((exe, key));
                continue;
            }
            // A window in front already gets the emulated key press itself.
            if (down ? GetForegroundWindow() == window : !Down.Remove((exe, key)))
                continue;
            if (down)
            {
                // Some games ignore keys once their window was told it is inactive. Never while another key
                // is held: they may drop held keys when they are activated.
                if (!Down.Any(held => held.Exe == exe))
                    PostMessageW(window, WM_ACTIVATE, WA_ACTIVE, IntPtr.Zero);
                Down.Add((exe, key));
            }
            long data = KeyData(MapVirtualKeyW((uint)key, 0), IsExtended(key), down);
            PostMessageW(window, down ? WM_KEYDOWN : WM_KEYUP, (IntPtr)(int)key, (IntPtr)data);
        }
    }

    private static IntPtr Window(string exe)
    {
        long now = System.Environment.TickCount64;
        if (Windows.TryGetValue(exe, out var known)
            && (known.Window != IntPtr.Zero ? IsWindow(known.Window) : now - known.LookedAt < LookAgainMs))
            return known.Window;
        IntPtr found = IntPtr.Zero;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
        {
            using (process)
            {
                try
                {
                    if (found == IntPtr.Zero)
                        found = process.MainWindowHandle;
                }
                catch (InvalidOperationException) { } // it ended meanwhile
            }
        }
        Windows[exe] = (found, now);
        return found;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint MapVirtualKeyW(uint code, uint mapType);
}
