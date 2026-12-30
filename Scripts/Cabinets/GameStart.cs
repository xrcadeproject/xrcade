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
/// Starts and stops the game of a cabinet from the menu, so that nobody has to take the headset off. Only the player does that:
/// nothing here is open to packages, and <see cref="Packages.SettingSpec"/> reserves both settings.
/// </summary>
internal sealed class GameStart
{
    private const double LookSeconds = 1;
    /// <summary>Loaders and slow drives need a while until the game's program runs.</summary>
    private const ulong StartLimitMs = 60_000;

    private const string PickTitle = "Choose start file";

    private enum State { Stopped, Starting, Running, Stopping }

    private readonly string _section;
    private readonly TextSetting _program, _file;
    private State _state;
    private ulong _startedMs;
    private double _sinceLook = LookSeconds;
    private bool _looking;
    private event Action Changed;

    /// <summary>Pid of the running game, 0 when it does not run, is stopping or no program is chosen.</summary>
    public int Pid { get; private set; }

    /// <param name="program">The setting that says which program the game is.</param>
    public GameStart(string section, TextSetting program)
    {
        _section = section;
        _program = program;
        _file = new TextSetting
        {
            Path = section + ".start_file", Label = "Start file", Placeholder = "Automatic",
            Hint = "The file you start the game with, such as start.bat. Automatic looks for it around the game, once XRCade has seen the game run. Choose lists what it found and opens your folders.",
            Suggestions = () => Find().Select(f => (f, Path.GetDirectoryName(f))).ToList(), SuggestionName = Path.GetFileName,
            SuggestionsTitle = PickTitle, Browse = panel => Browse(panel, _ => { }),
            Problem = text => Unquoted(text) is { Length: > 0 } path ? GameStartFile.Problem(path) : "",
        };
    }

    private string Program => SerialHookNames.NormalizeExe(GameProgram.Of(_section));
    private string PathSetting => _section + ".game_path";

    /// <summary>Whether the game runs, with the button that starts or stops it.</summary>
    public SettingDef PlayRow => new CustomSetting { Build = BuildCard };
    public SettingDef FileRow => _file;

    /// <summary>Call every frame. Follows whether the game runs, and remembers where it is.</summary>
    public async void Tick(double delta)
    {
        _sinceLook += delta;
        if (_looking || _state == State.Stopping || _sinceLook < LookSeconds)
            return;
        _sinceLook = 0;
        string program = Program;
        if (program.Length == 0)
        {
            Pid = 0;
            SetState(State.Stopped);
            return;
        }
        _looking = true;
        try
        {
            Running running = await Task.Run(() => FindRunning(program));
            if (program != Program || _state == State.Stopping)
                return;
            if (running.Pid == 0)
            {
                Pid = 0;
                bool late = _state == State.Starting && Time.GetTicksMsec() - _startedMs > StartLimitMs;
                if (late)
                    SerialLog.Warning($"{program} does not run {StartLimitMs / 1000} s after its start file was opened");
                if (late || _state == State.Running)
                    SetState(State.Stopped);
                return;
            }
            Pid = running.Pid;
            SetState(State.Running);
            if (running.Folder.Length > 0)
                Config.Set(PathSetting, Path.Combine(running.Folder, program));
        }
        catch (Exception e) { SerialLog.Warning($"{program}: cannot tell whether it runs: {e.Message}"); }
        finally { _looking = false; }
    }

    /// <summary>The newest running copy of the program; a pid of 0 when it does not run. Empty folder: unknown.</summary>
    private static Running FindRunning(string program)
    {
        var running = SerialHookInjector.Find(new[] { program });
        if (running.Count == 0)
            return default;
        var newest = running.MaxBy(p => p.CreationTime);
        return new Running(newest.Pid, IoBoardProcesses.FolderOf(newest.Pid));
    }

    private readonly record struct Running(int Pid, string Folder);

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
        if (found.Count == 0)
        {
            Browse(panel, file => Open(file, panel));
            return;
        }
        panel?.ShowList(PickTitle, "", found.Select(f => (Path.GetFileName(f), Path.GetDirectoryName(f), (Action)(() =>
        {
            _file.Value = f;
            Open(f, panel);
        }))).Append(("Browse\u2026", "", () => Browse(panel, file => Open(file, panel)))).ToList());
    }

    /// <summary>Lets the player look for the start file in the folders of this PC. It begins where the last one is, or the game.</summary>
    private void Browse(SettingsPanel panel, Action<string> picked)
    {
        string chosen = Unquoted(_file.Value);
        panel?.ShowStartFiles(PickTitle, chosen, chosen.Length > 0 ? chosen : Config.GetString(PathSetting, ""), () => _file.Value = "", file =>
        {
            _file.Value = file;
            picked(file);
        });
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

    private static void AskToStop(SettingsPanel panel, Action stop) =>
        panel?.Ask("Stop game?", "What the game has not saved is lost.", "Stop", true, stop);

    private async void Stop(SettingsPanel panel)
    {
        if (_state != State.Running)
            return;
        int stoppedPid = Pid;
        if (stoppedPid > 0)
        {
            if (GodotObject.IsInstanceValid(GamePauses.Instance))
            {
                GamePauses.Instance.ContinueBeforeStop(_section, stoppedPid);
            }
            else
            {
                GamePause.Continue(stoppedPid);
                var wait = Stopwatch.StartNew();
                while (GamePause.IsPaused(stoppedPid) && wait.ElapsedMilliseconds < 2000)
                    System.Threading.Thread.Sleep(5);
            }
        }
        string program = Program;
        Pid = 0;
        SetState(State.Stopping);
        string problem = await Task.Run(() => GameStop.Run(program));
        // When it still runs, or another program was chosen meanwhile, the next look says so.
        SetState(problem.Length > 0 ? State.Running : State.Stopped);
        if (problem.Length == 0)
        {
            SerialLog.Info($"{program}: stopped from the menu");
            return;
        }
        SerialLog.Warning($"cannot stop {program}: {problem}");
        if (GodotObject.IsInstanceValid(panel))
            panel.Tell(problem);
    }

    private void SetState(State state)
    {
        if (_state == state)
            return;
        _state = state;
        Changed?.Invoke();
    }

    private static string Unquoted(string path) => path.Trim().Trim('"');

    private Control BuildCard()
    {
        const int pad = 24;
        // Two buttons: Smooth keeps the style a button had at first.
        static Button Make(string text, string style) => new Button
        {
            Text = text, ThemeTypeVariation = style, CustomMinimumSize = new Vector2(240, 84),
            FocusMode = Control.FocusModeEnum.None, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        }.Smooth();
        Button start = Make("Start game", VrTheme.AccentButton), stop = Make("Stop game", "");
        var icon = VrTheme.Icon(Icons.Power, 44);
        var title = new Label { ThemeTypeVariation = VrTheme.Title };
        var detail = new Label { ThemeTypeVariation = VrTheme.Hint, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        void Refresh()
        {
            string program = Program;
            bool chosen = program.Length > 0;
            title.Text = !chosen ? "No game chosen" : _state switch
            {
                State.Starting => "Starting", State.Running => "Running", State.Stopping => "Stopping", _ => "Off",
            };
            detail.Text = detail.TooltipText = program;
            detail.Visible = chosen;
            icon.AddThemeColorOverride("font_color", chosen && _state == State.Running ? VrTheme.Success : VrTheme.TextDim);
            bool stops = chosen && _state is State.Running or State.Stopping;
            start.Visible = !stops;
            start.Text = chosen ? "Start game" : "Choose game\u2026";
            start.Disabled = chosen && _state != State.Stopped;
            stop.Visible = stops;
            // Play lock: nothing should end the game by accident.
            stop.Disabled = _state != State.Running || PlayerSettings.Locked.Value;
        }
        void OnConfig(string path)
        {
            if (path == _section || path == _program.Path || path == PlayerSettings.Locked.Path || path == "player")
                Refresh();
        }
        start.TreeEntered += () => { Changed += Refresh; Config.Changed += OnConfig; Refresh(); };
        start.TreeExiting += () => { Changed -= Refresh; Config.Changed -= OnConfig; };
        start.Pressed += () =>
        {
            var panel = NodeFinder.FindParent<SettingsPanel>(start);
            if (Program.Length == 0)
                panel?.ShowSuggestions(_program);
            else
                OnPressed(panel);
        };
        stop.Pressed += () =>
        {
            var panel = NodeFinder.FindParent<SettingsPanel>(stop);
            AskToStop(panel, () => Stop(panel));
        };

        var texts = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center };
        texts.AddThemeConstantOverride("separation", 4);
        texts.AddChild(title);
        texts.AddChild(detail);
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        row.AddThemeConstantOverride("separation", 20);
        row.AddChild(icon);
        row.AddChild(texts);
        row.AddChild(start);
        row.AddChild(stop);
        var card = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        card.AddThemeStyleboxOverride("panel", VrTheme.Box(VrTheme.Raised, VrTheme.Hairline, VrTheme.RadiusLarge, pad, pad));
        card.AddChild(row);
        var inset = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        inset.AddThemeConstantOverride("margin_top", 12);
        inset.AddThemeConstantOverride("margin_bottom", 20);
        inset.AddChild(card);
        return inset;
    }
}
