using System;
using Xrcade.Settings;

namespace Xrcade.Sound;

/// <summary>Definitions and shared values of the "Sound" settings page.</summary>
public static class SoundSettings
{
    public static readonly ChoiceSetting Mode = new()
    {
        Path = "sound.mode",
        Label = "Game sound",
        Options = new[] { "Off", "Simple", "Room" },
        Default = (int)GameSoundMode.Simple,
    };

    public static readonly BoolSetting Mute = new()
    {
        Path = "sound.mute",
        Label = "Mute games",
        Default = false,
        Enabled = () => Mode.Value != (int)GameSoundMode.Off,
    };

    public static readonly FloatSetting Volume = new()
    {
        Path = "sound.volume",
        Label = "Volume",
        Min = 0f,
        Max = 100f,
        Step = 1f,
        Default = 100f,
        Unit = "%",
        Format = "0",
    };

    public static readonly FloatSetting Reach = new()
    {
        Path = "sound.reach",
        Label = "Hearing distance",
        Min = 1.5f,
        Max = 20f,
        Step = 0.5f,
        Default = 6f,
        Unit = "m",
        Format = "0.0",
    };

    public static readonly FloatSetting Delay = new()
    {
        Path = "sound.delay",
        Label = "Sound delay",
        Min = 0f,
        Max = 150f,
        Step = 5f,
        Default = 0f,
        Unit = "ms",
        Format = "0",
    };

    public static readonly BoolSetting PauseGames = new()
    {
        Path = "sound.pause_games",
        Label = "Pause games you walk away from (experimental)",
        Default = false,
    };

    public static readonly FloatSetting PauseAfter = new()
    {
        Path = "sound.pause_after",
        Label = "Pause after",
        Min = 5f,
        Max = 120f,
        Step = 1f,
        Default = 20f,
        Unit = "s",
        Format = "0",
        Enabled = () => PauseGames.Value,
    };

    public static readonly ChoiceSetting Room = new()
    {
        Path = "sound.room",
        Label = "Room",
        Options = new[] { "Off", "Small room", "Arcade", "Large hall" },
        Default = 2,
    };

    public static readonly FloatSetting Reverb = new()
    {
        Path = "sound.reverb",
        Label = "Reverb",
        Min = 0f,
        Max = 100f,
        Step = 1f,
        Default = 50f,
        Unit = "%",
        Format = "0",
    };

    public static readonly FloatSetting Bass = new()
    {
        Path = "sound.bass",
        Label = "Bass",
        Min = -6f,
        Max = 6f,
        Step = 1f,
        Default = 0f,
        Unit = "dB",
        Format = "+0;-0;0",
    };

    public static readonly FloatSetting Width = new()
    {
        Path = "sound.width",
        Label = "Speaker width",
        Min = 0f,
        Max = 100f,
        Step = 1f,
        Default = 100f,
        Unit = "%",
        Format = "0",
    };

    public static GameSoundMode ModeValue => (GameSoundMode)Math.Clamp(Mode.Value, 0, 2);
    public static bool Muted => Mute.Value;
    public static float VolumeScale => Math.Clamp(Volume.Value / 100f, 0f, 1f);
    public static float ReachMeters => Math.Clamp(Reach.Value, Reach.Min, Reach.Max);
    public static bool PauseGamesOn => PauseGames.Value;
    public static double PauseAfterSeconds => Math.Clamp(PauseAfter.Value, PauseAfter.Min, PauseAfter.Max);

    /// <summary>Overall game sound factor: the Volume slider and the Mute games switch.</summary>
    public static float OutputScale => ModeValue == GameSoundMode.Off ? 1f : Muted ? 0f : VolumeScale;
}
