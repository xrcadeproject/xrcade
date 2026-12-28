using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Godot;
using Xrcade.Serial;
using Xrcade.Settings;

namespace Xrcade.Cabinets;

/// <summary>
/// Which program a cabinet plays. The user picks it on the settings panel; the screen capture and the
/// cabinet's serial ports both follow it. Nothing is preset, so a new cabinet shows its idle picture
/// until a program is chosen.
/// </summary>
public sealed class GameProgram
{
    private const int MaxListed = 10;

    /// <summary>Windows' own programs that always own a window.</summary>
    private static readonly HashSet<string> SystemPrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        "ApplicationFrameHost", "explorer", "SystemSettings", "TextInputHost", "ShellExperienceHost", "SearchHost",
    };

    private static readonly int[] BaudRates = { 0, 9600, 19200, 38400, 57600, 115200, 230400, 460800, 921600 };

    private readonly TextSetting _setting;
    private readonly ChoiceSetting _baud;
    private readonly BoolSetting _englishNumbers;
    private GameNumberFormat _numberFormat;
    private readonly GameStart _start;
    private readonly GameResolution _resolution;

    /// <param name="section">Settings section of the cabinet, e.g. "ring".</param>
    /// <param name="englishNumbers">Default of the number format setting: true for games that misread their
    /// own files where Windows writes numbers with a decimal comma.</param>
    /// <param name="gameResolution">Size of the game's picture in its own pixels, zero for none.</param>
    /// <param name="minResolutionScale">Smallest factor of that size the player can choose.</param>
    public GameProgram(string section, bool englishNumbers = false, Vector2I gameResolution = default, float minResolutionScale = 0.1f)
    {
        _setting = new TextSetting
        {
            Path = section + ".game_program", Label = "Program", Placeholder = "None chosen",
            Suggestions = RunningPrograms, SuggestionsTitle = "Choose program",
            NoSuggestions = "No program with a window is running. Start the game first.",
            PickedText = "Restart the game if touch does not react",
        };
        _start = new GameStart(section, _setting);
        _baud = new ChoiceSetting
        {
            Path = section + ".experimental_baud_override", Label = "Serial port speed (experimental)",
            Options = BaudRates.Select(rate => rate == 0 ? "Off" : rate.ToString()).ToArray(), Default = 0,
            Hint = "Slows the game's serial ports to this rate. Off is the fastest.",
        };
        _englishNumbers = new BoolSetting
        {
            Path = section + ".english_numbers", Label = "English number format", Default = englishNumbers,
            Hint = "Stops games from freezing when Windows writes numbers with a decimal comma. Takes effect the next time the game starts.",
        };
        _resolution = new GameResolution(section, gameResolution, minResolutionScale);
    }

    /// <summary>Executable name, e.g. "game.exe". Empty: not chosen yet.</summary>
    public string Value => _setting.Value.Trim();

    /// <summary>The program chosen for a cabinet's settings section, empty when none is.</summary>
    public static string Of(string section) => Config.GetString(section + ".game_program", "").Trim();

    /// <summary>The baud rate override chosen for a cabinet's settings section, 0 for none.</summary>
    public static int BaudOverrideOf(string section) =>
        BaudRates[Math.Clamp(Config.GetInt(section + ".experimental_baud_override", 0), 0, BaudRates.Length - 1)];

    /// <summary>Starts and stops the game.</summary>
    public SettingDef PlayRow => _start.PlayRow;

    /// <summary>What is set once: the program and the file that starts it.</summary>
    public IEnumerable<SettingDef> SetupRows() => new[] { _setting, _start.FileRow }.Concat(_resolution.Rows);

    public SettingDef EnglishNumbersRow => _englishNumbers;
    public SettingDef BaudRow => _baud;

    /// <summary>Call every frame.</summary>
    public void Tick(double delta)
    {
        _start.Tick(delta);
        _resolution.Tick(delta, _start.Pid);
    }

    /// <summary>Points the capture node and the serial endpoints at the chosen program.</summary>
    public void Apply(Node capture, params SerialEndpoint[] endpoints)
    {
        string program = Value;
        if (capture != null && capture.Get("target").AsString() != program)
            capture.Set("target", program);
        ApplyNumberFormat(program);
        foreach (var endpoint in endpoints)
        {
            if (endpoint == null)
                continue;
            endpoint.GameProcess = program;
            endpoint.ExperimentalBaudOverride = BaudRates[_baud.Value];
        }
    }

    /// <summary>Call when the cabinet leaves the room.</summary>
    public void Release()
    {
        _numberFormat?.Dispose();
        _numberFormat = null;
    }

    private void ApplyNumberFormat(string program)
    {
        string exe = _englishNumbers.Value ? SerialHookNames.NormalizeExe(program) : "";
        if (exe == (_numberFormat?.Exe ?? ""))
            return;
        Release();
        if (exe.Length == 0)
            return;
        try { _numberFormat = new GameNumberFormat(exe); }
        catch (Exception e) { SerialLog.Warning($"{exe}: cannot set the number format: {e.Message}"); }
    }

    /// <summary>Programs with a window, newest first: a game that was just started is at the top.</summary>
    private static IReadOnlyList<(string Exe, string Title)> RunningPrograms()
    {
        var found = new List<(string Exe, string Title, DateTime Started)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == System.Environment.ProcessId || SystemPrograms.Contains(process.ProcessName)
                        || process.MainWindowHandle == IntPtr.Zero)
                        continue;
                    DateTime started;
                    try { started = process.StartTime; }
                    catch (Exception) { started = DateTime.MinValue; } // another user's or elevated process
                    found.Add((process.ProcessName + ".exe", process.MainWindowTitle ?? "", started));
                }
                catch (Exception) { } // it ended meanwhile
            }
        }
        return found.OrderByDescending(p => p.Started).DistinctBy(p => p.Exe, StringComparer.OrdinalIgnoreCase)
            .Take(MaxListed).Select(p => (p.Exe, p.Title)).ToList();
    }
}
