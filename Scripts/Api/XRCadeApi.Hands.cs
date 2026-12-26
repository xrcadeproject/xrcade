using System;
using Godot;

namespace Xrcade.Api;

// What a cabinet tells XRCade about its buttons and touch cells, so that hands feel and hold them.
public partial class XRCadeApi
{
    /// <summary>
    /// Physics layer 23: the round spot of a hand that presses against a surface. Add this to the collision_mask of
    /// touch cells, so that a hand touches as wide as the player chose. Buttons leave it out.
    /// </summary>
    public int HandSpotMask => (int)SolidHand.SpotLayer;

    /// <summary>
    /// The game waits for this button or cell now: "tap" to be hit, "hold" to be held, "" for not any more.
    /// Hands stick to it when the player switched that on, and feel it. They only feel "swipe", to be moved over, and
    /// "trace", where a hand has to be.
    /// </summary>
    public void SetNote(Area3D area, string kind) => SetTypedNote(area, kind, "");

    /// <summary>The same with the type of the note, which vibrates as strong as the player chose, see <see cref="CabinetSettings.AddVibration"/>.</summary>
    public void SetTypedNote(Area3D area, string kind, string type)
    {
        if (!IsInstanceValid(area))
            return;
        switch (kind)
        {
            case "tap": HandNotes.Set(area, HandNotes.Kind.Tap, type ?? ""); break;
            case "hold": HandNotes.Set(area, HandNotes.Kind.Hold, type ?? ""); break;
            case "swipe": HandNotes.Set(area, HandNotes.Kind.Swipe, type ?? ""); break;
            case "trace": HandNotes.Set(area, HandNotes.Kind.Trace, type ?? ""); break;
            case "" or null: HandNotes.Set(area, HandNotes.Kind.None, ""); break;
            default: Write(area, $"SetNote: \"{kind}\" is not \"tap\", \"hold\", \"swipe\", \"trace\" or \"\"", true); break;
        }
    }

    /// <summary>
    /// A hand's area came onto a button or touch cell. Lets the controller vibrate as the surface feels: "glass" or
    /// "button". Pass on what area_entered gives; anything that is not a hand is ignored.
    /// </summary>
    public void HandTouched(Area3D hand, Area3D area, string surface) => Feel(hand, area, surface, true);

    /// <summary>The hand left it again.</summary>
    public void HandLeft(Area3D hand, Area3D area, string surface) => Feel(hand, area, surface, false);

    private void Feel(Area3D hand, Area3D area, string surface, bool touched)
    {
        if (!Enum.TryParse(surface, true, out XRHaptic.Surface material) || !Enum.IsDefined(material))
            Write(area, $"HandTouched: \"{surface}\" is not \"glass\" or \"button\"", true);
        else if (IsInstanceValid(XRHaptic.instance) && XRHaptic.instance.IsInsideTree())
            XRHaptic.instance.Feel(hand, area, material, touched);
    }
}
