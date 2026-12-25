using System;
using Godot;

namespace Xrcade.UI;

/// <summary>
/// The play lock button beside the closed menu. It is there whether or not play lock is on, so the player can
/// always reach it by touch, laser or mouse. One press locks. Unlocking needs a hold, because a hand
/// that brushes it during a song must not do it.
///
/// It only reports what the player does; whoever owns it changes the setting.
/// </summary>
public partial class LockButton : Node3D, IPointerTarget
{
    public const float Width = 0.24f;
    private const float Height = 0.05f, Depth = 0.02f, BarHeight = 0.005f, BarInset = 0.01f;
    private const double HoldSeconds = 0.6;

    /// <summary>Pressed to lock, or held long enough to unlock.</summary>
    public event Action Activated;

    private RoundedPlate _plate;
    private Label3D _label;
    private MeshInstance3D _bar;
    private StaticBody3D _body;
    private PokeSensor _poke;
    private bool _locked, _hover, _near, _held;
    private double _heldFor;
    private bool _enabled = true;

    public bool Locked
    {
        get => _locked;
        set { _locked = value; LetGo(); }
    }

    /// <summary>Hides the button and ignores all input.</summary>
    public bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            Visible = value;
            _body.CollisionLayer = value ? UiPointer.PointableLayer : 0;
            _body.InputRayPickable = value;
            _poke.Enabled = value;
            if (!value)
                (_hover, _near) = (false, false);
            LetGo();
        }
    }

    public override void _Ready()
    {
        AddChild(_plate = new RoundedPlate(new Vector2(Width, Height), 0.009f, Depth, VrTheme.Raised, VrTheme.Border)
        {
            Name = "Plate", Position = new Vector3(0, 0, Depth / 2),
        });
        AddChild(_label = new Label3D
        {
            Name = "Label", Font = VrTheme.BodyFont, FontSize = 78, PixelSize = 0.00025f, OutlineSize = 0,
            Position = new Vector3(0, 0, Depth / 2 + 0.001f),
        });
        AddChild(_bar = new MeshInstance3D
        {
            Name = "HoldBar",
            Mesh = new QuadMesh { Size = new Vector2(1, BarHeight) },
            MaterialOverride = new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = VrTheme.Accent },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false,
        });

        AddChild(_body = new StaticBody3D { Name = "PointerBody", CollisionLayer = UiPointer.PointableLayer, CollisionMask = 0 });
        _body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(Width, Height, Depth) } });
        _body.InputEvent += OnMouse;
        _body.MouseExited += () => { _hover = false; LetGo(); };

        AddChild(_poke = new PokeSensor
        {
            Name = "Poke", FaceSize = new Vector2(Width, Height + 0.03f), HoverDistance = 0.05f, Position = new Vector3(0, 0, Depth / 2),
        });
        _poke.Moved += (_, _, distance) => SetNear(distance < 0.02f);
        _poke.Pressed += (hand, _) =>
        {
            XRHands.Pulse(hand, XRHaptic.HapticType.Medium);
            Press();
        };
        _poke.Released += (_, _) => LetGo();
        _poke.Left += _ => { _near = false; LetGo(); };
        LetGo();
    }

    public override void _Process(double delta)
    {
        if (!_held)
            return;
        _heldFor += delta;
        ShowProgress();
        if (_heldFor < HoldSeconds)
            return;
        LetGo();
        Activated?.Invoke();
    }

    private void SetNear(bool near)
    {
        if (near == _near)
            return;
        _near = near;
        UpdateLook();
    }

    private void Press()
    {
        if (!_locked)
        {
            Activated?.Invoke();
            return;
        }
        _held = true;
        UpdateLook();
    }

    private void LetGo()
    {
        _held = false;
        _heldFor = 0;
        UpdateLook();
    }

    private void UpdateLook()
    {
        if (_bar == null)
            return;
        bool lit = _hover || _near || _held;
        _plate.FaceColor = lit ? VrTheme.SurfaceHover : VrTheme.Raised;
        _plate.OutlineColor = _locked ? VrTheme.Accent : lit ? VrTheme.Outline : VrTheme.Border;
        _label.Text = _locked ? Icons.Lock + "  Hold to unlock" : Icons.LockOpen + "  Lock";
        _label.Modulate = VrTheme.Text;
        ShowProgress();
    }

    private void ShowProgress()
    {
        float full = Width - BarInset * 2, length = full * (float)Math.Min(_heldFor / HoldSeconds, 1);
        _bar.Visible = length > 0.001f;
        _bar.Scale = new Vector3(Math.Max(length, 0.001f), 1, 1);
        _bar.Position = new Vector3((length - full) / 2, -Height / 2 + BarHeight, Depth / 2 + 0.001f);
    }

    // ---- laser -----------------------------------------------------------

    public void PointerMove(UiPointer pointer, Vector3 point)
    {
        if (_hover)
            return;
        _hover = true;
        UpdateLook();
    }

    public void PointerPress(UiPointer pointer, Vector3 point) => Press();
    public void PointerRelease(UiPointer pointer, Vector3 point) => LetGo();

    public void PointerExit(UiPointer pointer)
    {
        _hover = false;
        LetGo();
    }

    public bool IsHandNear(XRController3D controller) => _poke.Tracks(controller);
    public bool WantsStick(UiPointer pointer) => false;
    public void PointerStick(UiPointer pointer, Vector2 stick, float delta) { }

    // ---- mouse -----------------------------------------------------------

    private void OnMouse(Node camera, InputEvent ev, Vector3 position, Vector3 normal, long shapeIdx)
    {
        if (!_hover)
        {
            _hover = true;
            UpdateLook();
        }
        if (ev is not InputEventMouseButton { ButtonIndex: MouseButton.Left } button)
            return;
        if (button.Pressed)
            Press();
        else
            LetGo();
    }
}
