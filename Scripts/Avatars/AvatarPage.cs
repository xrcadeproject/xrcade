using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Xrcade.Packages;
using Xrcade.Play;
using Xrcade.Settings;
using Xrcade.UI;

namespace Xrcade.Avatars;

/// <summary>The avatar tabs of the "Player" settings page: built-in figures and VRM avatars, their looks, and how they follow the player.</summary>
public partial class AvatarPage : Node
{
    private const int PictureHeight = 200, CardHeight = PictureHeight + 108, Columns = 3, CalibrateSeconds = 5;

    private readonly PlayerAvatar _player;
    private readonly Dictionary<string, ChoiceCard> _cards = new();
    private readonly List<(ChoiceCard Card, AvatarPicture Picture, AvatarStyle Style)> _figures = new();
    private readonly Dictionary<string, Texture2D> _pictures = new();
    /// <summary>Rendered pixels per layout pixel, like the settings panel.</summary>
    private const float Sharpness = 1.35f;

    private VBoxContainer _chooser;
    private Label _trackers;
    private Button _calibrate;
    private bool _calibrating;
    private double _sinceTrackers;

    public AvatarPage() { }
    public AvatarPage(PlayerAvatar player) => _player = player;

    /// <summary>The one in the scene, null without a player.</summary>
    public static AvatarPage Instance { get; private set; }

    /// <summary>Who the player is: name and avatar.</summary>
    public IEnumerable<SettingDef> Profile => new SettingDef[] { PlayRoom.PlayerName, new CustomSetting { Build = BuildChooser }, AvatarSettings.Others };
    public IEnumerable<SettingDef> Colours => new SettingDef[]
    {
        AvatarLook.BodySetting, AvatarLook.HeadSetting, AvatarLook.VisorSetting, AvatarLook.HandsSetting, AvatarLook.SizeSetting,
    };
    public IEnumerable<SettingDef> Body => new SettingDef[] { AvatarSettings.Height, AvatarSettings.OwnBody, new CustomSetting { Build = BuildTrackers } };

    public override void _EnterTree()
    {
        Instance = this;
        SettingsPanel.RequestRebuild();
        Config.Changed += OnConfigChanged;
        AvatarStore.Changed += Fill;
        GetWindow().FilesDropped += OnFilesDropped;
        if (_player != null)
            _player.Changed += Mark;
    }

    public override void _ExitTree()
    {
        if (Instance == this)
        {
            Instance = null;
            SettingsPanel.RequestRebuild();
        }
        Config.Changed -= OnConfigChanged;
        AvatarStore.Changed -= Fill;
        GetWindow().FilesDropped -= OnFilesDropped;
        if (_player != null)
            _player.Changed -= Mark;
    }

    private void OnConfigChanged(string path)
    {
        if (!AvatarSettings.Concerns(path))
            return;
        foreach (var (_, picture, style) in _figures.Where(f => IsInstanceValid(f.Picture)))
            picture.Look = AvatarLook.Of(style);
        Mark();
    }

    // ---- import ---------------------------------------------------------------------------

    /// <summary>Imports a file and puts the avatar on.</summary>
    /// <param name="listed">Name in the official list. The file was only made for this import.</param>
    public static async void Import(IQuestionHost host, string path, string listed = null)
    {
        host?.Tell("Importing\u2026");
        string problem = "";
        try
        {
            var info = await AvatarStore.Import(path, listed);
            AvatarSettings.Selected = info.Hash;
            Tell($"{info.Name} imported");
        }
        catch (AvatarFileException e)
        {
            problem = e.Message;
        }
        if (listed != null)
            File.Delete(path);
        if (problem.Length == 0)
            return;
        AvatarStore.Log($"{listed ?? Path.GetFileName(path)} refused: {problem}", true);
        Tell("");
        if (host is Node node && IsInstanceValid(node) && node.IsInsideTree())
            host.Ask($"{listed ?? Path.GetFileName(path)} cannot be imported", problem, "", false, null);

        void Tell(string message)
        {
            if (host is Node menu && IsInstanceValid(menu) && menu.IsInsideTree())
                host.Tell(message);
        }
    }

    private void OnFilesDropped(string[] files)
    {
        if (Array.Find(files, f => f.EndsWith(AvatarFile.Extension, StringComparison.OrdinalIgnoreCase)) is { } file)
            Import(NodeFinder.FindFirst<SettingsPanel>(GetTree().Root), file);
    }

    // ---- the chooser -------------------------------------------------------------------------

    private Control BuildChooser()
    {
        _chooser = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        _chooser.AddThemeConstantOverride("separation", 24);
        Fill();
        // The next row begins with a line.
        var inset = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        inset.AddThemeConstantOverride("margin_bottom", 24);
        inset.AddChild(_chooser);
        return inset;
    }

    private void Fill()
    {
        if (_chooser == null || !IsInstanceValid(_chooser))
            return;
        foreach (var old in _chooser.GetChildren())
        {
            _chooser.RemoveChild(old);
            old.QueueFree();
        }
        _cards.Clear();
        _figures.Clear();
        var grid = new GridContainer { Columns = Columns, MouseFilter = Control.MouseFilterEnum.Pass };
        grid.AddThemeConstantOverride("h_separation", 16);
        grid.AddThemeConstantOverride("v_separation", 16);
        _chooser.AddChild(grid);
        for (int i = 0; i < AvatarStyles.All.Length; i++)
            grid.AddChild(Figure(i));
        foreach (var avatar in AvatarStore.Own)
        {
            if (!_pictures.TryGetValue(avatar.Hash, out var picture))
                _pictures[avatar.Hash] = picture = AvatarStore.PictureOf(avatar.Hash);
            var card = Card(avatar.Hash, avatar.Name, picture);
            card.TooltipText = string.Join("\n", new[] { avatar.Name, avatar.Author.Length > 0 ? "By " + avatar.Author : "", avatar.License }.Where(l => l.Length > 0));
            card.AddCorner(RemoveButton(avatar));
            grid.AddChild(card);
        }
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", 16);
        row.AddChild(PackageDialogs.BrowseButton("avatar"));
        var import = new Button { Text = "Import\u2026", CustomMinimumSize = new Vector2(148, 64), FocusMode = Control.FocusModeEnum.None }.Smooth();
        import.Pressed += () =>
        {
            var panel = NodeFinder.FindParent<SettingsPanel>(import);
            panel?.ShowFiles(AvatarFile.Extension, path => Import(panel, path));
        };
        row.AddChild(import);
        _chooser.AddChild(row);
        _chooser.MoveChild(row, 0);
        Mark();
    }

    private ChoiceCard Figure(int index)
    {
        var style = AvatarStyles.All[index];
        int pixels = Mathf.RoundToInt(PictureHeight * Sharpness);
        var picture = new AvatarPicture(new Vector2I(pixels, pixels), AvatarLook.Of(style));
        var card = new ChoiceCard(style.Name, picture, new Vector2(0, PictureHeight)) { CustomMinimumSize = new Vector2(0, CardHeight) };
        card.Pressed += () =>
        {
            AvatarLook.StyleSetting.Value = index;
            AvatarSettings.Selected = "";
            Mark();
        };
        _figures.Add((card, picture, style));
        return card;
    }

    private ChoiceCard Card(string hash, string name, Texture2D picture)
    {
        var card = new ChoiceCard(name, "", new Vector2(0, PictureHeight), several: false) { CustomMinimumSize = new Vector2(0, CardHeight) };
        card.SetPicture(picture, Icons.Shirt);
        // Also when it was chosen already: the card must not stay without its mark.
        card.Toggled += _ => { AvatarSettings.Selected = hash; Mark(); };
        return _cards[hash] = card;
    }

    private static Button RemoveButton(AvatarInfo avatar)
    {
        var remove = new Button
        {
            Text = Icons.Delete, CustomMinimumSize = new Vector2(60, 60), FocusMode = Control.FocusModeEnum.None,
            TooltipText = "Remove", AccessibilityName = "Remove " + avatar.Name,
        }.Smooth();
        remove.AddThemeFontOverride("font", VrTheme.IconFont);
        remove.AddThemeFontSizeOverride("font_size", 28);
        remove.Pressed += () =>
        {
            var panel = NodeFinder.FindParent<SettingsPanel>(remove);
            panel?.Ask($"Remove {avatar.Name}?", "", "Remove", true, () =>
            {
                if (AvatarSettings.Selected == avatar.Hash)
                    AvatarSettings.Selected = "";
                AvatarStore.Remove(avatar.Hash);
                panel.Tell($"{avatar.Name} removed");
            });
        };
        return remove;
    }

    private void Mark()
    {
        string chosen = AvatarSettings.Selected;
        if (chosen.Length > 0 && AvatarStore.Find(chosen) == null)
            chosen = "";
        for (int i = 0; i < _figures.Count; i++)
        {
            if (IsInstanceValid(_figures[i].Card))
                _figures[i].Card.SetChosen(chosen.Length == 0 && i == AvatarLook.StyleSetting.Value);
        }
        foreach (var (hash, card) in _cards.Where(c => IsInstanceValid(c.Value)))
        {
            card.SetChosen(hash == chosen);
            bool loading = _player != null && _player.IsLoading && hash == chosen;
            card.SetLoading(loading);
            card.Note = hash != chosen || _player == null ? "" : loading ? ""
                : _player.LastError.Length > 0 ? _player.LastError
                : hash.Length > 0 && _player.Model == null ? "Cannot be loaded" : "";
        }
    }

    // ---- body trackers ------------------------------------------------------------------------

    private Control BuildTrackers()
    {
        var row = new HBoxContainer { CustomMinimumSize = new Vector2(0, 76), MouseFilter = Control.MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", 16);
        row.AddChild(_trackers = new Label { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, VerticalAlignment = VerticalAlignment.Center });
        _calibrate = new Button { Text = "Calibrate", CustomMinimumSize = new Vector2(148, 64), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, FocusMode = Control.FocusModeEnum.None }.Smooth();
        _calibrate.Pressed += Calibrate;
        row.AddChild(_calibrate);
        ShowTrackers();
        return row;
    }

    private void ShowTrackers()
    {
        if (_trackers == null || !IsInstanceValid(_trackers))
            return;
        int found = _player?.Trackers.Found ?? 0;
        _trackers.Text = found == 0 ? "No body trackers" : $"{found} body tracker{(found == 1 ? "" : "s")}{(_player.Trackers.IsCalibrated ? "" : ", not calibrated")}";
        _calibrate.Visible = found > 0;
        _calibrate.Disabled = _calibrating;
    }

    /// <summary>The player needs time to stand up straight after pressing the button.</summary>
    private async void Calibrate()
    {
        var panel = NodeFinder.FindParent<SettingsPanel>(_calibrate);
        _calibrating = true;
        ShowTrackers();
        for (int left = CalibrateSeconds; left > 0; left--)
        {
            Tell($"Stand upright and look ahead: {left}");
            await ToSignal(GetTree().CreateTimer(1), SceneTreeTimer.SignalName.Timeout);
            if (!IsInstanceValid(this) || !IsInsideTree())
                return;
        }
        _calibrating = false;
        Tell(_player.CalibrateTrackers() ? "Calibrated" : "No body tracker is seen");
        ShowTrackers();

        void Tell(string message)
        {
            if (IsInstanceValid(panel) && panel.IsInsideTree())
                panel.Tell(message);
        }
    }

    public override void _Process(double delta)
    {
        if ((_sinceTrackers += delta) < 1)
            return;
        _sinceTrackers = 0;
        ShowTrackers();
    }
}
