using System;
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using Xrcade.Cabinets;

[assembly: SupportedOSPlatform("windows")]

namespace GamePauseTests;

internal static class GameChild
{
    public static int RunGame(string name)
    {
        using SharedBlock shared = SharedBlock.Open(name);
        ProcessTools.TryCreationTime(Environment.ProcessId, out ulong creation);
        shared.WriteGameCreation((long)creation);
        shared.WritePid(Environment.ProcessId);
        shared.WriteCounter(0);
        shared.WriteAudioFrames(0);
        shared.WriteAudioState(0);
        shared.WriteHostPaused(0);

        var counterThread = new Thread(() => Count(shared))
        {
            IsBackground = true,
            Name = "count",
        };
        var audioThread = new Thread(() => Audio(shared))
        {
            IsBackground = true,
            Name = "wasapi-silence",
        };
        counterThread.Start();
        audioThread.Start();
        Thread.Sleep(Timeout.Infinite);
        return 0;
    }

    public static int RunPauseHost(string name)
    {
        using SharedBlock shared = SharedBlock.Open(name);
        string self = Environment.ProcessPath;
        using Process game = Process.Start(new ProcessStartInfo
        {
            FileName = self,
            Arguments = $"--game {name}",
            UseShellExecute = false,
            CreateNoWindow = true,
        });
        if (game == null)
            return 1;
        bool leaveRunning = false;
        try
        {
            var deadline = Stopwatch.StartNew();
            while (deadline.ElapsedMilliseconds < 10000)
            {
                int state = shared.AudioState;
                if (state < 0)
                {
                    Console.Error.WriteLine($"WASAPI silence failed: 0x{state:X8}");
                    return 2;
                }
                if (shared.Pid == game.Id && state == 1 && shared.AudioFrames > 0)
                    break;
                Thread.Sleep(5);
            }
            if (shared.Pid != game.Id || shared.AudioState != 1)
            {
                Console.Error.WriteLine("test game did not become ready");
                return 3;
            }
            string result = GamePause.Pause(game.Id);
            if (result.Length > 0)
            {
                Console.Error.WriteLine(result);
                return 4;
            }
            deadline.Restart();
            while (deadline.ElapsedMilliseconds < 5000 && !GamePause.IsPaused(game.Id))
                Thread.Sleep(2);
            if (!GamePause.IsPaused(game.Id))
            {
                Console.Error.WriteLine("test game was not paused");
                return 5;
            }
            while (true)
            {
                shared.WriteHostPaused(GamePause.IsPaused(game.Id) ? 1 : 0);
                int control = shared.HostControl;
                if (control == 1)
                {
                    leaveRunning = true;
                    Environment.Exit(0);
                }
                if (control == 2)
                {
                    leaveRunning = true;
                    throw new InvalidOperationException("test unhandled exception");
                }
                Thread.Sleep(5);
            }
        }
        finally
        {
            if (!leaveRunning)
            {
                try { GamePause.Continue(game.Id); }
                catch (Exception) { }
                try
                {
                    if (!game.HasExited)
                        game.Kill();
                    game.WaitForExit(2000);
                }
                catch (Exception) { }
            }
        }
    }

    private static void Count(SharedBlock shared)
    {
        long count = 0;
        while (true)
        {
            count++;
            shared.WriteCounter(count);
            Thread.Sleep(10);
        }
    }

    private static void Audio(SharedBlock shared)
    {
        try
        {
            using var player = new SilencePlayer();
            shared.WriteAudioState(1);
            long frames = 0;
            while (true)
            {
                uint fed = player.Feed();
                if (fed > 0)
                {
                    frames += fed;
                    shared.WriteAudioFrames(frames);
                }
                Thread.Sleep(10);
            }
        }
        catch (NoPlaybackDeviceException)
        {
            // GitHub's runners have no sound device. The game still has to stand still and go on.
            shared.WriteAudioState(1);
            for (long frames = 480; ; frames += 480)
            {
                shared.WriteAudioFrames(frames);
                Thread.Sleep(10);
            }
        }
        catch (Exception e)
        {
            int hr = Marshal.GetHRForException(e);
            shared.WriteAudioState(hr < 0 ? hr : -1);
        }
    }
}

internal sealed class NoPlaybackDeviceException : Exception;

internal sealed unsafe class SharedBlock : IDisposable
{
    public const int Size = 64;
    private const int CounterOffset = 0;
    private const int AudioFramesOffset = 8;
    private const int AudioStateOffset = 16;
    private const int PidOffset = 20;
    private const int HostPausedOffset = 24;
    private const int HostControlOffset = 28;
    private const int GameCreationOffset = 32;

    private readonly MemoryMappedFile _file;
    private readonly MemoryMappedViewAccessor _view;
    private readonly byte* _pointer;
    private readonly object _lifetime = new();
    private bool _released;

    private SharedBlock(MemoryMappedFile file, MemoryMappedViewAccessor view, byte* pointer)
    {
        _file = file;
        _view = view;
        _pointer = pointer;
    }

    public long Counter => Volatile.Read(ref *(long*)(_pointer + CounterOffset));
    public long AudioFrames => Volatile.Read(ref *(long*)(_pointer + AudioFramesOffset));
    public int AudioState => Volatile.Read(ref *(int*)(_pointer + AudioStateOffset));
    public int Pid => Volatile.Read(ref *(int*)(_pointer + PidOffset));
    public int HostPaused => Volatile.Read(ref *(int*)(_pointer + HostPausedOffset));
    public int HostControl => Volatile.Read(ref *(int*)(_pointer + HostControlOffset));
    public long GameCreation => Volatile.Read(ref *(long*)(_pointer + GameCreationOffset));

    public static SharedBlock Create(string name)
    {
        MemoryMappedFile file = MemoryMappedFile.CreateNew(name, Size);
        return Map(file);
    }

    public static SharedBlock Open(string name)
    {
        MemoryMappedFile file = MemoryMappedFile.OpenExisting(name);
        return Map(file);
    }

    private static SharedBlock Map(MemoryMappedFile file)
    {
        MemoryMappedViewAccessor view = file.CreateViewAccessor(0, Size, MemoryMappedFileAccess.ReadWrite);
        byte* pointer = null;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref pointer);
        pointer += view.PointerOffset;
        return new SharedBlock(file, view, pointer);
    }

    public void WriteCounter(long value) => Volatile.Write(ref *(long*)(_pointer + CounterOffset), value);
    public void WriteAudioFrames(long value) => Volatile.Write(ref *(long*)(_pointer + AudioFramesOffset), value);
    public void WriteAudioState(int value) => Volatile.Write(ref *(int*)(_pointer + AudioStateOffset), value);
    public void WritePid(int value) => Volatile.Write(ref *(int*)(_pointer + PidOffset), value);
    public void WriteHostPaused(int value) => Volatile.Write(ref *(int*)(_pointer + HostPausedOffset), value);
    public void WriteHostControl(int value) => Volatile.Write(ref *(int*)(_pointer + HostControlOffset), value);
    public void WriteGameCreation(long value) => Volatile.Write(ref *(long*)(_pointer + GameCreationOffset), value);

    public bool TryReadGameIdentity(out int pid, out ulong creation)
    {
        lock (_lifetime)
        {
            if (_released)
            {
                pid = 0;
                creation = 0;
                return false;
            }
            long value = GameCreation;
            pid = Pid;
            creation = value > 0 ? (ulong)value : 0;
            return pid > 0 && creation != 0;
        }
    }

    public void Dispose()
    {
        lock (_lifetime)
        {
            if (_released)
                return;
            _released = true;
            _view.SafeMemoryMappedViewHandle.ReleasePointer();
            _view.Dispose();
            _file.Dispose();
        }
    }
}

internal sealed unsafe class SilencePlayer : IDisposable
{
    private const int eRender = 0;
    private const int eConsole = 0;
    private const int audclntShareModeShared = 0;
    private const uint clsctxAll = 23;
    private const uint coinitMultithreaded = 0x0;
    private static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IidAudioRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");

    private readonly IAudioClient _client;
    private readonly IAudioRenderClient _render;
    private readonly uint _bufferFrames;
    private readonly int _blockAlign;
    private bool _comInitialized;

    public SilencePlayer()
    {
        int hr = CoInitializeEx(IntPtr.Zero, coinitMultithreaded);
        if (hr < 0)
            Marshal.ThrowExceptionForHR(hr);
        _comInitialized = true;
        Type type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
        var enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(type);
        if (enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out IMMDevice device) < 0)
            throw new NoPlaybackDeviceException();
        Guid clientId = IidAudioClient;
        Check(device.Activate(ref clientId, clsctxAll, IntPtr.Zero, out _client));
        Check(_client.GetMixFormat(out IntPtr format));
        try
        {
            _blockAlign = Marshal.ReadInt16(format, 12);
            Check(_client.Initialize(audclntShareModeShared, 0, 500_000, 0, format, IntPtr.Zero));
        }
        finally
        {
            Marshal.FreeCoTaskMem(format);
        }
        Check(_client.GetBufferSize(out _bufferFrames));
        Guid renderId = IidAudioRenderClient;
        Check(_client.GetService(ref renderId, out _render));
        Check(_client.Start());
    }

    public uint Feed()
    {
        Check(_client.GetCurrentPadding(out uint padding));
        if (padding >= _bufferFrames)
            return 0;
        uint available = _bufferFrames - padding;
        Check(_render.GetBuffer(available, out IntPtr data));
        new Span<byte>((void*)data, checked((int)(available * (uint)_blockAlign))).Clear();
        Check(_render.ReleaseBuffer(available, 0));
        return available;
    }

    public void Dispose()
    {
        try { _client?.Stop(); }
        catch (Exception) { }
        if (_comInitialized)
        {
            _comInitialized = false;
            CoUninitialize();
        }
    }

    private static void Check(int hr)
    {
        if (hr < 0)
            Marshal.ThrowExceptionForHR(hr);
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role,
            [MarshalAs(UnmanagedType.Interface)] out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id,
            [MarshalAs(UnmanagedType.Interface)] out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams,
            [MarshalAs(UnmanagedType.Interface)] out IAudioClient client);
        [PreserveSig] int OpenPropertyStore(uint access, out IntPtr properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport]
    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long bufferDuration, long periodicity,
            IntPtr format, IntPtr sessionId);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closest);
        [PreserveSig] int GetMixFormat(out IntPtr format);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr handle);
        [PreserveSig] int GetService(ref Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out IAudioRenderClient service);
    }

    [ComImport]
    [Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint coInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();
}
