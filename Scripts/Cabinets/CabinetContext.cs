using Godot;
using Xrcade.Packages;

namespace Xrcade.Cabinets;

/// <summary>
/// Tells a node which cabinet it belongs to. <see cref="CabinetLoader"/> marks the root of every cabinet,
/// so parts of a cabinet need no settings script or fixed id to find their game.
/// </summary>
public static class CabinetContext
{
    private const string IdMeta = "xrcade_cabinet_id";

    /// <summary>Call before the cabinet enters the tree.</summary>
    public static void Mark(Node cabinetRoot, string cabinetId) => cabinetRoot.SetMeta(IdMeta, cabinetId);

    /// <summary>Root of the cabinet that contains <paramref name="node"/>, null outside of one.</summary>
    public static Node RootOf(Node node)
    {
        for (; node != null; node = node.GetParent())
        {
            if (node.HasMeta(IdMeta))
                return node;
            // A creator runs the cabinet's scene on its own from the editor.
            if (node.SceneFilePath.Length > 0 && PackageStore.LocalIdOf(node.SceneFilePath, PackageKind.Cabinet) is { Length: > 0 } id)
            {
                Mark(node, id);
                return node;
            }
        }
        return null;
    }

    /// <summary>Id of the cabinet, which is also its settings section. Empty outside of one.</summary>
    public static string IdOf(Node node) => RootOf(node)?.GetMeta(IdMeta).AsString() ?? "";

    internal const string RoomMeta = "xrcade_room_id";

    /// <summary>Marks the root of a room, for its settings and its lines in the log.</summary>
    public static void MarkRoom(Node roomRoot, string roomId) => roomRoot.SetMeta(RoomMeta, roomId);

    /// <summary>Root of the room that contains <paramref name="node"/>, null outside of one.</summary>
    public static Node RoomOf(Node node)
    {
        for (; node != null; node = node.GetParent())
        {
            if (node.HasMeta(RoomMeta))
                return node;
            // A creator runs the room's scene on its own from the editor.
            if (node.SceneFilePath.Length > 0 && PackageStore.LocalIdOf(node.SceneFilePath, PackageKind.Room) is { Length: > 0 } id)
            {
                MarkRoom(node, id);
                return node;
            }
        }
        return null;
    }

    /// <summary>Id of the cabinet or room that contains <paramref name="node"/>, "" outside of both.</summary>
    public static string OwnerIdOf(Node node)
    {
        for (; node != null; node = node.GetParent())
        {
            foreach (string meta in new[] { IdMeta, RoomMeta })
            {
                if (node.HasMeta(meta))
                    return node.GetMeta(meta).AsString();
            }
        }
        return "";
    }

    /// <summary>Executable name of the game chosen for the cabinet, e.g. "game.exe". Empty: none.</summary>
    public static string ProgramOf(Node node)
    {
        string id = IdOf(node);
        return id.Length == 0 ? "" : GameProgram.Of(id);
    }
}
