using Godot;

namespace Xrcade.Sound;

/// <summary>
/// Applies the computed level (distance, volume and mute already combined) for a cabinet's running game.
/// </summary>
public interface IGameSoundOutput
{
    void Update(string cabinet, int processId, float level, Vector3 head, Transform3D cabinetPose);
    void Release(string cabinet);
}
