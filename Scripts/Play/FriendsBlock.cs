using System;
using System.Linq;
using Godot;
using Xrcade.Settings;

namespace Xrcade.Play;

/// <summary>The part of the "Play together" page for friends over the internet: opening a room and joining one.</summary>
public sealed partial class FriendsBlock : MarginContainer
{
    private const int RowHeight = 60, Gap = 8;
    private readonly PlayRoom _room;
    private readonly VBoxContainer _rows = new();
    private string _shown;

    public FriendsBlock() { }

    public FriendsBlock(PlayRoom room)
    {
        _room = room;
        // Clear of the lines above and below.
        AddThemeConstantOverride("margin_top", Gap);
        AddThemeConstantOverride("margin_bottom", Gap);
        _rows.AddThemeConstantOverride("separation", Gap);
        AddChild(_rows);
    }

    public override void _EnterTree()
    {
        if (_room == null)
            return;
        _room.FriendsChanged += Fill;
        _shown = null;
        Fill();
    }

    public override void _ExitTree()
    {
        if (_room != null)
            _room.FriendsChanged -= Fill;
    }

    private void Fill()
    {
        var net = _room.Internet;
        // Rows stay in place while nothing changed: a button must not vanish under a finger.
        string now = $"{_room.IsWithFriends}|{_room.IsOpener}|{_room.IsShared}|{net.Code}|{net.Problem}|{net.Reply.Length}|{net.AwaitsReply}|{_room.IsForEveryone}|{string.Join('|', _room.Players.Select(p => $"{p.Id} {p.Name} {p.Muted}"))}";
        if (now == _shown)
            return;
        _shown = now;
        foreach (var child in _rows.GetChildren())
        {
            _rows.RemoveChild(child);
            child.QueueFree();
        }
        if (!_room.IsWithFriends)
        {
            AddRow("Room for friends", "Open", _room.OpenForFriends);
            AddRow("Join with a code", "Enter\u2026", () => Panel()?.ShowNumberPad("Room code", InternetRooms.CodeLength, "Join", _room.JoinCode));
            AddRow("Join with a copied code or invitation", "Paste", () => JoinShared(DisplayServer.ClipboardGet()));
            AddRow("Open rooms", "Browse\u2026", Browse);
            AddPlayers();
            return;
        }
        AddRow("Room for friends", "Leave", _room.LeaveFriends);
        if (_room.IsOpener)
        {
            if (net.Problem.Length > 0)
                AddRow(net.Problem, null, null);
            else if (net.Code.Length == 0)
                AddRow("Getting a room code\u2026", null, null);
            else
                AddRow($"Room code {InternetRooms.Pretty(net.Code)}", "Copy", () => Copy(_room.SharedCode, "Room code copied"));
            if (net.Code.Length > 0)
                AddRow(_room.IsForEveryone ? "Everyone can join" : "Only for friends", _room.IsForEveryone ? "Hide" : "Open to all\u2026", ToggleEveryone);
            AddRow("Invitation for one friend", "Copy", () => net.Invite(text => Copy(text, "Invitation copied, send it to one friend")));
            if (net.AwaitsReply)
                AddRow("Reply from your friend", "Paste", () => Tell(net.TakeReply(DisplayServer.ClipboardGet()) is { Length: > 0 } wrong ? wrong : "Connecting\u2026"));
        }
        else if (net.Reply.Length > 0)
        {
            AddRow("Reply for your friend", "Copy", () => Copy(net.Reply, "Reply copied, send it back"));
        }
        AddPlayers();
    }

    private void AddPlayers()
    {
        foreach (var player in _room.Players.ToArray())
        {
            void Mute()
            {
                player.Muted = !player.Muted;
                Fill();
            }
            var mute = (player.Muted ? "Unmute" : "Mute", (Action)Mute);
            if (_room.IsOpener)
                AddRow(player.Name, mute, ("Send out", () => _room.SendOut(player)));
            else
                AddRow(player.Name, mute);
        }
    }

    private void ToggleEveryone()
    {
        if (_room.IsForEveryone)
            _room.ShowToEveryone(false);
        else
            Panel()?.Ask("Open the room to all?", "Strangers can see your name, avatar and screens, and hear your microphone while it is on. "
                + "Players in a room connect directly, so they can find out each other's IP address.", "Open", false, () => _room.ShowToEveryone(true));
    }

    private async void Browse()
    {
        Tell("Looking for rooms\u2026");
        var rooms = await _room.Internet.FindRooms();
        if (!IsInstanceValid(this) || !IsInsideTree() || _room.IsWithFriends)
            return;
        Tell("");
        Panel()?.ShowList("Open rooms", rooms == null ? "The list cannot be reached" : "Nobody has an open room at the moment",
            (rooms ?? Array.Empty<OpenRoom>()).Select(r => (r.Name, string.Join(", ", r.Cabinets.Prepend(r.Players == 1 ? "1 player" : $"{r.Players} players")),
                (Action)(() => AskJoin(r)))).ToList());
    }

    private void AskJoin(OpenRoom room) => Panel()?.Ask($"Join the room of {room.Name}?",
        "You may not know the players there. They can find out your IP address.", "Join", false, () => _room.JoinCode(room.Code));

    private void JoinShared(string text)
    {
        if (!RoomAddress.ReadShared(text, out string code, out string address))
            _room.JoinInvitation(text);
        else if (address == null || address == PlayRoom.RoomService)
            _room.JoinCode(code);
        else
            Panel()?.Ask($"Join through {RoomAddress.Short(address)}?", "Your friend uses this room service. Whoever runs it can find out your IP address.",
                "Join", false, () => _room.JoinCodeAt(code, address));
    }

    private void Copy(string text, string done)
    {
        if (string.IsNullOrEmpty(text))
        {
            Tell("The invitation could not be made");
            return;
        }
        DisplayServer.ClipboardSet(text);
        Tell(done);
    }

    private SettingsPanel Panel() => NodeFinder.FindParent<SettingsPanel>(this);

    private void Tell(string message) => Panel()?.Tell(message);

    private void AddRow(string text, string action, Action run)
    {
        if (action == null)
            AddRow(text);
        else
            AddRow(text, (action, run));
    }

    private void AddRow(string text, params (string Text, Action Run)[] actions)
    {
        var row = new HBoxContainer { CustomMinimumSize = new Vector2(0, RowHeight) };
        row.AddChild(new Label
        {
            Text = text, SizeFlagsHorizontal = SizeFlags.ExpandFill, VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsVertical = SizeFlags.Fill, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, TooltipText = text,
        });
        row.AddThemeConstantOverride("separation", Gap);
        foreach (var (action, run) in actions)
        {
            var button = new Button { Text = action, CustomMinimumSize = new Vector2(160, RowHeight) };
            button.Pressed += run;
            row.AddChild(button);
        }
        _rows.AddChild(row);
    }
}
