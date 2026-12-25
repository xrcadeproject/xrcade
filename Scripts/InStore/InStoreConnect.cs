using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Play;
using Xrcade.Settings;

namespace Xrcade.InStore;

/// <summary>
/// Autoload "InStoreConnect": the machines of all players in the room, as if they stood in one store. Each
/// game finds the others by itself. It knows no game: every cabinet with a game that plays with other
/// machines on its local network can use it.
/// </summary>
public partial class InStoreConnect : Node
{
    private const string Channel = "store";
    private const double ProgramSeconds = 2;

    private static readonly BoolSetting Setting = new()
    {
        Path = "play.in_store", Label = "In-store connect", Default = true,
        Hint = "For players who run the game on their own PC: the games find each other like machines in one store. "
            + "In the test menu of the game, switch on linking and choose one machine as the main one, if it has these settings.",
    };

    private sealed class Linked
    {
        public string Cabinet;
        public GameFinder.Found Game;
        public GameRelay Relay;
        public int Shown;
    }

    public static InStoreConnect Instance { get; private set; }

    private readonly List<Linked> _games = new();
    private readonly Dictionary<string, Node> _claims = new();
    private readonly HashSet<GamePort> _ports = new();
    private PlayRoom _room;
    private GameFinder _finder;
    private double _sincePrograms = ProgramSeconds;
    private Label _status;

    /// <summary>For tests and scripts: players whose game is linked with the one at this cabinet.</summary>
    public int LinkedCount(string cabinet) => _games.FirstOrDefault(g => g.Cabinet == cabinet)?.Relay.Players.Count() ?? 0;

    /// <summary>
    /// An add-on that links the game at a cabinet in its own way takes the cabinet for itself. In-store connect
    /// leaves its game alone until <see cref="Release"/>, or until <paramref name="by"/> leaves the scene tree.
    /// </summary>
    public void Claim(string cabinet, Node by)
    {
        _claims[cabinet] = by;
        // Not in two seconds: a game that has just started would still get the hook.
        WatchPrograms();
    }

    public void Release(string cabinet, Node by)
    {
        if (_claims.GetValueOrDefault(cabinet) == by && _claims.Remove(cabinet))
            WatchPrograms();
    }

    public bool IsClaimed(string cabinet) => _claims.TryGetValue(cabinet, out var by) && IsInstanceValid(by) && by.IsInsideTree();

    private void WatchPrograms()
    {
        _sincePrograms = 0;
        _finder?.Watch(CabinetRegistry.All.Where(c => !IsClaimed(c.Id)).Select(c => GameProgram.Of(c.Id)));
    }

    public override void _EnterTree() => Instance = this;

    public override void _Ready()
    {
        // Right after the room has taken what arrived.
        ProcessPriority = -190;
        ProcessMode = ProcessModeEnum.Always;
        _room = PlayRoom.Instance;
        if (_room == null)
        {
            SetProcess(false);
            return;
        }
        _room.AddSettings(() => new SettingDef[] { Setting, new CustomSetting { Build = BuildStatus } });
        _room.AddOnReceived += OnReceived;
        _room.PlayerJoined += OnJoined;
        _room.PlayerLeft += OnLeft;
        Config.Changed += OnConfig;
        Restart();
    }

    public override void _ExitTree()
    {
        if (_room == null)
            return;
        _room.AddOnReceived -= OnReceived;
        _room.PlayerJoined -= OnJoined;
        _room.PlayerLeft -= OnLeft;
        Config.Changed -= OnConfig;
        Stop();
    }

    private void OnConfig(string path)
    {
        if (path is "play" || path == Setting.Path)
            Restart();
    }

    private void Restart()
    {
        if (Setting.Value == (_finder != null))
            return;
        if (!Setting.Value)
        {
            Stop();
            return;
        }
        // The DLL lies on the disk: next to an exported XRCade, or in the project.
        string dll = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? "", GameFinder.DllFileName);
        if (!File.Exists(dll))
            dll = ProjectSettings.GlobalizePath("res://native/relay_hook/bin/" + GameFinder.DllFileName);
        if (!File.Exists(dll))
        {
            Log($"{GameFinder.DllFileName} is missing", true);
            return;
        }
        // Two games on one PC, for trying things out.
        bool alone = OS.GetEnvironment("XRCADE_RELAY_ALONE") == "1";
        _finder = new GameFinder(dll, Machine(), alone, Log);
        _sincePrograms = ProgramSeconds;
    }

    private static ushort Machine()
    {
        int machine = Config.GetInt("play.machine", 0);
        if (machine is < 1 or > 65533)
            Config.Set("play.machine", machine = Random.Shared.Next(1, 65534));
        return (ushort)machine;
    }

    private void Stop()
    {
        foreach (var game in _games)
            game.Relay.Dispose();
        _games.Clear();
        _finder?.Dispose();
        _finder = null;
        ShowStatus();
    }

    public override void _Process(double delta)
    {
        if (_finder == null)
            return;
        if ((_sincePrograms += delta) >= ProgramSeconds)
            WatchPrograms();
        FollowGames();
        foreach (var game in _games)
        {
            if (_room.IsShared)
                game.Game.Block.Beat();
            if (game.Game.Block.TryReadPorts(_ports))
                game.Relay.SetPorts(_ports);
            game.Relay.Update();
            int players = game.Relay.Players.Count();
            if (players == game.Shown)
                continue;
            if (players > game.Shown)
                Log($"{game.Cabinet}: linked with {Names(game)}");
            game.Shown = players;
            ShowStatus();
        }
    }

    private void FollowGames()
    {
        var running = _finder.Games;
        for (int i = _games.Count - 1; i >= 0; i--)
        {
            if (running.Any(r => ReferenceEquals(r, _games[i].Game)) && !IsClaimed(_games[i].Cabinet))
                continue;
            // The others take its ports away.
            _games[i].Relay.SetPorts(Array.Empty<GamePort>());
            _games[i].Relay.Dispose();
            _games.RemoveAt(i);
            ShowStatus();
        }
        foreach (var found in running)
        {
            if (_games.Any(g => ReferenceEquals(g.Game, found)))
                continue;
            string cabinet = CabinetRegistry.All.FirstOrDefault(c => !IsClaimed(c.Id) && Serial.SerialHookNames.NormalizeExe(GameProgram.Of(c.Id)) == found.Program)?.Id;
            if (cabinet == null)
                continue;
            var game = new Linked { Cabinet = cabinet, Game = found };
            game.Relay = new GameRelay(found.Block.Machine, (to, reliable, write) => _room.SendAddOn(Channel, to, reliable, w =>
            {
                w.Write(cabinet);
                write(w);
            }), text => Log(text, true));
            _games.Add(game);
            // Players who came before the game was started have told about theirs already: ask by telling them.
            game.Relay.Introduce(0);
            ShowStatus();
        }
    }

    private void OnReceived(Player player, string addOn, BinaryReader from)
    {
        if (addOn != Channel)
            return;
        string cabinet = from.ReadString();
        _games.FirstOrDefault(g => g.Cabinet == cabinet)?.Relay.Take(player.Id, from);
    }

    private void OnJoined(Player player)
    {
        foreach (var game in _games)
            game.Relay.Introduce(player.Id);
    }

    private void OnLeft(Player player)
    {
        foreach (var game in _games)
            game.Relay.Remove(player.Id);
    }

    private Control BuildStatus()
    {
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(0, 56), VerticalAlignment = VerticalAlignment.Center };
        ShowStatus();
        return _status;
    }

    private void ShowStatus()
    {
        if (_status == null || !IsInstanceValid(_status))
            return;
        _status.Text = _finder == null ? "Games are not linked"
            : _games.Count == 0 ? "No game to link on this PC"
            : string.Join('\n', _games.Select(g => $"{CabinetRegistry.Find(g.Cabinet)?.DisplayName ?? g.Cabinet}: {StateOf(g)}"));
    }

    private string StateOf(Linked game) => game.Game.Late ? "restart the game"
        : game.Relay.SameNumber ? "another player has the same machine number, reset this page"
        : game.Shown == 0 ? "no other machine yet"
        : "linked with " + Names(game);

    private string Names(Linked game)
    {
        var linked = game.Relay.Players.ToHashSet();
        return string.Join(", ", _room.Players.Where(p => linked.Contains(p.Id)).Select(p => p.Name));
    }

    private static void Log(string message, bool warning = false)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [InStore] {message}";
        if (warning)
            GD.PushWarning(line);
        else
            GD.Print(line);
    }

}
