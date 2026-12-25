using System;
using System.Collections.Generic;

namespace Xrcade.Cabinets;

/// <summary>A circle in pixels of the picture it was found in.</summary>
public readonly record struct PixelCircle(float X, float Y, float Radius);

/// <summary>
/// Finds the round play field in a game picture: a big circle with picture inside and black around it.
/// Other things on the black area, such as statistics below the circle, do not disturb it.
/// No Godot types, so tests can run it on their own.
/// </summary>
public static class CircleDetector
{
    private const byte LitLevel = 20;
    private const int Bins = 72;
    private const int Rounds = 600;
    private const float EdgeTolerance = 1.6f;
    private const float MinCoverage = 0.6f;
    private const float MinDarkOutside = 0.8f;

    /// <param name="pixels">Tightly packed rows, <paramref name="bytesPerPixel"/> bytes each, colour first.</param>
    /// <param name="left">First column of the part to look at.</param>
    /// <param name="width">Width of the part to look at.</param>
    /// <returns>The circle, X relative to <paramref name="left"/>, or null when there is no clear one.</returns>
    public static PixelCircle? Find(byte[] pixels, int bytesPerPixel, int stride, int left, int width, int height)
    {
        var lit = new bool[width * height];
        int channels = Math.Min(3, bytesPerPixel);
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                int at = (y * stride + left + x) * bytesPerPixel;
                for (int c = 0; c < channels; c++)
                    lit[y * width + x] |= pixels[at + c] > LitLevel;
            }

        var edge = CollectEdge(lit, width, height);
        if (edge.Count < Bins)
            return null;

        // Same picture, same answer: the seed is fixed.
        var random = new Random(1);
        PixelCircle best = default;
        float bestScore = 0f;
        for (int i = 0; i < Rounds; i++)
        {
            var circle = Through(edge[random.Next(edge.Count)], edge[random.Next(edge.Count)], edge[random.Next(edge.Count)]);
            if (circle is not { } candidate || !Plausible(candidate, width, height))
                continue;
            float score = Coverage(edge, candidate);
            if (score > bestScore)
                (best, bestScore) = (candidate, score);
        }
        if (bestScore < MinCoverage * 0.7f)
            return null;

        for (int i = 0; i < 4; i++)
        {
            if (Refine(edge, best) is not { } refined || !Plausible(refined, width, height))
                break;
            best = refined;
        }
        return Coverage(edge, best) >= MinCoverage && DarkOutside(lit, width, height, best) >= MinDarkOutside
            ? best : null;
    }

    /// <summary>
    /// The part of the picture below <paramref name="circle"/> that shows something, or null when it is black.
    /// </summary>
    public static (int Left, int Top, int Right, int Bottom)? FindBelow(
        byte[] pixels, int bytesPerPixel, int stride, int left, int width, int height, PixelCircle circle)
    {
        int minX = width, minY = height, maxX = -1, maxY = -1, count = 0;
        float clear = (circle.Radius + 3f) * (circle.Radius + 3f);
        for (int y = Math.Max(0, (int)(circle.Y + circle.Radius * 0.7f)); y < height; y++)
            for (int x = 0; x < width; x++)
            {
                float dx = x - circle.X, dy = y - circle.Y;
                int at = (y * stride + left + x) * bytesPerPixel;
                if (dx * dx + dy * dy < clear
                    || Math.Max(pixels[at], Math.Max(pixels[at + 1], pixels[at + 2])) <= LitLevel)
                    continue;
                count++;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
                minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }
        return count < 40 ? null : (minX, minY, maxX + 1, maxY + 1);
    }

    /// <summary>Outermost lit pixel of every row and column, except where the picture runs into the border.</summary>
    private static List<(float X, float Y)> CollectEdge(bool[] lit, int width, int height)
    {
        var edge = new List<(float, float)>();
        for (int y = 1; y < height - 1; y++)
        {
            int first = -1, last = -1;
            for (int x = 0; x < width; x++)
                if (lit[y * width + x])
                {
                    if (first < 0) first = x;
                    last = x;
                }
            if (first > 0) edge.Add((first, y));
            if (last >= 0 && last < width - 1) edge.Add((last + 1, y));
        }
        for (int x = 1; x < width - 1; x++)
        {
            int first = -1, last = -1;
            for (int y = 0; y < height; y++)
                if (lit[y * width + x])
                {
                    if (first < 0) first = y;
                    last = y;
                }
            if (first > 0) edge.Add((x, first));
            if (last >= 0 && last < height - 1) edge.Add((x, last + 1));
        }
        return edge;
    }

    private static bool Plausible(PixelCircle c, int width, int height) =>
        c.Radius >= width * 0.3f && c.Radius <= width * 0.56f
        && Math.Abs(c.X - width / 2f) < width * 0.2f
        && c.Y > c.Radius * 0.9f && c.Y < height - c.Radius * 0.9f;

    private static PixelCircle? Through((float X, float Y) a, (float X, float Y) b, (float X, float Y) c)
    {
        float d = 2f * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
        if (Math.Abs(d) < 1f)
            return null;
        float a2 = a.X * a.X + a.Y * a.Y, b2 = b.X * b.X + b.Y * b.Y, c2 = c.X * c.X + c.Y * c.Y;
        float x = (a2 * (b.Y - c.Y) + b2 * (c.Y - a.Y) + c2 * (a.Y - b.Y)) / d;
        float y = (a2 * (c.X - b.X) + b2 * (a.X - c.X) + c2 * (b.X - a.X)) / d;
        return new PixelCircle(x, y, MathF.Sqrt((a.X - x) * (a.X - x) + (a.Y - y) * (a.Y - y)));
    }

    /// <summary>Share of the circle's outline that has an edge point on it.</summary>
    private static float Coverage(List<(float X, float Y)> edge, PixelCircle c)
    {
        Span<bool> hit = stackalloc bool[Bins];
        foreach (var (x, y) in edge)
        {
            float dx = x - c.X, dy = y - c.Y;
            if (Math.Abs(MathF.Sqrt(dx * dx + dy * dy) - c.Radius) <= EdgeTolerance)
                hit[(int)((MathF.Atan2(dy, dx) / MathF.Tau + 1f) * Bins) % Bins] = true;
        }
        int count = 0;
        foreach (bool h in hit)
            count += h ? 1 : 0;
        return count / (float)Bins;
    }

    /// <summary>Least squares circle through the edge points near <paramref name="c"/> (Kåsa fit).</summary>
    private static PixelCircle? Refine(List<(float X, float Y)> edge, PixelCircle c)
    {
        double sx = 0, sy = 0, sxx = 0, syy = 0, sxy = 0, sxz = 0, syz = 0, sz = 0;
        int n = 0;
        foreach (var (px, py) in edge)
        {
            double x = px - c.X, y = py - c.Y, z = x * x + y * y;
            if (Math.Abs(Math.Sqrt(z) - c.Radius) > EdgeTolerance * 1.5)
                continue;
            sx += x; sy += y; sxx += x * x; syy += y * y; sxy += x * y; sxz += x * z; syz += y * z; sz += z; n++;
        }
        if (n < Bins / 2)
            return null;
        double a11 = sxx - sx * sx / n, a12 = sxy - sx * sy / n, a22 = syy - sy * sy / n;
        double b1 = (sxz - sx * sz / n) / 2, b2 = (syz - sy * sz / n) / 2, det = a11 * a22 - a12 * a12;
        if (Math.Abs(det) < 1e-6)
            return null;
        double cx = (b1 * a22 - b2 * a12) / det, cy = (a11 * b2 - a12 * b1) / det;
        double r = Math.Sqrt(cx * cx + cy * cy + (sz - 2 * cx * sx - 2 * cy * sy) / n);
        return new PixelCircle((float)(c.X + cx), (float)(c.Y + cy), (float)r);
    }

    /// <summary>Share of the area just outside the circle, as far as it is on the picture, that is black.</summary>
    private static float DarkOutside(bool[] lit, int width, int height, PixelCircle c)
    {
        int dark = 0, seen = 0;
        for (int i = 0; i < 360; i++)
        {
            float angle = i * MathF.Tau / 360f, r = c.Radius + 4f;
            int x = (int)MathF.Round(c.X + r * MathF.Cos(angle)), y = (int)MathF.Round(c.Y + r * MathF.Sin(angle));
            if (x < 0 || y < 0 || x >= width || y >= height)
                continue;
            seen++;
            if (!lit[y * width + x]) dark++;
        }
        return seen < 60 ? 0f : dark / (float)seen;
    }
}
