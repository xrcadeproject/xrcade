using Godot;

namespace Xrcade.Sound;

/// <summary>The simple sound mode: changes the game's Windows session volume by distance.</summary>
public sealed class SimpleGameSoundOutput : IGameSoundOutput
{
    private readonly GameVolume _volume;

    public SimpleGameSoundOutput(GameVolume volume)
    {
        _volume = volume;
    }

    public void Update(string cabinet, int processId, float level, Vector3 head, Transform3D cabinetPose)
    {
        _volume.SetTarget(cabinet, processId, level);
    }

    public void Release(string cabinet)
    {
        _volume.Release(cabinet);
    }
}
