using System;
using Godot;
using Godot.Collections;
using Xrcade.Cabinets;

namespace Xrcade.GameState;

/// <summary>
/// Reports the calls of one function of a cabinet's game. The function is named in the "watches" of the
/// player's game profile, or in <see cref="WatchDefinition"/>. Only watching: the game gets and does
/// exactly what it would without. See docs/game-state.md.
/// </summary>
[GlobalClass]
public partial class FunctionWatch : Node
{
    /// <summary>Name of the watch to listen to. Empty: the name in <see cref="WatchDefinition"/>.</summary>
    [Export] public string WatchName { get; set; } = "";

    /// <summary>
    /// A watch the cabinet brings along: JSON of one entry of the profile's "watches". It is added for
    /// this run only; a watch of the same name in the player's profile wins. Read when the node enters the tree.
    /// </summary>
    [Export(PropertyHint.MultilineText)] public string WatchDefinition { get; set; } = "";

    /// <summary>Program to watch instead of the one chosen for the cabinet, for use outside a cabinet.</summary>
    [Export] public string GameProgramOverride { get; set; } = "";

    /// <summary>One call: the watch's argument names with int, PackedByteArray, String, or null for a bad pointer.</summary>
    [Signal] public delegate void calledEventHandler(Dictionary arguments);

    /// <summary>True while the function is hooked in the running game.</summary>
    public bool IsActive => Attached && _source.IsWatchActive(_name);

    /// <summary>Calls that never arrived, with "keep": "all".</summary>
    public long LostEvents => Attached ? _source.GetWatchLost(_name) : 0;

    private GameStateSource _source;
    private string _name = "";
    private Dictionary _last = new();

    private bool Attached => _source != null && IsInstanceValid(_source);

    /// <summary>Arguments of the newest call; empty before the first one.</summary>
    public Dictionary GetLast() => _last;

    public override void _EnterTree() => Callable.From(Attach).CallDeferred(); // the cabinet may still be adding its children

    public override void _ExitTree()
    {
        if (Attached)
        {
            _source.watch_called -= OnCall;
            _source.RemoveWatch(this);
        }
        _source = null;
    }

    private void Attach()
    {
        if (!IsInsideTree() || Attached)
            return;
        WatchSpec spec = null;
        if (!string.IsNullOrWhiteSpace(WatchDefinition))
        {
            try { spec = WatchSpec.Parse(WatchDefinition); }
            catch (FormatException e) { GameStateSource.Log($"{GetPath()}: WatchDefinition cannot be used: {e.Message}", true); }
        }
        _name = WatchName.Length > 0 ? WatchName : spec?.Name ?? "";
        if (_name.Length == 0)
        {
            if (string.IsNullOrWhiteSpace(WatchDefinition)) // a broken one is reported already
                GameStateSource.Log($"{GetPath()} has no WatchName", true);
            return;
        }
        if (spec != null && spec.Name != _name)
            GameStateSource.Log($"{GetPath()} listens to \"{_name}\", but its WatchDefinition is called \"{spec.Name}\"", true);
        _source = GameStateSource.For(this, GameProgramOverride);
        if (_source == null)
            return;
        _source.watch_called += OnCall;
        if (spec != null)
            _source.AddWatch(this, spec);
    }

    private void OnCall(string name, Dictionary arguments)
    {
        if (name != _name)
            return;
        _last = arguments;
        EmitSignal(SignalName.called, arguments);
    }
}
