using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace Xrcade.Settings;

/// <summary>
/// One entry of a settings page: where it is stored, how it is labelled and its default.
/// The same object is used to read the value at start-up and to build the panel row,
/// so defaults live in one place.
/// </summary>
public abstract class SettingDef
{
    /// <summary>Dotted config path, e.g. "player.hand_size". Empty for headers and actions.</summary>
    public string Path = "";
    public string Label = "";
    /// <summary>Optional help, opened with the "?" of the row. Only for what the label cannot say.</summary>
    public string Hint = "";
    /// <summary>Optional: whether the value has an effect right now. The row is greyed out when not.</summary>
    public Func<bool> Enabled;
}

/// <summary>A sub-heading inside a page.</summary>
public sealed class HeaderSetting : SettingDef
{
    public HeaderSetting(string label) { Label = label; }
}

/// <summary>
/// A heading that opens and closes the rows below it, up to the next heading or tab. Closed at first, for rows that few
/// players need or that are set once.
/// </summary>
public sealed class FoldSetting : SettingDef
{
    public FoldSetting(string label) { Label = label; }
}

public sealed class FloatSetting : SettingDef
{
    public float Min, Max, Step = 0.01f, Default;
    /// <summary>Unit appended to the value, e.g. "cm".</summary>
    public string Unit = "";
    /// <summary>A factor that players see in percent: 1 is "100%".</summary>
    public bool Percent;
    /// <summary>.NET number format for the value, e.g. "0.0".</summary>
    public string Format = "0.00";
    /// <summary>Optional: shown instead of the number at <see cref="Min"/>, e.g. "Never".</summary>
    public string MinText = "";
    /// <summary>Optional: a second line under the label that says what the value means, e.g. a size in pixels.</summary>
    public Func<float, string> Detail;

    public float Value
    {
        get => Math.Clamp(Config.GetFloat(Path, Default), Min, Max);
        set => Config.Set(Path, Math.Clamp(value, Min, Max));
    }

    public string Display(float v) => MinText.Length > 0 && v <= Min ? MinText
        : Percent ? $"{Math.Round(v * 100)}%"
        : v.ToString(Format, System.Globalization.CultureInfo.InvariantCulture) + (Unit.Length == 0 || Unit is "°" or "%" ? Unit : " " + Unit);
}

public sealed class BoolSetting : SettingDef
{
    public bool Default;
    /// <summary>Optional: names of the two states, shown as two options instead of a switch.</summary>
    public string OffText = "", OnText = "";

    public bool Value
    {
        get => Config.GetBool(Path, Default);
        set => Config.Set(Path, value);
    }
}

/// <summary>Pick one of a few named options. Stored as the option index, or by name when <see cref="Values"/> is set.</summary>
public sealed class ChoiceSetting : SettingDef
{
    public string[] Options = Array.Empty<string>();
    /// <summary>Optional: the text stored for each option, for lists whose order may change (e.g. world ids).</summary>
    public string[] Values;
    /// <summary>Optional: a colour per option, shown as a row of swatches.</summary>
    public Color[] Swatches;
    /// <summary>Optional: a picture (resource path) per option, shown as cards.</summary>
    public string[] Images;
    /// <summary>Default option index.</summary>
    public int Default;

    public int Value
    {
        get
        {
            if (Values == null)
                return Clamp(Config.GetInt(Path, Default));
            string stored = Config.GetString(Path, "");
            int index = Array.FindIndex(Values, v => string.Equals(v, stored, StringComparison.OrdinalIgnoreCase));
            return index >= 0 ? index : Default;
        }
        set
        {
            if (Values == null)
                Config.Set(Path, Clamp(value));
            else
                Config.Set(Path, Values[Clamp(value)]);
        }
    }

    private int Clamp(int index) => Math.Clamp(index, 0, Math.Max(0, Options.Length - 1));
}

/// <summary>A Windows virtual key. Stored by name ("VK_W", "F1") so the file stays readable.</summary>
public sealed class KeySetting : SettingDef
{
    public VirtualKeyCode Default;

    /// <summary>Settings section of the cabinet the key belongs to, e.g. "ring".</summary>
    public string Section => Path[..Path.IndexOf('.')];

    /// <summary>Every key, one name per value, in key-code order.</summary>
    public static readonly VirtualKeyCode[] Keys =
        Enum.GetValues<VirtualKeyCode>().Distinct().OrderBy(k => (int)k).ToArray();

    public VirtualKeyCode Value
    {
        // Not a number: a wrong type in the file would parse as a key code.
        get => Config.GetString(Path, Default.ToString()) is var name && !int.TryParse(name, out _)
            && Enum.TryParse(name, true, out VirtualKeyCode k) ? k : Default;
        set => Config.Set(Path, value.ToString());
    }
}

/// <summary>
/// A button in the menu that keeps a key down for as long as it is pressed. Which key is the value
/// of <see cref="Key"/>, the row that remaps it. Neighbouring ones are laid out as a grid.
/// </summary>
public sealed class HoldKeySetting : SettingDef
{
    public readonly KeySetting Key;
    /// <summary>Optional: other ways to send the press and its end. They return false to send the key after all.</summary>
    public Func<bool> Press, Release;

    public HoldKeySetting(KeySetting key)
    {
        Key = key;
        Label = key.Label;
        // Play lock: nothing should reach the game's service menu by accident.
        Enabled = () => !PlayerSettings.Locked.Value;
    }
}

/// <summary>One of a list that is read when it opens, e.g. the devices of the PC. Stored as text, "" for <see cref="EmptyText"/>.</summary>
public sealed class ListSetting : SettingDef
{
    public Func<IReadOnlyList<string>> Options;
    public string EmptyText = "";

    public string Value
    {
        get => Config.GetString(Path, "");
        set => Config.Set(Path, value ?? "");
    }
}

/// <summary>Free text, e.g. an executable name. Typed on the keyboard in the menu or on that of the PC.</summary>
public sealed class TextSetting : SettingDef
{
    public string Default = "";
    /// <summary>Shown while the field is empty.</summary>
    public string Placeholder = "";
    /// <summary>Optional: values to pick from a list, read when it opens, each with a detail such as a window title.</summary>
    public Func<IReadOnlyList<(string Value, string Detail)>> Suggestions;
    /// <summary>Optional: how a value is written in that list, e.g. a path as its file name.</summary>
    public Func<string, string> SuggestionName;
    /// <summary>Title of that list, and what it says when it is empty.</summary>
    public string SuggestionsTitle = "", NoSuggestions = "";
    /// <summary>Optional: another way to find a value. Its button is in that list, and it opens at once when the list is empty.</summary>
    public Action<SettingsPanel> Browse;
    /// <summary>Optional: message shown after a value was picked.</summary>
    public string PickedText = "";
    /// <summary>Only digits can be typed, on a number pad.</summary>
    public bool DigitsOnly;
    /// <summary>Longest text, 0 for any. Of a number: its digits.</summary>
    public int MaxLength;
    /// <summary>Optional: how a value is written in the menu, e.g. a number in groups.</summary>
    public Func<string, string> Format;
    /// <summary>Optional: why a text cannot be used, empty when it can.</summary>
    public Func<string, string> Problem;
    /// <summary>Optional: makes a value, with the text of its button.</summary>
    public Func<string> Generate;
    public string GenerateText = "";

    public string Display(string value) => Format?.Invoke(value) ?? value;

    /// <summary>The value of a typed text.</summary>
    public string Clean(string text) => DigitsOnly ? new string(text.Where(char.IsAsciiDigit).ToArray()) : text.Trim();

    /// <summary>Optional: for a text that is not stored in the settings file.</summary>
    public Func<string> Read;
    public Action<string> Write;
    /// <summary>Optional: takes a pasted text as a whole. True when it did, and nothing is left to type.</summary>
    public Func<string, bool> Pasted;
    /// <summary>The button that takes the text.</summary>
    public string DoneText = "Done";

    public string Value
    {
        get => Read != null ? Read() : Config.GetString(Path, Default);
        set
        {
            if (Write != null)
                Write(value ?? "");
            else
                Config.Set(Path, value ?? "");
        }
    }
}

/// <summary>A button that runs code, e.g. "Save camera position".</summary>
public sealed class ActionSetting : SettingDef
{
    public string ButtonText = "";
    /// <summary>Message shown after it ran.</summary>
    public string DoneText = "Done";
    public Action Run;
}

/// <summary>
/// A row or block a page builds itself, for UI the other settings cannot express (e.g. the cabinet
/// chooser). The control gets the panel's theme; the page keeps it up to date.
/// </summary>
public sealed class CustomSetting : SettingDef
{
    public Func<Control> Build;
}

/// <summary>
/// A node that contributes one page to the settings panel. Add the node to
/// <see cref="Group"/> (in _EnterTree) and every <see cref="SettingsPanel"/> picks it up.
/// </summary>
public interface ISettingsPage
{
    public const string Group = "xrcade_settings_pages";

    /// <summary>Page title.</summary>
    string SettingsTitle { get; }
    /// <summary>Short name for the navigation, where space is tight.</summary>
    string SettingsShortTitle => SettingsTitle;
    /// <summary>Icon in the navigation, one of <see cref="Xrcade.UI.Icons"/>.</summary>
    string SettingsIcon => Xrcade.UI.Icons.Tune;
    /// <summary>Pages are sorted by this, low first.</summary>
    int SettingsOrder { get; }
    /// <summary>Config section the "Reset" button clears, e.g. "player". Empty: no reset button.</summary>
    string SettingsSection { get; }
    /// <summary>Further config paths the "Reset" button clears, for rows stored outside of <see cref="SettingsSection"/>.</summary>
    string[] SettingsMoreSections => Array.Empty<string>();
    /// <summary>"Reset" only touches the rows of the open tab, for pages whose tabs have little in common.</summary>
    bool SettingsResetByTab => false;
    IEnumerable<SettingDef> GetSettings();
}

/// <summary>
/// Starts a new tab inside the page, so long pages need little scrolling in VR. As the first entry it
/// names the first tab, which is otherwise called "General".
/// </summary>
public sealed class TabBreak : SettingDef
{
    public TabBreak(string title) { Label = title; }
}
