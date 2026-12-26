using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Godot.Collections;

namespace Xrcade.GameState;

/// <summary>
/// The notes a cabinet's game waits for right now, as the game's .notes.json describes them. A cabinet
/// passes them on to its buttons and cells with XRCade.SetNote. See docs/game-state.md.
/// </summary>
[GlobalClass]
public partial class GameNotes : Node
{
    /// <summary>Program to read instead of the one chosen for the cabinet, for use outside a cabinet.</summary>
    [Export] public string GameProgramOverride { get; set; } = "";

    /// <summary>
    /// Notes came or went, or a held one moved. Every note is a Dictionary with id, player (1 or 2), kind ("tap",
    /// "hold", "swipe" or "trace"), type, area, place and width.
    /// </summary>
    [Signal] public delegate void changedEventHandler(Array<Dictionary> notes);

    /// <summary>True while the notes of the running game can be read.</summary>
    public bool IsActive => _source != null && IsInstanceValid(_source) && _source.Notes != null;

    private GameStateSource _source;
    private LiveNote[] _live = System.Array.Empty<LiveNote>();
    private Array<Dictionary> _notes = new();
    private bool _shown;

    /// <summary>The notes of the last <c>changed</c>.</summary>
    public Array<Dictionary> GetNotes() => _notes;

    /// <summary>Testing: acts as if the game waited for these notes. An empty list goes back to the game.</summary>
    public void ShowNotes(Array<Dictionary> notes)
    {
        _shown = notes is { Count: > 0 };
        _live = System.Array.Empty<LiveNote>();
        Tell(notes ?? new Array<Dictionary>());
    }

    public override void _EnterTree() => Callable.From(Attach).CallDeferred();

    public override void _ExitTree()
    {
        _source = null;
        _live = System.Array.Empty<LiveNote>();
        Tell(new Array<Dictionary>());
    }

    private void Attach()
    {
        if (IsInsideTree())
            _source = GameStateSource.For(this, GameProgramOverride);
    }

    public override void _PhysicsProcess(double delta)
    {
        if (_shown)
            return;
        var live = IsActive ? _source.Notes.Due : System.Array.Empty<LiveNote>();
        if (ReferenceEquals(live, _live) || live.AsSpan().SequenceEqual(_live))
            return;
        _live = live;
        Tell(new Array<Dictionary>(live.Select(ToDictionary)));
    }

    private void Tell(Array<Dictionary> notes)
    {
        if (notes.Count == 0 && _notes.Count == 0)
            return;
        _notes = notes;
        EmitSignal(SignalName.changed, notes);
    }

    private static Dictionary ToDictionary(LiveNote note) => new()
    {
        ["id"] = note.Id, ["player"] = note.Player, ["kind"] = note.Kind.ToString().ToLowerInvariant(), ["type"] = note.Type,
        ["area"] = note.Area, ["place"] = note.Place, ["width"] = note.Width,
    };
}
