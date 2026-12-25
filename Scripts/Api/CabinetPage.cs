using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Cards;
using Xrcade.IoBoard;
using Xrcade.Settings;

namespace Xrcade.Api;

/// <summary>
/// <see cref="CabinetSettings"/> for a cabinet that arranges its page itself: tabs, headers, buttons that hold a key,
/// and the ready rows for the picture, the card reader and the I/O board. Without <see cref="SetLayout"/> the
/// page looks like that of CabinetSettings.
/// </summary>
[GlobalClass]
public partial class CabinetPage : CabinetSettings
{
    /// <summary>Anything on the page changed, the ready rows included. Sent once, before setting_changed.</summary>
    [Signal] public delegate void page_changedEventHandler();

    /// <summary>Icon in the navigation, a name of Material Design Icons such as "circle-outline".</summary>
    [Export] public string PageIcon { get; set; } = "";
    /// <summary>Pages are sorted by this, low first.</summary>
    [Export] public int PageOrder { get; set; } = 120;
    /// <summary>Default of "English number format": on for games that misread their own files where Windows writes a decimal comma.</summary>
    [Export] public bool EnglishNumbers { get; set; }

    private const string ProgramRows = "program", FrameLimitRows = "frame_limit", PictureRows = "picture", CardRows = "card_reader",
        SerialRows = "serial", OperatorRows = "operator_input", BoardRows = "io_board";

    private readonly List<Func<IEnumerable<SettingDef>>> _layout = new();
    private PictureLook _picture;
    private CardReaderSettings _cards;
    private IoBoardInput _board;

    private protected override bool EnglishNumbersByDefault => EnglishNumbers;
    public override int SettingsOrder => PageOrder;
    public override string SettingsIcon => IconChar(PageIcon) ?? base.SettingsIcon;

    private string IconChar(string name)
    {
        var icons = GetNodeOrNull("/root/MaterialIconsDB")?.Get("icons").AsGodotDictionary();
        return icons != null && icons.TryGetValue(name, out Variant code) ? char.ConvertFromUtf32(code.AsInt32()) : null;
    }

    // ---- for creators ------------------------------------------------------

    /// <summary>
    /// More about a setting that was added: "hint" (text behind the question mark), "format" (.NET number format),
    /// "min_text" (shown in place of the lowest number), "percent" (1 is shown as 100%), "enabled_by" (name of a switch
    /// without which the setting does nothing), "saved_as_number" (a list is saved as the number of the option).
    /// </summary>
    public void SetDetails(string name, Godot.Collections.Dictionary details)
    {
        var row = RowOf(name);
        if (row == null)
            return;
        foreach (var (key, value) in details)
        {
            switch (key.AsString())
            {
                case "hint": row.Hint = value.AsString(); break;
                case "format" when row is FloatSetting number: number.Format = value.AsString(); break;
                case "min_text" when row is FloatSetting number: number.MinText = value.AsString(); break;
                case "percent" when row is FloatSetting number: number.Percent = value.AsBool(); break;
                case "saved_as_number" when row is ChoiceSetting choice: choice.Values = value.AsBool() ? null : choice.Options; break;
                case "enabled_by" when RowOf(value.AsString()) is BoolSetting on: row.Enabled = () => on.Value; break;
                default: XRCadeApi.Write(this, $"{Name}: '{key}' does not fit the setting '{name}'", true); break;
            }
        }
        SettingsPanel.RequestRebuild();
    }

    /// <summary>
    /// The rows of the page from top to bottom. An entry is the name of a setting or a dictionary with one of
    /// "tab": title, "header": title, "hold_key": name of a key setting, "rows": "program", "frame_limit", "picture",
    /// "card_reader", "serial", "operator_input" or "io_board". "operator_button": name of a key setting with "board": button of the I/O board
    /// is a button that sends either one, as the player chose in "operator_input".
    /// </summary>
    public void SetLayout(Godot.Collections.Array entries)
    {
        if (Section.Length == 0)
        {
            XRCadeApi.Write(this, $"{Name}: call SetLayout in _ready or later", true);
            return;
        }
        _board?.Release();
        var dictionaries = entries.Where(e => e.VariantType == Variant.Type.Dictionary).Select(e => e.AsGodotDictionary()).ToList();
        _board = new IoBoardInput(Section, dictionaries.Where(d => d.ContainsKey("board")).Select(d => d["board"].AsString()).ToArray());
        _layout.Clear();
        foreach (Variant entry in entries)
        {
            if (RowsOf(entry) is { } rows)
                _layout.Add(rows);
            else
                XRCadeApi.Write(this, $"{Name}: the page has no place for {entry}", true);
        }
        _board.Apply();
        SettingsPanel.RequestRebuild();
    }

    /// <summary>Gives a material whose emission is the game's picture the brightness and warmth of the rows "picture".</summary>
    public void ApplyPicture(BaseMaterial3D material) => _picture?.Apply(material);

    /// <summary>The same as one sRGB colour, for a shader that draws the picture without lighting.</summary>
    public Color GetPictureColor() => _picture?.AsColor() ?? Colors.White;

    // ---- for XRCade ----------------------------------------------------------

    private SettingDef RowOf(string name)
    {
        var row = Own.Find(o => o.Spec.Name == name).Row;
        if (row == null)
            XRCadeApi.Write(this, $"{Name}: there is no setting '{name}'", true);
        return row;
    }

    private Func<IEnumerable<SettingDef>> RowsOf(Variant entry)
    {
        if (entry.VariantType is Variant.Type.String or Variant.Type.StringName)
            return One(RowOf(entry.AsString()));
        if (entry.VariantType != Variant.Type.Dictionary)
            return null;
        var parts = entry.AsGodotDictionary();
        string Text(string key) => parts.TryGetValue(key, out Variant value) ? value.AsString() : null;
        if (Text("tab") is { } tab)
            return One(new TabBreak(tab));
        if (Text("header") is { } header)
            return One(new HeaderSetting(header));
        if (Text("hold_key") is { } held)
            return One(RowOf(held) is KeySetting key ? new HoldKeySetting(key) : null);
        if (Text("operator_button") is { } operated)
            return One(RowOf(operated) is KeySetting key && Text("board") is { } button ? _board.Button(key, button) : null);
        return Text("rows") switch
        {
            ProgramRows => Game.Rows,
            FrameLimitRows => One(FrameLimit(Section)),
            PictureRows => _picture.Rows,
            CardRows => _cards.Rows,
            SerialRows => Game.SerialRows,
            OperatorRows => One(_board.Row),
            BoardRows => _board.BoardRows,
            _ => null,
        };
    }

    private static Func<IEnumerable<SettingDef>> One(SettingDef row) => row == null ? null : () => new[] { row };

    public override IEnumerable<SettingDef> GetSettings() => _layout.Count == 0 ? base.GetSettings() : _layout.SelectMany(rows => rows());

    public override void _EnterTree()
    {
        base._EnterTree();
        _picture = new PictureLook(Section);
        _cards = new CardReaderSettings(Section);
    }

    public override void _ExitTree()
    {
        base._ExitTree();
        _board?.Release();
    }

    private protected override void OnSectionChanged()
    {
        base.OnSectionChanged();
        _board?.Apply();
        EmitSignal(SignalName.page_changed);
    }
}
