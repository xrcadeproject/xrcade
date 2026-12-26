using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.GameState;
using Xrcade.Packages;
using Xrcade.Settings;

namespace Xrcade.Api;

/// <summary>How strong each touch and type of note vibrates at this cabinet, on top of the player's strength for all.</summary>
public partial class CabinetSettings
{
    internal const string GlassVibration = "glass", ButtonVibration = "button";
    private const string VibrationPrefix = "vibration_";

    private static readonly List<CabinetSettings> Placed = new();

    private readonly Dictionary<string, FloatSetting> _vibrations = new(StringComparer.Ordinal);

    /// <summary>
    /// A strength from 0 to 200 %, saved as "vibration_&lt;type&gt;". The type is "glass" or "button" for the touch itself,
    /// or one of the notes: a name of the game's .notes.json, or "tap", "hold", "swipe", "trace" for those without one.
    /// </summary>
    public void AddVibration(string type, string label)
    {
        if (!NoteSpec.IsType(type))
        {
            XRCadeApi.Write(this, $"{Name}: \"{type}\" is not a name for a vibration", true);
            return;
        }
        bool ofNote = type is not (GlassVibration or ButtonVibration);
        var row = new FloatSetting
        {
            Percent = true, Min = 0f, Max = 2f, Step = 0.05f, Default = 1f, MinText = "Off",
            Enabled = () => PlayerSettings.HapticsOn.Value && (!ofNote || PlayerSettings.HapticsFromGame.Value),
        };
        if (AddRow(new SettingSpec { Name = VibrationPrefix + type, Label = label, Kind = SettingKind.Number }, row) != null)
            _vibrations[type] = row;
    }

    /// <summary>What the player chose, 1 for 100 %. Null when the cabinet has no such row.</summary>
    internal float? VibrationOf(string type) => _vibrations.TryGetValue(type, out var row) ? row.Value : null;

    /// <summary>The page of the cabinet that a button or cell belongs to, or null.</summary>
    internal static CabinetSettings Around(Node node) => Placed.FirstOrDefault(p => p.Cabinet is { } cabinet && cabinet.IsAncestorOf(node));
}
