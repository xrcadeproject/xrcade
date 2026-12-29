using System;
using Godot;
using Xrcade.Avatars;
using Xrcade.UI;

namespace Xrcade.Spectator;

/// <summary>One third-person camera model in the room: a small camera, a badge and a live preview screen.</summary>
public partial class CameraBody : Node3D, IPointerTarget
{
    public const float Width = 0.14f, Height = 0.09f, Depth = 0.09f;
    public const float PreviewWidth = 0.24f, PreviewHeight = 0.135f;
    private static readonly Vector2I PreviewSize = new(480, 270);
    private const double PreviewInterval = 1.0 / 15.0;
    private const float HandNear = 0.18f;

    public event Action<CameraBody, UiPointer> TakenByLaser;
    public event Action<CameraBody> ReleasedByLaser;
    public event Action<CameraBody, Node> TakenByMouse;
    public event Action<CameraBody, UiPointer, Vector2, float> StickPushed;

    public int Index { get; set; }
    public bool IsHeld { get; private set; }
    public bool HeldByLaser { get; set; }
    public XRController3D Holder { get; private set; }
    public string BadgeText => _badge?.Text ?? "";
    public bool DotVisible => _dot != null && _dot.Visible;
    public int PreviewRenders { get; private set; }
    public SubViewport PreviewView => _view;
    public Camera3D PreviewCamera => _previewCamera;

    private StaticBody3D _pointerBody;
    private MeshInstance3D _dot;
    private Label3D _badge;
    private Node3D _previewRoot;
    private SubViewport _view;
    private Camera3D _previewCamera;
    private StandardMaterial3D _bodyMaterial;
    private bool _hover;
    private bool _interactable;
    private bool _previewVisible = true;
    private double _lastPreview = -10;

    public override void _Ready()
    {
        _bodyMaterial = Lit(VrTheme.Surface, 0.75f);
        BuildModel();
        BuildPointerBody();
        SetOwnEyesLayer(this);
    }

    private static StandardMaterial3D Lit(Color colour, float roughness = 0.6f) => new()
    {
        AlbedoColor = colour,
        Roughness = roughness,
    };

    private static StandardMaterial3D Unshaded(Color colour) => new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        AlbedoColor = colour,
    };

    private void BuildModel()
    {
        Mesh(new BoxMesh { Size = new Vector3(Width, Height, Depth) }, _bodyMaterial, new Vector3(0, 0, 0), "Body");
        Mesh(new BoxMesh { Size = new Vector3(0.044f, 0.008f, 0.034f) }, Lit(VrTheme.Border), new Vector3(0, Height / 2 + 0.004f, 0.012f), "Top");
        Mesh(new CylinderMesh { TopRadius = 0.029f, BottomRadius = 0.032f, Height = 0.024f, RadialSegments = 24, Rings = 1 },
            Lit(VrTheme.Border), new Vector3(0, 0, -0.056f), "LensBarrel", new Vector3(Mathf.Pi / 2, 0, 0));
        Mesh(new CylinderMesh { TopRadius = 0.021f, BottomRadius = 0.021f, Height = 0.004f, RadialSegments = 24, Rings = 1 },
            Unshaded(VrTheme.Background), new Vector3(0, 0, -0.0695f), "LensGlass", new Vector3(Mathf.Pi / 2, 0, 0));
        Mesh(new SphereMesh { Radius = 0.007f, Height = 0.014f, RadialSegments = 16, Rings = 8 },
            Unshaded(VrTheme.Danger), new Vector3(-0.048f, 0.028f, 0.0465f), "LiveDot");
        _dot = GetNode<MeshInstance3D>("LiveDot");
        _dot.Visible = false;

        _badge = new Label3D
        {
            Name = "Badge",
            Font = VrTheme.TitleFont,
            FontSize = 44,
            PixelSize = 0.00042f,
            OutlineSize = 6,
            OutlineModulate = VrTheme.Background,
            Modulate = VrTheme.Text,
            Position = new Vector3(0, 0.028f, 0.0465f),
        };
        AddChild(_badge);

        _previewRoot = new Node3D { Name = "PreviewScreen", Position = new Vector3(0.21f, 0, 0) };
        AddChild(_previewRoot);
        _previewRoot.AddChild(new MeshInstance3D
        {
            Name = "Arm",
            Mesh = new BoxMesh { Size = new Vector3(0.018f, 0.016f, 0.016f) },
            MaterialOverride = Lit(VrTheme.Border, 0.75f),
            Position = new Vector3(-0.133f, 0, -0.004f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
        _previewRoot.AddChild(new RoundedPlate(new Vector2(PreviewWidth + 0.012f, PreviewHeight + 0.012f), 0.008f, 0.008f, VrTheme.Raised, VrTheme.Border)
        {
            Name = "Bezel",
        });

        _view = new SubViewport
        {
            Name = "PreviewView",
            Size = PreviewSize,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
            TransparentBg = false,
            Msaa3D = Viewport.Msaa.Disabled,
            AudioListenerEnable3D = false,
            HandleInputLocally = false,
            GuiDisableInput = true,
        };
        AddChild(_view);
        _view.World3D = GetWorld3D();
        _previewCamera = new Camera3D { Name = "PreviewCamera" };
        _view.AddChild(_previewCamera);
        _previewCamera.MakeCurrent();

        var screenMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoTexture = _view.GetTexture(),
            TextureFilter = BaseMaterial3D.TextureFilterEnum.Linear,
            DisableReceiveShadows = true,
        };
        _previewRoot.AddChild(new MeshInstance3D
        {
            Name = "Screen",
            Mesh = new QuadMesh { Size = new Vector2(PreviewWidth, PreviewHeight) },
            MaterialOverride = screenMaterial,
            Position = new Vector3(0, 0, 0.0015f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
    }

    private MeshInstance3D Mesh(Mesh mesh, Material material, Vector3 position, string name, Vector3? rotation = null)
    {
        var instance = new MeshInstance3D
        {
            Name = name,
            Mesh = mesh,
            MaterialOverride = material,
            Position = position,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        if (rotation.HasValue)
            instance.Rotation = rotation.Value;
        AddChild(instance);
        return instance;
    }

    private void BuildPointerBody()
    {
        _pointerBody = new StaticBody3D { Name = "PointerBody", CollisionLayer = UiPointer.PointableLayer, CollisionMask = 0 };
        _pointerBody.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(Width + 0.02f, Height + 0.02f, Depth + 0.02f) } });
        AddChild(_pointerBody);
        _pointerBody.InputEvent += (camera, ev, _, _, _) =>
        {
            if (_interactable && ev is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
                TakenByMouse?.Invoke(this, camera);
        };
        _pointerBody.MouseEntered += () => SetHover(true);
        _pointerBody.MouseExited += () => SetHover(false);
    }

    private static void SetOwnEyesLayer(Node node)
    {
        if (node is VisualInstance3D visual)
            visual.Layers = AvatarModel.OwnEyesLayer;
        foreach (Node child in node.GetChildren())
            SetOwnEyesLayer(child);
    }

    private void SetHover(bool on)
    {
        if (_hover == on)
            return;
        _hover = on;
        _bodyMaterial.AlbedoColor = on ? VrTheme.SurfaceHover : VrTheme.Surface;
    }

    public void SetMark(int index, bool selected)
    {
        Index = index;
        if (_dot != null)
            _dot.Visible = selected;
        if (_badge != null)
        {
            _badge.Text = selected ? "LIVE" : (index + 1).ToString();
            _badge.Modulate = selected ? VrTheme.Text : VrTheme.TextDim;
        }
    }

    public void SetPreviewVisible(bool visible)
    {
        _previewVisible = visible;
        if (_previewRoot != null)
            _previewRoot.Visible = visible;
        if (!visible && _view != null)
            _view.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
    }

    public void SetInteractable(bool interactable)
    {
        _interactable = interactable;
        if (_pointerBody != null)
        {
            _pointerBody.CollisionLayer = interactable && !IsHeld ? UiPointer.PointableLayer : 0;
            _pointerBody.InputRayPickable = interactable && !IsHeld;
        }
        if (!interactable)
            SetHover(false);
    }

    public bool CanRenderPreview(double now) =>
        _interactable && _previewVisible && _view != null && IsInsideTree() && IsVisibleInTree()
        && now - _lastPreview >= PreviewInterval - 0.001;

    public void RenderPreview(Camera3D source, double now)
    {
        if (_view == null || _previewCamera == null || !IsInstanceValid(source))
            return;
        _lastPreview = now;
        PreviewRenders++;
        _previewCamera.GlobalTransform = GlobalTransform;
        _previewCamera.Fov = source.Fov;
        _previewCamera.CullMask = source.CullMask;
        _previewCamera.Near = source.Near;
        _previewCamera.Far = source.Far;
        _view.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
    }

    public void Hold(XRController3D holder)
    {
        IsHeld = true;
        Holder = holder;
        _pointerBody.CollisionLayer = 0;
        _pointerBody.InputRayPickable = false;
        SetHover(false);
    }

    public void Release()
    {
        IsHeld = false;
        Holder = null;
        HeldByLaser = false;
        _pointerBody.CollisionLayer = _interactable ? UiPointer.PointableLayer : 0;
        _pointerBody.InputRayPickable = _interactable;
    }

    public float DistanceTo(Vector3 point)
    {
        Vector3 local = ToLocal(point);
        var half = new Vector3(Width / 2, Height / 2, Depth / 2);
        return local.DistanceTo(new Vector3(
            Mathf.Clamp(local.X, -half.X, half.X),
            Mathf.Clamp(local.Y, -half.Y, half.Y),
            Mathf.Clamp(local.Z, -half.Z, half.Z)));
    }

    public void PointerMove(UiPointer pointer, Vector3 point)
    {
        if (_interactable)
            SetHover(!IsHeld);
    }

    public void PointerPress(UiPointer pointer, Vector3 point)
    {
        if (_interactable)
            TakenByLaser?.Invoke(this, pointer);
    }

    public void PointerRelease(UiPointer pointer, Vector3 point)
    {
        if (HeldByLaser && Holder == pointer.Controller)
            ReleasedByLaser?.Invoke(this);
    }

    public void PointerExit(UiPointer pointer) => SetHover(false);
    public bool IsHandNear(XRController3D controller) => IsHeld || DistanceTo(controller.GlobalPosition) < HandNear;
    public bool WantsStick(UiPointer pointer) => IsHeld && HeldByLaser && Holder == pointer.Controller;
    public void PointerStick(UiPointer pointer, Vector2 stick, float delta)
    {
        if (IsHeld && HeldByLaser)
            StickPushed?.Invoke(this, pointer, stick, delta);
    }
}
