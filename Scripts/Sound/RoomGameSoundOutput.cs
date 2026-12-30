using System;
using System.IO;
using Godot;

namespace Xrcade.Sound;

/// <summary>The Room sound mode: RoomGameSoundCore behind the cabinet sound output interface.</summary>
public sealed class RoomGameSoundOutput : IGameSoundOutput, IDisposable
{
    private readonly RoomGameSoundCore _core;
    private string _device = "\0";
    private long _nextDeviceCheckMs;

    public RoomGameSoundOutput(GameVolume volume)
    {
        _core = new RoomGameSoundCore(volume);
    }

    public long NoticeVersion => _core.NoticeVersion;
    public System.Collections.Generic.IReadOnlyList<RoomFallback> Notices => _core.Notices;

    public static string AvailabilityReason()
    {
        string room = RoomSound.ResolveDllPath();
        if (string.IsNullOrEmpty(room) || !File.Exists(room))
            return "xrcade_room_sound.dll not found";
        string hook = SoundHookService.ResolveDll();
        if (string.IsNullOrEmpty(hook) || !File.Exists(hook))
            return "xrcade_sound_hook.dll not found";
        return "";
    }

    public void Update(string cabinet, int processId, float level, Vector3 head, Transform3D cabinetPose)
    {
        Update(cabinet, processId, level, head, cabinetPose,
            new Transform3D(Basis.Identity, head), 1f);
    }

    public void Update(string cabinet, int processId, float level, Vector3 head, Transform3D cabinetPose,
        Transform3D headPose, float cabinetWidth)
    {
        _ = head;
        long now = System.Environment.TickCount64;
        if (now >= _nextDeviceCheckMs)
        {
            _nextDeviceCheckMs = now + 250;
            string device = AudioServer.OutputDevice;
            _device = string.IsNullOrEmpty(device) || device == "Default" ? "" : device;
        }
        Transform3D cab = cabinetPose.Orthonormalized();
        Transform3D headBasis = headPose.Orthonormalized();
        RoomPose listener = new(
            ToNumeric(headBasis.Origin),
            ToNumeric(-headBasis.Basis.Z),
            ToNumeric(headBasis.Basis.Y));
        RoomPose cabinetPoseNumeric = new(
            ToNumeric(cab.Origin),
            ToNumeric(cab.Basis.Z),
            ToNumeric(cab.Basis.Y));
        RoomPreset preset = (RoomPreset)Math.Clamp(SoundSettings.Room.Value, 0, 3);
        _core.Update(cabinet, processId, level, SoundSettings.OutputScale, SoundSettings.ReachMeters,
            listener, cabinetPoseNumeric, cabinetWidth, preset,
            SoundSettings.Reverb.Value, SoundSettings.Bass.Value, SoundSettings.Width.Value,
            SoundSettings.Delay.Value, _device);
    }

    public void Release(string cabinet)
    {
        _core.Release(cabinet);
    }

    public bool TryGetShareSource(string cabinet, out int processId) =>
        _core.TryGetShareSource(cabinet, out processId);

    public bool IsFallback(string cabinet) => _core.IsFallback(cabinet);
    public string FallbackReasonOf(string cabinet) => _core.FallbackReasonOf(cabinet);
    public bool IsEnginePlaying(string cabinet) => _core.IsEnginePlaying(cabinet);
    public bool IsRoomSilenced(string cabinet) => _core.IsRoomSilenced(cabinet);

    public void Dispose()
    {
        _core.Dispose();
        GC.SuppressFinalize(this);
    }

    private static System.Numerics.Vector3 ToNumeric(Vector3 value) => new(value.X, value.Y, value.Z);
}
