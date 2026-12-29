using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

#pragma warning disable CA1416

namespace GameVolumeTests;

internal static class Native
{
    [DllImport("ole32.dll", PreserveSig = true)]
    public static extern int CoInitializeEx(IntPtr reserved, uint model);
    [DllImport("ole32.dll")]
    public static extern void CoUninitialize();
    [DllImport("ole32.dll", PreserveSig = true)]
    public static extern int CoCreateInstance(ref Guid classId, IntPtr outer, uint context, ref Guid interfaceId, out IntPtr instance);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateEventW(IntPtr attributes, bool manualReset, bool initialState, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool CloseHandle(IntPtr handle);
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct WAVEFORMATEX
{
    public ushort wFormatTag;
    public ushort nChannels;
    public uint nSamplesPerSec;
    public uint nAvgBytesPerSec;
    public ushort nBlockAlign;
    public ushort wBitsPerSample;
    public ushort cbSize;
}

internal sealed class AudioSession
{
    private readonly ISimpleAudioVolume _volume;
    public int ProcessId { get; }
    public string SessionId { get; }
    public string InstanceId { get; }

    public AudioSession(int processId, string sessionId, string instanceId, ISimpleAudioVolume volume)
    {
        ProcessId = processId;
        SessionId = sessionId;
        InstanceId = instanceId;
        _volume = volume;
    }

    public float Volume
    {
        get { _volume.GetMasterVolume(out float v); return v; }
        set { _volume.SetMasterVolume(Math.Clamp(value, 0f, 1f), IntPtr.Zero); }
    }

    public bool Muted
    {
        get { _volume.GetMute(out int v); return v != 0; }
        set { _volume.SetMute(value ? 1 : 0, IntPtr.Zero); }
    }
}

internal sealed class ToneStream : IDisposable
{
    private const uint EventCallback = 0x00040000;
    private const uint AutoConvert = 0x80000000;
    private static readonly Guid IidAudioClient = new("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    private static readonly Guid IidAudioRenderClient = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
    private readonly IAudioClient _client;
    private readonly IAudioRenderClient _render;
    private readonly IntPtr _event;
    private readonly uint _bufferFrames;
    private readonly double _frequency;
    private readonly bool _silence;
    private double _phase;
    private bool _started;

    public ToneStream(Guid? sessionGuid, double frequency, bool silence)
    {
        IMMDeviceEnumerator enumerator = AudioProbe.Enumerator();
        int hr = enumerator.GetDefaultAudioEndpoint(0, 0, out IMMDevice device);
        Check(hr, "GetDefaultAudioEndpoint");
        Guid iid = IidAudioClient;
        hr = device.Activate(ref iid, 23, IntPtr.Zero, out IntPtr raw);
        Check(hr, "Activate IAudioClient");
        _client = (IAudioClient)Marshal.GetTypedObjectForIUnknown(raw, typeof(IAudioClient));
        Marshal.Release(raw);
        var format = new WAVEFORMATEX
        {
            wFormatTag = 1,
            nChannels = 2,
            nSamplesPerSec = 48000,
            nAvgBytesPerSec = 48000 * 4,
            nBlockAlign = 4,
            wBitsPerSample = 16,
            cbSize = 0,
        };
        IntPtr guidPointer = IntPtr.Zero;
        if (sessionGuid.HasValue)
        {
            guidPointer = Marshal.AllocHGlobal(16);
            Marshal.StructureToPtr(sessionGuid.Value, guidPointer, false);
        }
        try
        {
            hr = _client.Initialize(0, EventCallback | AutoConvert, 0, 0, ref format, guidPointer);
            if (hr < 0)
                hr = _client.Initialize(0, EventCallback | AutoConvert, 200000, 0, ref format, guidPointer);
            Check(hr, "IAudioClient.Initialize");
        }
        finally
        {
            if (guidPointer != IntPtr.Zero)
                Marshal.FreeHGlobal(guidPointer);
        }
        _event = Native.CreateEventW(IntPtr.Zero, false, false, null);
        Check(_client.SetEventHandle(_event), "SetEventHandle");
        Check(_client.GetBufferSize(out _bufferFrames), "GetBufferSize");
        Guid renderIid = IidAudioRenderClient;
        Check(_client.GetService(ref renderIid, out IntPtr renderRaw), "GetService render");
        _render = (IAudioRenderClient)Marshal.GetTypedObjectForIUnknown(renderRaw, typeof(IAudioRenderClient));
        Marshal.Release(renderRaw);
        _frequency = frequency;
        _silence = silence;
    }

    public void Start()
    {
        if (_started)
            return;
        _started = true;
        Check(_client.Start(), "Start");
    }

    public void Pump()
    {
        Native.WaitForSingleObject(_event, 20);
        if (_client.GetCurrentPadding(out uint padding) < 0)
            return;
        uint available = _bufferFrames > padding ? _bufferFrames - padding : 0;
        if (available == 0)
            return;
        if (_render.GetBuffer(available, out IntPtr buffer) < 0)
            return;
        var samples = new short[available * 2];
        if (!_silence)
        {
            for (int frame = 0; frame < available; frame++)
            {
                short sample = (short)Math.Round(Math.Sin(_phase) * 0.02 * 32767);
                samples[frame * 2] = sample;
                samples[frame * 2 + 1] = sample;
                _phase += 2 * Math.PI * _frequency / 48000.0;
            }
        }
        Marshal.Copy(samples, 0, buffer, samples.Length);
        _render.ReleaseBuffer(available, 0);
    }

    public void Dispose()
    {
        try { _client.Stop(); } catch (Exception) { }
        if (_event != IntPtr.Zero)
            Native.CloseHandle(_event);
    }

    private static void Check(int hr, string what)
    {
        if (hr < 0)
            throw new COMException($"{what} failed: 0x{hr:X8}", hr);
    }
}

internal static class AudioProbe
{
    private static readonly Guid ClsidMmDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IidMmDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
    private static readonly Guid IidSessionManager2 = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
    private static IMMDeviceEnumerator _enumerator;
    private static int _initialized;

    public static void Initialize()
    {
        if (Interlocked.Exchange(ref _initialized, 1) == 0)
            Native.CoInitializeEx(IntPtr.Zero, 0);
    }

    public static void Shutdown()
    {
        if (Interlocked.Exchange(ref _initialized, 0) == 1)
            Native.CoUninitialize();
    }

    public static IMMDeviceEnumerator Enumerator()
    {
        lock (typeof(AudioProbe))
        {
            if (_enumerator != null)
                return _enumerator;
            Initialize();
            Guid classId = ClsidMmDeviceEnumerator, iid = IidMmDeviceEnumerator;
            int hr = Native.CoCreateInstance(ref classId, IntPtr.Zero, 23, ref iid, out IntPtr raw);
            if (hr < 0)
                throw new COMException($"CoCreateInstance failed: 0x{hr:X8}", hr);
            _enumerator = (IMMDeviceEnumerator)Marshal.GetTypedObjectForIUnknown(raw, typeof(IMMDeviceEnumerator));
            Marshal.Release(raw);
            return _enumerator;
        }
    }

    public static List<AudioSession> Sessions(int processId = 0)
    {
        var found = new List<AudioSession>();
        IMMDeviceEnumerator enumerator = Enumerator();
        Check(enumerator.EnumAudioEndpoints(0, 1, out IMMDeviceCollection devices), "EnumAudioEndpoints");
        Check(devices.GetCount(out uint count), "device count");
        for (uint i = 0; i < count; i++)
        {
            if (devices.Item(i, out IMMDevice device) < 0)
                continue;
            try
            {
                Guid managerId = IidSessionManager2;
                if (device.Activate(ref managerId, 23, IntPtr.Zero, out IntPtr raw) < 0)
                    continue;
                try
                {
                    var manager = (IAudioSessionManager2)Marshal.GetTypedObjectForIUnknown(raw, typeof(IAudioSessionManager2));
                    if (manager.GetSessionEnumerator(out IAudioSessionEnumerator sessions) >= 0 && sessions != null)
                    {
                        if (sessions.GetCount(out int sessionCount) >= 0)
                        {
                            for (int s = 0; s < sessionCount; s++)
                            {
                                if (sessions.GetSession(s, out IAudioSessionControl control) < 0 || control == null)
                                    continue;
                                var c2 = (IAudioSessionControl2)control;
                                if (c2.GetProcessId(out uint pid) >= 0 && (processId == 0 || pid == processId) && c2.IsSystemSoundsSession() != 0)
                                {
                                    string id = Text(c2.GetSessionIdentifier);
                                    string instance = Text(c2.GetSessionInstanceIdentifier);
                                    var volume = (ISimpleAudioVolume)control;
                                    found.Add(new AudioSession((int)pid, id, instance, volume));
                                }
                            }
                        }
                    }
                }
                finally
                {
                    Marshal.Release(raw);
                }
            }
            finally { }
        }
        return found;
    }

    public static List<AudioSession> WaitSessions(int processId, int count, int timeoutMs = 5000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < timeoutMs)
        {
            var sessions = Sessions(processId);
            if (sessions.Count >= count)
                return sessions;
            Thread.Sleep(30);
        }
        throw new TimeoutException($"Process {processId} did not open {count} audio session(s)");
    }

    private static string Text(StringGetter getter)
    {
        int hr = getter(out IntPtr pointer);
        if (hr < 0 || pointer == IntPtr.Zero)
            return "";
        try { return Marshal.PtrToStringUni(pointer) ?? ""; }
        finally { Marshal.FreeCoTaskMem(pointer); }
    }

    private delegate int StringGetter(out IntPtr value);

    private static void Check(int hr, string what)
    {
        if (hr < 0)
            throw new COMException($"{what} failed: 0x{hr:X8}", hr);
    }
}

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IMMDeviceCollection devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
}

[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid interfaceId, uint context, IntPtr activationParams, out IntPtr instance);
    [PreserveSig] int OpenPropertyStore(uint access, out IntPtr properties);
    [PreserveSig] int GetId(out IntPtr id);
    [PreserveSig] int GetState(out uint state);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionManager2
{
    [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, uint flags, out IntPtr control);
    [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, uint flags, out IntPtr volume);
    [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    [PreserveSig] int RegisterSessionNotification(IntPtr notification);
    [PreserveSig] int UnregisterSessionNotification(IntPtr notification);
    [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string sessionId, IntPtr notification);
    [PreserveSig] int UnregisterDuckNotification(IntPtr notification);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionEnumerator
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
}

[ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl
{
    [PreserveSig] int GetState(out int state);
    [PreserveSig] int GetDisplayName(out IntPtr name);
    [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr context);
    [PreserveSig] int GetIconPath(out IntPtr path);
    [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr context);
    [PreserveSig] int GetGroupingParam(out Guid grouping);
    [PreserveSig] int SetGroupingParam(IntPtr grouping, IntPtr context);
    [PreserveSig] int RegisterAudioSessionNotification(IntPtr notification);
    [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notification);
}

[ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioSessionControl2
{
    [PreserveSig] int GetState(out int state);
    [PreserveSig] int GetDisplayName(out IntPtr name);
    [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr context);
    [PreserveSig] int GetIconPath(out IntPtr path);
    [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, IntPtr context);
    [PreserveSig] int GetGroupingParam(out Guid grouping);
    [PreserveSig] int SetGroupingParam(IntPtr grouping, IntPtr context);
    [PreserveSig] int RegisterAudioSessionNotification(IntPtr notification);
    [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notification);
    [PreserveSig] int GetSessionIdentifier(out IntPtr id);
    [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
    [PreserveSig] int GetProcessId(out uint processId);
    [PreserveSig] int IsSystemSoundsSession();
    [PreserveSig] int SetDuckingPreference(int optOut);
}

[ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface ISimpleAudioVolume
{
    [PreserveSig] int SetMasterVolume(float level, IntPtr context);
    [PreserveSig] int GetMasterVolume(out float level);
    [PreserveSig] int SetMute(int mute, IntPtr context);
    [PreserveSig] int GetMute(out int mute);
}

[ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioClient
{
    [PreserveSig] int Initialize(int shareMode, uint flags, long bufferDuration, long periodicity, ref WAVEFORMATEX format, IntPtr sessionGuid);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int shareMode, ref WAVEFORMATEX format, out IntPtr closest);
    [PreserveSig] int GetMixFormat(out IntPtr format);
    [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(IntPtr handle);
    [PreserveSig] int GetService(ref Guid interfaceId, out IntPtr service);
}

[ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioRenderClient
{
    [PreserveSig] int GetBuffer(uint frames, out IntPtr data);
    [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
}
