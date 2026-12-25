using System;
using Godot;
using Xrcade.Settings;

namespace Xrcade.Api;

public partial class XRCadeApi
{
    /// <summary>Another room was loaded, or the brightness or colours of this one changed. For pictures taken of the room.</summary>
    [Signal] public delegate void room_changedEventHandler(string room_id);

    private const string LookSection = "world.", RoomsSection = "rooms.";
    private string _room = "";

    internal void RoomChanged(string id)
    {
        _room = id;
        EmitSignal(SignalName.room_changed, id);
    }

    private void WatchRoom(bool watch)
    {
        Config.Changed -= OnRoomSetting;
        if (watch)
            Config.Changed += OnRoomSetting;
    }

    private void OnRoomSetting(string path)
    {
        // Another room announces itself once it is loaded.
        if (path == Xrcade.Worlds.WorldSelection.SettingPath)
            return;
        if (path.StartsWith(LookSection, StringComparison.Ordinal) || path.StartsWith($"{RoomsSection}{_room}.", StringComparison.Ordinal))
            EmitSignal(SignalName.room_changed, _room);
    }
}
