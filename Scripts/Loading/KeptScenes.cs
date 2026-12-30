using System.Collections.Generic;
using Godot;

namespace Xrcade.Loading;

/// <summary>
/// Keeps every loaded room and cabinet scene until XRCade closes. Their sub-resources with C# scripts
/// (ports, light looks, layer rules) stay in the engine's cache until the garbage collector has run;
/// loading such a scene again in that time ends the program ("gchandle.is_released()").
/// </summary>
public static class KeptScenes
{
    private static readonly HashSet<Resource> Scenes = new();

    public static T Keep<T>(T scene) where T : Resource
    {
        if (scene != null)
            Scenes.Add(scene);
        return scene;
    }

    internal static void Release()
    {
        foreach (Resource scene in Scenes)
            scene.Dispose();
        Scenes.Clear();
    }
}
