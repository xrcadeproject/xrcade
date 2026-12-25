using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Packages;
using Xrcade.Settings;

namespace Xrcade.Api;

/// <summary>
/// The settings a creator gives a cabinet or a room: see <see cref="CabinetSettings"/> and
/// <see cref="RoomSettings"/>. Values are stored as <c>&lt;section&gt;.&lt;name&gt;</c>.
/// </summary>
public abstract partial class PackageSettings : Node
{
    /// <summary>A setting changed, by the player or by <see cref="SetValue"/>.</summary>
    [Signal] public delegate void setting_changedEventHandler(string name, Variant value);

    [Export] public CabinetSetting[] Settings { get; set; } = Array.Empty<CabinetSetting>();

    private protected readonly List<(SettingSpec Spec, SettingDef Row)> Own = new();
    /// <summary>Empty until the node is in the tree.</summary>
    private protected string Section = "";

    // ---- for creators ------------------------------------------------------

    public void AddBool(string name, string label, bool @default) =>
        Add(new SettingSpec { Name = name, Label = label, Kind = SettingKind.Bool, DefaultBool = @default });

    public void AddNumber(string name, string label, double @default, double min, double max, double step, string unit) =>
        Add(new SettingSpec { Name = name, Label = label, Kind = SettingKind.Number, DefaultNumber = @default, Min = min, Max = max, Step = step, Unit = unit ?? "" });

    public void AddChoice(string name, string label, string[] options, string @default) =>
        Add(new SettingSpec { Name = name, Label = label, Kind = SettingKind.Choice, Options = options, DefaultText = @default });

    /// <param name="default">A key such as "F1", or "" for none.</param>
    public void AddKey(string name, string label, string @default) =>
        Add(new SettingSpec { Name = name, Label = label, Kind = SettingKind.Key, DefaultText = @default });

    /// <summary>bool, float, the text of the chosen option, or the name of the key. Null for an unknown name.</summary>
    public Variant GetValue(string name)
    {
        var (_, row) = Own.Find(o => o.Spec.Name == name);
        switch (row)
        {
            case BoolSetting b: return b.Value;
            case FloatSetting f: return f.Value;
            case ChoiceSetting { Values: null } n: return n.Value;
            case ChoiceSetting c: return c.Options[c.Value];
            case KeySetting k: return KeyNames.Name(k.Value);
        }
        XRCadeApi.Write(this, $"{Name}: there is no setting '{name}'", true);
        return default;
    }

    /// <summary>Changes a setting as if the player did. False when the name or the value does not fit.</summary>
    public bool SetValue(string name, Variant value)
    {
        var (_, row) = Own.Find(o => o.Spec.Name == name);
        switch (row)
        {
            case BoolSetting b when value.VariantType == Variant.Type.Bool:
                b.Value = value.AsBool();
                return true;
            case FloatSetting f when value.VariantType is Variant.Type.Float or Variant.Type.Int:
                f.Value = value.AsSingle();
                return true;
            case ChoiceSetting { Values: null } n when value.VariantType is Variant.Type.Int or Variant.Type.Float:
                n.Value = value.AsInt32();
                return true;
            case ChoiceSetting c when Array.IndexOf(c.Options, value.AsString()) is >= 0 and var index:
                c.Value = index;
                return true;
            case KeySetting k when KeyCodes.Parse(value) is not VirtualKeyCode.NULL and var key:
                k.Value = key;
                return true;
        }
        XRCadeApi.Write(this, $"{Name}: '{name}' cannot be set to {value}", true);
        return false;
    }

    // ---- for XRCade ----------------------------------------------------------

    /// <summary>Reads the settings of the manifest and the inspector, and follows the settings file.</summary>
    private protected void Open(string section, string packageId)
    {
        Section = section;
        Own.Clear();
        foreach (var spec in (PackageStore.Find(packageId)?.Manifest?.Settings ?? Array.Empty<SettingSpec>())
            .Concat(Settings.Where(s => s != null).Select(s => s.ToSpec())))
            Add(spec);
        Config.Changed += OnConfigChanged;
    }

    public override void _ExitTree() => Config.Changed -= OnConfigChanged;

    /// <summary>Null when it cannot be added. The log says why.</summary>
    private protected SettingDef Add(SettingSpec spec)
    {
        SettingDef row = spec.Kind switch
        {
            SettingKind.Bool => new BoolSetting { Default = spec.DefaultBool },
            SettingKind.Number => new FloatSetting
            {
                Min = (float)spec.Min, Max = (float)spec.Max, Step = (float)spec.Step, Default = (float)spec.DefaultNumber, Unit = spec.Unit,
                Format = spec.Step >= 1 ? "0" : spec.Step >= 0.1 ? "0.0" : "0.00",
            },
            SettingKind.Choice => new ChoiceSetting { Options = spec.Options, Values = spec.Options, Default = Array.IndexOf(spec.Options, spec.DefaultText) },
            _ => new KeySetting { Default = KeyCodes.Parse(spec.DefaultText) },
        };
        return AddRow(spec, row);
    }

    private protected SettingDef AddRow(SettingSpec spec, SettingDef row)
    {
        string problem = Section.Length == 0 ? $"add '{spec.Name}' in _ready or later" : spec.Problem(KeyCodes.IsKey);
        if (problem == null && Own.Exists(o => o.Spec.Name == spec.Name))
            problem = $"there is already a setting '{spec.Name}'";
        if (problem != null)
        {
            XRCadeApi.Write(this, $"{Name}: {problem}", true);
            return null;
        }
        row.Path = Section + "." + spec.Name;
        row.Label = spec.Label;
        Own.Add((spec, row));
        OnAdded(row, spec.Name);
        SettingsPanel.RequestRebuild();
        return row;
    }

    private protected SettingDef Find(string name) => Own.Find(o => o.Spec.Name == name).Row;

    /// <summary>A setting was added.</summary>
    private protected virtual void OnAdded(SettingDef row, string name) { }

    private void OnConfigChanged(string path)
    {
        if (path != Section && !path.StartsWith(Section + ".", StringComparison.Ordinal))
            return;
        OnSectionChanged();
        foreach (var (spec, row) in Own.ToArray())
        {
            // The section alone: "Reset" was pressed.
            if (path == Section || path == row.Path)
                EmitSignal(SignalName.setting_changed, spec.Name, GetValue(spec.Name));
        }
    }

    /// <summary>Something in the section changed, before the signals.</summary>
    private protected virtual void OnSectionChanged() { }
}
