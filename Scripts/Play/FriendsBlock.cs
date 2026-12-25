using System;
using System.Linq;
using Godot;
using Xrcade.Settings;
using Xrcade.UI;

namespace Xrcade.Play;

/// <summary>The part of the "Play together" page for the room: opening or joining one, and who is in it.</summary>
public sealed partial class FriendsBlock : MarginContainer
{
    private const int RowHeight = 60, Gap = 8, WideButton = 176;
    private const float VolumeStep = 0.25f, LoudestPlayer = 2;
    private readonly PlayRoom _room;
    private readonly VBoxContainer _rows = new();
    private string _shown;
    private LockedRoom _asked;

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
        _asked = _room.Internet.Locked;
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
        if (net.Locked is { } locked && locked != _asked)
        {
            _asked = locked;
            // Not from inside of what the room does right now.
            Callable.From(() => AskPassword(locked)).CallDeferred();
        }
        // Rows stay in place while nothing changed: a button must not vanish under a finger.
        string now = $"{_room.IsWithFriends}|{_room.IsOpener}|{_room.IsShared}|{net.Code}|{net.Password}|{net.Problem}|{net.Reply.Length}|{net.AwaitsReply}|{_room.IsForEveryone}|{string.Join('|', _room.Players.Select(p => $"{p.Id} {p.Name} {p.Muted} {p.Volume}"))}";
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
            AddRow("Room for friends", ("Open", _room.OpenForFriends));
            AddRow("Join a room", ("Enter code\u2026", EnterCode));
            AddRow("Open rooms", ("Browse\u2026", Browse));
        }
        else if (_room.IsOpener)
        {
            if (net.Code.Length > 0)
            {
                AddRow($"Room code {InternetRooms.Pretty(net.Code)}", ("Copy", () => Copy(_room.SharedCode, net.Password.Length > 0 ? "Code and password copied" : "Room code copied")), ("Leave", _room.LeaveFriends));
                AddRow(net.Password.Length > 0 ? $"Password {RoomPassword.Pretty(net.Password)}" : "No password", (net.Password.Length > 0 ? "Change\u2026" : "Set\u2026", ChangePassword));
                AddRow(_room.IsForEveryone ? "In the list of open rooms" : "Only for friends", (_room.IsForEveryone ? "Hide" : "Open to all\u2026", ToggleEveryone));
            }
            else
            {
                AddRow(net.Problem.Length > 0 ? net.Problem : "Getting a room code\u2026", ("Leave", _room.LeaveFriends));
            }
            if (net.AwaitsReply)
                AddRow("Reply from your friend", ("Paste", () => Tell(net.TakeReply(OnScreenKeyboard.Clipboard()) is { Length: > 0 } wrong ? wrong : "Connecting\u2026")));
            else
                AddRow("Invitation without a code", ("Copy", () => net.Invite(text => Copy(text, "Invitation copied, send it to one friend"))));
        }
        else
        {
            if (net.Reply.Length > 0)
                AddRow("Reply for your friend", ("Copy", () => Copy(net.Reply, "Reply copied, send it back")), ("Leave", _room.LeaveFriends));
            else
                AddRow("Room of a friend", ("Leave", _room.LeaveFriends));
        }
        foreach (var player in _room.Players.ToArray())
            AddPlayer(player);
    }

    private void AddPlayer(Player player)
    {
        void Louder(float by)
        {
            player.Volume = Math.Clamp(player.Volume + by, 0, LoudestPlayer);
            Fill();
        }
        var row = AddRow(player.Name);
        row.AddChild(new Label { Text = $"{player.Volume * 100:0}%", HorizontalAlignment = HorizontalAlignment.Right, CustomMinimumSize = new Vector2(76, 0), SizeFlagsVertical = SizeFlags.Fill, VerticalAlignment = VerticalAlignment.Center });
        AddIcon(row, Icons.Minus, $"{player.Name} quieter", () => Louder(-VolumeStep));
        AddIcon(row, Icons.Plus, $"{player.Name} louder", () => Louder(VolumeStep));
        AddButton(row, player.Muted ? "Unmute" : "Mute", () => { player.Muted = !player.Muted; Fill(); });
        if (_room.IsOpener && _room.IsWithFriends)
            AddButton(row, "Send out", () => _room.SendOut(player));
    }

    // ---- joining --------------------------------------------------------------------

    /// <summary>One place for all ways in: the digits of a code, or a pasted code or invitation.</summary>
    private void EnterCode()
    {
        string typed = "";
        Panel()?.ShowKeyboard(new TextSetting
        {
            Label = "Room code", DigitsOnly = true, MaxLength = InternetRooms.CodeLength, Format = InternetRooms.Pretty, DoneText = "Join",
            Problem = code => code.Length == InternetRooms.CodeLength ? "" : " ",
            Pasted = text => JoinShared(text), Read = () => typed, Write = code => _room.JoinCode(code),
        });
    }

    /// <summary>Joins with what a friend copied. False when the text is only digits or nothing useful.</summary>
    private bool JoinShared(string text)
    {
        if (!RoomAddress.ReadShared(text, out string code, out string password, out string address))
        {
            if (Invitation.Read(text) == null)
                return false;
            Panel()?.CloseDialog();
            _room.JoinInvitation(text);
            return true;
        }
        Panel()?.CloseDialog();
        if (address == null || address == PlayRoom.RoomService)
            _room.JoinCodeAt(code, password, null);
        else
            Panel()?.Ask($"Join through {RoomAddress.Short(address)}?", "Your friend uses this room service. Whoever runs it can find out your IP address.",
                "Join", false, () => _room.JoinCodeAt(code, password, address));
        return true;
    }

    private void AskPassword(LockedRoom room)
    {
        if (!IsInsideTree())
            return;
        Panel()?.ShowKeyboard(new TextSetting
        {
            Label = room.Wrong ? "Wrong password, try again" : $"Password of room {InternetRooms.Pretty(room.Code)}", MaxLength = RoomPassword.Longest, DoneText = "Join",
            Problem = text => RoomPassword.Clean(text).Length < RoomPassword.Shortest ? " " : "",
            Read = () => "", Write = text => _room.JoinCodeAt(room.Code, RoomPassword.Clean(text), room.Address),
        });
    }

    private async void Browse()
    {
        Tell("Looking for rooms\u2026");
        var rooms = await _room.Internet.FindRooms();
        if (!IsInstanceValid(this) || !IsInsideTree() || _room.IsWithFriends)
            return;
        Tell("");
        Panel()?.ShowList("Open rooms", rooms == null ? "The list cannot be reached" : "Nobody has an open room at the moment",
            (rooms ?? Array.Empty<OpenRoom>()).Select(r => (r.Name, Describe(r), (Action)(() => AskJoin(r)))).ToList());
    }

    private static string Describe(OpenRoom room) =>
        string.Join(", ", room.Cabinets.Prepend(room.Players == 1 ? "1 player" : $"{room.Players} players").Concat(room.Locked ? new[] { "password" } : Array.Empty<string>()));

    private void AskJoin(OpenRoom room) => Panel()?.Ask($"Join the room of {room.Name}?",
        "You may not know the players there. They can find out your IP address.", "Join", false, () => _room.JoinCode(room.Code));

    // ---- the own room ---------------------------------------------------------------

    private void ChangePassword() => Panel()?.ShowKeyboard(new TextSetting
    {
        Label = "Room password", Placeholder = "No password", MaxLength = RoomPassword.Longest,
        Problem = text => text.Length == 0 ? "" : RoomPassword.ProblemOf(RoomPassword.Clean(text)),
        Generate = RoomPassword.Random, GenerateText = "Random", Read = () => _room.Password, Write = text => _room.Password = text,
    });

    private void ToggleEveryone()
    {
        if (_room.IsForEveryone)
            _room.ShowToEveryone(false);
        else
            Panel()?.Ask("Open the room to all?", "Strangers can join without a password, see your name, avatar and screens, and hear your microphone while it is on. "
                + "Players in a room connect directly, so they can find out each other's IP address.", "Open", false, () => _room.ShowToEveryone(true));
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

    // ---- rows -----------------------------------------------------------------------

    private SettingsPanel Panel() => NodeFinder.FindParent<SettingsPanel>(this);

    private void Tell(string message) => Panel()?.Tell(message);

    private HBoxContainer AddRow(string text, params (string Text, Action Run)[] actions)
    {
        var row = new HBoxContainer { CustomMinimumSize = new Vector2(0, RowHeight) };
        row.AddChild(new Label
        {
            Text = text, SizeFlagsHorizontal = SizeFlags.ExpandFill, VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsVertical = SizeFlags.Fill, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, TooltipText = text,
        });
        row.AddThemeConstantOverride("separation", Gap);
        foreach (var (action, run) in actions)
            AddButton(row, action, run);
        _rows.AddChild(row);
        return row;
    }

    private static Button AddButton(HBoxContainer row, string text, Action run, int width = WideButton)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(width, RowHeight), FocusMode = FocusModeEnum.None };
        button.Pressed += run;
        row.AddChild(button);
        return button;
    }

    private static void AddIcon(HBoxContainer row, string icon, string name, Action run)
    {
        var button = AddButton(row, icon, run, RowHeight);
        button.AddThemeFontOverride("font", VrTheme.IconFont);
        button.AddThemeFontSizeOverride("font_size", 32);
        button.AccessibilityName = button.TooltipText = name;
    }
}
