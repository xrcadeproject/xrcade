using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Godot;

namespace Xrcade.Avatars;

/// <summary>Who looks at an avatar.</summary>
public enum AvatarView
{
    /// <summary>Everybody sees all of it.</summary>
    Other,
    /// <summary>The player wears it and sees it without its head, cameras see all of it.</summary>
    Own,
}

/// <summary>Turns avatar files into bodies while the game goes on.</summary>
public static class AvatarLoader
{
    // The order matters: materials and springs use what the main part of the format has prepared.
    private static readonly string[] Formats =
    {
        "1.0/VRMC_materials_mtoon", "1.0/VRMC_materials_hdr_emissiveMultiplier", "1.0/VRMC_springBone", "1.0/VRMC_node_constraint",
        "1.0/VRMC_vrm", "vrm_extension",
    };
    private const uint NamedSkinBinds = 16;
    private const int WithBothHeads = 3, WholeOnly = 0;

    private static readonly SemaphoreSlim OneAtATime = new(1);
    private static bool _ready;

    /// <summary>Loads a file. Call it on the main thread, it continues there. Null when it cannot be used.</summary>
    public static async Task<AvatarModel> Load(string path, AvatarView view)
    {
        if (!_ready)
        {
            _ready = true;
            foreach (string format in Formats)
                GltfDocument.RegisterGltfDocumentExtension((GltfDocumentExtension)GD.Load<GDScript>($"res://addons/vrm/{format}.gd").New().AsGodotObject(), true);
        }
        await OneAtATime.WaitAsync();
        try
        {
            var root = await Task.Run(() => Read(path, view));
            if (AvatarModel.From(root, view) is { } model)
                return model;
            root?.Free();
            AvatarStore.Log($"{Path.GetFileName(path)} has no usable body", true);
        }
        catch (Exception e)
        {
            AvatarStore.Log($"{Path.GetFileName(path)} cannot be loaded: {e.Message}", true);
        }
        finally
        {
            OneAtATime.Release();
        }
        return null;
    }

    private static Node Read(string path, AvatarView view)
    {
        // Checked again: the file may have changed on the disk.
        var file = AvatarFile.Read(File.ReadAllBytes(path));
        using var document = new GltfDocument();
        using var state = new GltfState { HandleBinaryImageMode = GltfState.HandleBinaryImageModeEnum.EmbedAsUncompressed };
        state.SetAdditionalData("vrm/head_hiding_method", view == AvatarView.Own ? WithBothHeads : WholeOnly);
        state.SetAdditionalData("vrm/first_person_layers", AvatarModel.OwnEyesLayer);
        state.SetAdditionalData("vrm/third_person_layers", GameCamera.CameraOnlyLayer);
        return document.AppendFromBuffer(file.ForEngine(), "", state, NamedSkinBinds) == Error.Ok ? document.GenerateScene(state) : null;
    }
}
