using System;
using System.Collections.Generic;
using Godot;
using Xrcade.Settings;
using Xrcade.UI;

namespace Xrcade.Sound;

/// <summary>The "Sound" settings page. The Room effects values are saved for the room output.</summary>
public partial class SoundPage : Node, ISettingsPage
{
    private const int ControlHeight = 60;
    private const int ControlsWidth = 440;

    public string SettingsTitle => "Sound";
    public string SettingsShortTitle => "Sound";
    public string SettingsIcon => Icons.Sound;
    /// <summary>Below "Room": the same number, and pages of one number stand in the order of their titles.</summary>
    public int SettingsOrder => -5;
    public string SettingsSection => "sound";

    public override void _EnterTree()
    {
        AddToGroup(ISettingsPage.Group);
        Config.Changed += OnConfigChanged;
        GameSounds.OutputsChanged += OnOutputsChanged;
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        GameSounds.OutputsChanged -= OnOutputsChanged;
    }

    private bool RoomAvailable => GameSounds.IsOutputRegistered(GameSoundMode.Room);

    private void OnConfigChanged(string path)
    {
        if (path is "sound.mode" or "sound")
            SettingsPanel.RequestRebuild();
    }

    private void OnOutputsChanged()
    {
        if (SoundSettings.ModeValue == GameSoundMode.Room)
            SettingsPanel.RequestRebuild();
    }

    public IEnumerable<SettingDef> GetSettings()
    {
        var rows = new List<SettingDef>
        {
            new CustomSetting { Path = SoundSettings.Mode.Path, Label = SoundSettings.Mode.Label, Build = BuildModeRow },
            SoundSettings.Mute,
            SoundSettings.Volume,
            SoundSettings.Reach,
        };
        if (SoundSettings.ModeValue == GameSoundMode.Room)
        {
            rows.Add(new FoldSetting("Room effects"));
            rows.Add(SoundSettings.Room);
            rows.Add(SoundSettings.Reverb);
            rows.Add(SoundSettings.Bass);
            rows.Add(SoundSettings.Width);
        }
        return rows;
    }

    private Control BuildModeRow()
    {
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", 12);
        var name = new Label
        {
            Text = SoundSettings.Mode.Label,
            AccessibilityName = SoundSettings.Mode.Label,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        row.AddChild(name);

        var controls = new VBoxContainer
        {
            CustomMinimumSize = new Vector2(ControlsWidth, 0),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Pass,
        };
        controls.AddThemeConstantOverride("separation", 4);
        row.AddChild(controls);

        var options = new Segmented { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        bool room = RoomAvailable;
        foreach (string option in SoundSettings.Mode.Options)
            options.Add(option, ControlHeight);
        for (int i = 0; i < options.Buttons.Count; i++)
        {
            var button = options.Buttons[i];
            button.AccessibilityName = SoundSettings.Mode.Options[i];
            if (i == (int)GameSoundMode.Room)
            {
                button.Disabled = !room;
                button.TooltipText = room ? "Room mode" : "Not ready yet";
            }
        }
        controls.AddChild(options);
        var hint = new Label
        {
            Text = "Not ready yet",
            AccessibilityName = "Not ready yet",
            ThemeTypeVariation = VrTheme.Hint,
            HorizontalAlignment = HorizontalAlignment.Right,
            Visible = !room,
        };
        controls.AddChild(hint);
        options.Select(SoundSettings.Mode.Value);
        options.Selected += index => SoundSettings.Mode.Value = index;

        var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        margin.AddThemeConstantOverride("margin_top", 9);
        margin.AddThemeConstantOverride("margin_bottom", 9);
        margin.AddChild(row);
        return margin;
    }
}
