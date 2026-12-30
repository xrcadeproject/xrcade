using System.Collections.Generic;
using Godot;
using Xrcade.Cabinets;

/// <summary>
/// Shows an idle picture on a cabinet screen while no game frames arrive (game not started, closed or
/// frozen), instead of an empty capture texture or the last frame. The capture keeps writing into
/// <see cref="DisplayMaterial"/>; this node only overrides it on the meshes that use it.
/// </summary>
public partial class CaptureIdleScreen : Node
{
    /// <summary>The ProcessCapture node (addons/gpu_capture).</summary>
    [Export] public Node Capture;
    /// <summary>Every mesh below this node that uses DisplayMaterial is a screen.</summary>
    [Export] public Node3D ScreenRoot;
    /// <summary>Material the capture writes into.</summary>
    [Export] public Material DisplayMaterial;
    [Export] public Texture2D IdleTexture;
    /// <summary>Seconds without a new frame before the idle picture shows. 0 = keep the last frame.</summary>
    [Export] public float IdleTimeout = 5f;

    private readonly List<(MeshInstance3D Mesh, int Surface)> _screens = new();
    private StandardMaterial3D _idleMaterial;
    private double _sinceFrame;
    private bool _idle;

    public bool IsIdle => _idle;

    public override void _Ready()
    {
        if (Capture == null || !Capture.HasSignal("frame_received") || ScreenRoot == null || DisplayMaterial == null)
        {
            GD.PushWarning($"{Name}: capture, screen root or display material not set, the idle picture is off.");
            SetProcess(false);
            return;
        }
        FindScreens(ScreenRoot);
        if (_screens.Count == 0)
            GD.PushWarning($"{Name}: no mesh below {ScreenRoot.Name} uses the display material.");
        _idleMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoTexture = IdleTexture,
            AlbedoColor = IdleTexture == null ? Colors.Black : Colors.White,
        };
        if (DisplayMaterial is BaseMaterial3D display)
        {
            _idleMaterial.Uv1Scale = display.Uv1Scale;
            _idleMaterial.Uv1Offset = display.Uv1Offset;
        }
        Capture.Connect("frame_received", Callable.From(OnFrame));
        SetIdle(true);
    }

    public override void _Process(double delta)
    {
        if (!_idle && Capture != null && GamePause.IsPaused(Capture.Get("pid").AsInt32()))
        {
            _sinceFrame = 0;
            return;
        }
        _sinceFrame += delta;
        if (!_idle && IdleTimeout > 0f && _sinceFrame > IdleTimeout)
            SetIdle(true);
    }

    private void OnFrame()
    {
        _sinceFrame = 0;
        if (_idle)
            SetIdle(false);
    }

    /// <summary>Colours the idle picture, white for its own colours.</summary>
    public void SetTint(Color tint)
    {
        if (_idleMaterial != null && IdleTexture != null)
            _idleMaterial.AlbedoColor = tint;
    }

    private void SetIdle(bool idle)
    {
        _idle = idle;
        foreach (var (mesh, surface) in _screens)
            mesh.SetSurfaceOverrideMaterial(surface, idle ? _idleMaterial : DisplayMaterial);
    }

    private void FindScreens(Node node)
    {
        if (node is MeshInstance3D mesh && mesh.Mesh != null)
            for (int i = 0; i < mesh.Mesh.GetSurfaceCount(); i++)
                if (mesh.GetActiveMaterial(i) == DisplayMaterial)
                    _screens.Add((mesh, i));
        foreach (var child in node.GetChildren())
            FindScreens(child);
    }
}
