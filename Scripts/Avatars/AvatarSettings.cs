using System;
using Xrcade.Settings;

namespace Xrcade.Avatars;

/// <summary>Which avatar the player wears and how it fits them.</summary>
public static class AvatarSettings
{
    public const string Section = "avatar", SelectedPath = "avatar.selected";
    /// <summary>The eyes are a little below the top of the head.</summary>
    private const float EyesOfHeight = 0.936f;

    public static readonly FloatSetting Height = new()
    {
        Path = "avatar.height", Label = "Your height", Unit = "cm", Format = "0", Min = 100, Max = 220, Step = 1, Default = 170,
        Hint = "Your avatar gets this size, so that its hands and feet are where yours are.",
    };
    public static readonly BoolSetting OwnBody = new() { Path = "avatar.own_body", Label = "See your own body", Default = true };
    public static readonly BoolSetting Others = new()
    {
        Path = "avatar.others", Label = "Avatars of other players", Default = true,
        Hint = "Off: other players have a plain body, and their avatars are not downloaded.",
    };

    /// <summary>Hash of the chosen avatar, "" for the plain body.</summary>
    public static string Selected
    {
        get => Config.GetString(SelectedPath, "") is { } hash && AvatarStore.IsHash(hash) ? hash : "";
        set => Config.Set(SelectedPath, value);
    }

    /// <summary>How high the eyes are when the player stands, in metres. A raised view makes the avatar taller.</summary>
    public static float EyeHeight => Math.Clamp((Height.Value * EyesOfHeight + PlayerSettings.HeightOffset.Value) / 100, 0.5f, 3);

    /// <summary>A change of this setting, or of its whole section, touches avatars.</summary>
    public static bool Concerns(string path) => path == Section || path.StartsWith(Section + ".", StringComparison.Ordinal)
        || path == "player" || path == PlayerSettings.HeightOffset.Path;
}
