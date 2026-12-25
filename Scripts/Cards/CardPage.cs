using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Settings;
using Xrcade.UI;

namespace Xrcade.Cards;

/// <summary>The "Cards" page of the settings panel: all cards, and name, number and colour of the chosen one.</summary>
public partial class CardPage : Node, ISettingsPage
{
    private const int Columns = 5, Gap = 16, TileHeight = 236, TileInset = 10;
    private const int MaxName = 24;

    private string _chosen = "";

    public string SettingsTitle => "Cards";
    public string SettingsIcon => Icons.Cards;
    public int SettingsOrder => 2;
    /// <summary>No reset button: it would throw the cards away.</summary>
    public string SettingsSection => "";

    public override void _EnterTree()
    {
        AddToGroup(ISettingsPage.Group);
        Config.Changed += OnChanged;
    }

    public override void _ExitTree() => Config.Changed -= OnChanged;

    private static void OnChanged(string path)
    {
        // Name, number and colour refresh by themselves.
        if (path is "cards" or "cards.order")
            SettingsPanel.RequestRebuild();
    }

    public IEnumerable<SettingDef> GetSettings()
    {
        yield return new CustomSetting { Build = BuildCards };
        var card = CardStore.Find(_chosen) ?? CardStore.All.FirstOrDefault();
        if (card == null)
            yield break;
        _chosen = card.Id;
        yield return new TextSetting { Path = CardStore.NamePath(card.Id), Label = "Name", MaxLength = MaxName, Problem = text => text.Length == 0 ? "The card needs a name" : "" };
        yield return new TextSetting
        {
            Path = CardStore.NumberPath(card.Id), Label = "Number", DigitsOnly = true, MaxLength = CardNumber.Digits, Format = CardNumber.Grouped,
            Problem = number => CardNumber.IsValid(number) ? "" : $"{number.Length} of {CardNumber.Digits} digits",
            Generate = CardNumber.Random, GenerateText = "Random",
        };
        yield return new ChoiceSetting
        {
            Path = CardStore.ColourPath(card.Id), Label = "Colour",
            Options = CardLook.Colours.Select(c => c.Name).ToArray(), Swatches = CardLook.Colours.Select(c => c.Colour).ToArray(),
        };
        yield return new CustomSetting { Build = () => DeleteRow(card.Id) };
    }

    private Control BuildCards()
    {
        var grid = new GridContainer { Columns = Columns, MouseFilter = Control.MouseFilterEnum.Pass };
        grid.AddThemeConstantOverride("h_separation", Gap);
        grid.AddThemeConstantOverride("v_separation", Gap);
        var cards = CardStore.All;
        string chosen = (CardStore.Find(_chosen) ?? cards.FirstOrDefault())?.Id;
        float width = (TileHeight - TileInset * 2) * CardLook.Size3D.X / CardLook.Size3D.Y + TileInset * 2;
        foreach (var card in cards)
        {
            var tile = Tile(width, card.Name);
            tile.ToggleMode = true;
            tile.SetPressedNoSignal(card.Id == chosen);
            tile.Pressed += () => { _chosen = card.Id; SettingsPanel.RequestRebuild(); };
            var look = new CardLook { Card = card };
            look.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect, Control.LayoutPresetMode.Minsize, TileInset);
            tile.AddChild(look);
            void Refresh(string path)
            {
                if (CardStore.Concerns(path) && CardStore.Find(card.Id) is { } now)
                    look.Card = now;
            }
            tile.TreeEntered += () => Config.Changed += Refresh;
            tile.TreeExiting += () => Config.Changed -= Refresh;
            grid.AddChild(tile);
        }
        if (!CardStore.IsFull)
        {
            var add = Tile(width, "New card");
            add.Text = Icons.Plus + "\nNew card";
            add.Pressed += () => _chosen = CardStore.Add("", CardNumber.Random()).Id;
            grid.AddChild(add);
        }
        var inset = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        inset.AddThemeConstantOverride("margin_top", 4);
        inset.AddThemeConstantOverride("margin_bottom", 16);
        inset.AddChild(grid);
        return inset;
    }

    private static Button Tile(float width, string name) => new Button
    {
        CustomMinimumSize = new Vector2(width, TileHeight), FocusMode = Control.FocusModeEnum.None,
        ThemeTypeVariation = VrTheme.Card, AccessibilityName = name, TooltipText = name,
    }.Smooth();

    private static Control DeleteRow(string id)
    {
        var delete = new Button { Text = Icons.Delete + "  Delete card\u2026", CustomMinimumSize = new Vector2(148, 60), FocusMode = Control.FocusModeEnum.None }.Smooth();
        delete.Pressed += () => NodeFinder.FindParent<SettingsPanel>(delete)?.Ask($"Delete {CardStore.Find(id)?.Name}?",
            "Its number is gone unless you have it written down.", "Delete", true, () => CardStore.Remove(id));
        var row = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End, MouseFilter = Control.MouseFilterEnum.Pass };
        row.AddChild(delete);
        var inset = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        inset.AddThemeConstantOverride("margin_top", 9);
        inset.AddChild(row);
        return inset;
    }
}
