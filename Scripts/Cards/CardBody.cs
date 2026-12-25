using System;
using Godot;
using Xrcade.UI;

namespace Xrcade.Cards;

/// <summary>
/// One card in the room. <see cref="CardRack"/> moves it while it is held. Let go on a reader, it glides onto that
/// reader's field and stays there; let go elsewhere, it glides back to <see cref="Rest"/>.
/// </summary>
public partial class CardBody : Node3D, IPointerTarget
{
    public const float Thickness = 0.0012f;
    private const float FaceLift = 0.0002f;
    private const float ReturnSpeed = 12f, Arrived = 0.0005f;
    private const float HandNear = 0.12f;
    private static readonly Vector2I PictureSize = new(432, 685);

    public readonly string Id;

    public event Action<CardBody, UiPointer> TakenByLaser;
    public event Action<CardBody> ReleasedByLaser;
    public event Action<CardBody> TakenByMouse;

    private PlayerCard _card;
    private RoundedPlate _plate;
    private StandardMaterial3D _front;
    private SubViewport _view;
    private CardLook _look;
    private StaticBody3D _body;
    private Vector3 _rest;
    private CardReader _reader;
    private bool _placed, _hover;
    private int _drawing;

    public CardBody(string id) => Id = id;

    public bool IsHeld { get; private set; }
    /// <summary>True while the card lies on a reader's field.</summary>
    public bool IsPlaced => _reader != null;
    /// <summary>The controller that holds the card, null for the mouse.</summary>
    public XRController3D Holder { get; private set; }

    /// <summary>Its place on the rack.</summary>
    public Vector3 Rest
    {
        get => _rest;
        set
        {
            _rest = value;
            if (!_placed)
                Position = value;
            _placed = true;
        }
    }

    public PlayerCard Card
    {
        get => _card;
        set
        {
            if (value == _card)
                return;
            _card = value;
            if (IsNodeReady())
                Draw();
        }
    }

    public override void _Ready()
    {
        _front = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.AlphaScissor,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
        };
        AddChild(new MeshInstance3D
        {
            Name = "Front", Mesh = new QuadMesh { Size = CardLook.Size3D }, MaterialOverride = _front, Visible = false,
            Position = new Vector3(0, 0, FaceLift), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });

        _view = new SubViewport { Name = "Picture", Size = PictureSize, Disable3D = true, TransparentBg = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled };
        _look = new CardLook { Size = PictureSize };
        _view.AddChild(_look);
        AddChild(_view);

        _body = new StaticBody3D { Name = "PointerBody", CollisionLayer = UiPointer.PointableLayer, CollisionMask = 0 };
        _body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(CardLook.Size3D.X, CardLook.Size3D.Y, 0.006f) } });
        AddChild(_body);
        _body.InputEvent += (_, ev, _, _, _) =>
        {
            if (ev is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
                TakenByMouse?.Invoke(this);
        };
        _body.MouseEntered += () => SetHover(true);
        _body.MouseExited += () => SetHover(false);
        Draw();
    }

    /// <summary>Paints the front once into a texture with mipmaps, so that it does not flicker at arm's length.</summary>
    private async void Draw()
    {
        if (_card == null)
            return;
        int drawing = ++_drawing;
        _plate?.QueueFree();
        Color colour = CardLook.ColourOf(_card);
        _plate = new RoundedPlate(CardLook.Size3D, CardLook.Corner3D, Thickness, colour, Edge) { Name = "Plate" };
        AddChild(_plate);
        _look.Card = _card;
        if (DisplayServer.GetName() == "headless")
            return;
        _view.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        // The first frame lays the card out, the second one shows it.
        for (int frame = 0; frame < 2; frame++)
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        if (!IsInstanceValid(this) || drawing != _drawing)
            return;
        var picture = _view.GetTexture().GetImage();
        picture.GenerateMipmaps();
        _front.AlbedoTexture = ImageTexture.CreateFromImage(picture);
        GetNode<MeshInstance3D>("Front").Visible = true;
    }

    private Color Edge => _hover ? VrTheme.Accent : CardLook.ColourOf(_card).Darkened(0.25f);

    private void SetHover(bool on)
    {
        if (_hover == on)
            return;
        _hover = on;
        if (_plate != null)
            _plate.OutlineColor = Edge;
    }

    public override void _Process(double delta)
    {
        if (IsHeld)
            return;
        if (_reader != null)
        {
            if (!IsInstanceValid(_reader) || !_reader.IsInsideTree())
            {
                _reader = null;
            }
            else
            {
                var lie = _reader.LieTransform;
                if (GlobalTransform.IsEqualApprox(lie))
                    return;
                GlobalTransform = GlobalPosition.DistanceTo(lie.Origin) < Arrived ? lie
                    : new Transform3D(GlobalBasis.Orthonormalized(), GlobalPosition)
                        .InterpolateWith(lie, 1f - Mathf.Exp(-ReturnSpeed * (float)delta));
                return;
            }
        }
        var home = new Transform3D(Basis.Identity, _rest);
        if (Transform.IsEqualApprox(home))
            return;
        Transform = Position.DistanceTo(_rest) < Arrived ? home
            : new Transform3D(Transform.Basis.Orthonormalized(), Position).InterpolateWith(home, 1f - Mathf.Exp(-ReturnSpeed * (float)delta));
    }

    public void Hold(XRController3D holder)
    {
        ForgetReader();
        IsHeld = true;
        Holder = holder;
        // The laser keeps hold of what it pressed; nobody else can point at the card meanwhile.
        _body.CollisionLayer = 0;
        _body.InputRayPickable = false;
        SetHover(false);
    }

    public void Release()
    {
        IsHeld = false;
        Holder = null;
        _body.CollisionLayer = UiPointer.PointableLayer;
        _body.InputRayPickable = true;
    }

    /// <summary>Puts the card down on a reader's field; <see cref="CardReader.Place"/> already checked it fits.</summary>
    public void PlaceOn(CardReader reader) => _reader = reader;

    /// <summary>The reader that holds it is gone, so the card goes back to the rack.</summary>
    internal void DropPlacement() => _reader = null;

    /// <summary>The card is taken off a reader again: the reader forgets it.</summary>
    public void ForgetReader()
    {
        if (_reader == null)
            return;
        var reader = _reader;
        _reader = null;
        reader.Forget(this);
    }

    /// <summary>From a point in the room to the nearest point of the card.</summary>
    public float DistanceTo(Vector3 point)
    {
        Vector3 local = ToLocal(point);
        Vector2 half = CardLook.Size3D / 2;
        return local.DistanceTo(new Vector3(Mathf.Clamp(local.X, -half.X, half.X), Mathf.Clamp(local.Y, -half.Y, half.Y), 0));
    }

    // ---- laser -----------------------------------------------------------

    public void PointerMove(UiPointer pointer, Vector3 point) => SetHover(!IsHeld);
    public void PointerPress(UiPointer pointer, Vector3 point) => TakenByLaser?.Invoke(this, pointer);
    public void PointerRelease(UiPointer pointer, Vector3 point)
    {
        if (Holder == pointer.Controller)
            ReleasedByLaser?.Invoke(this);
    }
    public void PointerExit(UiPointer pointer) => SetHover(false);
    public bool IsHandNear(XRController3D controller) => IsHeld || GlobalPosition.DistanceTo(controller.GlobalPosition) < HandNear;
    public bool WantsStick(UiPointer pointer) => false;
    public void PointerStick(UiPointer pointer, Vector2 stick, float delta) { }
}
