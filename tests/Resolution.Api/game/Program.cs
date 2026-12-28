using System;
using System.IO;
using System.Runtime.InteropServices;

// One plain window, 800 x 600 inside, shown without taking the focus. Its starting size and every WM_SIZE are
// written to sizes.log beside the exe, so the test sees which size XRCade gave the window. Ends on a file
// "stop" beside it, at the latest after 90 s.
internal static class Program
{
    private const int WS_OVERLAPPEDWINDOW = 0x00CF0000;
    private const int CW_USEDEFAULT = unchecked((int)0x80000000);
    private const int SW_SHOWNOACTIVATE = 4;
    private const uint WM_SIZE = 0x0005, WM_CLOSE = 0x0010, WM_DESTROY = 0x0002, WM_TIMER = 0x0113;
    private const int TimerId = 1, TickMs = 250, LifeMs = 90_000;

    private static readonly string Folder = AppContext.BaseDirectory;
    private static readonly string Log = Path.Combine(Folder, "sizes.log");
    private static readonly string StopFile = Path.Combine(Folder, "stop");
    private static readonly WndProc Handler = Window;
    private static long _started;

    private delegate IntPtr WndProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint Size, Style;
        public IntPtr WndProc;
        public int ClassExtra, WindowExtra;
        public IntPtr Instance, Icon, Cursor, Background;
        [MarshalAs(UnmanagedType.LPWStr)] public string MenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string ClassName;
        public IntPtr SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Hwnd;
        public uint Message;
        public IntPtr WParam, LParam;
        public uint Time;
        public Point Cursor;
        public uint Private;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WndClassEx cls);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowExW(int exStyle, string className, string windowName, int style,
        int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    private static extern bool AdjustWindowRectEx(ref Rect rect, int style, bool menu, int exStyle);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hwnd, int command);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int code);

    [DllImport("user32.dll")]
    private static extern IntPtr SetTimer(IntPtr hwnd, IntPtr id, uint interval, IntPtr proc);

    [DllImport("user32.dll")]
    private static extern int GetMessageW(out Msg msg, IntPtr hwnd, uint min, uint max);

    [DllImport("user32.dll")]
    private static extern bool TranslateMessage(ref Msg msg);

    [DllImport("user32.dll")]
    private static extern IntPtr DispatchMessageW(ref Msg msg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DefWindowProcW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    [STAThread]
    private static void Main()
    {
        _started = Environment.TickCount64;
        var rect = new Rect { Right = 800, Bottom = 600 };
        AdjustWindowRectEx(ref rect, WS_OVERLAPPEDWINDOW, false, 0);
        var cls = new WndClassEx
        {
            Size = (uint)Marshal.SizeOf<WndClassEx>(),
            WndProc = Marshal.GetFunctionPointerForDelegate(Handler),
            Instance = GetModuleHandleW(null),
            Background = (IntPtr)6,
            ClassName = "XRCadeResolutionTest",
        };
        RegisterClassExW(ref cls);
        IntPtr window = CreateWindowExW(0, cls.ClassName, "XRCade resolution test game", WS_OVERLAPPEDWINDOW,
            CW_USEDEFAULT, CW_USEDEFAULT, rect.Right - rect.Left, rect.Bottom - rect.Top,
            IntPtr.Zero, IntPtr.Zero, cls.Instance, IntPtr.Zero);
        if (window == IntPtr.Zero)
            return;
        ShowWindow(window, SW_SHOWNOACTIVATE);
        WriteSize(window);
        SetTimer(window, (IntPtr)TimerId, TickMs, IntPtr.Zero);
        while (GetMessageW(out Msg message, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref message);
            DispatchMessageW(ref message);
        }
    }

    private static IntPtr Window(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case WM_SIZE:
                WriteSize(hwnd);
                return IntPtr.Zero;
            case WM_TIMER:
                if (File.Exists(StopFile) || Environment.TickCount64 - _started > LifeMs)
                    DestroyWindow(hwnd);
                return IntPtr.Zero;
            case WM_CLOSE:
                DestroyWindow(hwnd);
                return IntPtr.Zero;
            case WM_DESTROY:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, message, wParam, lParam);
    }

    private static void WriteSize(IntPtr hwnd)
    {
        if (!GetClientRect(hwnd, out Rect rect))
            return;
        try { File.AppendAllText(Log, $"{rect.Right - rect.Left}x{rect.Bottom - rect.Top}\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
