using System;
using Godot;
using Xrcade.Settings;

namespace Xrcade.Api;

public partial class XRCadeApi
{
    /// <summary>The room or its look changed: another world, its brightness, its colours. For pictures taken of the room.</summary>
    [Signal] public delegate void room_changedEventHandler();

    private const string RoomSection = "world";

    private void WatchRoom(bool watch)
    {
        Config.Changed -= OnRoomSetting;
        if (watch)
            Config.Changed += OnRoomSetting;
    }

    private void OnRoomSetting(string path)
    {
        if (path.StartsWith(RoomSection, StringComparison.Ordinal))
            EmitSignal(SignalName.room_changed);
    }
}
