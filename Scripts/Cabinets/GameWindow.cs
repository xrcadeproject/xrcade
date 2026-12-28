using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Xrcade.Cabinets;

/// <summary>What <see cref="GameWindow.Fit"/> did.</summary>
public enum FitResult
{
    /// <summary>The process has no main window.</summary>
    NoWindow,
    /// <summary>The inner size is already exact.</summary>
    Right,
    /// <summary>Windows accepted the new size.</summary>
    Asked,
    /// <summary>Windows refused the new size, for example when the game runs as administrator.</summary>
    Denied,
}

/// <summary>
/// The game's main window. A frame limits a window to about the size of the desktop; asking through
/// SetWindowPos with SWP_NOSENDCHANGING keeps the size the game asked for.
/// </summary>
public static class GameWindow
{
    private const int MinSide = 64;
    private const uint SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010,
        SWP_NOSENDCHANGING = 0x0400, SWP_ASYNCWINDOWPOS = 0x4000;
    private const int GWL_EXSTYLE = -20;
    private const uint GW_OWNER = 4;
    private const long WS_EX_TOOLWINDOW = 0x80;

    /// <summary>
    /// Asks the game's main window to be this large inside, in the pixels the game itself counts. Returns at once.
    /// </summary>
    public static FitResult Fit(int pid, int width, int height)
    {
        if (pid <= 0 || width < 1 || height < 1)
            return FitResult.NoWindow;
        IntPtr window = FindMain(pid, out IntPtr context);
        if (window == IntPtr.Zero)
            return FitResult.NoWindow;
        IntPtr previous = IntPtr.Zero;
        bool switched = false;
        try
        {
            if (context != IntPtr.Zero)
            {
                previous = SetThreadDpiAwarenessContext(context);
                switched = previous != IntPtr.Zero;
            }
            if (!GetWindowRect(window, out RECT outer) || !GetClientRect(window, out RECT client))
                return FitResult.NoWindow;
            int innerWidth = client.Right - client.Left, innerHeight = client.Bottom - client.Top;
            if (innerWidth == width && innerHeight == height)
                return FitResult.Right;
            int outerWidth = width + (outer.Right - outer.Left) - innerWidth;
            int outerHeight = height + (outer.Bottom - outer.Top) - innerHeight;
            bool asked = SetWindowPos(window, IntPtr.Zero, 0, 0, outerWidth, outerHeight,
                SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOSENDCHANGING | SWP_ASYNCWINDOWPOS);
            return asked ? FitResult.Asked : FitResult.Denied;
        }
        catch (Exception)
        {
            return FitResult.NoWindow;
        }
        finally
        {
            if (switched)
                SetThreadDpiAwarenessContext(previous);
        }
    }

    private static IntPtr FindMain(int pid, out IntPtr context)
    {
        context = IntPtr.Zero;
        var candidates = new List<IntPtr>();
        EnumWindowsProc consider = (window, _) =>
        {
            if (IsMainCandidate(window, pid))
                candidates.Add(window);
            return true;
        };
        EnumWindows(consider, IntPtr.Zero);
        IntPtr best = IntPtr.Zero;
        long bestArea = 0;
        foreach (IntPtr window in candidates)
        {
            IntPtr windowContext = GetWindowDpiAwarenessContext(window);
            IntPtr previous = windowContext != IntPtr.Zero ? SetThreadDpiAwarenessContext(windowContext) : IntPtr.Zero;
            try
            {
                if (!GetClientRect(window, out RECT client))
                    continue;
                int width = client.Right - client.Left, height = client.Bottom - client.Top;
                if (width < MinSide || height < MinSide)
                    continue;
                long area = (long)width * height;
                if (area > bestArea)
                {
                    best = window;
                    bestArea = area;
                    context = windowContext;
                }
            }
            finally
            {
                if (previous != IntPtr.Zero)
                    SetThreadDpiAwarenessContext(previous);
            }
        }
        return best;
    }

    private static bool IsMainCandidate(IntPtr window, int pid)
    {
        GetWindowThreadProcessId(window, out int windowPid);
        if (windowPid != pid || !IsWindowVisible(window) || IsIconic(window)
            || GetWindow(window, GW_OWNER) != IntPtr.Zero
            || (GetWindowLongPtrW(window, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0)
            return false;
        var name = new char[64];
        int length = GetClassNameW(window, name, name.Length);
        if (length == 0)
            return false;
        string className = new(name, 0, length);
        return className != "#32770" && className != "ConsoleWindowClass";
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr param);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern long GetWindowLongPtrW(IntPtr window, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr window, [Out] char[] name, int maxCount);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
}
