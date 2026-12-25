using Godot;
using Godot.Collections;

namespace Xrcade.Cabinets.Ring;

/// <summary>
/// Tells the cabinet's glossy materials (ring_mirror.gdshaderinc) what there is to mirror: a small soft
/// copy of the picture in the round opening, the colours of the touch panels and where the ring stands.
/// </summary>
public partial class RingMirror : Node
{
    private const int PictureSize = 16;
    private const float Opening = 0.2965f; // RING_INNER in the shader

    private static readonly StringName FromWorld = "ring_from_world", Cells = "ring_cells", Picture = "ring_picture",
        CellEnergy = "cell_energy", Source = "picture", Placing = "placing", Tint = "tint";

    [Export] public Node3D ModelRoot;
    [Export] public RingLights Lights;
    /// <summary>The ProcessCapture node (addons/gpu_capture).</summary>
    [Export] public Node Capture;
    [Export] public Shader PictureShader;
    [Export] public Array<ShaderMaterial> Materials = new();

    private Node3D _ring;
    private MeshInstance3D _screen;
    private SubViewport _viewport;
    private ShaderMaterial _copy;
    private Transform3D _place;
    private Texture2D _shown;
    private Vector4 _placing;
    private float _energy = -1f;
    private Rect2 _screenArea; // in the ring's plane
    private bool _newFrame;

    /// <summary>Colours the mirrored picture like the one on the screen.</summary>
    public void SetTint(Color tint)
    {
        _copy?.SetShaderParameter(Tint, new Vector3(tint.R, tint.G, tint.B));
        _newFrame = true;
    }

    public override void _Ready()
    {
        _ring = ModelRoot?.FindChild("ButtonCovers", true, false) as Node3D;
        _screen = ModelRoot?.FindChild("Screen", true, false) as MeshInstance3D;
        if (_ring == null || _screen?.Mesh == null || Lights == null || PictureShader == null)
        {
            GD.PushWarning($"{Name}: ring, screen, lights or shader not found, the cabinet mirrors only the room");
            SetProcess(false);
            return;
        }
        Transform3D toRing = _ring.GlobalTransform.AffineInverse() * _screen.GlobalTransform;
        Aabb box = toRing * _screen.Mesh.GetAabb();
        _screenArea = new Rect2(box.Position.X, box.Position.Y, box.Size.X, box.Size.Y);

        _copy = new ShaderMaterial { Shader = PictureShader };
        var size = new Vector2I(PictureSize, PictureSize);
        _viewport = new SubViewport { Disable3D = true, Size = size, RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled };
        // A plain white texture gives the shader its pixel size.
        var white = Image.CreateEmpty(PictureSize, PictureSize, false, Image.Format.L8);
        _viewport.AddChild(new TextureRect { Size = size, Texture = ImageTexture.CreateFromImage(white), Material = _copy });
        AddChild(_viewport);
        SetAll(Picture, _viewport.GetTexture());
        if (Capture != null && Capture.HasSignal("frame_received"))
            Capture.Connect("frame_received", Callable.From(() => { _newFrame = true; }));
    }

    public override void _Process(double delta)
    {
        if (_place != _ring.GlobalTransform)
        {
            _place = _ring.GlobalTransform;
            SetAll(FromWorld, _place.AffineInverse());
            SetAll(Cells, Lights.RingTexture);
        }
        if (_energy != Lights.EmissionEnergy)
        {
            _energy = Lights.EmissionEnergy;
            SetAll(CellEnergy, _energy);
        }
        if (_screen.GetActiveMaterial(0) is not BaseMaterial3D material)
            return;
        Texture2D texture = material.EmissionEnabled ? material.EmissionTexture : material.AlbedoTexture;
        Vector4 placing = PlacingOf(material);
        if (texture != _shown || placing != _placing)
        {
            (_shown, _placing, _newFrame) = (texture, placing, true);
            _copy.SetShaderParameter(Source, texture);
            _copy.SetShaderParameter(Placing, placing);
        }
        if (!_newFrame)
            return;
        _newFrame = false;
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }

    // The materials are shared with the next instance of the scene.
    public override void _ExitTree()
    {
        SetAll(Picture, default);
        SetAll(Cells, default);
    }

    /// <summary>From a position in the opening, -1 to 1 with y down, to the place in the screen's texture.</summary>
    private Vector4 PlacingOf(BaseMaterial3D material)
    {
        var scale = new Vector2(material.Uv1Scale.X, material.Uv1Scale.Y);
        var offset = new Vector2(material.Uv1Offset.X, material.Uv1Offset.Y);
        // The screen's own coordinates run right and up.
        Vector2 perUnit = new Vector2(Opening, -Opening) / _screenArea.Size;
        Vector2 middle = -_screenArea.Position / _screenArea.Size;
        Vector2 to = perUnit * scale, at = middle * scale + offset;
        return new Vector4(to.X, to.Y, at.X, at.Y);
    }

    private void SetAll(StringName name, Variant value)
    {
        foreach (var material in Materials)
            material?.SetShaderParameter(name, value);
    }
}
