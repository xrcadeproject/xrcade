using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Settings;

namespace Xrcade.Api;

/// <summary>
/// The settings of an imported room, shown on the "World" page of the settings panel. The creator adds
/// them in the manifest, in the inspector (<see cref="PackageSettings.Settings"/>) or from GDScript
/// (<c>AddBool</c> and the others, in _ready). Values are stored as <c>rooms.&lt;room id&gt;.&lt;name&gt;</c>.
/// A room with settings in its manifest and without this node gets one when it is loaded.
/// </summary>
[GlobalClass]
public partial class RoomSettings : PackageSettings
{
    /// <summary>Room id when the scene runs on its own, outside of XRCade's room.</summary>
    private const string TestId = "room_test";

    /// <summary>The settings node of the room that contains a node, or null.</summary>
    public static RoomSettings Of(Node node) => NodeFinder.FindFirst<RoomSettings>(CabinetContext.RoomOf(node) ?? node.Owner);

    internal IEnumerable<SettingDef> Rows => Own.Select(o => o.Row);

    internal static string SectionOf(string roomId) => "rooms." + roomId;

    public override void _EnterTree()
    {
        string id = CabinetContext.RoomOf(this)?.GetMeta(CabinetContext.RoomMeta).AsString() ?? TestId;
        Open(SectionOf(id), id);
    }
}
