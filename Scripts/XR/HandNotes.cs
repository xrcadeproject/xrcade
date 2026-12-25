using System.Collections.Generic;
using Godot;

/// <summary>Which buttons and touch cells the game waits for right now. Cabinets fill it in through XRCade.SetNote.</summary>
public static class HandNotes
{
    public enum Kind { None, Tap, Hold }

    private static readonly Dictionary<Area3D, Kind> Notes = new();

    public static void Set(Area3D area, Kind kind)
    {
        if (kind != Kind.None)
        {
            if (Notes.TryAdd(area, kind))
                area.TreeExiting += () => Notes.Remove(area);
            else
                Notes[area] = kind;
        }
        else if (Notes.ContainsKey(area))
        {
            Notes[area] = Kind.None;
        }
    }

    public static Kind Of(Area3D area) => area != null && Notes.TryGetValue(area, out var kind) ? kind : Kind.None;

    /// <summary>The note a hand is on with its ball or its spot, one to hold before one to hit. Null: none.</summary>
    public static Area3D Under(Area3D hand, Area3D spot)
    {
        Area3D found = null;
        foreach (var (area, kind) in Notes)
        {
            if (kind == Kind.None || found != null && kind != Kind.Hold || !area.Monitoring
                || !area.OverlapsArea(hand) && !area.OverlapsArea(spot))
                continue;
            found = area;
            if (kind == Kind.Hold)
                break;
        }
        return found;
    }
}
