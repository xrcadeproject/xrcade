using Godot;
using Xrcade.Settings;

namespace Xrcade.Cabinets;

/// <summary>How bright and how warm the game picture of one cabinet is, with the settings for it.</summary>
public sealed class PictureLook
{
    private readonly FloatSetting _brightness, _warmth;

    /// <param name="section">Settings section of the cabinet, e.g. "ring".</param>
    public PictureLook(string section)
    {
        _brightness = new FloatSetting
        {
            Path = section + ".picture_brightness", Label = "Picture brightness", Unit = "x", Format = "0.00",
            Min = 0.2f, Max = 2f, Step = 0.05f, Default = 1f,
        };
        _warmth = new FloatSetting
        {
            Path = section + ".picture_warmth", Label = "Picture warmth", Format = "+0;-0;0",
            Min = -100f, Max = 100f, Step = 10f, Default = 0f,
            Hint = "Below 0 is bluer, above 0 more yellow.",
        };
    }

    public SettingDef[] Rows() => new SettingDef[] { _brightness, _warmth };

    /// <summary>Factor for the light of the picture.</summary>
    public float Brightness => _brightness.Value;

    /// <summary>sRGB, white when the picture keeps its colours.</summary>
    public Color Tint
    {
        get
        {
            float warm = Mathf.Max(_warmth.Value / 100f, 0), cool = Mathf.Max(-_warmth.Value / 100f, 0);
            return new Color(1 - 0.3f * cool, 1 - 0.1f * warm - 0.08f * cool, 1 - 0.35f * warm);
        }
    }

    /// <summary>The picture is the emission texture of this material.</summary>
    public void Apply(BaseMaterial3D material)
    {
        material.EmissionOperator = BaseMaterial3D.EmissionOperatorEnum.Multiply;
        material.Emission = Tint;
        material.EmissionEnergyMultiplier = Brightness;
    }

    /// <summary>The same look as one sRGB colour, for a picture drawn without lighting.</summary>
    public Color AsColor()
    {
        float scale = Mathf.Pow(Brightness, 1 / 2.2f);
        Color tint = Tint;
        return new Color(tint.R * scale, tint.G * scale, tint.B * scale);
    }
}
