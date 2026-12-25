using System;
using System.Runtime.InteropServices;
using System.Threading;
using Godot;

namespace Xrcade.GameCameras;

/// <summary>
/// Reads pictures of a viewport back from the graphics card and hands them to a <see cref="CameraPort"/>.
/// With OpenGL a thread of its own does it, with an OpenGL context that shares Godot's textures. Reading on
/// the drawing thread costs milliseconds even through pixel buffers: NVIDIA's driver finishes the transfer
/// inside the call. Other renderers read on the drawing thread, which is slower. Use it on the main thread.
/// </summary>
internal sealed class PictureReader : IDisposable
{
    private readonly AutoResetEvent _work = new(false);
    private readonly Thread _thread;
    private readonly IntPtr _window, _context;
    private volatile bool _busy, _stop, _failed;
    private uint _texture;
    private IntPtr _drawn;
    private int _width, _height;
    private CameraPort _port;

    public PictureReader()
    {
        if (RenderingServer.GetCurrentRenderingDriverName() != "opengl3" || !Gl.Ready
            || ProjectSettings.GetSetting("rendering/driver/threads/thread_model").AsInt32() == 2)
            return;
        _window = Gl.wglGetCurrentDC();
        IntPtr godot = Gl.wglGetCurrentContext();
        if (_window == IntPtr.Zero || godot == IntPtr.Zero)
            return;
        int[] version = { Gl.ContextMajorVersion, 3, Gl.ContextMinorVersion, 3, 0 };
        _context = Gl.CreateContextAttribs(_window, godot, version);
        if (_context == IntPtr.Zero)
        {
            CameraLink.Log("camera pictures are read on the drawing thread: no second OpenGL context", true);
            return;
        }
        _thread = new Thread(Run) { IsBackground = true, Name = "Game camera", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>The viewport must not be drawn or freed while this is true.</summary>
    public bool Busy => _busy;

    /// <summary>Call right after the viewport was drawn, only when not <see cref="Busy"/>.</summary>
    public void Start(Rid texture, int width, int height, CameraPort port)
    {
        if (_thread == null || _failed)
        {
            ReadHere(texture, port);
            return;
        }
        (_width, _height, _port) = (width, height, port);
        _texture = (uint)RenderingServer.TextureGetNativeHandle(texture);
        _drawn = Gl.FenceSync(Gl.SyncGpuCommandsComplete, 0);
        // The other context only sees the fence once it is on its way to the card.
        Gl.glFlush();
        _busy = true;
        _work.Set();
    }

    private void Run()
    {
        if (!Gl.wglMakeCurrent(_window, _context))
        {
            _failed = true;
            _busy = false;
            return;
        }
        uint frame = 0;
        IntPtr pixels = IntPtr.Zero;
        int size = 0;
        Gl.GenFramebuffers(1, ref frame);
        Gl.BindFramebuffer(Gl.ReadFramebuffer, frame);
        Gl.glPixelStorei(Gl.PackAlignment, 4);
        while (true)
        {
            _work.WaitOne();
            if (_busy)
            {
                try
                {
                    int needed = _width * _height * 4;
                    if (size < needed)
                        pixels = Marshal.ReAllocHGlobal(pixels, size = needed);
                    Take(pixels);
                }
                catch (Exception e) { CameraLink.Log($"camera picture lost: {e.Message}", true); }
                _busy = false;
            }
            if (_stop)
                break;
        }
        Marshal.FreeHGlobal(pixels);
        Gl.DeleteFramebuffers(1, ref frame);
        Gl.wglMakeCurrent(IntPtr.Zero, IntPtr.Zero);
        Gl.wglDeleteContext(_context);
    }

    private void Take(IntPtr pixels)
    {
        uint state = Gl.ClientWaitSync(_drawn, 0, 500_000_000);
        Gl.DeleteSync(_drawn);
        if (state != Gl.AlreadySignaled && state != Gl.ConditionSatisfied)
            return;
        Gl.FramebufferTexture2D(Gl.ReadFramebuffer, Gl.ColorAttachment0, Gl.Texture2D, _texture, 0);
        Gl.glReadPixels(0, 0, _width, _height, Gl.Bgra, Gl.UnsignedByte, pixels);
        Gl.FramebufferTexture2D(Gl.ReadFramebuffer, Gl.ColorAttachment0, Gl.Texture2D, 0, 0);
        // Godot draws the top row of a viewport first, unlike OpenGL's own habit.
        _port.Write(pixels, _width, _height, 0);
    }

    private static void ReadHere(Rid texture, CameraPort port)
    {
        using var image = RenderingServer.Texture2DGet(texture);
        if (image == null)
            return;
        if (image.GetFormat() != Image.Format.Rgba8)
            image.Convert(Image.Format.Rgba8);
        var data = GCHandle.Alloc(image.GetData(), GCHandleType.Pinned);
        try { port.Write(data.AddrOfPinnedObject(), image.GetWidth(), image.GetHeight(), CameraBlock.Rgba); }
        finally { data.Free(); }
    }

    /// <summary>Waits for the picture in progress, a few milliseconds.</summary>
    public void Dispose()
    {
        _stop = true;
        _work.Set();
        _thread?.Join();
        _work.Dispose();
    }

    /// <summary>The few OpenGL functions this needs.</summary>
    private static class Gl
    {
        public const uint Texture2D = 0x0DE1, ReadFramebuffer = 0x8CA8, ColorAttachment0 = 0x8CE0, Bgra = 0x80E1, UnsignedByte = 0x1401,
            PackAlignment = 0x0D05, SyncGpuCommandsComplete = 0x9117, AlreadySignaled = 0x911A, ConditionSatisfied = 0x911C;
        public const int ContextMajorVersion = 0x2091, ContextMinorVersion = 0x2092;

        public delegate IntPtr CreateContextAttribsFunction(IntPtr window, IntPtr share, int[] attributes);
        public delegate void NamesFunction(int count, ref uint name);
        public delegate void BindFunction(uint target, uint name);
        public delegate void FramebufferTexture2DFunction(uint target, uint attachment, uint textureTarget, uint texture, int level);
        public delegate IntPtr FenceSyncFunction(uint condition, uint flags);
        public delegate uint ClientWaitSyncFunction(IntPtr sync, uint flags, ulong timeoutNs);
        public delegate void DeleteSyncFunction(IntPtr sync);

        public static readonly CreateContextAttribsFunction CreateContextAttribs = Load<CreateContextAttribsFunction>("wglCreateContextAttribsARB");
        public static readonly NamesFunction GenFramebuffers = Load<NamesFunction>("glGenFramebuffers");
        public static readonly NamesFunction DeleteFramebuffers = Load<NamesFunction>("glDeleteFramebuffers");
        public static readonly BindFunction BindFramebuffer = Load<BindFunction>("glBindFramebuffer");
        public static readonly FramebufferTexture2DFunction FramebufferTexture2D = Load<FramebufferTexture2DFunction>("glFramebufferTexture2D");
        public static readonly FenceSyncFunction FenceSync = Load<FenceSyncFunction>("glFenceSync");
        public static readonly ClientWaitSyncFunction ClientWaitSync = Load<ClientWaitSyncFunction>("glClientWaitSync");
        public static readonly DeleteSyncFunction DeleteSync = Load<DeleteSyncFunction>("glDeleteSync");

        public static bool Ready => CreateContextAttribs != null && GenFramebuffers != null && DeleteFramebuffers != null
            && BindFramebuffer != null && FramebufferTexture2D != null && FenceSync != null && ClientWaitSync != null && DeleteSync != null;

        private static T Load<T>(string name) where T : Delegate
        {
            IntPtr function = wglGetProcAddress(name);
            return function == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(function);
        }

        [DllImport("opengl32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr wglGetProcAddress(string name);
        [DllImport("opengl32.dll")] public static extern IntPtr wglGetCurrentDC();
        [DllImport("opengl32.dll")] public static extern IntPtr wglGetCurrentContext();
        [DllImport("opengl32.dll")] public static extern bool wglMakeCurrent(IntPtr window, IntPtr context);
        [DllImport("opengl32.dll")] public static extern bool wglDeleteContext(IntPtr context);
        [DllImport("opengl32.dll")] public static extern void glFlush();
        [DllImport("opengl32.dll")] public static extern void glPixelStorei(uint name, int value);
        [DllImport("opengl32.dll")] public static extern void glReadPixels(int x, int y, int width, int height, uint format, uint type, IntPtr pixels);
    }
}
