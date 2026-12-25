using System;
using System.Collections.Generic;
using Godot;

namespace Xrcade.UI;

/// <summary>
/// Keys that type into a <see cref="LineEdit"/>, for hands and lasers. The field keeps the focus, so
/// the PC keyboard types into it as well. Keys act when they are touched, not when they are let go.
/// </summary>
public partial class OnScreenKeyboard : VBoxContainer
{
    private const int Gap = 8;
    private const double RepeatDelay = 0.45, RepeatInterval = 0.07;
    private const float WideKey = 1.5f;

    private static readonly string[] Letters = { "1234567890", "qwertyuiop", "asdfghjkl", "zxcvbnm" };
    private static readonly string[] Symbols = { "1234567890", "-_.,:;!?'\"", "()[]{}/\\&", "#%+=@~$" };
    private static readonly string[] Digits = { "123", "456", "789" };

    /// <summary>What "Paste" reads. Tests put something else here, so that they leave the clipboard of the PC alone.</summary>
    public static Func<string> Clipboard = DisplayServer.ClipboardGet;

    private enum Shift { Off, Once, Locked }

    private readonly LineEdit _field;
    private readonly bool _digitsOnly;
    private readonly int _keyHeight;
    private readonly Func<string, bool> _pasted;
    private readonly List<(Button Key, char Letter)> _letterKeys = new();
    private Button _shiftKey;
    private Shift _shift;
    private bool _symbols;
    private Action _repeating;
    private double _untilRepeat;

    /// <param name="pasted">Optional: takes a pasted text as a whole, true when it did.</param>
    public OnScreenKeyboard(LineEdit field, bool digitsOnly, int keyHeight, Func<string, bool> pasted = null)
    {
        _pasted = pasted;
        _field = field;
        _digitsOnly = digitsOnly;
        _keyHeight = keyHeight;
        AddThemeConstantOverride("separation", Gap);
        MouseFilter = MouseFilterEnum.Pass;
    }

    public override void _Ready() => Build();

    public override void _Process(double delta)
    {
        if (_repeating == null)
            return;
        _untilRepeat -= delta;
        if (_untilRepeat > 0)
            return;
        _untilRepeat = RepeatInterval;
        _repeating();
    }

    private void Build()
    {
        _repeating = null;
        _letterKeys.Clear();
        _shiftKey = null;
        foreach (Node child in GetChildren())
        {
            RemoveChild(child);
            child.QueueFree();
        }
        if (_digitsOnly)
            BuildDigits();
        else
            BuildLetters();
        UpdateShift();
    }

    private void BuildDigits()
    {
        foreach (string line in Digits)
            AddCharacters(Row(), line);
        var last = Row();
        AddEditKey(last, Icons.Backspace, "Backspace", 1, Backspace);
        AddCharacters(last, "0");
        AddKey(last, "Clear", 1, Clear, VrTheme.GhostButton);
        AddKey(Row(), "Paste", 1, Paste);
    }

    private void BuildLetters()
    {
        string[] lines = _symbols ? Symbols : Letters;
        AddCharacters(Row(), lines[0]);
        AddCharacters(Row(), lines[1]);
        var middle = Row();
        AddSpace(middle, 0.5f);
        AddCharacters(middle, lines[2]);
        AddSpace(middle, 0.5f);

        var lower = Row();
        if (_symbols)
            AddSpace(lower, WideKey);
        else
            _shiftKey = AddIconKey(lower, Icons.Shift, "Shift", WideKey, NextShift);
        AddCharacters(lower, lines[3]);
        AddEditKey(lower, Icons.Backspace, "Backspace", WideKey, Backspace);

        var bottom = Row();
        AddKey(bottom, _symbols ? "abc" : "#+=", WideKey, () => { _symbols = !_symbols; Callable.From(Build).CallDeferred(); });
        AddEditKey(bottom, Icons.ChevronLeft, "Left", 1, () => _field.CaretColumn--);
        AddKey(bottom, "Space", 3.5f, () => Type(" "));
        AddEditKey(bottom, Icons.ChevronRight, "Right", 1, () => _field.CaretColumn++);
        AddKey(bottom, "Paste", WideKey, Paste);
        AddKey(bottom, "Clear", WideKey, Clear, VrTheme.GhostButton);
    }

    private HBoxContainer Row()
    {
        var row = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", Gap);
        AddChild(row);
        return row;
    }

    private static void AddSpace(Container row, float width) => row.AddChild(new Control
    {
        SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = width, MouseFilter = MouseFilterEnum.Pass,
    });

    private void AddCharacters(Container row, string characters)
    {
        foreach (char character in characters)
        {
            var key = AddKey(row, character.ToString(), 1, () => TypeKey(character));
            if (char.IsLetter(character))
                _letterKeys.Add((key, character));
        }
    }

    private Button AddKey(Container row, string text, float width, Action act, string variation = "")
    {
        var key = new Button
        {
            Text = text,
            FocusMode = FocusModeEnum.None,
            ActionMode = BaseButton.ActionModeEnum.Press,
            CustomMinimumSize = new Vector2(0, _keyHeight),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = width,
            ThemeTypeVariation = variation,
        }.Smooth();
        // Every key of a row starts from the same width, whatever is written on it.
        key.ClipText = true;
        key.Pressed += act;
        row.AddChild(key);
        return key;
    }

    private Button AddIconKey(Container row, string icon, string name, float width, Action act)
    {
        var key = AddKey(row, icon, width, act);
        key.AddThemeFontOverride("font", VrTheme.IconFont);
        key.AddThemeFontSizeOverride("font_size", 30);
        key.AccessibilityName = key.TooltipText = name;
        return key;
    }

    /// <summary>A key that repeats while it is held.</summary>
    private void AddEditKey(Container row, string icon, string name, float width, Action act)
    {
        var key = AddIconKey(row, icon, name, width, act);
        key.ButtonDown += () => { _repeating = act; _untilRepeat = RepeatDelay; };
        key.ButtonUp += () => _repeating = null;
        key.MouseExited += () => _repeating = null;
    }

    private void TypeKey(char character)
    {
        Type((_shift == Shift.Off ? character : char.ToUpperInvariant(character)).ToString());
        if (_shift != Shift.Once || !char.IsLetter(character))
            return;
        _shift = Shift.Off;
        UpdateShift();
    }

    private void Type(string text)
    {
        if (_field.HasSelection())
            _field.DeleteText(_field.GetSelectionFromColumn(), _field.GetSelectionToColumn());
        _field.InsertTextAtCaret(text);
        _field.EmitSignal(LineEdit.SignalName.TextChanged, _field.Text);
    }

    private void Backspace()
    {
        if (_field.HasSelection())
        {
            Type("");
            return;
        }
        int at = _field.CaretColumn;
        // A space between groups of digits comes back by itself: take the digit before it.
        if (_digitsOnly && at > 0 && _field.Text[at - 1] == ' ')
            _field.CaretColumn = --at;
        if (at == 0)
            return;
        _field.DeleteText(at - 1, at);
        _field.EmitSignal(LineEdit.SignalName.TextChanged, _field.Text);
    }

    private void Paste()
    {
        string text = Clipboard() ?? "";
        if (text.Trim().Length == 0 || _pasted?.Invoke(text) == true)
            return;
        Type(text.Trim().ReplaceLineEndings(" "));
    }

    private void Clear()
    {
        _field.Text = "";
        _field.EmitSignal(LineEdit.SignalName.TextChanged, "");
    }

    private void NextShift()
    {
        _shift = _shift == Shift.Locked ? Shift.Off : _shift + 1;
        UpdateShift();
    }

    private void UpdateShift()
    {
        foreach (var (key, letter) in _letterKeys)
            key.Text = (_shift == Shift.Off ? letter : char.ToUpperInvariant(letter)).ToString();
        if (_shiftKey == null)
            return;
        _shiftKey.Text = _shift == Shift.Locked ? Icons.ShiftLocked : Icons.Shift;
        _shiftKey.AccessibilityName = _shiftKey.TooltipText = _shift == Shift.Locked ? "Caps lock" : "Shift";
        var colour = _shift == Shift.Off ? VrTheme.Text : VrTheme.Accent;
        foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color" })
            _shiftKey.AddThemeColorOverride(state, colour);
    }
}
