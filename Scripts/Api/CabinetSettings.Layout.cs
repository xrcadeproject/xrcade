using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Cards;
using Xrcade.IoBoard;
using Xrcade.Packages;
using Xrcade.Settings;

namespace Xrcade.Api;

/// <summary>
/// The page in the creator's own order. Without <see cref="AddTab"/>, <see cref="AddHeader"/> or
/// <see cref="AddRows"/> the page keeps its usual tabs.
/// </summary>
public partial class CabinetSettings
{
    /// <summary>Cabinets that XRCade itself lists first. A page cannot go above XRCade's own pages.</summary>
    private const int FirstOrder = 100;

    private static readonly Dictionary<string, string> PageIcons = new(StringComparer.Ordinal)
    {
        ["Gamepad"] = UI.Icons.Gamepad, ["Ring"] = UI.Icons.Ring, ["Box"] = UI.Icons.Box,
        ["Video"] = UI.Icons.Video, ["Cards"] = UI.Icons.Cards, ["Tune"] = UI.Icons.Tune,
    };

    [ExportGroup("Page")]
    /// <summary>Icon of the page in the menu.</summary>
    [Export(PropertyHint.Enum, "Gamepad,Ring,Box,Video,Cards,Tune")] public string PageIcon { get; set; } = "Gamepad";
    /// <summary>Pages are sorted by this, low first. At least 100.</summary>
    [Export] public int PageOrder { get; set; } = 120;
    /// <summary>Default of "English number format": on for games that misread their own files where Windows writes a decimal comma.</summary>
    [Export] public bool EnglishNumbers { get; set; }
    /// <summary>Size of the game's picture in its own pixels, zero for no resolution rows: off, 1080 x 1920, or 2160 x 1920 for two screens.</summary>
    [Export] public Vector2I GameResolution { get; set; }
    /// <summary>Smallest factor of <see cref="GameResolution"/> the player can choose, for games that cut off a small picture.</summary>
    [Export(PropertyHint.Range, "0.1,1,0.05")] public float MinResolutionScale { get; set; } = 0.1f;

    // A row, or rows that are asked for when the page is built.
    private List<Func<IEnumerable<SettingDef>>> _layout;
    private readonly HashSet<string> _placed = new(StringComparer.Ordinal), _groups = new(StringComparer.Ordinal);
    private readonly List<(KeySetting Key, string BoardButton)> _buttons = new();
    private IoBoardInput _board;
    private PictureLook _picture;

    // ---- for creators ------------------------------------------------------

    /// <summary>Starts a tab. What is added next belongs to it.</summary>
    public void AddTab(string title) => Place(new TabBreak(title));

    /// <summary>A heading inside a tab.</summary>
    public void AddHeader(string title) => Place(new HeaderSetting(title));

    /// <summary>
    /// A heading that opens and closes what is added next, up to the next heading, fold or tab. Closed at first, for
    /// settings that few players need.
    /// </summary>
    public void AddFold(string title) => Place(new FoldSetting(title));

    /// <summary>
    /// Rows that XRCade knows: "play", "program", "advanced", "frame_limit", "card_reader", "serial_ports", "picture",
    /// "hold_keys", "buttons", "button_keys", "io_board" or "hands". "program" also has the rows of "play" and the
    /// number format of "advanced" when the page does not place those.
    /// </summary>
    public void AddRows(string group)
    {
        _layout ??= new();
        _groups.Add(group);
        switch (group)
        {
            case "play": Place(_game.PlayRow); break;
            case "program": Place(ProgramRows); break;
            case "advanced": Place(AdvancedRows); break;
            case "frame_limit": Place(FrameLimit(Section)); break;
            case "card_reader":
                var cards = new CardReaderSettings(Section);
                Place(() => cards.Rows());
                break;
            case "serial_ports": Place(() => new[] { new FoldSetting("Serial ports"), _game.BaudRow }); break;
            case "picture":
                foreach (var row in Picture.Rows())
                    AddRow(new SettingSpec { Name = row.Path[(Section.Length + 1)..], Label = row.Label, Kind = SettingKind.Number }, row);
                break;
            case "hold_keys": Place(HoldRows); break;
            case "buttons": Place(ButtonRows); break;
            case "button_keys": Place(() => _buttons.Select(b => b.Key)); break;
            case "io_board": Place(() => _board?.BoardRows() ?? Array.Empty<SettingDef>()); break;
            case "hands":
                _placed.Add(SolidHandsName);
                Place(HandRows);
                break;
            default: XRCadeApi.Write(this, $"{Name}: there are no rows '{group}'", true); break;
        }
    }

    /// <summary>
    /// A button that the player presses in the menu and whose key they choose ("button_keys"). One of the cabinet's
    /// operator, such as Test or Coin, is among the rows "buttons" and can be sent as that key or by the I/O board.
    /// </summary>
    /// <param name="boardButton">Name of the button on the I/O board, see <see cref="GameIoBoard"/>. Empty: only the key, among the rows "hold_keys".</param>
    public void AddButton(string name, string label, string defaultKey, string boardButton)
    {
        _placed.Add(name);
        if (Add(new SettingSpec { Name = name, Label = label, Kind = SettingKind.Key, DefaultText = defaultKey }) is not KeySetting key)
            return;
        _buttons.Add((key, boardButton));
        if (string.IsNullOrEmpty(boardButton))
            return;
        _board?.Release();
        _board = new IoBoardInput(Section, BoardButtons.Select(b => b.BoardButton).ToArray());
        Callable.From(ApplyBoard).CallDeferred();
    }

    /// <summary>A list whose value is the number of the option, from 0, so that the options can be renamed.</summary>
    public void AddNumberedChoice(string name, string label, string[] options, int @default)
    {
        var spec = new SettingSpec { Name = name, Label = label, Kind = SettingKind.Choice, Options = options, DefaultText = options.ElementAtOrDefault(@default) ?? "" };
        AddRow(spec, new ChoiceSetting { Options = options, Default = @default });
    }

    /// <summary>Help behind the "?" of a setting. Only for what its label cannot say.</summary>
    public void SetHint(string name, string text) => Change(name, row => row.Hint = text);

    /// <summary>Text in place of the lowest value of a number, such as "Off".</summary>
    public void SetMinText(string name, string text) => Change(name, row =>
    {
        if (row is FloatSetting number)
            number.MinText = text;
    });

    /// <summary>The setting is greyed out while the switch is off.</summary>
    public void SetNeeds(string name, string switchName) => Change(name, row =>
    {
        if (Find(switchName) is BoolSetting needed)
            row.Enabled = () => needed.Value;
        else
            XRCadeApi.Write(this, $"{Name}: there is no switch '{switchName}'", true);
    });

    /// <summary>Gives a material that shows the picture as its emission the brightness and warmth of the "picture" rows.</summary>
    public void ApplyPicture(BaseMaterial3D material)
    {
        if (material != null)
            Picture.Apply(material);
    }

    /// <summary>The same look as one colour, for a picture drawn without lighting.</summary>
    public Color GetPictureColor() => Picture.AsColor();

    // ---- for XRCade ----------------------------------------------------------

    private PictureLook Picture => _picture ??= new PictureLook(Section);

    private protected override void OnAdded(SettingDef row, string name)
    {
        if (_layout == null || !_placed.Add(name))
            return;
        _layout.Add(() => new[] { row });
    }

    private void Place(SettingDef row) => Place(() => new[] { row });

    private void Place(Func<IEnumerable<SettingDef>> rows)
    {
        _layout ??= new();
        _layout.Add(rows);
        SettingsPanel.RequestRebuild();
    }

    private void Change(string name, Action<SettingDef> change)
    {
        if (Find(name) is { } row)
            change(row);
        else
            XRCadeApi.Write(this, $"{Name}: there is no setting '{name}'", true);
        SettingsPanel.RequestRebuild();
    }

    private IEnumerable<(KeySetting Key, string BoardButton)> BoardButtons => _buttons.Where(b => !string.IsNullOrEmpty(b.BoardButton));

    private IEnumerable<SettingDef> HoldRows() => _buttons.Where(b => string.IsNullOrEmpty(b.BoardButton)).Select(b => new HoldKeySetting(b.Key));

    private IEnumerable<SettingDef> ButtonRows()
    {
        if (_board == null)
            return Array.Empty<SettingDef>();
        var buttons = BoardButtons.Select(b => (SettingDef)_board.Button(b.Key, b.BoardButton));
        return _layout == null || _groups.Contains("io_board") ? buttons : buttons.Append(_board.Row);
    }

    private IEnumerable<SettingDef> ProgramRows()
    {
        if (!_groups.Contains("play"))
            yield return _game.PlayRow;
        foreach (var row in _game.SetupRows())
            yield return row;
        if (!_groups.Contains("advanced"))
            yield return _game.EnglishNumbersRow;
    }

    private IEnumerable<SettingDef> AdvancedRows()
    {
        yield return new FoldSetting("Advanced");
        yield return _game.EnglishNumbersRow;
        if (!_groups.Contains("frame_limit"))
            yield return FrameLimit(Section);
        if (!_groups.Contains("serial_ports"))
            yield return _game.BaudRow;
    }

    /// <summary>Null: no layout was given.</summary>
    private List<SettingDef> LaidOut()
    {
        if (_layout == null)
            return null;
        var list = _layout.SelectMany(rows => rows()).ToList();
        // Of the manifest or the inspector: they are there before the first tab.
        var rest = Own.Where(o => !_placed.Contains(o.Spec.Name)).Select(o => o.Row).ToList();
        // A cabinet that does not know these rows.
        if (!_placed.Contains(SolidHandsName))
            rest.AddRange(HandRows());
        if (rest.Count > 0)
            list.AddRange(rest.Prepend(new TabBreak("Options")));
        return list;
    }

    private void ApplyBoard()
    {
        if (IsInsideTree())
            _board?.Apply();
    }

    private void ForgetLayout()
    {
        _board?.Release();
        _board = null;
        _picture = null;
        _layout = null;
        _buttons.Clear();
        _vibrations.Clear();
        _placed.Clear();
        _groups.Clear();
    }
}
