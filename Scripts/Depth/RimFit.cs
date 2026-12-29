using System;
using System.Collections.Generic;

namespace Xrcade.Depth;

/// <summary>
/// Finds how near the glass is in a depth picture of a tunnel. What runs down a round tunnel gets nearer in a straight
/// line with its distance from the middle; that line at the rim is the glass. The flat backdrop is left out.
/// </summary>
internal static class RimFit
{
    private const int Bins = 24, MinPerBin = 4, MinBins = 4;
    /// <summary>The middle is too crowded and the rim is full of sparks.</summary>
    private const float From = 0.25f, To = 0.98f, MinSpan = 0.25f, OverBackdrop = 1.08f;

    /// <summary>
    /// Nearness at the rim, or 0 when the picture does not tell. <paramref name="nearness"/> is a square of
    /// <paramref name="side"/> pixels around the round play field.
    /// </summary>
    public static float Find(float[] nearness, int side)
    {
        var inside = new List<float>();
        float half = side / 2f;
        float ShareOf(int i)
        {
            float x = (i % side + 0.5f) / half - 1f, y = (i / side + 0.5f) / half - 1f;
            return MathF.Sqrt(x * x + y * y);
        }
        for (int i = 0; i < nearness.Length; i++)
        {
            if (ShareOf(i) < To)
                inside.Add(nearness[i]);
        }
        if (inside.Count == 0)
            return 0f;
        inside.Sort();
        float backdrop = inside[inside.Count / 2];

        var bins = new List<float>[Bins];
        for (int i = 0; i < nearness.Length; i++)
        {
            float share = ShareOf(i);
            if (share < From || share >= To || nearness[i] <= backdrop * OverBackdrop || nearness[i] <= 0f)
                continue;
            (bins[(int)(share * Bins)] ??= new()).Add(nearness[i]);
        }

        int count = 0;
        double sumX = 0, sumY = 0, sumXx = 0, sumXy = 0, first = 2, last = -1;
        for (int b = 0; b < Bins; b++)
        {
            if (bins[b] is not { } values || values.Count < MinPerBin)
                continue;
            values.Sort();
            double x = (b + 0.5) / Bins, y = values[values.Count / 2];
            count++;
            sumX += x;
            sumY += y;
            sumXx += x * x;
            sumXy += x * y;
            first = Math.Min(first, x);
            last = Math.Max(last, x);
        }
        if (count < MinBins || last - first < MinSpan)
            return 0f;
        double slope = (count * sumXy - sumX * sumY) / (count * sumXx - sumX * sumX);
        double rim = (sumY - slope * sumX) / count + slope;
        return slope > 0 && rim > backdrop && rim <= 1 ? (float)rim : 0f;
    }
}
