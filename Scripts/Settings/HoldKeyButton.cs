using Godot;
using Xrcade.Cabinets;

namespace Xrcade.Settings;

/// <summary>
/// Keeps a key down while the button is pressed. The key goes up again, exactly the one that went
/// down, when the press ends in any way: let go, slid off, hidden, disabled, removed or quit.
/// </summary>
public partial class HoldKeyButton : Button
{
    private readonly HoldKeySetting _setting;
    private bool _heldElsewhere;
    private VirtualKeyCode _held = VirtualKeyCode.NULL;
    private string _game = "";

    public HoldKeyButton(HoldKeySetting setting)
    {
        _setting = setting;
        ButtonDown += KeyDown;
        ButtonUp += KeyUp;
        // Godot reports no "up" while the pointer is only outside a pressed button.
        GuiInput += ev =>
        {
            if (ev is InputEventMouseMotion motion && (_heldElsewhere || _held != VirtualKeyCode.NULL) && !new Rect2(Vector2.Zero, Size).HasPoint(motion.Position))
                Cancel();
        };
        MouseExited += Cancel;
    }

    /// <summary>Ends a press without waiting for the pointer. It takes a new press to go down again.</summary>
    public void Cancel()
    {
        KeyUp();
        if (Disabled)
            return;
        // Disabling is what makes Godot forget a press, and with it the pressed look.
        Disabled = true;
        Disabled = false;
    }

    public void SetAvailable(bool on)
    {
        if (!on)
            KeyUp();
        Disabled = !on;
    }

    public override void _Notification(int what)
    {
        // Godot drops a press on these without a ButtonUp.
        if (what == NotificationExitTree || what == NotificationWMCloseRequest
            || (what == NotificationVisibilityChanged && !IsVisibleInTree()))
            KeyUp();
    }

    private void KeyDown()
    {
        KeyUp();
        if (_heldElsewhere = _setting.Press?.Invoke() ?? false)
            return;
        var key = _setting.Key.Value;
        if (key == VirtualKeyCode.NULL)
            return;
        _held = key;
        EmulateKeyboard.PressKey(key, _game = GameProgram.Of(_setting.Key.Section));
    }

    private void KeyUp()
    {
        if (_heldElsewhere)
        {
            _heldElsewhere = false;
            _setting.Release();
        }
        if (_held == VirtualKeyCode.NULL)
            return;
        var key = _held;
        _held = VirtualKeyCode.NULL;
        EmulateKeyboard.ReleaseKey(key, _game);
    }
}
