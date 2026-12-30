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
    private static bool _formatsRequested;
    private static int _formatsRegistered;

    /// <summary>Loads a file. Call it on the main thread, it continues there. Null when it cannot be used.</summary>
    public static async Task<AvatarModel> Load(string path, AvatarView view)
    {
        EnsureFormats();
        try
        {
            var root = await ReadSerialized(path, view);
            if (AvatarModel.From(root, view) is { } model)
                return model;
            root?.Free();
            AvatarStore.Log($"{Path.GetFileName(path)} has no usable body", true);
        }
        catch (Exception e)
        {
            AvatarStore.Log($"{Path.GetFileName(path)} cannot be loaded: {e.Message}", true);
        }
        return null;
    }

    /// <summary>Registers the VRM formats once. Call on the main thread before reading a file.</summary>
    internal static void EnsureFormats()
    {
        while (!_ready)
            RegisterNextFormat();
    }

    internal static bool FormatsReady => _ready;

    internal static void RequestFormats()
    {
        if (_ready || _formatsRequested)
            return;
        _formatsRequested = true;
        foreach (string format in Formats)
        {
            ResourceLoader.LoadThreadedRequest($"res://addons/vrm/{format}.gd", "", false, ResourceLoader.CacheMode.Reuse);
        }
    }

    internal static bool ThreadedFormatsReady(out bool failed)
    {
        failed = false;
        if (_ready)
            return true;
        for (int i = _formatsRegistered; i < Formats.Length; i++)
        {
            string format = Formats[i];
            ResourceLoader.ThreadLoadStatus status = ResourceLoader.LoadThreadedGetStatus($"res://addons/vrm/{format}.gd");
            if (status == ResourceLoader.ThreadLoadStatus.InProgress)
                return false;
            if (status != ResourceLoader.ThreadLoadStatus.Loaded)
            {
                failed = true;
                return true;
            }
        }
        return true;
    }

    internal static bool RegisterNextFormat()
    {
        if (_ready)
            return true;
        if (_formatsRegistered >= Formats.Length)
        {
            _ready = true;
            return true;
        }
        string format = Formats[_formatsRegistered];
        string path = $"res://addons/vrm/{format}.gd";
        GDScript script = (ResourceLoader.LoadThreadedGetStatus(path) == ResourceLoader.ThreadLoadStatus.Loaded
            ? ResourceLoader.LoadThreadedGet(path) as GDScript : null) ?? GD.Load<GDScript>(path);
        if (script != null)
        {
            GodotObject instance = script.New().AsGodotObject();
            GltfDocument.RegisterGltfDocumentExtension((GltfDocumentExtension)instance, true);
        }
        _formatsRegistered++;
        if (_formatsRegistered >= Formats.Length)
            _ready = true;
        return _ready;
    }

    /// <summary>Reads and builds the scene on a worker thread, one at a time.</summary>
    internal static Task<Node> ReadSerialized(string path, AvatarView view) => Task.Run(async () =>
    {
        await OneAtATime.WaitAsync();
        try
        {
            return Read(path, view);
        }
        finally
        {
            OneAtATime.Release();
        }
    });

    internal static Node Read(string path, AvatarView view)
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
