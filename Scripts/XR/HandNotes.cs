using System.Collections.Generic;
using Godot;

/// <summary>Which buttons and touch cells the game waits for right now. Cabinets fill it in through XRCade.SetNote.</summary>
public static class HandNotes
{
    public enum Kind { None, Tap, Hold, Swipe, Trace }

    private static readonly Dictionary<Area3D, (Kind Kind, string Type)> Notes = new();

    /// <param name="type">Name of the note's type, for the strength the player chose for it.</param>
    public static void Set(Area3D area, Kind kind, string type)
    {
        if (kind != Kind.None)
        {
            if (Notes.TryAdd(area, (kind, type)))
                area.TreeExiting += () => Notes.Remove(area);
            else
                Notes[area] = (kind, type);
        }
        else if (Notes.ContainsKey(area))
        {
            Notes[area] = (Kind.None, "");
        }
    }

    public static Kind Of(Area3D area) => area != null && Notes.TryGetValue(area, out var note) ? note.Kind : Kind.None;

    public static string TypeOf(Area3D area) => area != null && Notes.TryGetValue(area, out var note) ? note.Type : "";

    /// <summary>The kind of a note that hands stick to. A hand has to move for the others.</summary>
    public static Kind StickyOf(Area3D area) => Of(area) is Kind.Tap or Kind.Hold ? Of(area) : Kind.None;

    /// <summary>The note a hand can stick to with its ball or its spot, one to hold before one to hit. Null: none.</summary>
    public static Area3D Under(Area3D hand, Area3D spot)
    {
        Area3D found = null;
        foreach (var (area, (kind, _)) in Notes)
        {
            if (kind is not (Kind.Tap or Kind.Hold) || found != null && kind != Kind.Hold || !area.Monitoring
                || !area.OverlapsArea(hand) && !area.OverlapsArea(spot))
                continue;
            found = area;
            if (kind == Kind.Hold)
                break;
        }
        return found;
    }
}
