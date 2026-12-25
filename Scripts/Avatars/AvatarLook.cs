using System;
using System.IO;
using System.Linq;
using Godot;
using Xrcade.Settings;

namespace Xrcade.Avatars;

/// <summary>The shape of an avatar. Outlines go from top to bottom: radius, height in metres.</summary>
/// <param name="Id">Stable id, stored in the settings and sent to other players.</param>
/// <param name="VisorHalfAngle">How far the visor reaches around the head, in radians.</param>
/// <param name="EarAt">Distance of the ear caps from the middle of the head.</param>
/// <param name="NeckHeight">Where the body starts, below the middle of the head.</param>
/// <param name="BodyDepth">Depth of the body for a width of 1.</param>
public sealed record AvatarStyle(string Id, string Name, Vector2[] Head, Vector3 HeadShape, Vector2[] Body, Vector2[] Band,
    float VisorMiddle, float VisorHalfHeight, float VisorHalfAngle, float EarAt, float NeckHeight, float BodyDepth, bool Antenna = false);

/// <summary>The avatars to choose from. A new one needs only an entry here.</summary>
public static class AvatarStyles
{
    public static readonly AvatarStyle[] All =
    {
        new("classic", "Classic",
            new Vector2[]
            {
                new(0, 0.125f), new(0.05f, 0.117f), new(0.088f, 0.085f), new(0.105f, 0.035f), new(0.104f, -0.02f),
                new(0.088f, -0.075f), new(0.055f, -0.112f), new(0, -0.122f),
            }, new Vector3(0.92f, 1, 1.06f),
            new Vector2[]
            {
                new(0.045f, 0.03f), new(0.05f, -0.02f), new(0.085f, -0.05f), new(0.16f, -0.085f), new(0.195f, -0.14f),
                new(0.195f, -0.22f), new(0.175f, -0.34f), new(0.155f, -0.45f), new(0.13f, -0.53f), new(0.07f, -0.575f), new(0, -0.585f),
            },
            new Vector2[] { new(0.192f, -0.235f), new(0.198f, -0.245f), new(0.192f, -0.285f), new(0.184f, -0.295f) },
            0.022f, 0.05f, 1.3f, 0.1f, -0.125f, 0.62f),
        new("round", "Round",
            new Vector2[]
            {
                new(0, 0.14f), new(0.07f, 0.127f), new(0.121f, 0.085f), new(0.146f, 0.02f), new(0.143f, -0.045f),
                new(0.113f, -0.1f), new(0.065f, -0.13f), new(0, -0.14f),
            }, new Vector3(1, 1, 0.96f),
            new Vector2[]
            {
                new(0.06f, 0.03f), new(0.075f, -0.015f), new(0.12f, -0.05f), new(0.175f, -0.11f), new(0.205f, -0.2f),
                new(0.205f, -0.29f), new(0.18f, -0.38f), new(0.13f, -0.445f), new(0.07f, -0.475f), new(0, -0.485f),
            },
            new Vector2[] { new(0.206f, -0.225f), new(0.212f, -0.235f), new(0.21f, -0.265f), new(0.202f, -0.275f) },
            0.012f, 0.062f, 1.05f, 0.143f, -0.14f, 0.8f),
        new("robot", "Robot",
            new Vector2[]
            {
                new(0, 0.115f), new(0.085f, 0.113f), new(0.106f, 0.1f), new(0.112f, 0.07f), new(0.112f, 0),
                new(0.11f, -0.075f), new(0.098f, -0.1f), new(0.07f, -0.108f), new(0, -0.11f),
            }, new Vector3(1.02f, 1, 0.92f),
            new Vector2[]
            {
                new(0.035f, 0.03f), new(0.035f, -0.045f), new(0.12f, -0.05f), new(0.175f, -0.062f), new(0.19f, -0.1f),
                new(0.185f, -0.25f), new(0.165f, -0.39f), new(0.15f, -0.42f), new(0.1f, -0.432f), new(0, -0.435f),
            },
            new Vector2[] { new(0.182f, -0.235f), new(0.195f, -0.245f), new(0.19f, -0.29f), new(0.176f, -0.3f) },
            0.025f, 0.03f, 1.15f, 0.112f, -0.105f, 0.7f, Antenna: true),
    };

    /// <summary>The style with this id. Unknown ones, e.g. of a newer XRCade, become the first.</summary>
    public static AvatarStyle Find(string id) =>
        Array.Find(All, s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) ?? All[0];
}

/// <summary>What a player looks like to others and to game cameras.</summary>
public sealed record AvatarLook(AvatarStyle Style, Color Body, Color Head, Color Visor, Color Hands, float Size)
{
    private const float SmallestPercent = 80, LargestPercent = 120;
    private static readonly Color Orange = new(0.98f, 0.45f, 0.16f), Shell = new(0.88f, 0.88f, 0.86f), Glass = new(0.03f, 0.035f, 0.045f);

    /// <summary>For the body, the head and the hands.</summary>
    private static readonly (string Name, Color Colour)[] Colours =
    {
        ("White", Shell), ("Orange", Orange), ("Red", new(0.86f, 0.22f, 0.28f)), ("Yellow", new(0.95f, 0.76f, 0.2f)),
        ("Green", new(0.33f, 0.68f, 0.3f)), ("Teal", new(0.13f, 0.62f, 0.58f)), ("Blue", new(0.2f, 0.45f, 0.88f)),
        ("Pink", new(0.95f, 0.45f, 0.7f)), ("Black", new(0.09f, 0.09f, 0.1f)),
    };
    private static readonly (string Name, Color Colour)[] VisorColours =
    {
        ("Black", Glass), ("Amber", new(0.9f, 0.52f, 0.08f)), ("Red", new(0.65f, 0.08f, 0.12f)), ("Green", new(0.08f, 0.5f, 0.28f)),
        ("Blue", new(0.08f, 0.26f, 0.7f)), ("Pink", new(0.8f, 0.2f, 0.5f)), ("Silver", new(0.6f, 0.62f, 0.65f)),
    };

    public const string Section = "avatar";

    public static readonly ChoiceSetting StyleSetting = new()
    {
        Path = Section + ".style", Label = "Avatar",
        Options = AvatarStyles.All.Select(s => s.Name).ToArray(), Values = AvatarStyles.All.Select(s => s.Id).ToArray(),
    };
    public static readonly ChoiceSetting BodySetting = Swatches("body", "Body", Colours, 1);
    public static readonly ChoiceSetting HeadSetting = Swatches("head", "Head", Colours, 0);
    public static readonly ChoiceSetting VisorSetting = Swatches("visor", "Visor", VisorColours, 0);
    public static readonly ChoiceSetting HandsSetting = Swatches("hands", "Hands", Colours, 0);
    public static readonly FloatSetting SizeSetting = new()
    {
        Path = Section + ".size", Label = "Size", Unit = "%", Format = "0",
        Min = SmallestPercent, Max = LargestPercent, Step = 5, Default = 100,
    };

    /// <summary>The look on the "Avatar" page.</summary>
    public static AvatarLook Mine => Of(AvatarStyles.All[StyleSetting.Value]);

    /// <summary>The player has picked something. Until then, others give this player a colour of its own.</summary>
    public static bool IsChosen => All.Any(s => Config.Has(s.Path));

    private static SettingDef[] All => new SettingDef[] { StyleSetting, BodySetting, HeadSetting, VisorSetting, HandsSetting, SizeSetting };

    /// <summary>The player's colours on this style.</summary>
    public static AvatarLook Of(AvatarStyle style) => new(style, Colours[BodySetting.Value].Colour, Colours[HeadSetting.Value].Colour,
        VisorColours[VisorSetting.Value].Colour, Colours[HandsSetting.Value].Colour, SizeSetting.Value / 100f);

    /// <summary>For a player whose look is not known.</summary>
    public static AvatarLook Plain(Color accent) => new(AvatarStyles.All[0], accent, Shell, Glass, accent, 1);

    public void Write(BinaryWriter to)
    {
        to.Write(Style.Id);
        foreach (Color color in new[] { Body, Head, Visor, Hands })
        {
            to.Write((byte)color.R8);
            to.Write((byte)color.G8);
            to.Write((byte)color.B8);
        }
        to.Write((byte)Mathf.RoundToInt(Size * 100));
    }

    /// <summary>Null when nothing follows, or something this version does not know.</summary>
    public static AvatarLook Read(BinaryReader from)
    {
        if (from.BaseStream.Position >= from.BaseStream.Length)
            return null;
        try
        {
            return ReadAll(from);
        }
        catch (Exception e) when (e is IOException or FormatException or ArgumentException)
        {
            return null;
        }
    }

    private static AvatarLook ReadAll(BinaryReader from)
    {
        var style = AvatarStyles.Find(from.ReadString());
        Color Next() => Color.Color8(from.ReadByte(), from.ReadByte(), from.ReadByte());
        Color body = Next(), head = Next(), visor = Next(), hands = Next();
        return new AvatarLook(style, body, head, visor, hands, Mathf.Clamp(from.ReadByte(), SmallestPercent, LargestPercent) / 100f);
    }

    private static ChoiceSetting Swatches(string id, string label, (string Name, Color Colour)[] colours, int fallback) => new()
    {
        Path = $"{Section}.{id}", Label = label, Default = fallback,
        Options = colours.Select(c => c.Name).ToArray(), Swatches = colours.Select(c => c.Colour).ToArray(),
    };
}
