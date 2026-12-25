using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Cabinets;

namespace Xrcade.Api;

/// <summary>
/// A place the player's hands can touch: a button, a pad, a lever. Give it a CollisionShape3D. With a
/// <see cref="Key"/> it also presses that key in the cabinet's game.
/// </summary>
[GlobalClass]
public partial class PressArea : Area3D, ISharedButton
{
    public enum Vibration { None, Touch, Light, Medium, Heavy }

    /// <summary>A hand came in. "left" or "right".</summary>
    [Signal] public delegate void pressedEventHandler(string hand);
    /// <summary>A hand went out, or the area was removed or switched off.</summary>
    [Signal] public delegate void releasedEventHandler(string hand);

    /// <summary>Held down while a hand is inside. NULL: none.</summary>
    [Export] public VirtualKeyCode Key { get; set; } = VirtualKeyCode.NULL;
    /// <summary>Name of a key setting of the cabinet. It is used in place of <see cref="Key"/>, so the player can change it.</summary>
    [Export] public string KeySetting { get; set; } = "";
    [Export] public Vibration PressVibration { get; set; } = Vibration.Heavy;
    [Export] public Vibration ReleaseVibration { get; set; } = Vibration.Medium;
    /// <summary>Executable name to use in place of the cabinet's game, for test scenes.</summary>
    [Export] public string GameProgramOverride { get; set; } = "";

    private readonly List<(Area3D Area, string Hand)> _inside = new();
    private HeldKeys _keys;

    public bool IsPressed => _inside.Count > 0;

    private bool _gameIsElsewhere, _heldByOther;
    bool ISharedButton.IsTouched => IsPressed;
    bool ISharedButton.GameIsElsewhere { get => _gameIsElsewhere; set { _gameIsElsewhere = value; UpdateKey(); } }
    bool ISharedButton.HeldByOther { get => _heldByOther; set { _heldByOther = value; UpdateKey(); } }

    public override void _Ready()
    {
        // Seen by nothing else, so press areas next to each other do not press each other.
        Monitorable = false;
        AreaEntered += OnEntered;
        AreaExited += OnExited;
    }

    public override void _ExitTree()
    {
        foreach (var (area, _) in _inside.ToArray())
            OnExited(area);
        _keys?.ReleaseAll();
    }

    private void OnEntered(Area3D area)
    {
        string hand = HandOf(area);
        if (hand.Length == 0 || _inside.Exists(i => i.Area == area))
            return;
        _inside.Add((area, hand));
        if (_inside.Count == 1)
            UpdateKey();
        Vibrate(area, hand, PressVibration, true);
        EmitSignal(SignalName.pressed, hand);
    }

    private void UpdateKey()
    {
        if (!_heldByOther && (!IsPressed || _gameIsElsewhere))
        {
            _keys?.ReleaseAll();
            return;
        }
        if (_keys is { Any: true })
            return;
        var key = KeySetting.Length == 0 ? Key : KeyCodes.Parse(CabinetSettings.Of(this)?.GetValue(KeySetting).AsString() ?? "");
        if (key != VirtualKeyCode.NULL)
            (_keys ??= new HeldKeys(this)).Press(key, GameProgramOverride.Length > 0 ? GameProgramOverride : CabinetContext.ProgramOf(this));
    }

    private void OnExited(Area3D area)
    {
        int index = _inside.FindIndex(i => i.Area == area);
        if (index < 0)
            return;
        string hand = _inside[index].Hand;
        _inside.RemoveAt(index);
        if (_inside.Count == 0)
            UpdateKey();
        Vibrate(area, hand, ReleaseVibration, false);
        EmitSignal(SignalName.released, hand);
    }

    // The strongest one is a real button. The weaker ones are what the creator chose.
    private void Vibrate(Area3D area, string hand, Vibration vibration, bool touched)
    {
        if (PressVibration == Vibration.Heavy && ReleaseVibration == Vibration.Medium)
        {
            if (IsInstanceValid(XRHaptic.instance) && XRHaptic.instance.IsInsideTree())
                XRHaptic.instance.Feel(area, this, XRHaptic.Surface.Button, touched);
        }
        else
        {
            XRCadeApi.Pulse(hand, vibration.ToString());
        }
    }

    private static string HandOf(Node node)
    {
        for (; node != null; node = node.GetParent())
        {
            if (node is XRNode3D tracked)
                return tracked.Tracker == "left_hand" ? "left" : tracked.Tracker == "right_hand" ? "right" : "";
        }
        return "";
    }
}
