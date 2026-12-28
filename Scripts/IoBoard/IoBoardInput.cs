using System;
using System.Collections.Generic;
using Xrcade.Settings;

namespace Xrcade.IoBoard;

/// <summary>
/// The settings of one cabinet for how its operator buttons (test, service, coin, volume) reach the game: as keys
/// for the game's own keyboard input, or as buttons of its I/O board.
/// </summary>
public sealed class IoBoardInput
{
    private readonly string _cabinetId;
    private readonly string[] _boardButtons;
    private readonly ChoiceSetting _way;
    private readonly TextSetting _program;
    private readonly BoolSetting _virtualBoard;
    private readonly Dictionary<string, HeldBoardButton> _buttons = new();

    /// <param name="cabinetId">Settings section of the cabinet, e.g. "ring".</param>
    /// <param name="boardButtons">The buttons the cabinet offers, names of <see cref="IoBoardButtons"/>.</param>
    public IoBoardInput(string cabinetId, params string[] boardButtons)
    {
        _cabinetId = cabinetId;
        _boardButtons = boardButtons;
        _way = new ChoiceSetting
        {
            Path = cabinetId + ".button_input", Label = "Send operator buttons by",
            Options = new[] { "Keyboard", "I/O board" }, Default = 0,
            Hint = "Operator buttons are Test, Service, Coin and volume. I/O board works without matching keys and while another window is in front.",
        };
        _program = new TextSetting
        {
            Path = IoBoardService.IoProgramPath(cabinetId), Label = "I/O board program", Placeholder = "Automatic",
            Enabled = () => UsesBoard,
        };
        _virtualBoard = new BoolSetting
        {
            Path = IoBoardService.VirtualBoardPath(cabinetId), Label = "Emulate the I/O board", Default = false,
            Enabled = () => UsesBoard,
            Hint = "Only for games that find no I/O board at all. Takes effect the next time the game starts.",
        };
    }

    public bool UsesBoard => _way.Value == 1;

    public SettingDef Row => _way;

    /// <summary>Rows that are rarely needed.</summary>
    public IEnumerable<SettingDef> BoardRows() => new SettingDef[] { new FoldSetting("I/O board"), _way, _program, _virtualBoard };

    /// <summary>A menu button that sends its key or, when the player chose so, the board's button.</summary>
    public HoldKeySetting Button(KeySetting key, string boardButton)
    {
        key.Enabled = () => !UsesBoard;
        return new HoldKeySetting(key)
        {
            Press = () => Hold(boardButton, true),
            Release = () => Hold(boardButton, false),
        };
    }

    /// <summary>False when the key is to be sent instead.</summary>
    private bool Hold(string button, bool down)
    {
        if (!_buttons.TryGetValue(button, out var held))
            return false;
        if (down) held.Press();
        else held.Release();
        return true;
    }

    /// <summary>Connects to the board while it is chosen. Call when the cabinet appears and after its settings changed.</summary>
    public void Apply()
    {
        if (!UsesBoard)
        {
            Release();
            return;
        }
        foreach (string button in _boardButtons)
        {
            if (!_buttons.ContainsKey(button))
                _buttons[button] = new HeldBoardButton(_cabinetId, 1, button, false);
        }
    }

    /// <summary>Call when the cabinet leaves the room.</summary>
    public void Release()
    {
        foreach (var button in _buttons.Values)
            button.Dispose();
        _buttons.Clear();
    }
}
