using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Xrcade.Settings;

/// <summary>Readable names for Windows virtual keys, the groups the key picker offers, and the
/// conversion from a key pressed on the PC keyboard.</summary>
public static class KeyNames
{
    private static readonly Dictionary<VirtualKeyCode, string> Names = new()
    {
        [VirtualKeyCode.NULL] = "None", [VirtualKeyCode.RETURN] = "Enter", [VirtualKeyCode.ESCAPE] = "Esc",
        [VirtualKeyCode.SPACE] = "Space", [VirtualKeyCode.TAB] = "Tab", [VirtualKeyCode.BACK] = "Backspace",
        [VirtualKeyCode.LEFT] = "Left", [VirtualKeyCode.RIGHT] = "Right", [VirtualKeyCode.UP] = "Up", [VirtualKeyCode.DOWN] = "Down",
        [VirtualKeyCode.INSERT] = "Insert", [VirtualKeyCode.DELETE] = "Delete", [VirtualKeyCode.HOME] = "Home",
        [VirtualKeyCode.END] = "End", [VirtualKeyCode.PRIOR] = "Page up", [VirtualKeyCode.NEXT] = "Page down",
        [VirtualKeyCode.SHIFT] = "Shift", [VirtualKeyCode.CONTROL] = "Ctrl", [VirtualKeyCode.MENU] = "Alt",
        [VirtualKeyCode.LSHIFT] = "Left Shift", [VirtualKeyCode.RSHIFT] = "Right Shift",
        [VirtualKeyCode.LCONTROL] = "Left Ctrl", [VirtualKeyCode.RCONTROL] = "Right Ctrl",
        [VirtualKeyCode.LMENU] = "Left Alt", [VirtualKeyCode.RMENU] = "Right Alt", [VirtualKeyCode.CAPITAL] = "Caps Lock",
        [VirtualKeyCode.MULTIPLY] = "Num *", [VirtualKeyCode.ADD] = "Num +",
        [VirtualKeyCode.SUBTRACT] = "Num -", [VirtualKeyCode.DECIMAL] = "Num .", [VirtualKeyCode.DIVIDE] = "Num /",
        [VirtualKeyCode.OEM_PLUS] = "+", [VirtualKeyCode.OEM_MINUS] = "-", [VirtualKeyCode.OEM_COMMA] = ",", [VirtualKeyCode.OEM_PERIOD] = ".",
    };

    /// <summary>Groups of keys shown by the key picker.</summary>
    public static readonly (string Name, VirtualKeyCode[] Keys)[] Groups =
    {
        ("Letters", Range(VirtualKeyCode.VK_A, 26)),
        ("Numbers", Range(VirtualKeyCode.VK_1, 9).Append(VirtualKeyCode.VK_0).ToArray()),
        ("Numpad", Range(VirtualKeyCode.NUMPAD1, 9).Concat(new[]
        {
            VirtualKeyCode.NUMPAD0, VirtualKeyCode.ADD, VirtualKeyCode.SUBTRACT,
            VirtualKeyCode.MULTIPLY, VirtualKeyCode.DIVIDE, VirtualKeyCode.DECIMAL,
        }).ToArray()),
        ("F keys", Range(VirtualKeyCode.F1, 12)),
        ("Other", new[]
        {
            VirtualKeyCode.RETURN, VirtualKeyCode.SPACE, VirtualKeyCode.ESCAPE, VirtualKeyCode.TAB, VirtualKeyCode.BACK,
            VirtualKeyCode.LEFT, VirtualKeyCode.RIGHT, VirtualKeyCode.UP, VirtualKeyCode.DOWN,
            VirtualKeyCode.INSERT, VirtualKeyCode.DELETE, VirtualKeyCode.HOME, VirtualKeyCode.END,
            VirtualKeyCode.PRIOR, VirtualKeyCode.NEXT, VirtualKeyCode.SHIFT, VirtualKeyCode.CONTROL, VirtualKeyCode.MENU,
        }),
    };

    public static string Name(VirtualKeyCode key)
    {
        if (Names.TryGetValue(key, out string name))
            return name;
        if (key is >= VirtualKeyCode.NUMPAD0 and <= VirtualKeyCode.NUMPAD9)
            return "Num " + (key - VirtualKeyCode.NUMPAD0);
        string s = key.ToString();
        return s.StartsWith("VK_", System.StringComparison.Ordinal) ? s[3..] : s;
    }

    /// <summary>The virtual key of a Godot key event, or null when there is no match.</summary>
    public static VirtualKeyCode? FromGodot(Key key)
    {
        // Letters and digits have the same codes in both.
        if (key is >= Key.A and <= Key.Z or >= Key.Key0 and <= Key.Key9)
            return (VirtualKeyCode)(int)key;
        if (key is >= Key.F1 and <= Key.F24)
            return VirtualKeyCode.F1 + (int)(key - Key.F1);
        if (key is >= Key.Kp0 and <= Key.Kp9)
            return VirtualKeyCode.NUMPAD0 + (int)(key - Key.Kp0);
        return key switch
        {
            Key.Enter or Key.KpEnter => VirtualKeyCode.RETURN,
            Key.Space => VirtualKeyCode.SPACE,
            Key.Escape => VirtualKeyCode.ESCAPE,
            Key.Tab or Key.Backtab => VirtualKeyCode.TAB,
            Key.Backspace => VirtualKeyCode.BACK,
            Key.Left => VirtualKeyCode.LEFT,
            Key.Right => VirtualKeyCode.RIGHT,
            Key.Up => VirtualKeyCode.UP,
            Key.Down => VirtualKeyCode.DOWN,
            Key.Insert => VirtualKeyCode.INSERT,
            Key.Delete => VirtualKeyCode.DELETE,
            Key.Home => VirtualKeyCode.HOME,
            Key.End => VirtualKeyCode.END,
            Key.Pageup => VirtualKeyCode.PRIOR,
            Key.Pagedown => VirtualKeyCode.NEXT,
            Key.Shift => VirtualKeyCode.SHIFT,
            Key.Ctrl => VirtualKeyCode.CONTROL,
            Key.Alt => VirtualKeyCode.MENU,
            Key.Capslock => VirtualKeyCode.CAPITAL,
            Key.KpAdd => VirtualKeyCode.ADD,
            Key.KpSubtract => VirtualKeyCode.SUBTRACT,
            Key.KpMultiply => VirtualKeyCode.MULTIPLY,
            Key.KpDivide => VirtualKeyCode.DIVIDE,
            Key.KpPeriod => VirtualKeyCode.DECIMAL,
            Key.Plus or Key.Equal => VirtualKeyCode.OEM_PLUS,
            Key.Minus => VirtualKeyCode.OEM_MINUS,
            Key.Comma => VirtualKeyCode.OEM_COMMA,
            Key.Period => VirtualKeyCode.OEM_PERIOD,
            _ => null,
        };
    }

    private static VirtualKeyCode[] Range(VirtualKeyCode first, int count) =>
        Enumerable.Range((int)first, count).Select(i => (VirtualKeyCode)i).ToArray();
}
