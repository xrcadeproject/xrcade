using System;
using System.Globalization;

namespace Xrcade.IoBoard;

/// <summary>
/// Names of the board's buttons. Test and Service are the same in every known game, Start in most of
/// them; the volume buttons only exist in some and the bits mean something else in others.
/// </summary>
public static class IoBoardButtons
{
    public const string Test = "Test", Service = "Service", Start = "Start", Coin = "Coin", VolumeUp = "VolumeUp", VolumeDown = "VolumeDown";

    /// <summary>For the inspector.</summary>
    public const string InspectorHint = Test + "," + Service + "," + Start + "," + Coin + "," + VolumeUp + "," + VolumeDown;

    private static readonly (string Name, int Bit)[] Named =
    {
        (Test, 9), (Service, 6), (Start, 7), (VolumeUp, 1), (VolumeDown, 0),
    };

    public static bool IsCoin(string button) => string.Equals(button, Coin, StringComparison.OrdinalIgnoreCase);

    /// <summary>The bit of a named button or of a number from 0 to 15; -1 for anything else, also for the coin.</summary>
    public static int BitOf(string button)
    {
        foreach (var (name, bit) in Named)
        {
            if (string.Equals(name, button, StringComparison.OrdinalIgnoreCase))
                return bit;
        }
        return int.TryParse(button, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number < IoBoardLink.Bits ? number : -1;
    }
}
