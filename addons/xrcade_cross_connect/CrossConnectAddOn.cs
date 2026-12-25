using System;
using System.IO;
using System.Linq;
using Godot;
using MaiCrossConnect;
using Xrcade.Cabinets;
using Xrcade.InStore;
using Xrcade.Play;
using Xrcade.Settings;

namespace Xrcade.CrossConnect;

/// <summary>
/// Two players at one MaiDXR machine, each with the game on their own PC. The messages of the two games go
/// through the room that XRCade has open. Started by XRCade's "AddOns" autoload.
/// </summary>
public partial class CrossConnectAddOn : Node
{
    private const string Channel = "cross", Cabinet = "washer", Dll = "mai_cross_hook.dll";
    private const double ProgramSeconds = 2;

    private static readonly BoolSetting Together = new()
    {
        Path = "play.cross_connect", Label = "Mai cross connect", Default = false,
        Hint = "Each player runs the game on their own PC and logs in there. The other player stands at the second half for the "
            + "whole visit. Your PC judges only you.",
    };

    private PlayRoom _room;
    private GameLink _link;
    private Label _status;
    private string _shown;
    private double _sinceProgram = ProgramSeconds;

    /// <summary>For tests: the game runs with the mod.</summary>
    public bool GameRuns => _link is { Running: true };

    public override void _Ready()
    {
        ProcessPriority = -190; // right after the room has taken what arrived
        ProcessMode = ProcessModeEnum.Always;
        _room = PlayRoom.Instance;
        if (_room == null)
        {
            SetProcess(false);
            return;
        }
        _room.AddSettings(() => new SettingDef[] { Together, new CustomSetting { Build = BuildStatus } });
        _room.AddOnReceived += OnReceived;
        _room.PlayerLeft += OnLeft;
        Config.Changed += OnConfig;
        Restart();
    }

    public override void _ExitTree()
    {
        if (_room == null)
            return;
        _room.AddOnReceived -= OnReceived;
        _room.PlayerLeft -= OnLeft;
        Config.Changed -= OnConfig;
        _link?.Dispose();
    }

    private void OnConfig(string path)
    {
        if (path == "play" || path == Together.Path)
            Restart();
    }

    private Control BuildStatus()
    {
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(0, 56), VerticalAlignment = VerticalAlignment.Center };
        _shown = null;
        ShowStatus();
        return _status;
    }

    private void ShowStatus()
    {
        if (_status == null || !IsInstanceValid(_status))
            return;
        _status.Visible = _link != null;
        string text = _link == null ? "" : !_room.IsShared && !_link.Running ? "No other player in the room"
            : !_link.Running ? "Waiting for the MaiDXR game" : _link.State.Length == 0 ? "Game starting" : _link.State;
        if (text != _shown)
            _status.Text = _shown = text;
    }

    private void Restart()
    {
        if (Together.Value == (_link != null))
            return;
        if (!Together.Value)
        {
            _link.Dispose();
            _link = null;
            InStoreConnect.Instance?.Release(Cabinet, this);
            return;
        }
        // The files lie on the disk: next to an exported XRCade, or in the project.
        string dll = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath()) ?? "", "xrcade_cross_connect", Dll);
        if (!File.Exists(dll))
            dll = ProjectSettings.GlobalizePath("res://addons/xrcade_cross_connect/game/" + Dll);
        if (!File.Exists(dll))
        {
            Log(Dll + " is missing");
            return;
        }
        _link = new GameLink(dll, Log);
        // Both would link the same game, each in its own way.
        InStoreConnect.Instance?.Claim(Cabinet, this);
        _sinceProgram = ProgramSeconds;
    }

    public override void _Process(double delta)
    {
        ShowStatus();
        if (_link == null)
            return;
        if ((_sinceProgram += delta) >= ProgramSeconds)
        {
            _sinceProgram = 0;
            // Without other players the game stays as it is.
            _link.Program = _room.IsShared || _link.Running ? GameProgram.Of(Cabinet) : "";
        }
        _link.Update((player, reliable, data) => _room.SendAddOn(Channel, player, reliable, w => w.Write(data)));
    }

    private void OnReceived(Player player, string addOn, BinaryReader from)
    {
        if (addOn == Channel)
            _link?.Take(player.Id, from.ReadBytes((int)(from.BaseStream.Length - from.BaseStream.Position)));
    }

    private void OnLeft(Player player) => _link?.Left(player.Id);

    private static void Log(string text) => GD.Print($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [CrossConnect] {text}");
}
