using Godot;

namespace Xrcade.Settings;

internal static class NodeFinder
{
    /// <summary>Nearest parent of type T, or null.</summary>
    public static T FindParent<T>(Node node) where T : class
    {
        for (node = node?.GetParent(); node != null; node = node.GetParent())
        {
            if (node is T hit)
                return hit;
        }
        return null;
    }

    /// <summary>First node of type T under root (depth first), or null.</summary>
    public static T FindFirst<T>(Node root) where T : class
    {
        if (root == null)
            return null;
        if (root is T hit)
            return hit;
        foreach (Node child in root.GetChildren())
        {
            var found = FindFirst<T>(child);
            if (found != null)
                return found;
        }
        return null;
    }
}
