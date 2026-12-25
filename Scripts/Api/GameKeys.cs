using System;
using Godot;
using Xrcade.Cabinets;

namespace Xrcade.Api;

/// <summary>
/// Presses keyboard keys in the cabinet's game. A key is a name ("A", "1", "F1", "Enter", "Num 5") or
/// a Windows virtual key code. All keys go up when the node leaves the tree.
/// </summary>
[GlobalClass]
public partial class GameKeys : Node
{
    /// <summary>Executable name to use in place of the cabinet's game, for test scenes.</summary>
    [Export] public string GameProgramOverride { get; set; } = "";
    /// <summary>How long <see cref="Tap"/> holds a key.</summary>
    [Export(PropertyHint.Range, "0.02,1,0.01,suffix:s")] public float TapSeconds { get; set; } = 0.06f;

    private HeldKeys _keys;
    private HeldKeys Keys => _keys ??= new HeldKeys(this);

    /// <summary>Holds a key down. False when there is no such key or no game is chosen.</summary>
    public bool Press(Variant key) =>
        IsInsideTree() && Keys.Press(Parse(key), GameProgramOverride.Length > 0 ? GameProgramOverride : CabinetContext.ProgramOf(this));

    public void Release(Variant key) => Keys.Release(Parse(key));

    /// <summary>Presses a key for a moment.</summary>
    public async void Tap(Variant key)
    {
        var code = Parse(key);
        if (Keys.IsDown(code) || !Press(key))
            return;
        await ToSignal(GetTree().CreateTimer(Math.Max(0.02f, TapSeconds)), SceneTreeTimer.SignalName.Timeout);
        if (IsInstanceValid(this))
            Keys.Release(code);
    }

    public bool IsPressed(Variant key) => Keys.IsDown(KeyCodes.Parse(key));

    public void ReleaseAll() => Keys.ReleaseAll();

    public override void _ExitTree() => Keys.ReleaseAll();

    private VirtualKeyCode Parse(Variant key)
    {
        var code = KeyCodes.Parse(key);
        if (code == VirtualKeyCode.NULL)
            XRCadeApi.Write(this, $"{Name}: '{key}' is not a key that can be sent", true);
        return code;
    }
}
