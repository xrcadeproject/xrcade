using Godot;
using Xrcade.Avatars;
using Xrcade.UI;

namespace Xrcade.Play;

/// <summary>Small microphone at the lower left of the player's view while others are there: off, on, or speaking.</summary>
public sealed partial class MicrophoneIcon : Label3D
{
    private static readonly Color Muted = new(1, 0.42f, 0.38f), Silent = new(1, 1, 1, 0.55f), Speaking = new(0.45f, 1, 0.55f);

    public override void _Ready()
    {
        Font = VrTheme.IconFont;
        FontSize = 64;
        PixelSize = 0.0004f;
        OutlineSize = 10;
        NoDepthTest = true;
        RenderPriority = 20;
        OutlineRenderPriority = 19;
        // Far enough to look at without squinting, clear of the middle in every headset.
        Position = new Vector3(-0.2f, -0.17f, -0.75f);
        Layers = AvatarModel.OwnEyesLayer;
        if (GetParent() is Camera3D eyes)
            eyes.CullMask |= AvatarModel.OwnEyesLayer;
    }

    public override void _Process(double delta)
    {
        var room = PlayRoom.Instance;
        bool shown = VoiceChat.IconOn.Value && room is { IsShared: true };
        if (shown != Visible)
            Visible = shown;
        if (!shown)
            return;
        bool on = room.Voice.MayTalk;
        string icon = on ? Icons.Microphone : Icons.MicrophoneOff;
        if (Text != icon)
            Text = icon;
        var colour = !on ? Muted : room.Voice.Speaking ? Speaking : Silent;
        if (Modulate != colour)
            Modulate = colour;
    }
}
