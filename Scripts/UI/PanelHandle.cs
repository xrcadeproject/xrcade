using System;
using Godot;

namespace Xrcade.UI;

/// <summary>
/// Bar under a 3D panel, with two jobs:
/// - panel open: grab it to move the panel. Point the laser at it and hold the trigger (stick
///   up / down pushes it away or pulls it closer), or put a hand on it and squeeze grip or trigger;
/// - panel closed (<see cref="Collapsed"/>): a button that opens the panel again, by touch, laser
///   or mouse, so a closed menu can always be found.
///
/// It only reports what the player does; the panel moves itself.
/// </summary>
public partial class PanelHandle : Node3D, IPointerTarget
{
    public const float Height = 0.05f;
    private const float Width = 0.24f;
    private const float Depth = 0.02f;

    public string MoveText = "Move";
    public string OpenText = "Settings";

    /// <summary>The panel was grabbed by this controller; the flag tells whether by laser.</summary>
    public event Action<XRController3D, bool> Grabbed;
    public event Action Dropped;
    /// <summary>Stick up / down while dragging with the laser: -1..1 times seconds.</summary>
    public event Action<float> PushPull;
    public event Action OpenRequested;

    private RoundedPlate _plate;
    private Label3D _label;
    private StaticBody3D _body;
    private PokeSensor _poke;
    private bool _collapsed;
    private bool _enabled = true;
    private bool _hover;
    private bool _nearHand;
    private bool _pressed;
    private UiPointer _pointer;
    private XRController3D _hand;
    private bool _squeezed;

    public bool IsGrabbed => _pointer != null || _hand != null;

    /// <summary>True: works as the "open" button. False: works as the move bar.</summary>
    public bool Collapsed
    {
        get => _collapsed;
        set { _collapsed = value; Drop(); UpdateLook(); }
    }

    /// <summary>Hides the bar and ignores all input.</summary>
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
                Drop();
        }
    }

    public override void _Ready()
    {
        _plate = new RoundedPlate(new Vector2(Width, Height), 0.009f, Depth, VrTheme.Raised, VrTheme.Border)
        {
            Name = "Bar",
            Position = new Vector3(0, 0, Depth / 2),
        };
        AddChild(_plate);
        // Same text size as the panel: 26 px at 0.75 mm per pixel.
        _label = new Label3D
        {
            Name = "Label",
            Font = VrTheme.BodyFont,
            FontSize = 78,
            PixelSize = 0.00025f,
            OutlineSize = 0,
            Position = new Vector3(0, 0, Depth / 2 + 0.001f),
        };
        AddChild(_label);

        _body = new StaticBody3D { Name = "PointerBody", CollisionLayer = UiPointer.PointableLayer, CollisionMask = 0 };
        _body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(Width, Height, Depth) } });
        AddChild(_body);
        _body.InputEvent += OnMouse;
        _body.MouseExited += () => { _hover = false; UpdateLook(); };

        _poke = new PokeSensor
        {
            Name = "Poke",
            FaceSize = new Vector2(Width, Height + 0.03f),
            HoverDistance = 0.05f,
            Position = new Vector3(0, 0, Depth / 2),
        };
        AddChild(_poke);
        _poke.Moved += (_, _, distance) => SetNear(distance < 0.02f);
        _poke.Left += _ => SetNear(false);
        _poke.Pressed += (controller, _) =>
        {
            if (!_collapsed)
                return;
            XRHands.Pulse(controller, XRHaptic.HapticType.Medium);
            OpenRequested?.Invoke();
        };
        UpdateLook();
    }

    private void SetNear(bool near)
    {
        if (near == _nearHand)
            return;
        _nearHand = near;
        UpdateLook();
    }

    private void UpdateLook()
    {
        if (_plate == null)
            return;
        bool lit = _hover || _nearHand || IsGrabbed;
        _plate.FaceColor = IsGrabbed || _pressed ? VrTheme.Accent : lit ? VrTheme.SurfaceHover : VrTheme.Raised;
        _plate.OutlineColor = IsGrabbed || _pressed ? VrTheme.Accent : lit ? VrTheme.Outline : VrTheme.Border;
        _label.Text = _collapsed ? Icons.Cog + "  " + OpenText : Icons.Move + "  " + MoveText;
        _label.Modulate = IsGrabbed || _pressed ? VrTheme.OnAccent : lit || _collapsed ? VrTheme.Text : VrTheme.TextDim;
    }

    private void Drop()
    {
        if (!IsGrabbed)
            return;
        _pointer = null;
        _hand = null;
        UpdateLook();
        Dropped?.Invoke();
    }

    // ---- hand grab -------------------------------------------------------

    public override void _PhysicsProcess(double delta)
    {
        if (_hand != null)
        {
            if (!IsInstanceValid(_hand) || XRHands.Squeeze(_hand) < XRHands.DropLevel)
                Drop();
            return;
        }
        if (!_enabled || _collapsed || _pointer != null)
            return;

        bool squeezed = false;
        XRController3D grabber = null;
        foreach (var controller in _poke.Controllers)
        {
            if (XRHands.Squeeze(controller) < XRHands.GrabLevel)
                continue;
            squeezed = true;
            grabber = controller;
        }
        // Only a fresh squeeze grabs: moving a closed fist past the bar does not.
        if (squeezed && !_squeezed && _nearHand)
        {
            _hand = grabber;
            XRHands.Pulse(grabber, XRHaptic.HapticType.Medium);
            UpdateLook();
            Grabbed?.Invoke(grabber, false);
        }
        _squeezed = squeezed;
    }

    // ---- laser -----------------------------------------------------------

    public void PointerMove(UiPointer pointer, Vector3 point)
    {
        if (_hover)
            return;
        _hover = true;
        UpdateLook();
    }

    public void PointerPress(UiPointer pointer, Vector3 point)
    {
        if (_collapsed)
        {
            _pressed = true;
            UpdateLook();
            return;
        }
        if (IsGrabbed)
            return;
        _pointer = pointer;
        UpdateLook();
        Grabbed?.Invoke(pointer.Controller, true);
    }

    public void PointerRelease(UiPointer pointer, Vector3 point)
    {
        if (_collapsed && _pressed)
        {
            _pressed = false;
            UpdateLook();
            OpenRequested?.Invoke();
        }
        if (_pointer == pointer)
            Drop();
    }

    public void PointerExit(UiPointer pointer)
    {
        _hover = false;
        _pressed = false;
        UpdateLook();
    }

    public bool IsHandNear(XRController3D controller) => _poke.Tracks(controller);
    public bool WantsStick(UiPointer pointer) => _pointer == pointer;

    public void PointerStick(UiPointer pointer, Vector2 stick, float delta)
    {
        if (_pointer == pointer)
            PushPull?.Invoke(stick.Y * delta);
    }

    // ---- mouse -----------------------------------------------------------

    private void OnMouse(Node camera, InputEvent ev, Vector3 position, Vector3 normal, long shapeIdx)
    {
        if (!_hover)
        {
            _hover = true;
            UpdateLook();
        }
        if (_collapsed && ev is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true })
            OpenRequested?.Invoke();
    }
}
