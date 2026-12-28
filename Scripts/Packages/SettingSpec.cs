using System;
using System.Collections.Generic;

namespace Xrcade.Packages;

public enum SettingKind { Bool, Number, Choice, Key }

/// <summary>A setting an imported cabinet or room declares, in its manifest, in the inspector or from GDScript.</summary>
public sealed record SettingSpec
{
    public const int MaxLabel = 40;

    /// <summary>Settings XRCade itself stores in a cabinet's section. Rooms keep the same rule.</summary>
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "game_program", "game_path", "start_file", "english_numbers", "experimental_baud_override", "capture_fps_limit",
        "custom_resolution", "resolution_scale",
    };

    public string Name { get; init; } = "";
    public string Label { get; init; } = "";
    public SettingKind Kind { get; init; }
    public bool DefaultBool { get; init; }
    public double DefaultNumber { get; init; }
    public double Min { get; init; }
    public double Max { get; init; } = 1;
    public double Step { get; init; } = 0.1;
    public string Unit { get; init; } = "";
    public string[] Options { get; init; } = Array.Empty<string>();
    /// <summary>The option, or the key's name.</summary>
    public string DefaultText { get; init; } = "";

    /// <summary>What is wrong with it, null when it can be used.</summary>
    /// <param name="isKey">Whether a name is a key. Null: not checked.</param>
    public string Problem(Func<string, bool> isKey = null)
    {
        if (!PackageManifest.IsId(Name))
            return $"the name '{Name}' may only have a-z, 0-9, - and _, and starts with a letter";
        if (Reserved.Contains(Name))
            return $"'{Name}' is a setting XRCade has already";
        if (string.IsNullOrWhiteSpace(Label) || Label.Length > MaxLabel)
            return $"'{Name}' needs a label of 1 to {MaxLabel} characters";
        switch (Kind)
        {
            case SettingKind.Number:
                if (!(double.IsFinite(Min) && double.IsFinite(Max) && Min < Max))
                    return $"'{Name}': min must be less than max";
                if (!(Step > 0 && Step <= Max - Min))
                    return $"'{Name}': step must be above 0 and no more than max - min";
                if (!(DefaultNumber >= Min && DefaultNumber <= Max))
                    return $"'{Name}': default must be between min and max";
                break;
            case SettingKind.Choice:
                if (Options.Length < 2 || Array.Exists(Options, string.IsNullOrWhiteSpace) || new HashSet<string>(Options, StringComparer.OrdinalIgnoreCase).Count != Options.Length)
                    return $"'{Name}' needs at least two different options";
                if (Array.IndexOf(Options, DefaultText) < 0)
                    return $"'{Name}': default must be one of the options";
                break;
            case SettingKind.Key:
                if (DefaultText.Length > 0 && isKey != null && !isKey(DefaultText))
                    return $"'{Name}': there is no key '{DefaultText}'";
                break;
        }
        return null;
    }
}
