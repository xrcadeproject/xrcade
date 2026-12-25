using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Xrcade.IoBoard;
using Xrcade.Serial;
using Xrcade.Settings;
using Xrcade.UI;

namespace Xrcade.Cabinets;

/// <summary>
/// Starts the game of a cabinet from the menu, so that nobody has to take the headset off. Only the player does that:
/// nothing here is open to packages, and <see cref="Packages.SettingSpec"/> reserves both settings.
/// </summary>
internal sealed class GameStart
{
    private const double LookSeconds = 1;
    /// <summary>Loaders and slow drives need a while until the game's program runs.</summary>
    private const ulong StartLimitMs = 60_000;

    private enum State { Stopped, Starting, Running }

    private readonly string _section;
    private readonly TextSetting _file;
    private State _state;
    private ulong _startedMs;
    private double _sinceLook = LookSeconds;
    private bool _looking;
    private event Action Changed;

    public GameStart(string section)
    {
        _section = section;
        _file = new TextSetting
        {
            Path = section + ".start_file", Label = "Start file", Placeholder = "Automatic",
            Hint = "The file you start the game with, such as start.bat. Automatic looks for it around the game, once XRCade has seen the game run.",
            Suggestions = () => Find().Select(f => (f, Path.GetDirectoryName(f))).ToList(), SuggestionName = Path.GetFileName,
            SuggestionsTitle = "Choose start file", NoSuggestions = "No start file found. Start the game once from Windows, then it is listed here.",
            Problem = text => Unquoted(text) is { Length: > 0 } path ? GameStartFile.Problem(path) : "",
        };
    }

    private string Program => SerialHookNames.NormalizeExe(GameProgram.Of(_section));
    private string PathSetting => _section + ".game_path";

    public IEnumerable<SettingDef> Rows() => new SettingDef[] { new CustomSetting { Build = BuildRow }, _file };

    /// <summary>Call every frame. Follows whether the game runs, and remembers where it is.</summary>
    public async void Tick(double delta)
    {
        _sinceLook += delta;
        if (_looking || _sinceLook < LookSeconds)
            return;
        _sinceLook = 0;
        string program = Program;
        if (program.Length == 0)
        {
            SetState(State.Stopped);
            return;
        }
        _looking = true;
        try
        {
            string folder = await Task.Run(() => FolderOfRunning(program));
            if (program != Program)
                return;
            if (folder == null)
            {
                bool late = _state == State.Starting && Time.GetTicksMsec() - _startedMs > StartLimitMs;
                if (late)
                    SerialLog.Warning($"{program} does not run {StartLimitMs / 1000} s after its start file was opened");
                if (late || _state == State.Running)
                    SetState(State.Stopped);
                return;
            }
            SetState(State.Running);
            if (folder.Length > 0)
                Config.Set(PathSetting, Path.Combine(folder, program));
        }
        catch (Exception e) { SerialLog.Warning($"{program}: cannot tell whether it runs: {e.Message}"); }
        finally { _looking = false; }
    }

    /// <summary>Null: it does not run. Empty: its folder is unknown.</summary>
    private static string FolderOfRunning(string program)
    {
        var running = SerialHookInjector.Find(new[] { program });
        return running.Count == 0 ? null : IoBoardProcesses.FolderOf(running.MaxBy(p => p.CreationTime).Pid);
    }

    /// <summary>Start files of the chosen game, none before XRCade has seen it run.</summary>
    private IReadOnlyList<string> Find()
    {
        string path = Config.GetString(PathSetting, "");
        // Another program was chosen since.
        if (path.Length == 0 || SerialHookNames.NormalizeExe(path) != Program)
            return Array.Empty<string>();
        try { return GameStartFile.Find(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return Array.Empty<string>(); }
    }

    private void OnPressed(SettingsPanel panel)
    {
        string chosen = Unquoted(_file.Value);
        if (chosen.Length > 0)
        {
            Open(chosen, panel);
            return;
        }
        var found = Find();
        if (found.Count == 1)
        {
            Open(found[0], panel);
            return;
        }
        panel?.ShowList(_file.SuggestionsTitle, _file.NoSuggestions, found.Select(f => (Path.GetFileName(f), Path.GetDirectoryName(f), (Action)(() =>
        {
            _file.Value = f;
            Open(f, panel);
        }))).ToList());
    }

    private async void Open(string file, SettingsPanel panel)
    {
        if (_state != State.Stopped)
            return;
        string problem = GameStartFile.Problem(file);
        if (problem.Length == 0)
        {
            _startedMs = Time.GetTicksMsec();
            SetState(State.Starting);
            // Windows may ask something first. That must not stop the picture in the headset.
            problem = await Task.Run(() => Run(file));
            if (problem.Length == 0)
            {
                SerialLog.Info($"{Program}: opened its start file {file}");
                return;
            }
            SetState(State.Stopped);
        }
        SerialLog.Warning($"cannot open the start file {file}: {problem}");
        if (GodotObject.IsInstanceValid(panel))
            panel.Tell(problem);
    }

    private static string Run(string file)
    {
        try
        {
            using var process = Process.Start(GameStartFile.Prepare(file));
            return "";
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException) { return e.Message; }
    }

    private void SetState(State state)
    {
        if (_state == state)
            return;
        _state = state;
        Changed?.Invoke();
    }

    private static string Unquoted(string path) => path.Trim().Trim('"');

    private Control BuildRow()
    {
        var button = new Button { CustomMinimumSize = new Vector2(200, 60), FocusMode = Control.FocusModeEnum.None, ThemeTypeVariation = VrTheme.AccentButton }.Smooth();
        void Refresh()
        {
            button.Text = _state switch { State.Starting => "Starting", State.Running => "Running", _ => "Start game" };
            button.Disabled = _state != State.Stopped || Program.Length == 0;
        }
        void OnConfig(string path)
        {
            if (path == _section || path == _section + ".game_program")
                Refresh();
        }
        button.TreeEntered += () => { Changed += Refresh; Config.Changed += OnConfig; Refresh(); };
        button.TreeExiting += () => { Changed -= Refresh; Config.Changed -= OnConfig; };
        button.Pressed += () => OnPressed(NodeFinder.FindParent<SettingsPanel>(button));
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        row.AddChild(new Label { Text = "Game", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        row.AddChild(button);
        var inset = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        inset.AddThemeConstantOverride("margin_top", 9);
        inset.AddThemeConstantOverride("margin_bottom", 9);
        inset.AddChild(row);
        return inset;
    }
}
