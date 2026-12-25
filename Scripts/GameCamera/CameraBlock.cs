using System;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Xrcade.GameCameras;

/// <summary>What a camera offers the game. Width and Height 0: the usual sizes, the game chooses.</summary>
internal sealed record CameraOffer(string Name, int Width, int Height, int MaxFps, bool Mirror, bool HideOthers, int ExtraDevices);

/// <summary>What the game does with a camera.</summary>
internal readonly record struct CameraUse(int Listed, int Open, int Opened, int Width, int Height, double IntervalSeconds, long Delivered);

/// <summary>
/// The memory shared with the camera hook DLL in one game process
/// (layout: native/camera_hook/src/camera_block.h, keep both in step).
/// </summary>
internal sealed class CameraBlock : IDisposable
{
    public const int MaxCameras = 4, MaxWidth = 1920, MaxHeight = 1080, MaxName = 63, MaxExtraDevices = 3;
    public const int BottomUp = 1, Rgba = 2;
    private const uint Magic = 0x4D434758;
    private const int Version = 1, FrameSlots = 3, MaxFrameBytes = MaxWidth * MaxHeight * 4;
    private const int Cameras = 64, CameraSize = 480, Size = Cameras + MaxCameras * CameraSize;
    private const int EnabledAt = 0, FlagsAt = 4, WidthAt = 8, HeightAt = 12, MaxFpsAt = 16, ExtraAt = 20, HeartbeatAt = 24, NameAt = 32;
    private const int ListedAt = 160, OpenAt = 164, OpenedAt = 168, WantedWidthAt = 172, WantedHeightAt = 176, WantedIntervalAt = 180, DeliveredAt = 184;
    private const int NewestAt = 224, FramesAt = 232, FrameInfoSize = 24;

    private readonly int _pid;
    private readonly Mapping _block;
    private readonly Mapping[] _frames = new Mapping[MaxCameras];

    private sealed class Mapping : IDisposable
    {
        private readonly MemoryMappedFile _file;
        private readonly MemoryMappedViewAccessor _view;
        public readonly IntPtr At;

#pragma warning disable CA1416 // XRCade only runs on Windows
        public Mapping(string name, long size)
        {
            _file = MemoryMappedFile.CreateOrOpen(name, size);
            _view = _file.CreateViewAccessor(0, size);
            At = _view.SafeMemoryMappedViewHandle.DangerousGetHandle();
        }
#pragma warning restore CA1416

        public void Dispose()
        {
            _view.Dispose();
            _file.Dispose();
        }
    }

    /// <summary>Opens the memory of process <paramref name="pid"/>, or creates it when the DLL is not there yet.</summary>
    public CameraBlock(int pid)
    {
        _pid = pid;
        _block = new Mapping($@"Local\xrcade-camera-{pid}", Size);
    }

    public bool HookAnswers => (uint)Marshal.ReadInt32(_block.At) == Magic;
    public bool HookFits => Marshal.ReadInt32(_block.At, 4) == Version;
    public bool Hooked => Marshal.ReadInt32(_block.At, 8) > 0;
    public bool CameLate => Marshal.ReadInt32(_block.At, 12) != 0;

    private IntPtr Camera(int index) => _block.At + Cameras + index * CameraSize;

    public void Offer(int index, CameraOffer offer)
    {
        IntPtr camera = Camera(index);
        Marshal.WriteInt32(camera, FlagsAt, (offer.Mirror ? 1 : 0) | (offer.HideOthers ? 2 : 0));
        Marshal.WriteInt32(camera, WidthAt, offer.Width);
        Marshal.WriteInt32(camera, HeightAt, offer.Height);
        Marshal.WriteInt32(camera, MaxFpsAt, offer.MaxFps);
        Marshal.WriteInt32(camera, ExtraAt, offer.ExtraDevices);
        var name = new byte[(MaxName + 1) * 2];
        Encoding.Unicode.GetBytes(offer.Name, 0, Math.Min(offer.Name.Length, MaxName), name, 0);
        Marshal.Copy(name, 0, camera + NameAt, name.Length);
        Thread.MemoryBarrier();
        Marshal.WriteInt32(camera, EnabledAt, 1);
    }

    public void Withdraw(int index) => Marshal.WriteInt32(Camera(index), EnabledAt, 0);

    public void Beat(int index)
    {
        IntPtr camera = Camera(index);
        Marshal.WriteInt64(camera, HeartbeatAt, Marshal.ReadInt64(camera, HeartbeatAt) + 1);
    }

    public CameraUse Use(int index)
    {
        IntPtr camera = Camera(index);
        return new CameraUse(Marshal.ReadInt32(camera, ListedAt), Marshal.ReadInt32(camera, OpenAt), Marshal.ReadInt32(camera, OpenedAt),
            Marshal.ReadInt32(camera, WantedWidthAt), Marshal.ReadInt32(camera, WantedHeightAt),
            Marshal.ReadInt32(camera, WantedIntervalAt) / 1e6, Marshal.ReadInt64(camera, DeliveredAt));
    }

    /// <summary>Hands a picture with 4 bytes per pixel to the game. One thread at a time per camera.</summary>
    public void Write(int index, IntPtr pixels, int width, int height, int flags)
    {
        int stride = width * 4;
        if (width <= 0 || height <= 0 || (long)stride * height > MaxFrameBytes)
            return;
        _frames[index] ??= new Mapping($@"Local\xrcade-camera-{_pid}-{index}", (long)MaxFrameBytes * FrameSlots);
        IntPtr camera = Camera(index);
        // Goes on counting where an XRCade before this one stopped.
        long number = Marshal.ReadInt64(camera, NewestAt) + 1;
        int slot = (int)(number % FrameSlots);
        IntPtr info = camera + FramesAt + slot * FrameInfoSize;
        Marshal.WriteInt64(info, 0);
        Thread.MemoryBarrier();
        Marshal.WriteInt32(info, 8, width);
        Marshal.WriteInt32(info, 12, height);
        Marshal.WriteInt32(info, 16, stride);
        Marshal.WriteInt32(info, 20, flags);
        RtlMoveMemory(_frames[index].At + slot * (nint)MaxFrameBytes, pixels, (UIntPtr)((long)stride * height));
        Thread.MemoryBarrier();
        Marshal.WriteInt64(info, number);
        Thread.MemoryBarrier();
        Marshal.WriteInt64(camera, NewestAt, number);
    }

    public void Dispose()
    {
        foreach (var frames in _frames)
            frames?.Dispose();
        _block.Dispose();
    }

    [DllImport("kernel32.dll")] private static extern void RtlMoveMemory(IntPtr target, IntPtr source, UIntPtr bytes);
}
