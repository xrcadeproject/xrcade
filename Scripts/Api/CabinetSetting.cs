using System;
using Godot;
using Xrcade.Packages;

namespace Xrcade.Api;

/// <summary>One extra setting of a cabinet or room, filled in in the inspector of <see cref="CabinetSettings"/> or <see cref="RoomSettings"/>.</summary>
[GlobalClass]
public partial class CabinetSetting : Resource
{
    /// <summary>Name for scripts and the settings file: a-z, 0-9, - and _.</summary>
    [Export] public string SettingName { get; set; } = "";
    /// <summary>What the player reads.</summary>
    [Export] public string Label { get; set; } = "";
    [Export] public SettingKind Kind { get; set; } = SettingKind.Bool;
    /// <summary>"true" or "false", a number, one of the options, or a key such as "F1".</summary>
    [Export] public string Default { get; set; } = "";
    [ExportGroup("Number")]
    [Export] public float Min { get; set; }
    [Export] public float Max { get; set; } = 1f;
    [Export] public float Step { get; set; } = 0.1f;
    [Export] public string Unit { get; set; } = "";
    [ExportGroup("Choice")]
    [Export] public string[] Options { get; set; } = Array.Empty<string>();

    internal SettingSpec ToSpec() => new()
    {
        Name = SettingName, Label = Label, Kind = Kind, Min = Round(Min), Max = Round(Max), Step = Round(Step), Unit = Unit, Options = Options,
        DefaultBool = Default.Trim().Equals("true", StringComparison.OrdinalIgnoreCase),
        DefaultNumber = Default.IsValidFloat() ? Default.ToFloat() : Round(Min),
        DefaultText = Kind == SettingKind.Choice && Default.Length == 0 && Options.Length > 0 ? Options[0] : Default,
    };

    // The inspector's 0.1 is a float: without this the slider would step by 0.10000000149.
    private static double Round(float value) => Math.Round(value, 5);
}
