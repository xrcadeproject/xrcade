using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Xrcade.Cabinets;

if (args.Length > 0 && args[0] == "--exit")
    return 0;

int failed = 0;

void Check(bool ok, string what)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")}  {what}");
    if (!ok)
        failed++;
}

bool WaitFor(Func<bool> condition, int milliseconds)
{
    long end = Environment.TickCount64 + milliseconds;
    while (Environment.TickCount64 < end)
    {
        if (condition())
            return true;
        Thread.Sleep(5);
    }
    return condition();
}

(int Width, int Height) Inner(IntPtr window)
{
    Native.GetClientRect(window, out Native.RECT rect);
    return (rect.Right - rect.Left, rect.Bottom - rect.Top);
}

int DeadPid()
{
    using var child = Process.Start(new ProcessStartInfo(Environment.ProcessPath, "--exit")
    {
        UseShellExecute = false,
        CreateNoWindow = true,
    });
    child.WaitForExit();
    return child.Id;
}

using var ui = new UiThread();
int pid = Environment.ProcessId;
var open = new List<IntPtr>();

IntPtr New(int width, int height, IntPtr owner, uint exStyle, WindowState state, bool show, bool minimize = false)
{
    IntPtr window = ui.Create(width, height, owner, exStyle, state, show, minimize);
    open.Add(window);
    return window;
}

void Close(IntPtr window)
{
    if (open.Remove(window))
        ui.Destroy(window);
}

void CloseAll()
{
    foreach (IntPtr window in open)
        ui.Destroy(window);
    open.Clear();
}

try
{
    var sizes = new WindowState();
    IntPtr main = New(800, 600, IntPtr.Zero, 0, sizes, true);

    (int Width, int Height) plain = ui.Invoke(() =>
    {
        Native.GetWindowRect(main, out Native.RECT outside);
        Native.GetClientRect(main, out Native.RECT inside);
        int outerWidth = 2160 + (outside.Right - outside.Left) - (inside.Right - inside.Left);
        int outerHeight = 9000 + (outside.Bottom - outside.Top) - (inside.Bottom - inside.Top);
        Native.SetWindowPos(main, IntPtr.Zero, 0, 0, outerWidth, outerHeight,
            Native.SWP_NOMOVE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        return Inner(main);
    });
    Check(plain.Width < 2160 || plain.Height < 9000,
        $"a plain SetWindowPos is cut short by Windows (inner {plain.Width}x{plain.Height})");

    Check(GameWindow.Fit(pid, 2160, 9000) == FitResult.Asked, "Fit 2160x9000 is asked");
    Check(WaitFor(() => Inner(main) == (2160, 9000), 2000),
        $"the inner size becomes exactly 2160x9000 ({Inner(main).Width}x{Inner(main).Height})");
    Check(GameWindow.Fit(pid, 2160, 9000) == FitResult.Right, "the next Fit finds the size right");
    Check(WaitFor(() => sizes.Saw(2160, 9000), 2000), "the window gets WM_SIZE 2160x9000");

    Check(GameWindow.Fit(pid, 540, 960) == FitResult.Asked, "Fit down to 540x960 is asked");
    Check(WaitFor(() => Inner(main) == (540, 960), 2000),
        $"the inner size becomes 540x960 ({Inner(main).Width}x{Inner(main).Height})");

    Check(GameWindow.Fit(pid, 108, 192) == FitResult.Asked, "Fit 108x192 is asked");
    Check(WaitFor(() => Inner(main) == (108, 192), 2000),
        $"the minimum size is skipped too ({Inner(main).Width}x{Inner(main).Height})");

    Check(GameWindow.Fit(pid, 540, 960) == FitResult.Asked, "Fit back up to 540x960 is asked");
    Check(WaitFor(() => Inner(main) == (540, 960), 2000),
        $"the inner size goes back to 540x960 ({Inner(main).Width}x{Inner(main).Height})");

    Close(main);

    IntPtr owner = New(300, 300, IntPtr.Zero, 0, new WindowState(), false);
    IntPtr ownedWindow = New(1100, 1100, owner, 0, new WindowState(), true);
    IntPtr minimized = New(1000, 1000, IntPtr.Zero, 0, new WindowState(), true, true);
    IntPtr tool = New(1200, 1200, IntPtr.Zero, Native.WS_EX_TOOLWINDOW, new WindowState(), true);
    IntPtr tiny = New(40, 40, IntPtr.Zero, 0, new WindowState(), true);
    ui.Invoke(() => Native.SetWindowPos(tiny, IntPtr.Zero, 0, 0, 40, 40,
        Native.SWP_NOMOVE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_NOSENDCHANGING));
    IntPtr hidden = New(1200, 1200, IntPtr.Zero, 0, new WindowState(), false);
    IntPtr larger = New(700, 700, IntPtr.Zero, 0, new WindowState(), true);
    IntPtr smaller = New(620, 620, IntPtr.Zero, 0, new WindowState(), true);

    var ignored = new[] { ownedWindow, minimized, tool, tiny, hidden };
    var ignoredBefore = new Dictionary<IntPtr, (int Width, int Height)>();
    foreach (IntPtr window in ignored)
        ignoredBefore[window] = Inner(window);
    (int Width, int Height) smallerBefore = Inner(smaller);
    (int Width, int Height) tinyInner = Inner(tiny);
    Check(Native.IsWindowVisible(ownedWindow), "the owned window is visible");
    Check(Native.IsWindowVisible(tool), "the tool window is visible");
    Check(Native.IsWindowVisible(tiny), "the tiny window is visible");
    Check(!Native.IsWindowVisible(hidden), "the hidden window is hidden");
    Check(tinyInner.Width < 64 || tinyInner.Height < 64,
        $"the tiny window stays under 64 px ({tinyInner.Width}x{tinyInner.Height})");

    Check(GameWindow.Fit(pid, 320, 340) == FitResult.Asked, "Fit takes the largest valid window");
    Check(WaitFor(() => Inner(larger) == (320, 340), 2000),
        $"the largest valid window gets 320x340 ({Inner(larger).Width}x{Inner(larger).Height})");
    Check(Inner(smaller) == smallerBefore, "the smaller valid window is left alone");
    bool untouched = true;
    foreach (IntPtr window in ignored)
        untouched &= Inner(window) == ignoredBefore[window];
    Check(untouched, "minimized, owned, tool, tiny and hidden windows are ignored");
    Check(Native.IsIconic(minimized), "the minimized window stays minimized");

    CloseAll();

    int dead = DeadPid();
    Check(GameWindow.Fit(dead, 500, 500) == FitResult.NoWindow, "a dead pid has no window");
    Check(GameWindow.Fit(pid, 0, 500) == FitResult.NoWindow, "a width below 1 has no window");
    Check(GameWindow.Fit(pid, 500, 0) == FitResult.NoWindow, "a height below 1 has no window");

    var ready = new ManualResetEventSlim();
    var release = new ManualResetEventSlim();
    IntPtr hung = IntPtr.Zero;
    Exception hungError = null;
    var thread = new Thread(() =>
    {
        try
        {
            hung = Native.CreateWindowExW(Native.WS_EX_NOACTIVATE, Native.ClassName, "",
                Native.WS_OVERLAPPEDWINDOW, 40, 40, 800, 600, IntPtr.Zero, IntPtr.Zero, Native.Module, IntPtr.Zero);
            if (hung == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            Native.WindowStates[hung] = new WindowState();
            Native.ShowWindow(hung, Native.SW_SHOWNOACTIVATE);
        }
        catch (Exception e)
        {
            hungError = e;
        }
        finally
        {
            ready.Set();
        }
        release.Wait();
        if (hung != IntPtr.Zero)
        {
            Native.WindowStates.TryRemove(hung, out _);
            Native.DestroyWindow(hung);
        }
    })
    {
        IsBackground = true,
        Name = "hung-window",
    };
    thread.Start();
    try
    {
        if (!ready.Wait(5000))
            throw new TimeoutException("the hung window thread did not start");
        if (hungError != null)
            throw new Exception("the hung window could not be created", hungError);
        var watch = Stopwatch.StartNew();
        FitResult result = GameWindow.Fit(pid, 640, 480);
        watch.Stop();
        Check(result != FitResult.NoWindow, $"the hung game's window is found ({result})");
        Check(watch.ElapsedMilliseconds < 1000, $"Fit returns at once on a hung game ({watch.ElapsedMilliseconds} ms)");
    }
    finally
    {
        release.Set();
        thread.Join(3000);
    }
}
finally
{
    CloseAll();
}

Console.WriteLine(failed == 0 ? "PASS  all game window checks" : $"FAIL  {failed}");
return failed == 0 ? 0 : 1;

sealed class WindowState
{
    private readonly object _gate = new();
    private readonly List<(int Width, int Height)> _sizes = new();

    public void Add(int width, int height)
    {
        lock (_gate)
            _sizes.Add((width, height));
    }

    public bool Saw(int width, int height)
    {
        lock (_gate)
            return _sizes.Contains((width, height));
    }
}

static class Native
{
    public const string ClassName = "XrcadeGameWindowTest";
    public const uint WS_OVERLAPPEDWINDOW = 0x00CF0000;
    public const uint WS_EX_NOACTIVATE = 0x08000000;
    public const uint WS_EX_TOOLWINDOW = 0x00000080;
    public const uint SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010,
        SWP_NOSENDCHANGING = 0x0400;
    public const int SW_SHOWNOACTIVATE = 4, SW_MINIMIZE = 6;
    public const uint WM_SIZE = 0x0005, WM_QUIT = 0x0012, RunMessage = 0x8001;
    private const int IDC_ARROW = 32512;
    public static readonly IntPtr Module = GetModuleHandleW(null);
    public static readonly IntPtr HWND_MESSAGE = new(-3);
    public static readonly ConcurrentDictionary<IntPtr, WindowState> WindowStates = new();
    private static readonly WndProc Proc = WindowProc;

    public static void RegisterClass()
    {
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Proc),
            hInstance = Module,
            hCursor = LoadCursorW(IntPtr.Zero, new IntPtr(IDC_ARROW)),
            lpszClassName = ClassName,
        };
        if (RegisterClassExW(ref wc) == 0)
        {
            int error = Marshal.GetLastWin32Error();
            if (error != 1410)
                throw new Win32Exception(error);
        }
    }

    private static IntPtr WindowProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == RunMessage)
        {
            UiThread.Current?.Drain();
            return IntPtr.Zero;
        }
        if (message == WM_SIZE && WindowStates.TryGetValue(window, out WindowState state))
        {
            long packed = lParam.ToInt64();
            state.Add((int)(packed & 0xFFFF), (int)((packed >> 16) & 0xFFFF));
        }
        return DefWindowProcW(window, message, wParam, lParam);
    }

    private delegate IntPtr WndProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEXW
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public POINT point;
        public uint lPrivate;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr CreateWindowExW(uint exStyle,
        string className, string windowName, uint style, int x, int y, int width, int height, IntPtr parent, IntPtr menu,
        IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y,
        int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool PostMessageW(IntPtr window, uint message,
        IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern bool PostThreadMessageW(uint threadId, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern int GetMessageW(out MSG message, IntPtr window, uint min, uint max);
    [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG message);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr DispatchMessageW(ref MSG message);
    [DllImport("user32.dll")] public static extern IntPtr DefWindowProcW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] public static extern IntPtr LoadCursorW(IntPtr instance, IntPtr cursor);
}

sealed class UiThread : IDisposable
{
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private readonly ConcurrentQueue<Action> _actions = new();
    private Exception _error;
    private IntPtr _helper;
    private uint _threadId;

    public static UiThread Current { get; private set; }

    public UiThread()
    {
        Current = this;
        _thread = new Thread(Run) { IsBackground = true, Name = "win32-ui" };
        _thread.Start();
        if (!_ready.Wait(TimeSpan.FromSeconds(10)))
            throw new TimeoutException("the Win32 window thread did not start");
        if (_error != null)
            throw new Exception("the Win32 window thread failed", _error);
    }

    private void Run()
    {
        try
        {
            Native.RegisterClass();
            _helper = Native.CreateWindowExW(0, Native.ClassName, "", 0, 0, 0, 0, 0,
                Native.HWND_MESSAGE, IntPtr.Zero, Native.Module, IntPtr.Zero);
            if (_helper == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            _threadId = Native.GetCurrentThreadId();
            _ready.Set();
            while (true)
            {
                int result = Native.GetMessageW(out Native.MSG message, IntPtr.Zero, 0, 0);
                if (result <= 0)
                    break;
                Native.TranslateMessage(ref message);
                Native.DispatchMessageW(ref message);
            }
        }
        catch (Exception e)
        {
            _error ??= e;
            _ready.Set();
        }
        finally
        {
            if (_helper != IntPtr.Zero)
                Native.DestroyWindow(_helper);
        }
    }

    public void Drain()
    {
        while (_actions.TryDequeue(out Action action))
            action();
    }

    public T Invoke<T>(Func<T> function)
    {
        T result = default;
        Exception error = null;
        using var done = new ManualResetEventSlim();
        _actions.Enqueue(() =>
        {
            try
            {
                result = function();
            }
            catch (Exception e)
            {
                error = e;
            }
            finally
            {
                done.Set();
            }
        });
        if (!Native.PostMessageW(_helper, Native.RunMessage, IntPtr.Zero, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!done.Wait(TimeSpan.FromSeconds(10)))
            throw new TimeoutException("the Win32 window thread did not answer");
        if (error != null)
            throw new Exception("a Win32 window action failed", error);
        return result;
    }

    public void Invoke(Action action) => Invoke(() =>
    {
        action();
        return 0;
    });

    public IntPtr Create(int width, int height, IntPtr owner, uint exStyle, WindowState state, bool show, bool minimize = false)
    {
        return Invoke(() =>
        {
            IntPtr window = Native.CreateWindowExW(Native.WS_EX_NOACTIVATE | exStyle, Native.ClassName, "",
                Native.WS_OVERLAPPEDWINDOW, 32, 32, width, height, owner, IntPtr.Zero, Native.Module, IntPtr.Zero);
            if (window == IntPtr.Zero)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            Native.WindowStates[window] = state;
            if (minimize)
                Native.ShowWindow(window, Native.SW_MINIMIZE);
            else if (show)
                Native.ShowWindow(window, Native.SW_SHOWNOACTIVATE);
            return window;
        });
    }

    public void Destroy(IntPtr window)
    {
        if (window == IntPtr.Zero)
            return;
        Invoke(() =>
        {
            Native.WindowStates.TryRemove(window, out _);
            Native.DestroyWindow(window);
        });
    }

    public void Dispose()
    {
        if (_threadId != 0)
            Native.PostThreadMessageW(_threadId, Native.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(3000);
    }
}
