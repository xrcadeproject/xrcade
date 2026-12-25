using System;
using Godot;
using Godot.Collections;
using Xrcade.Settings;

namespace Xrcade.Cabinets.Ring;

/// <summary>
/// Gives the cabinet materials a small picture of the room for their reflections (the "room" cubemap
/// of ring_room.gdshaderinc). It is rendered once from this node's position, and again after the world
/// or its brightness changes, so it costs nothing per frame. A ReflectionProbe would do the same but
/// reserves an atlas of about 260 MB with the project's settings.
/// </summary>
public partial class RingReflections : Node3D
{
    /// <summary>Materials with a "room" parameter.</summary>
    [Export] public Array<ShaderMaterial> Materials = new();
    [Export] public int FaceSize = 128;

    private const double SettleSeconds = 0.5;

    // Cubemap faces in order +X -X +Y -Y +Z -Z, as (direction, camera up). Cubemap images are mirrored
    // compared with a camera picture: these ups plus a vertical flip give the expected layout.
    private static readonly (Vector3 Look, Vector3 Up)[] Faces =
    {
        (Vector3.Right, Vector3.Down), (Vector3.Left, Vector3.Down),
        (Vector3.Up, Vector3.Back), (Vector3.Down, Vector3.Forward),
        (Vector3.Back, Vector3.Down), (Vector3.Forward, Vector3.Down),
    };

    private double _captureIn = SettleSeconds;
    private bool _capturing;

    public override void _EnterTree()
    {
        Config.Changed += OnConfigChanged;
        SetNotifyTransform(true);
    }

    // The cabinet was put into another place of the room.
    public override void _Notification(int what)
    {
        if (what == NotificationTransformChanged)
            CaptureSoon();
    }

    public override void _ExitTree() => Config.Changed -= OnConfigChanged;

    private void OnConfigChanged(string path)
    {
        if (path.StartsWith("world", StringComparison.Ordinal))
            CaptureSoon();
    }

    private void CaptureSoon()
    {
        _captureIn = SettleSeconds;
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        _captureIn -= delta;
        if (_captureIn > 0 || _capturing)
            return;
        SetProcess(false);
        Capture();
    }

    private async void Capture()
    {
        if (DisplayServer.GetName() == "headless")
            return;
        _capturing = true;
        var views = new SubViewport[Faces.Length];
        for (int i = 0; i < Faces.Length; i++)
        {
            views[i] = new SubViewport
            {
                Size = new Vector2I(FaceSize, FaceSize),
                World3D = GetWorld3D(),
                RenderTargetUpdateMode = SubViewport.UpdateMode.Once,
                PositionalShadowAtlasSize = 0,
            };
            var camera = new Camera3D { Fov = 90, Near = 0.05f, Far = 30 };
            views[i].AddChild(camera);
            AddChild(views[i]);
            camera.LookAtFromPosition(GlobalPosition, GlobalPosition + Faces[i].Look, Faces[i].Up);
            camera.Current = true;
        }
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        _capturing = false;
        if (!IsInstanceValid(this) || !IsInsideTree())
            return;

        var images = new Array<Image>();
        foreach (var view in views)
        {
            var image = view.GetTexture().GetImage();
            image.FlipY();
            image.Convert(Image.Format.Rgb8);
            image.GenerateMipmaps();
            images.Add(image);
            view.QueueFree();
        }
        var room = new Cubemap();
        if (room.CreateFromImages(images) != Error.Ok)
        {
            GD.PushWarning($"{Name}: the room reflections could not be created");
            return;
        }
        foreach (var material in Materials)
            material?.SetShaderParameter("room", room);
    }
}
