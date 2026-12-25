using System;
using System.Collections.Generic;
using System.Linq;

namespace Xrcade.Cabinets;

/// <summary>Decides which cabinet stands in which spot of a room. No Godot types, see tests/SpotPlan.Tests.</summary>
public static class SpotPlan
{
    /// <param name="MaxWidth">Widest cabinet that fits, in metres. 0: any.</param>
    public readonly record struct Spot(string Id, float MaxWidth)
    {
        public bool Fits(float width) => MaxWidth <= 0 || width <= MaxWidth + 0.001f;
    }

    public readonly record struct Cabinet(string Id, float Width);

    /// <summary>
    /// Cabinet id by spot id. Each cabinet goes to the spot the player gave it in this room
    /// (<paramref name="saved"/>), the others to the first free spot they fit in. A cabinet without a
    /// spot is left out.
    /// </summary>
    public static Dictionary<string, string> Fill(IReadOnlyList<Spot> spots, IReadOnlyList<Cabinet> cabinets,
        IReadOnlyDictionary<string, string> saved)
    {
        var plan = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var spot in spots)
        {
            string wanted = saved.FirstOrDefault(s => Same(s.Key, spot.Id)).Value;
            foreach (var cabinet in cabinets.Where(c => Same(c.Id, wanted) && spot.Fits(c.Width) && placed.Add(c.Id)))
                plan[spot.Id] = cabinet.Id;
        }
        foreach (var cabinet in cabinets.Where(c => !placed.Contains(c.Id)))
        {
            int free = -1;
            for (int i = 0; i < spots.Count && free < 0; i++)
            {
                if (!plan.ContainsKey(spots[i].Id) && spots[i].Fits(cabinet.Width))
                    free = i;
            }
            if (free >= 0)
                plan[spots[free].Id] = cabinet.Id;
        }
        return plan;
    }

    /// <summary>
    /// The plan after the player put a cabinet into a spot. A cabinet that came from another spot
    /// changes places with the one that was here, when that one fits there.
    /// </summary>
    public static Dictionary<string, string> Put(IReadOnlyDictionary<string, string> plan, Spot spot, Cabinet cabinet,
        IReadOnlyList<Spot> spots, IReadOnlyList<Cabinet> cabinets)
    {
        var next = new Dictionary<string, string>(plan, StringComparer.OrdinalIgnoreCase);
        string from = plan.FirstOrDefault(p => Same(p.Value, cabinet.Id)).Key;
        next.TryGetValue(spot.Id, out string displaced);
        if (from != null)
            next.Remove(from);
        next[spot.Id] = cabinet.Id;
        if (from != null && displaced != null && !Same(displaced, cabinet.Id)
            && spots.First(s => Same(s.Id, from)).Fits(cabinets.First(c => Same(c.Id, displaced)).Width))
            next[from] = displaced;
        return next;
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
