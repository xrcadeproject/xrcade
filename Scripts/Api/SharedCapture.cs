using System;
using System.Collections.Generic;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Settings;

namespace Xrcade.Api;

/// <summary>
/// One screen capture for all <see cref="GameScreen"/>s of a cabinet, because a game can only be
/// captured once. It follows the game the player chooses.
/// </summary>
internal sealed class SharedCapture
{
    private const string CaptureScript = "res://addons/gpu_capture/process_capture.gd";
    private static readonly Dictionary<(ulong Root, string Program), SharedCapture> InUse = new();

    /// <summary>The ProcessCapture node.</summary>
    public Node Node { get; }

    private readonly (ulong, string) _key;
    private readonly string _section, _override;
    private int _users;

    /// <summary>Null when the capture add-on is missing.</summary>
    public static SharedCapture Take(Node user, string programOverride)
    {
        var root = CabinetContext.RootOf(user) ?? user;
        var key = (root.GetInstanceId(), programOverride);
        if (!InUse.TryGetValue(key, out var capture))
        {
            if (GD.Load<GDScript>(CaptureScript)?.New().AsGodotObject() is not Node node)
                return null;
            InUse[key] = capture = new SharedCapture(key, root, node, programOverride);
        }
        capture._users++;
        return capture;
    }

    private SharedCapture((ulong, string) key, Node root, Node node, string programOverride)
    {
        (_key, Node, _override, _section) = (key, node, programOverride, CabinetContext.IdOf(root));
        node.Name = "SharedCapture";
        Follow("");
        Config.Changed += Follow;
        // The cabinet is still adding its own children.
        root.CallDeferred(Godot.Node.MethodName.AddChild, node, false, (int)Godot.Node.InternalMode.Back);
    }

    public void Return()
    {
        if (--_users > 0)
            return;
        InUse.Remove(_key);
        Config.Changed -= Follow;
        if (GodotObject.IsInstanceValid(Node))
            Node.QueueFree();
    }

    private void Follow(string path)
    {
        if (path.Length > 0 && !path.StartsWith(_section, StringComparison.Ordinal))
            return;
        Node.Set("target", _override.Length > 0 ? _override : _section.Length == 0 ? "" : GameProgram.Of(_section));
        Node.Set("target_fps_limit", CabinetSettings.FrameLimitOf(_section));
    }
}
