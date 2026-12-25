using System;
using Godot;

namespace Xrcade.Api;

/// <summary>
/// Autoload "AddOns": starts what is installed below <c>res://addons</c> and has a scene named
/// <c>xrcade_addon.tscn</c>. An add-on can use the whole project, see docs/playing-together.md.
/// </summary>
public partial class AddOns : Node
{
    private const string Folder = "res://addons", SceneFile = "xrcade_addon.tscn";

    public override void _Ready()
    {
        foreach (string name in DirAccess.GetDirectoriesAt(Folder))
        {
            string path = $"{Folder}/{name}/{SceneFile}";
            if (!ResourceLoader.Exists(path))
                continue;
            if (ResourceLoader.Load<PackedScene>(path)?.Instantiate() is not { } addOn)
            {
                GD.PushWarning($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [AddOns] {name} cannot be started");
                continue;
            }
            addOn.Name = name;
            AddChild(addOn);
            GD.Print($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [AddOns] {name} started");
        }
    }
}
