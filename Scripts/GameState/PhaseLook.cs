using Godot;

namespace Xrcade.GameState;

/// <summary>How a room or cabinet looks in one phase, used by <see cref="PhaseEffects"/>. 1 means "as in the scene".</summary>
[GlobalClass]
public partial class PhaseLook : Resource
{
    [Export] public GamePhase Phase { get; set; } = GamePhase.Playing;

    /// <summary>Factor for the lights and lamp materials.</summary>
    [Export(PropertyHint.Range, "0,2,0.05,or_greater")] public float LightEnergy { get; set; } = 1f;

    /// <summary>Colour the lights move towards, by <see cref="LightColorAmount"/>.</summary>
    [Export] public Color LightColor { get; set; } = Colors.White;

    /// <summary>0: the lights keep their own colour, 1: they all take <see cref="LightColor"/>.</summary>
    [Export(PropertyHint.Range, "0,1,0.05")] public float LightColorAmount { get; set; }

    /// <summary>Factor for the ambient light of the WorldEnvironment.</summary>
    [Export(PropertyHint.Range, "0,2,0.05,or_greater")] public float Ambient { get; set; } = 1f;

    /// <summary>Factor for the neon materials.</summary>
    [Export(PropertyHint.Range, "0,3,0.05,or_greater")] public float Neon { get; set; } = 1f;

    /// <summary>Seconds to fade to this look. Shorter than <see cref="PhaseEffects.ShortestFade"/> is not possible, so nothing flashes.</summary>
    [Export(PropertyHint.Range, "0.3,10,0.1,suffix:s")] public float FadeSeconds { get; set; } = 1.5f;

    /// <summary>Go back to the scene's own look this long after the phase began. 0: stay for the whole phase.</summary>
    [Export(PropertyHint.Range, "0,30,0.5,suffix:s")] public float HoldSeconds { get; set; }

    /// <summary>Played once on the AnimationPlayer when the phase begins. Empty: none.</summary>
    [Export] public string Animation { get; set; } = "";
}
