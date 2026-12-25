using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Xrcade.Touch;

/// <summary>
/// Real Windows touches (InjectSyntheticPointerInput) at the place of the game's window. Windows gives them
/// to whatever window is on top there, so a finger only goes down where that is the game.
/// </summary>
internal sealed class SystemTouchLink : TouchLink
{
    // Windows lifts injected contacts that are not repeated.
    private const int RepeatMs = 10;

    private struct Sent
    {
        public bool Down;
        public uint Downs;
        public POINT At;
        public uint Flags;
    }

    private readonly Sent[] _sent = new Sent[TouchBlock.Slots];
    private readonly Contact[] _wanted = new Contact[TouchBlock.Slots];
    private readonly POINTER_TYPE_INFO[] _frame = new POINTER_TYPE_INFO[TouchBlock.Slots];
    private readonly EnumWindowsProc _consider;
    private IntPtr _window, _device;
    private long _largestArea;
    private volatile bool _left;

    public SystemTouchLink(string exe, Setup setup) : base(exe, setup) => _consider = Consider;

    public override void Flush() => Wake.Set();

    protected override void Leave() => _left = true;

    protected override void Run()
    {
        SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        long nextSearch = 0;
        while (!_left)
        {
            try
            {
                if (Environment.TickCount64 >= nextSearch)
                {
                    nextSearch = Environment.TickCount64 + SearchIntervalMs;
                    FindGame();
                    _window = Game.Pid == 0 ? IntPtr.Zero : FindWindow();
                    Connected = _window != IntPtr.Zero;
                }
                bool touching = Send();
                Wake.WaitOne(touching ? RepeatMs : SearchIntervalMs / 2);
            }
            catch (Exception e)
            {
                Warn(e.Message);
                Wake.WaitOne(SearchIntervalMs);
            }
        }
        try { Send(); } // lifts what is still down
        catch (Exception e) { Warn(e.Message); }
        if (_device != IntPtr.Zero)
            DestroySyntheticPointerDevice(_device);
        Connected = false;
    }

    /// <summary>One frame with every finger. True while there is more to send.</summary>
    private bool Send()
    {
        lock (Gate)
            Contacts.CopyTo(_wanted, 0);
        bool window = GetClientRect(_window, out var client) && client.Right > 0 && client.Bottom > 0 && !IsIconic(_window);
        var desktop = new POINT { X = GetSystemMetrics(SM_XVIRTUALSCREEN), Y = GetSystemMetrics(SM_YVIRTUALSCREEN) };
        int count = 0;
        bool more = false;
        for (int i = 0; i < _wanted.Length; i++)
        {
            ref var sent = ref _sent[i];
            ref readonly var wanted = ref _wanted[i];
            bool newPress = wanted.Downs != sent.Downs;
            if (window)
            {
                sent.At = new POINT { X = Pixel(wanted.X, client.Right), Y = Pixel(wanted.Y, client.Bottom) };
                ClientToScreen(_window, ref sent.At);
            }
            if (sent.Down)
            {
                bool lift = !window || !wanted.Down || newPress;
                sent.Flags = lift ? POINTER_FLAG_UP : POINTER_FLAG_UPDATE | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT;
            }
            else
            {
                if (!newPress)
                    continue;
                sent.Downs = wanted.Downs;
                if (!window)
                    continue;
                if (GetAncestor(WindowFromPoint(sent.At), GA_ROOT) != _window)
                {
                    Warn("another window covers it, so its System touches go nowhere. Bring it to the front or use the mode Automatic");
                    continue;
                }
                sent.Down = true;
                sent.Flags = POINTER_FLAG_DOWN | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT;
            }
            more = true;
            ref var info = ref _frame[count++];
            info = default;
            info.Type = info.Touch.Pointer.PointerType = PT_TOUCH;
            info.Touch.Pointer.PointerId = (uint)i;
            info.Touch.Pointer.PointerFlags = sent.Flags;
            // Relative to the top left corner of all monitors, unlike every other screen position.
            info.Touch.Pointer.PixelLocation = new POINT { X = sent.At.X - desktop.X, Y = sent.At.Y - desktop.Y };
        }
        if (count == 0)
            return false;
        if (_device == IntPtr.Zero)
            _device = CreateSyntheticPointerDevice(PT_TOUCH, (uint)_sent.Length, POINTER_FEEDBACK_NONE);
        if (_device == IntPtr.Zero)
            throw new Win32Exception();
        bool ok = InjectSyntheticPointerInput(_device, _frame, (uint)count);
        for (int attempt = 0; !ok && attempt < 5 && Marshal.GetLastWin32Error() == ERROR_NOT_READY; attempt++)
        {
            System.Threading.Thread.Sleep(1);
            ok = InjectSyntheticPointerInput(_device, _frame, (uint)count);
        }
        if (!ok)
            Warn($"Windows refused a touch: {new Win32Exception().Message}");
        for (int i = 0; i < _sent.Length; i++)
        {
            if (_sent[i].Down && (!ok || _sent[i].Flags == POINTER_FLAG_UP))
                _sent[i].Down = false;
        }
        return more;
    }

    private static int Pixel(float share, int length) => Math.Clamp((int)MathF.Floor(share * length), 0, length - 1);

    private IntPtr FindWindow()
    {
        _largestArea = 0;
        _found = IntPtr.Zero;
        EnumWindows(_consider, IntPtr.Zero);
        return _found;
    }

    private IntPtr _found;

    // The same choice as native/touch_hook/src/worker.cpp.
    private bool Consider(IntPtr window, IntPtr _)
    {
        GetWindowThreadProcessId(window, out int pid);
        if (pid != Game.Pid || !IsWindowVisible(window) || IsIconic(window) || GetWindow(window, GW_OWNER) != IntPtr.Zero
            || (GetWindowLongPtrW(window, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0 || !GetClientRect(window, out var size))
            return true;
        long area = (long)size.Right * size.Bottom;
        if (area > _largestArea)
            (_largestArea, _found) = (area, window);
        return true;
    }

    // ---- Win32 ---------------------------------------------------------------------------------

    private static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);
    private const uint PT_TOUCH = 2, POINTER_FEEDBACK_NONE = 3;
    private const uint POINTER_FLAG_INRANGE = 0x2, POINTER_FLAG_INCONTACT = 0x4, POINTER_FLAG_DOWN = 0x10000,
        POINTER_FLAG_UPDATE = 0x20000, POINTER_FLAG_UP = 0x40000;
    private const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, ERROR_NOT_READY = 21, GWL_EXSTYLE = -20;
    private const uint GA_ROOT = 2, GW_OWNER = 4;
    private const long WS_EX_TOOLWINDOW = 0x80;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_INFO
    {
        public uint PointerType, PointerId, FrameId, PointerFlags;
        public IntPtr SourceDevice, Target;
        public POINT PixelLocation, HimetricLocation, PixelLocationRaw, HimetricLocationRaw;
        public uint Time, HistoryCount;
        public int InputData;
        public uint KeyStates;
        public ulong PerformanceCount;
        public uint ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_TOUCH_INFO
    {
        public POINTER_INFO Pointer;
        public uint TouchFlags, TouchMask;
        public RECT Contact, ContactRaw;
        public uint Orientation, Pressure;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINTER_TYPE_INFO
    {
        public uint Type;
        public POINTER_TOUCH_INFO Touch; // larger than the pen variant of the union
    }

    private delegate bool EnumWindowsProc(IntPtr window, IntPtr param);

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr CreateSyntheticPointerDevice(uint type, uint maxCount, uint feedback);
    [DllImport("user32.dll")] private static extern void DestroySyntheticPointerDevice(IntPtr device);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool InjectSyntheticPointerInput(IntPtr device, POINTER_TYPE_INFO[] info, uint count);
    [DllImport("user32.dll")] private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr param);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern long GetWindowLongPtrW(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref POINT point);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
