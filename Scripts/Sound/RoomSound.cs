using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Xrcade.Sound;

public static class RoomSoundLayout
{
    public const uint Magic = 0x444E5358u;
    public const uint Version = 1u;
    public const int MaxGames = 4;
    public const int MaxStreams = 4;
    public const int HeaderSize = 24;
    public const int StreamHeaderSize = 40;
    public const int RingFrames = 32768;
    public const int RingChannels = 2;
    public const int StreamSize = StreamHeaderSize + RingFrames * RingChannels * sizeof(float);
    public const int BlockSize = HeaderSize + MaxStreams * StreamSize;
}

public static class SoundReach
{
    public static float Level(float distance, float reach)
    {
        if (!float.IsFinite(distance))
            return 0f;
        if (distance <= 1f)
            return 1f;
        if (!float.IsFinite(reach))
            reach = 20f;
        reach = Math.Clamp(reach, 1.5f, 20f);
        if (distance >= reach)
            return 0f;
        float value = (1f / distance - 1f / reach) / (1f - 1f / reach);
        return Math.Clamp(value, 0f, 1f);
    }
}

public enum RoomPreset : int
{
    Off = 0,
    SmallRoom = 1,
    Arcade = 2,
    LargeHall = 3,
}

[StructLayout(LayoutKind.Sequential)]
public struct RoomVec3
{
    public float X;
    public float Y;
    public float Z;

    public RoomVec3(float x, float y, float z)
    {
        X = x;
        Y = y;
        Z = z;
    }
}

[StructLayout(LayoutKind.Sequential)]
public struct RoomSpeaker
{
    public RoomVec3 Position;
    public RoomVec3 Direction;
}

[StructLayout(LayoutKind.Sequential)]
public struct RoomParameters
{
    public float SizeX;
    public float SizeY;
    public float SizeZ;
    public float WallDampingX;
    public float WallDampingY;
    public float WallDampingZ;
    public float ReverbBassSeconds;
    public float ReverbTrebleSeconds;
    public float EarlyGain;
    public float LateGain;
    public float WetGain;
    public float BassShelfGain;
    public float BassShelfHz;
    public float PredelayMs;
}

[StructLayout(LayoutKind.Sequential)]
public struct RoomSoundStatus
{
    public double WaitMs;
    public double TargetWaitMs;
    public double OutputPeriodMs;
    public ulong Gaps;
    public ulong FramesRendered;
    public float Peak;
    public uint SampleRate;
    public uint Channels;
    public uint PeriodFrames;
    public uint ActiveStreams;
    public uint Running;
    public uint Offline;
    public uint Reopens;
    public uint UsingClient3;
    public uint PlayingGames;
}

[StructLayout(LayoutKind.Sequential)]
public struct RoomDeviceInfo
{
    public uint DefaultDevice;
    public uint SampleRate;
    public uint Channels;
    public uint PeriodFrames;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
    public byte[] Id;
    [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
    public byte[] Name;

    public string IdText => Utf8Text(Id);
    public string NameText => Utf8Text(Name);

    private static string Utf8Text(byte[] bytes)
    {
        if (bytes == null)
            return string.Empty;
        int length = Array.IndexOf(bytes, (byte)0);
        if (length < 0)
            length = bytes.Length;
        return Encoding.UTF8.GetString(bytes, 0, length);
    }
}

public sealed class RoomSoundException : Exception
{
    public int ResultCode { get; }

    public RoomSoundException(int resultCode, string message)
        : base(message)
    {
        ResultCode = resultCode;
    }
}

public static class RoomEffects
{
    public static RoomParameters For(RoomPreset preset, float reverbPercent = 50f, float bassDb = 0f)
    {
        RoomParameters room = Preset(preset);
        float reverb = Math.Clamp(float.IsFinite(reverbPercent) ? reverbPercent : 50f, 0f, 100f) / 50f;
        room.EarlyGain = Math.Clamp(room.EarlyGain * reverb, 0f, 2f);
        room.LateGain = Math.Clamp(room.LateGain * reverb, 0f, 2f);
        room.WetGain = Math.Clamp(room.WetGain * reverb, 0f, 2f);
        float bass = Math.Clamp(float.IsFinite(bassDb) ? bassDb : 0f, -6f, 6f);
        room.BassShelfGain = Math.Clamp(room.BassShelfGain * MathF.Pow(10f, bass / 20f), 0.1f, 4f);
        return room;
    }

    public static RoomParameters Preset(RoomPreset preset) => preset switch
    {
        RoomPreset.Off => new RoomParameters
        {
            SizeX = 14f, SizeY = 3.2f, SizeZ = 10f,
            WallDampingX = 0.60f, WallDampingY = 0.70f, WallDampingZ = 0.90f,
            ReverbBassSeconds = 0.20f, ReverbTrebleSeconds = 0.20f,
            EarlyGain = 0f, LateGain = 0f, WetGain = 0f,
            BassShelfGain = 1f, BassShelfHz = 160f, PredelayMs = 0f,
        },
        RoomPreset.SmallRoom => new RoomParameters
        {
            SizeX = 5.5f, SizeY = 2.5f, SizeZ = 4f,
            WallDampingX = 0.42f, WallDampingY = 0.55f, WallDampingZ = 0.74f,
            ReverbBassSeconds = 0.32f, ReverbTrebleSeconds = 0.25f,
            EarlyGain = 0.45f, LateGain = 0.65f, WetGain = 0.22f,
            BassShelfGain = 1.12f, BassShelfHz = 180f, PredelayMs = 4f,
        },
        RoomPreset.LargeHall => new RoomParameters
        {
            SizeX = 30f, SizeY = 8f, SizeZ = 20f,
            WallDampingX = 0.22f, WallDampingY = 0.28f, WallDampingZ = 0.52f,
            ReverbBassSeconds = 1.50f, ReverbTrebleSeconds = 1.30f,
            EarlyGain = 0.55f, LateGain = 0.95f, WetGain = 0.30f,
            BassShelfGain = 1.15f, BassShelfHz = 150f, PredelayMs = 18f,
        },
        _ => new RoomParameters
        {
            SizeX = 14f, SizeY = 3.2f, SizeZ = 10f,
            WallDampingX = 0.48f, WallDampingY = 0.62f, WallDampingZ = 0.86f,
            ReverbBassSeconds = 0.55f, ReverbTrebleSeconds = 0.45f,
            EarlyGain = 0.72f, LateGain = 0.85f, WetGain = 0.105f,
            BassShelfGain = 1.40f, BassShelfHz = 160f, PredelayMs = 6f,
        },
    };
}

public sealed class RoomSound : IDisposable
{
    private const string LibraryName = "xrcade_room_sound";
    private static readonly object ResolverSync = new();
    private static bool _resolverInstalled;

    private readonly object _sync = new();
    private IntPtr _handle;
    private uint _offlineChannels;

    static RoomSound()
    {
        EnsureResolver();
    }

    public RoomSound()
    {
        _handle = Native.rs_create();
        if (_handle == IntPtr.Zero)
            throw new OutOfMemoryException("cannot create the room sound handle");
    }

    public static string Version => Marshal.PtrToStringUTF8(Native.rs_version()) ?? string.Empty;

    public void Start(string device = null)
    {
        lock (_sync)
        {
            IntPtr handle = Handle();
            Check(Native.rs_start(handle, device));
            _offlineChannels = 0;
        }
    }

    public void StartOffline(uint sampleRate = 48000, uint channels = 2, uint periodFrames = 128)
    {
        lock (_sync)
        {
            IntPtr handle = Handle();
            Check(Native.rs_start_offline(handle, sampleRate, channels, periodFrames));
            _offlineChannels = channels;
        }
    }

    public void RenderOffline(float[] interleaved, int frames)
    {
        if (interleaved == null)
            throw new ArgumentNullException(nameof(interleaved));
        if (frames <= 0)
            throw new ArgumentOutOfRangeException(nameof(frames));
        lock (_sync)
        {
            IntPtr handle = Handle();
            uint channels = _offlineChannels;
            if (channels == 0)
                throw new InvalidOperationException("StartOffline must be called before rendering");
            if (interleaved.Length < (long)frames * channels)
                throw new ArgumentException("the buffer is too small for the requested frames", nameof(interleaved));
            Check(Native.rs_render_offline(handle, interleaved, (uint)frames));
        }
    }

    public void RenderOffline(float[] interleaved)
    {
        if (interleaved == null)
            throw new ArgumentNullException(nameof(interleaved));
        uint channels = _offlineChannels;
        if (channels == 0)
            throw new InvalidOperationException("StartOffline must be called before rendering");
        if (interleaved.Length % channels != 0)
            throw new ArgumentException("the buffer must hold whole stereo frames", nameof(interleaved));
        RenderOffline(interleaved, (int)(interleaved.Length / channels));
    }

    public void Stop()
    {
        lock (_sync)
        {
            IntPtr handle = Handle();
            Check(Native.rs_stop(handle));
        }
    }

    public void SetPreset(RoomPreset preset)
    {
        lock (_sync)
            Check(Native.rs_set_preset(Handle(), (int)preset));
    }

    public void SetRoom(RoomParameters room)
    {
        lock (_sync)
            Check(Native.rs_set_room(Handle(), ref room));
    }

    public void SetListener(RoomVec3 position, RoomVec3 forward, RoomVec3 up)
    {
        lock (_sync)
            Check(Native.rs_set_listener(Handle(), position, forward, up));
    }

    public void SetSpeakers(uint game, RoomSpeaker left, RoomSpeaker right)
    {
        lock (_sync)
            Check(Native.rs_set_speakers(Handle(), game, ref left, ref right));
    }

    public void SetCabinet(uint game, RoomVec3 leftPosition, RoomVec3 rightPosition, RoomVec3 direction)
    {
        lock (_sync)
            Check(Native.rs_set_cabinet(Handle(), game, leftPosition, rightPosition, direction));
    }

    public void SetGameVolume(uint game, float volume)
    {
        lock (_sync)
            Check(Native.rs_set_game_volume(Handle(), game, volume));
    }

    public void SetMasterVolume(float volume)
    {
        lock (_sync)
            Check(Native.rs_set_master_volume(Handle(), volume));
    }

    public void SetReach(uint game, float reach)
    {
        lock (_sync)
            Check(Native.rs_set_reach(Handle(), game, reach));
    }

    public void SetDistanceDelay(bool enabled)
    {
        lock (_sync)
            Check(Native.rs_set_distance_delay(Handle(), enabled ? 1u : 0u));
    }

    public void SetDelay(uint game, float delayMilliseconds)
    {
        if (game >= RoomSoundLayout.MaxGames)
            throw new ArgumentOutOfRangeException(nameof(game));
        lock (_sync)
            Check(Native.rs_set_delay(Handle(), game, delayMilliseconds));
    }

    public void SetSharedMemory(uint game, uint pid)
    {
        lock (_sync)
            Check(Native.rs_set_shared_memory(Handle(), game, pid));
    }

    public int PushStereo(uint game, float[] interleaved, int frames, uint rate)
    {
        if (interleaved == null)
            throw new ArgumentNullException(nameof(interleaved));
        if (frames <= 0)
            throw new ArgumentOutOfRangeException(nameof(frames));
        if (interleaved.Length < (long)frames * 2)
            throw new ArgumentException("the buffer is too small for the requested frames", nameof(interleaved));
        lock (_sync)
        {
            int result = Native.rs_push_stereo(Handle(), game, interleaved, (uint)frames, rate);
            Check(result);
            return result;
        }
    }

    public int PushStereo(uint game, float[] interleaved, uint rate = 48000)
    {
        if (interleaved == null)
            throw new ArgumentNullException(nameof(interleaved));
        if ((interleaved.Length & 1) != 0)
            throw new ArgumentException("the buffer must hold whole stereo frames", nameof(interleaved));
        int frames = interleaved.Length / 2;
        if (frames == 0)
            return 0;
        return PushStereo(game, interleaved, frames, rate);
    }

    public RoomSoundStatus Status
    {
        get
        {
            lock (_sync)
            {
                Check(Native.rs_get_status(Handle(), out RoomSoundStatus status));
                return status;
            }
        }
    }

    public string DeviceName
    {
        get
        {
            lock (_sync)
                return ReadText(Native.rs_copy_device_name);
        }
    }

    public string Problem
    {
        get
        {
            lock (_sync)
                return ReadText(Native.rs_copy_problem);
        }
    }

    public static RoomDeviceInfo[] ListDevices()
    {
        EnsureResolver();
        int count = Native.rs_list_devices(IntPtr.Zero, 0);
        if (count < 0)
            throw Error(count);
        if (count == 0)
            return Array.Empty<RoomDeviceInfo>();

        int stride = Marshal.SizeOf<RoomDeviceInfo>();
        IntPtr buffer = Marshal.AllocHGlobal(stride * count);
        try
        {
            int copied = Native.rs_list_devices(buffer, (uint)count);
            if (copied < 0)
                throw Error(copied);
            RoomDeviceInfo[] result = new RoomDeviceInfo[copied];
            for (int i = 0; i < copied; i++)
                result[i] = Marshal.PtrToStructure<RoomDeviceInfo>(buffer + i * stride);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static string ResolveDllPath()
    {
        foreach (string candidate in CandidatePaths(LibraryName + ".dll"))
        {
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_handle == IntPtr.Zero)
                return;
            IntPtr handle = _handle;
            _handle = IntPtr.Zero;
            Native.rs_destroy(handle);
        }
        GC.SuppressFinalize(this);
    }

    ~RoomSound()
    {
        lock (_sync)
        {
            if (_handle != IntPtr.Zero)
            {
                Native.rs_destroy(_handle);
                _handle = IntPtr.Zero;
            }
        }
    }

    private IntPtr Handle()
    {
        if (_handle == IntPtr.Zero)
            throw new ObjectDisposedException(nameof(RoomSound));
        return _handle;
    }

    private string ReadText(Native.CopyTextFn copy)
    {
        IntPtr handle = Handle();
        int required = copy(handle, null, 0);
        if (required < 0)
            throw Error(required);
        int bytes = Math.Max(required, 1);
        byte[] buffer = new byte[bytes];
        int length = copy(handle, buffer, (uint)buffer.Length);
        if (length < 0)
            throw Error(length);
        if (length > buffer.Length)
            length = buffer.Length;
        int terminator = Array.IndexOf(buffer, (byte)0, 0, length);
        if (terminator >= 0)
            length = terminator;
        return Encoding.UTF8.GetString(buffer, 0, length);
    }

    private static void Check(int result)
    {
        if (result < 0)
            throw Error(result);
    }

    private static RoomSoundException Error(int result)
    {
        string text = Marshal.PtrToStringUTF8(Native.rs_result_text(result)) ?? "room sound failed";
        return new RoomSoundException(result, text);
    }

    private static void EnsureResolver()
    {
        lock (ResolverSync)
        {
            if (_resolverInstalled)
                return;
            _resolverInstalled = true;
            try
            {
                NativeLibrary.SetDllImportResolver(typeof(RoomSound).Assembly, Resolve);
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (libraryName != LibraryName)
            return IntPtr.Zero;

        string fileName = libraryName + ".dll";
        foreach (string candidate in CandidatePaths(fileName))
        {
            if (!File.Exists(candidate))
                continue;
            if (NativeLibrary.TryLoad(candidate, assembly, searchPath, out IntPtr handle))
                return handle;
        }
        return IntPtr.Zero;
    }

    private static IEnumerable<string> CandidatePaths(string fileName)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        string configured = Environment.GetEnvironmentVariable("XRCADE_ROOM_SOUND_DLL");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            string path = Directory.Exists(configured) ? Path.Combine(configured, fileName) : configured;
            if (seen.Add(path))
                yield return path;
        }

        string beside = Path.Combine(AppContext.BaseDirectory, fileName);
        if (seen.Add(beside))
            yield return beside;

        foreach (string start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            DirectoryInfo directory = new(start);
            for (int depth = 0; directory != null && depth < 8; depth++, directory = directory.Parent)
            {
                string path = Path.Combine(directory.FullName, "native", "room_sound", "bin", fileName);
                if (seen.Add(path))
                    yield return path;
            }
        }
    }

    private static class Native
    {
        public delegate int CopyTextFn(IntPtr handle, byte[] buffer, uint bytes);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr rs_version();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr rs_result_text(int result);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr rs_create();

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void rs_destroy(IntPtr handle);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_start(IntPtr handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string device);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_start_offline(IntPtr handle, uint sampleRate, uint channels, uint periodFrames);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_render_offline(IntPtr handle, [In, Out] float[] interleaved, uint frames);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_stop(IntPtr handle);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_list_devices(IntPtr devices, uint capacity);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_set_preset(IntPtr handle, int preset);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_set_room(IntPtr handle, ref RoomParameters room);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_set_listener(IntPtr handle, RoomVec3 position, RoomVec3 forward, RoomVec3 up);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_set_speakers(IntPtr handle, uint game, ref RoomSpeaker left, ref RoomSpeaker right);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_set_cabinet(IntPtr handle, uint game, RoomVec3 leftPosition,
            RoomVec3 rightPosition, RoomVec3 direction);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_set_game_volume(IntPtr handle, uint game, float volume);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_set_master_volume(IntPtr handle, float volume);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_set_reach(IntPtr handle, uint game, float reach);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_set_distance_delay(IntPtr handle, uint enabled);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_set_delay(IntPtr handle, uint game, float delayMilliseconds);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_set_shared_memory(IntPtr handle, uint game, uint pid);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_push_stereo(IntPtr handle, uint game, [In] float[] interleaved, uint frames, uint rate);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_get_status(IntPtr handle, out RoomSoundStatus status);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_copy_device_name(IntPtr handle, byte[] buffer, uint bytes);

        [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int rs_copy_problem(IntPtr handle, byte[] buffer, uint bytes);
    }
}
