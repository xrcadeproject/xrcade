using System;
using System.Collections.Generic;

namespace Xrcade.Play;

/// <summary>One part of the picture and how it is sent. The place is 0 to 1 of the whole picture; Fps 0: every frame.</summary>
public readonly record struct PicturePart(double X, double Y, double W, double H, int Width, int Height, double Fps, double Megabits, bool FullColour);

/// <summary>
/// Shares the bandwidth between the parts of a game's picture. During a song the player's own field gets
/// nearly all of it; between songs the players look at each other's screens and at the upper screens too.
/// </summary>
public static class PicturePlan
{
    /// <summary>Fewer than two fields: the second part stays unused.</summary>
    public const int Parts = 3;

    /// <param name="width">Size of the game's picture.</param>
    /// <param name="split">Two players next to each other.</param>
    /// <param name="fieldTop">Where the play fields begin, 0 to 1 of the height.</param>
    /// <param name="playing">A song runs.</param>
    /// <param name="watchedSides">Fields that belong to the players who receive the picture: bit 0 player 1, bit 1 player 2.</param>
    /// <param name="megabits">For everything together.</param>
    public static IReadOnlyList<PicturePart?> For(int width, int height, bool split, double fieldTop, bool playing, int watchedSides, double megabits)
    {
        var parts = new PicturePart?[Parts];
        if (width < 32 || height < 32)
            return parts;
        fieldTop = Math.Clamp(fieldTop, 0, 0.9);
        int fields = split ? 2 : 1;
        double share = 1.0 / fields;
        if (!split || (watchedSides & 3) == 0)
            watchedSides = split ? 3 : 1;
        int own = (watchedSides & 1) + (split ? watchedSides >> 1 & 1 : 0), others = fields - own;

        double otherBits = others == 0 ? 0 : playing ? 0.05 : 0.2;
        double topBits = playing ? 0.05 : 0.15;
        double ownBits = (1 - otherBits - topBits) / own;
        for (int i = 0; i < fields; i++)
        {
            bool mine = (watchedSides >> i & 1) != 0;
            parts[i] = Part(i * share, fieldTop, share, 1 - fieldTop, mine || !playing ? 1 : 0.5,
                mine ? 0 : playing ? 15 : 30, mine ? ownBits : otherBits, mine);
        }
        // The upper screens and everything above the fields.
        if (fieldTop > 0.01)
            parts[2] = Part(0, 0, 1, fieldTop, playing ? 0.5 : 1, playing ? 10 : 30, topBits, false);
        return parts;

        PicturePart Part(double x, double y, double w, double h, double scale, double fps, double bits, bool fullColour) =>
            new(x, y, w, h, Even(w * width * scale), Even(h * height * scale), fps, Math.Round(bits * megabits, 1), fullColour);
    }

    private static int Even(double pixels) => Math.Max(16, (int)Math.Round(pixels / 2) * 2);
}

/// <summary>Lowers the bandwidth when packets get lost and raises it again slowly.</summary>
public sealed class BandwidthControl
{
    private const double Lossy = 0.005, Down = 0.75, UpPerSecond = 0.03, Least = 0.1;
    private long _received, _lost;
    private bool _any;

    /// <summary>Share of the wanted bandwidth, 0.1 to 1.</summary>
    public double Scale { get; private set; } = 1;

    /// <summary>Call about once a second with the totals so far.</summary>
    public void Update(long received, long lost, double seconds)
    {
        long newReceived = received - _received, newLost = lost - _lost;
        (_received, _lost) = (received, lost);
        bool first = !_any;
        _any = true;
        if (first || newReceived + newLost <= 0)
            return;
        Scale = newLost > (newReceived + newLost) * Lossy ? Math.Max(Least, Scale * Down) : Math.Min(1, Scale + UpPerSecond * seconds);
    }
}
