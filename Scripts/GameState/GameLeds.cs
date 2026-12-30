using System;
using Godot;

namespace Xrcade.GameState;

/// <summary>
/// The LED colours a cabinet's game sends, as named by the "leds" of the game's profile or in
/// <see cref="LedDefinition"/>, for cabinets that want them without C#. See docs/game-state.md.
/// </summary>
[GlobalClass]
public partial class GameLeds : Node
{
    /// <summary>Program to read instead of the one chosen for the cabinet, for use outside a cabinet.</summary>
    [Export] public string GameProgramOverride { get; set; } = "";

    /// <summary>
    /// An LED description the cabinet brings along: JSON of the profile's "leds" object. It is added
    /// for this run only; the LED description of the player's profile wins. Read when the node enters
    /// the tree.
    /// </summary>
    [Export(PropertyHint.MultilineText)] public string LedDefinition { get; set; } = "";

    /// <summary>The game sent new colours, one per LED in the game's order.</summary>
    [Signal] public delegate void frameEventHandler(Color[] colors);

    /// <summary>The LED function was hooked in a running game, or that game ended.</summary>
    [Signal] public delegate void active_changedEventHandler(bool active);

    /// <summary>Number of LEDs: of the active layout while the game's colours can be read, else of the last frame.</summary>
    public int Count => _feed?.Layout.Count ?? _colors.Length;

    /// <summary>True while the LED function is hooked in the running game.</summary>
    public bool IsActive => _feed != null;

    private readonly LedReader _reader = new();
    private GameStateSource _source;
    private LedFeed _feed;
    private byte[] _rgba = Array.Empty<byte>();
    private Color[] _colors = Array.Empty<Color>();

    /// <summary>The last frame; empty before the first one.</summary>
    public Color[] GetColors() => _colors;

    /// <summary>Testing: shows these colours as if the game had sent them.</summary>
    public void ShowColors(Color[] colors)
    {
        _colors = colors ?? Array.Empty<Color>();
        EmitSignal(SignalName.frame, _colors);
    }

    public override void _EnterTree() => Callable.From(Attach).CallDeferred();

    public override void _ExitTree()
    {
        _reader.Dispose();
        if (_source != null && IsInstanceValid(_source))
            _source.RemoveLeds(this);
        _source = null;
        _feed = null;
    }

    private void Attach()
    {
        if (!IsInsideTree() || _source != null && IsInstanceValid(_source))
            return;
        LedLayout layout = null;
        if (!string.IsNullOrWhiteSpace(LedDefinition))
        {
            try { layout = GameProfile.ParseLeds(LedDefinition); }
            catch (FormatException e) { GameStateSource.Log($"{GetPath()}: LedDefinition cannot be used: {e.Message}", true); }
        }
        _source = GameStateSource.For(this, GameProgramOverride);
        if (_source != null && layout != null)
            _source.AddLeds(this, layout);
    }

    public override void _Process(double delta)
    {
        var feed = _source != null && IsInstanceValid(_source) ? _source.GameLeds : null;
        if (feed != _feed)
        {
            _feed = feed;
            _reader.Dispose();
            // The colours of another game or layout mean nothing.
            if (feed != null && _rgba.Length != feed.Layout.Count * 4)
            {
                _rgba = new byte[feed.Layout.Count * 4];
                _colors = Array.Empty<Color>();
            }
            EmitSignal(SignalName.active_changed, feed != null);
        }
        if (feed == null || !_reader.TryOpen(feed.Pid) || !_reader.TryRead(feed.Layout, _rgba))
            return;
        if (_colors.Length != feed.Layout.Count)
            _colors = new Color[feed.Layout.Count];
        for (int i = 0; i < _colors.Length; i++)
            _colors[i] = Color.Color8(_rgba[i * 4], _rgba[i * 4 + 1], _rgba[i * 4 + 2]);
        EmitSignal(SignalName.frame, _colors);
    }
}
