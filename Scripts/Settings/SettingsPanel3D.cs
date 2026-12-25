using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Cabinets;
using Xrcade.UI;

namespace Xrcade.Settings;

/// <summary>
/// Shows a <see cref="SettingsPanel"/> on a quad in the 3D world. It can be used by
/// - touching it with a hand ball (<see cref="PokeSensor"/>);
/// - pointing a controller at it and pulling the trigger (<see cref="UiPointer"/>);
/// - clicking it with the mouse on the desktop, in the room or flat on the screen (<see cref="DesktopMenu"/>).
/// Dragging up or down anywhere but on a slider scrolls, like on a phone.
///
/// The panel lives at its home place beside the cabinets (<see cref="SetHome"/>). The menu button
/// (or holding B / Y) brings it in front of the player, next to a cabinet rather than inside or in
/// front of it, and closes it again. Closed, it leaves a small "Settings" button at home, and beside it the
/// play lock button, which also stays while play lock is on. The bar below the panel moves it.
///
/// The menu is only redrawn after something in it changed (<see cref="Wake"/>), so an open panel
/// nobody touches costs no more than a picture on the wall.
///
/// Builds all its nodes itself, so the scene (Scenes/Settings/settings_panel.tscn) is just this node.
/// </summary>
public partial class SettingsPanel3D : Node3D, IPointerTarget
{
    public const string Group = "xrcade_settings_panel";

    /// <summary>Size of the panel in metres.</summary>
    [Export] public Vector2 PanelSize = new(0.9f, 0.675f);
    /// <summary>Layout size of the UI in pixels. 13.3 px per cm with the default size.</summary>
    [Export] public Vector2I Resolution = new(1200, 900);
    /// <summary>Rendered pixels per layout pixel; above 1 keeps text crisp up close.</summary>
    [Export] public float RenderScale = 1.35f;

    /// <summary>Controller button that opens and closes the panel.</summary>
    [Export] public string MenuAction = "menu_button";
    /// <summary>Held for <see cref="MenuHoldSeconds"/> it does the same, for controllers whose menu
    /// button belongs to the system (Valve Index, right Touch controller).</summary>
    [Export] public string MenuHoldAction = "by_button";
    [Export] public float MenuHoldSeconds = 0.8f;

    private const float DragThreshold = 26f; // px, about 2 cm
    private const float ScrollSpeed = 1100f; // px per second at full stick
    private const float StickReach = 1.5f;
    /// <summary>Redrawing goes on this long after the last change; longer than any transition.</summary>
    private const double AwakeSeconds = 0.3;
    private const float SameSpot = 0.75f; // px a resting pointer may tremble
    private const float SlabMargin = 0.01f;
    private const float SlabRadius = 0.024f;
    private static readonly Vector2 Nowhere = new(-1000, -1000);
    private static readonly float[] SizeScales = { 0.8f, 1f, 1.25f };

    private SubViewport _viewport;
    private SettingsPanel _panel;
    private PokeCursor _cursor;
    private Node3D _content;
    private StaticBody3D _body;
    private PokeSensor _poke;
    private PanelHandle _handle;
    private LockButton _lock;
    private Vector2 _mediumSize;

    private XROrigin3D _origin;
    private Camera3D _head;
    private readonly Dictionary<XRController3D, float> _menuHeld = new();
    private readonly List<(XRController3D controller, XRController3D.ButtonPressedEventHandler down, XRController3D.ButtonReleasedEventHandler up)> _menuButtons = new();

    private Transform3D _home;
    private bool _summoned;
    private bool _homeMovedByPlayer;
    private bool _locked;
    private bool _openBeforeLock = true;

    /// <summary>Stands for the mouse on the PC screen where a hand or laser would be.</summary>
    private readonly object _screen = new();

    // One "mouse" in the viewport: whoever holds it is the source (hand, laser or the real mouse).
    private object _source;
    private bool _down;
    private bool _dragging;
    private bool _canDrag;
    private Vector2 _pressPixel;
    private Vector2 _lastPixel;

    private XRController3D _grabber;
    private Vector3 _grabOffset;
    private double _awake;

    public SubViewport Viewport => _viewport;
    public SettingsPanel Panel => _panel;
    /// <summary>The panel in the room is open.</summary>
    public bool IsOpen { get; private set; } = true;
    /// <summary>The menu is open on the PC screen, whether or not it is in the room.</summary>
    public bool IsOnScreen
    {
        get => _onScreen;
        set
        {
            if (value == _onScreen)
                return;
            _onScreen = value;
            if (!value)
                ScreenLeave();
            if (!IsUsed)
                _panel.OnHidden();
            Wake();
            ScreenChanged?.Invoke();
        }
    }
    public event System.Action ScreenChanged;
    private bool _onScreen;
    private bool IsUsed => IsOpen || _onScreen;
    /// <summary>The player chose another menu size.</summary>
    public event System.Action Resized;
    /// <summary>How much further each side reaches than at the medium size, in metres.</summary>
    public float ExtraHalfWidth => (PanelSize.X - _mediumSize.X) / 2;

    public override void _EnterTree()
    {
        AddToGroup(Group);
        // Before any _Ready: CabinetLoader sets the home place from its own.
        _home = GlobalTransform;
        _mediumSize = PanelSize;
        PanelSize = _mediumSize * ChosenScale;
    }

    private static float ChosenScale => SizeScales[PlayerSettings.MenuSize.Value];

    public override void _Ready()
    {
        _viewport = new SubViewport
        {
            Name = "Viewport",
            Size = new Vector2I(Mathf.RoundToInt(Resolution.X * RenderScale), Mathf.RoundToInt(Resolution.Y * RenderScale)),
            Size2DOverride = Resolution,
            Size2DOverrideStretch = true,
            Disable3D = true,
            GuiEmbedSubwindows = true,
            TransparentBg = false,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
        };
        AddChild(_viewport);
        GetTree().NodeAdded += WatchForChanges; // before the menu builds its controls
        VisibilityChanged += () =>
        {
            // Nobody can see what they hold down on a hidden panel.
            if (!IsVisibleInTree() && _source != _screen)
                CancelPress();
            Wake();
        };

        _panel = new SettingsPanel { Name = "SettingsPanel" };
        _panel.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        // Whoever pressed the button closes the menu where they see it.
        _panel.CloseRequested += () =>
        {
            if (_source == _screen || !IsOpen)
                IsOnScreen = false;
            else
                Close();
        };
        _viewport.AddChild(_panel);

        _cursor = new PokeCursor { Name = "Cursor", Visible = false, ZIndex = 100 };
        _viewport.AddChild(_cursor);

        BuildContent();

        _handle = new PanelHandle
        {
            Name = "Handle",
            Position = HandlePosition,
        };
        AddChild(_handle);
        _handle.Grabbed += BeginGrab;
        _handle.Dropped += EndGrab;
        _handle.PushPull += amount => _grabOffset *= Mathf.Clamp(1f + amount * 1.5f, 0.5f, 2f);
        _handle.OpenRequested += () => Open();

        AddChild(_lock = new LockButton { Name = "Lock", Position = new Vector3(LockButton.Width + 0.02f, 0, 0) });
        _lock.Activated += () => PlayerSettings.Locked.Value = !PlayerSettings.Locked.Value;

        AddChild(new DesktopMenu(this) { Name = "DesktopMenu" });
        GetViewport().PhysicsObjectPicking = true;

        _locked = PlayerSettings.Locked.Value;
        Config.Changed += OnConfigChanged;
        if (_locked)
            IsOpen = false;
        Apply();
        Callable.From(FindRig).CallDeferred();
    }

    /// <summary>The picture of the menu and what the player touches, in the size of <see cref="PanelSize"/>.</summary>
    private void BuildContent()
    {
        _content = new Node3D { Name = "Content" };
        AddChild(_content);
        _content.AddChild(new MeshInstance3D
        {
            Name = "Screen",
            Mesh = new QuadMesh { Size = PanelSize },
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoTexture = _viewport.GetTexture(),
                TextureFilter = BaseMaterial3D.TextureFilterEnum.Linear,
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
        _content.AddChild(new RoundedPlate(PanelSize + Vector2.One * SlabMargin * 2, SlabRadius, 0.012f, VrTheme.Border, VrTheme.Border)
        {
            Name = "Back",
            Position = new Vector3(0, 0, -0.0015f),
        });

        // Target of the laser and the mouse. On its own layer, so nothing in the room reacts to it.
        _body = new StaticBody3D { Name = "PointerBody", CollisionLayer = UiPointer.PointableLayer, CollisionMask = 0 };
        _body.AddChild(new CollisionShape3D
        {
            Shape = new BoxShape3D { Size = new Vector3(PanelSize.X, PanelSize.Y, 0.01f) },
            Position = new Vector3(0, 0, -0.005f),
        });
        _content.AddChild(_body);
        _body.InputEvent += OnMouseInput;
        _body.MouseExited += () => { if (!_down) Leave(this); };

        _poke = new PokeSensor { Name = "Poke", FaceSize = PanelSize };
        _content.AddChild(_poke);
        _poke.Moved += OnPokeMoved;
        _poke.Pressed += (hand, face) =>
        {
            Press(hand, FaceToPixel(face));
            XRHands.Pulse(hand, XRHaptic.HapticType.Light);
        };
        _poke.Released += (hand, face) => Release(hand, FaceToPixel(face));
        _poke.Left += hand => { _cursor.Visible = false; Leave(hand); };
    }

    private void UseChosenSize()
    {
        Vector2 size = _mediumSize * ChosenScale;
        if (!IsInsideTree() || size.IsEqualApprox(PanelSize))
            return;
        CancelPress();
        _source = null;
        RemoveChild(_content);
        _content.QueueFree();
        PanelSize = size;
        BuildContent();
        Apply();
        Resized?.Invoke();
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        GetTree().NodeAdded -= WatchForChanges;
        foreach (var (controller, down, up) in _menuButtons)
        {
            if (!IsInstanceValid(controller))
                continue;
            controller.ButtonPressed -= down;
            controller.ButtonReleased -= up;
        }
        _menuButtons.Clear();
    }

    private Vector3 HandlePosition => new(0, -PanelSize.Y / 2 - 0.02f - PanelHandle.Height / 2, 0);

    // ---- redraw on demand --------------------------------------------------

    /// <summary>Everything drawn in the menu wakes it when it redraws itself.</summary>
    private void WatchForChanges(Node node)
    {
        if (node is CanvasItem item && _viewport.IsAncestorOf(item))
            item.Draw += Wake;
    }

    /// <summary>Redraws the menu for a moment, long enough for a transition to finish.</summary>
    private void Wake()
    {
        if (!IsUsed)
            return;
        _awake = AwakeSeconds;
        _viewport.RenderTargetUpdateMode = _onScreen ? SubViewport.UpdateMode.Always : SubViewport.UpdateMode.WhenParentVisible;
    }

    private void FallAsleep(double delta)
    {
        if (_awake <= 0)
            return;
        _awake -= delta;
        if (_awake <= 0)
            _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
    }

    // ---- open, close, place ---------------------------------------------

    /// <summary>
    /// Sets where the panel lives, e.g. beside the cabinets, and moves it there unless the player
    /// called it in front of them. Ignored once the player has moved the panel by hand.
    /// </summary>
    public void SetHome(Transform3D home)
    {
        if (_homeMovedByPlayer)
            return;
        _home = home;
        if (!_summoned)
            GlobalTransform = home;
    }

    public Transform3D Home => _home;

    /// <summary>Keeps a panel the player called next to them when they are moved.</summary>
    public void CarryWithPlayer(Transform3D move)
    {
        if (_summoned)
            GlobalTransform = move * GlobalTransform;
    }

    /// <summary>Shows the panel where it is.</summary>
    public void Open()
    {
        IsOpen = true;
        Apply();
    }

    /// <summary>Closes the panel and sends it home, where its "Settings" button stays.</summary>
    public void Close()
    {
        IsOpen = false;
        _summoned = false;
        GlobalTransform = _home;
        Apply();
    }

    /// <summary>Menu button: closes the panel when the player is looking at it, else brings it to them.</summary>
    public void Toggle()
    {
        if (IsOpen && IsInView())
            Close();
        else
            Summon();
    }

    /// <summary>Opens the panel in front of the player, turned to them and clear of the cabinets.</summary>
    public void Summon()
    {
        if (_head == null)
        {
            Open();
            return;
        }
        Vector3 eye = _head.GlobalPosition;
        Vector3 forward = -_head.GlobalBasis.Z;
        forward.Y = 0;
        forward = forward.LengthSquared() > 1e-4f ? forward.Normalized() : Vector3.Forward;

        var obstacles = NodeFinder.FindFirst<CabinetLoader>(GetTree().CurrentScene ?? GetTree().Root)?.GetObstacles()
            ?? new List<Aabb>();
        Vector3 best = Place(eye, forward);
        // At a cabinet, straight ahead is the play area: take the nearest free side instead.
        foreach (float angle in new[] { 0f, 40f, -40f, 65f, -65f, 90f, -90f, 125f, -125f, 180f })
        {
            Vector3 candidate = Place(eye, forward.Rotated(Vector3.Up, Mathf.DegToRad(angle)));
            if (obstacles.Any(box => Blocks(candidate, eye, box)))
                continue;
            best = candidate;
            break;
        }
        GlobalTransform = Facing(best, eye);
        _summoned = true;
        Open();
    }

    private static Vector3 Place(Vector3 eye, Vector3 direction) => eye + direction * PlayerSettings.MenuDistance.Value / 100f + Vector3.Down * 0.2f;

    private bool Blocks(Vector3 centre, Vector3 eye, Aabb box)
    {
        var t = Facing(centre, eye);
        for (int x = -2; x <= 2; x++)
        {
            for (int y = -1; y <= 1; y++)
            {
                Vector3 p = t * new Vector3(x * PanelSize.X / 4, y * PanelSize.Y / 2, 0);
                if (box.HasPoint(p))
                    return true;
            }
        }
        return false;
    }

    /// <summary>Upright, front turned to the eye, leaning back a little when it is below eye level.</summary>
    private static Transform3D Facing(Vector3 position, Vector3 eye)
    {
        Vector3 toEye = eye - position;
        float flat = new Vector2(toEye.X, toEye.Z).Length();
        if (flat < 1e-3f)
            return new Transform3D(Basis.Identity, position);
        float yaw = Mathf.Atan2(toEye.X, toEye.Z);
        float pitch = Mathf.Clamp(Mathf.Atan2(toEye.Y, flat), Mathf.DegToRad(-35), Mathf.DegToRad(35));
        return new Transform3D(new Basis(Vector3.Up, yaw) * new Basis(Vector3.Right, -pitch), position);
    }

    private bool IsInView()
    {
        if (_head == null)
            return true;
        Vector3 to = GlobalPosition - _head.GlobalPosition;
        return to.Length() < 1.5f && Mathf.RadToDeg((-_head.GlobalBasis.Z).AngleTo(to)) < 50f;
    }

    private void OnConfigChanged(string path)
    {
        // Later: the button that chose it is part of what gets replaced.
        if (path == PlayerSettings.MenuSize.Path || path == "player")
            Callable.From(UseChosenSize).CallDeferred();
        if (path != PlayerSettings.LockedPath && path != "player")
            return;
        bool locked = PlayerSettings.Locked.Value;
        if (locked == _locked)
            return;
        _locked = locked;
        if (locked)
        {
            _openBeforeLock = IsOpen && !_summoned;
            Close();
        }
        else if (_openBeforeLock && !IsOpen)
        {
            Open();
        }
        Apply();
    }

    private void Apply()
    {
        if (!IsOpen)
        {
            _cursor.Visible = false;
            if (_source != _screen)
                CancelPress();
            if (!_onScreen)
                _panel.OnHidden();
        }
        else
        {
            _panel.OnShown();
        }
        _content.Visible = IsOpen;
        _awake = 0;
        _viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        Wake();
        _body.CollisionLayer = IsOpen ? UiPointer.PointableLayer : 0;
        _body.InputRayPickable = IsOpen;
        _poke.Enabled = IsOpen;
        _handle.Collapsed = !IsOpen;
        _handle.Position = IsOpen ? HandlePosition : Vector3.Zero;
        // Locked means playing: nothing to bump into but the lock, only the menu button opens the panel.
        _handle.Enabled = IsOpen || !_locked;
        _lock.Locked = _locked;
        _lock.Enabled = !IsOpen;
    }

    // ---- menu button -----------------------------------------------------

    private void FindRig()
    {
        if (!IsInsideTree())
            return;
        _origin = NodeFinder.FindFirst<XROrigin3D>(GetTree().CurrentScene ?? GetTree().Root);
        if (_origin == null)
            return;
        _head = NodeFinder.FindFirst<XRCamera3D>(_origin);
        foreach (Node child in _origin.GetChildren())
        {
            if (child is not XRController3D controller)
                continue;
            XRController3D.ButtonPressedEventHandler down = null;
            XRController3D.ButtonReleasedEventHandler up = null;
            down = name =>
            {
                if (name == MenuAction)
                    ToggleFrom(controller);
                else if (name == MenuHoldAction && PlayerSettings.MenuOnHold.Value)
                    _menuHeld[controller] = 0f;
            };
            up = name => { if (name == MenuHoldAction) _menuHeld.Remove(controller); };
            controller.ButtonPressed += down;
            controller.ButtonReleased += up;
            _menuButtons.Add((controller, down, up));
        }
    }

    private void ToggleFrom(XRController3D controller)
    {
        XRHands.Pulse(controller, XRHaptic.HapticType.Medium);
        Toggle();
    }

    public override void _Process(double delta)
    {
        FallAsleep(delta);
        foreach (var controller in _menuHeld.Keys.ToArray())
        {
            _menuHeld[controller] += (float)delta;
            if (_menuHeld[controller] < MenuHoldSeconds)
                continue;
            _menuHeld.Remove(controller);
            ToggleFrom(controller);
        }

        if (_grabber != null && IsInstanceValid(_grabber))
        {
            Vector3 handle = _grabber.GlobalTransform * _grabOffset;
            Vector3 eye = _head?.GlobalPosition ?? _grabber.GlobalPosition;
            // Keep the bar where it was grabbed and turn the panel above it to the player.
            var facing = Facing(handle, eye);
            facing.Origin = handle - facing.Basis * HandlePosition;
            GlobalTransform = facing;
        }
    }

    // ---- moving ----------------------------------------------------------

    private void BeginGrab(XRController3D controller, bool byLaser)
    {
        CancelPress();
        _poke.Enabled = false;
        _grabber = controller;
        _grabOffset = controller.GlobalTransform.AffineInverse() * _handle.GlobalPosition;
    }

    private void EndGrab()
    {
        _grabber = null;
        _poke.Enabled = IsOpen;
        if (_summoned || !IsOpen)
            return;
        // Moved from its usual place: that is where it lives now.
        _home = GlobalTransform;
        _homeMovedByPlayer = true;
    }

    // ---- hand ------------------------------------------------------------

    private void OnPokeMoved(XRController3D hand, Vector2 face, float distance)
    {
        Vector2 pixel = FaceToPixel(face);
        Move(hand, pixel);
        _cursor.Visible = true;
        _cursor.Show(pixel, Mathf.Clamp(distance / _poke.HoverDistance, 0f, 1f), _poke.IsPressed);
    }

    // ---- laser -----------------------------------------------------------

    public void PointerMove(UiPointer pointer, Vector3 point) => Move(pointer, WorldToPixel(point));
    public void PointerPress(UiPointer pointer, Vector3 point) => Press(pointer, WorldToPixel(point));
    public void PointerRelease(UiPointer pointer, Vector3 point) => Release(pointer, WorldToPixel(point));
    public void PointerExit(UiPointer pointer) => Leave(pointer);
    public bool IsHandNear(XRController3D controller) => _poke.Tracks(controller);

    public bool WantsStick(UiPointer pointer) =>
        IsOpen && _panel.CanScrollAt(_lastPixel) && pointer.GlobalPosition.DistanceTo(GlobalPosition) < StickReach;

    public void PointerStick(UiPointer pointer, Vector2 stick, float delta)
    {
        if (Mathf.Abs(stick.Y) > Mathf.Abs(stick.X))
            _panel.ScrollBy(_lastPixel, -stick.Y * ScrollSpeed * delta);
    }

    // ---- mouse and keyboard ----------------------------------------------

    private void OnMouseInput(Node camera, InputEvent ev, Vector3 position, Vector3 normal, long shapeIdx) => Mouse(this, ev, WorldToPixel(position));

    private void Mouse(object source, InputEvent ev, Vector2 pixel)
    {
        switch (ev)
        {
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } b:
                if (b.Pressed)
                    Press(source, pixel);
                else
                    Release(source, pixel);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                _panel.ScrollBy(pixel, 80);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                _panel.ScrollBy(pixel, -80);
                break;
            case InputEventMouseMotion:
                Move(source, pixel);
                break;
        }
    }

    public override void _Input(InputEvent ev)
    {
        switch (ev)
        {
            // Mouse released outside the panel while dragging a slider: release inside too.
            case InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false } when _source == this && _down:
                Release(this, _lastPixel);
                break;
            // The panel's viewport gets no keyboard of its own. Pass keys on only while it asks for one.
            case InputEventKey key when IsOpen && !_onScreen:
                if (TakeKey(key))
                    GetViewport().SetInputAsHandled();
                break;
        }
    }

    /// <summary>Key on the PC keyboard. True when the menu had use for it.</summary>
    public bool TakeKey(InputEventKey key)
    {
        if (_panel.HandleKey(key))
            return true;
        if (!_panel.IsTyping)
            return false;
        _viewport.PushInput(key, true);
        return true;
    }

    // ---- mouse on the PC screen --------------------------------------------

    public void ScreenInput(InputEventMouse ev, Vector2 pixel) => Mouse(_screen, ev, pixel);
    public void ScreenLeave() => Leave(_screen);

    // ---- shared pointer --------------------------------------------------

    private void Move(object source, Vector2 pixel)
    {
        if (_source != source)
        {
            // The first one there keeps the cursor until it leaves or another one presses.
            if (_source != null)
                return;
            _source = source;
        }
        if (_down && !_dragging && _canDrag && Mathf.Abs(pixel.Y - _pressPixel.Y) > DragThreshold)
        {
            // A drag, not a click: let go of the button without pressing it, then scroll.
            _dragging = true;
            SendMotion(Nowhere, true);
            SendButton(false, Nowhere);
            _lastPixel = pixel;
            return;
        }
        if (_dragging)
        {
            _panel.ScrollBy(_pressPixel, _lastPixel.Y - pixel.Y);
            _lastPixel = pixel;
            return;
        }
        SendMotion(pixel, _down);
    }

    private void Press(object source, Vector2 pixel)
    {
        if (_down)
            return;
        _source = source;
        SendMotion(pixel, false);
        _canDrag = _panel.CanDragScrollAt(pixel, _viewport.GuiGetHoveredControl());
        _pressPixel = pixel;
        _down = true;
        _dragging = false;
        _panel.OnPress(_viewport.GuiGetHoveredControl());
        SendButton(true, pixel);
    }

    private void Release(object source, Vector2 pixel)
    {
        if (!_down || _source != source)
            return;
        _down = false;
        if (_dragging)
        {
            _dragging = false;
            SendMotion(pixel, false);
            return;
        }
        SendMotion(pixel, true);
        SendButton(false, pixel);
    }

    private void Leave(object source)
    {
        if (_source != source)
            return;
        CancelPress();
        _source = null;
        SendMotion(Nowhere, false); // clears the hover highlight
    }

    private void CancelPress()
    {
        if (!_down)
            return;
        _down = false;
        if (!_dragging)
        {
            SendMotion(Nowhere, true);
            SendButton(false, Nowhere);
        }
        _dragging = false;
    }

    private Vector2 WorldToPixel(Vector3 world)
    {
        Vector3 local = ToLocal(world);
        return FaceToPixel(new Vector2(local.X, local.Y));
    }

    private Vector2 FaceToPixel(Vector2 face)
    {
        float u = Mathf.Clamp(face.X / PanelSize.X + 0.5f, 0f, 1f);
        float v = Mathf.Clamp(0.5f - face.Y / PanelSize.Y, 0f, 1f);
        return new Vector2(u * Resolution.X, v * Resolution.Y);
    }

    private void SendMotion(Vector2 pixel, bool pressed)
    {
        var motion = new InputEventMouseMotion
        {
            Position = pixel,
            GlobalPosition = pixel,
            Relative = pixel - _lastPixel,
            ButtonMask = pressed ? MouseButtonMask.Left : 0,
        };
        if (_lastPixel.DistanceTo(pixel) > SameSpot)
            Wake();
        _lastPixel = pixel;
        _viewport.PushInput(motion, true);
    }

    private void SendButton(bool pressed, Vector2 pixel)
    {
        _viewport.PushInput(new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left,
            Pressed = pressed,
            Position = pixel,
            GlobalPosition = pixel,
            ButtonMask = pressed ? MouseButtonMask.Left : 0,
        }, true);
    }

    /// <summary>Ring that closes in as the hand gets closer, so the player sees where a poke lands.
    /// Always wider than a default hand ball (7 cm), which would hide it.</summary>
    private partial class PokeCursor : Control
    {
        private float _far;
        private bool _pressed;

        public PokeCursor()
        {
            MouseFilter = MouseFilterEnum.Ignore;
        }

        public void Show(Vector2 pixel, float far, bool pressed)
        {
            if (Position.DistanceTo(pixel) < SameSpot && Mathf.Abs(_far - far) < 0.02f && _pressed == pressed)
                return;
            Position = pixel;
            _far = far;
            _pressed = pressed;
            QueueRedraw();
        }

        public override void _Draw()
        {
            float radius = Mathf.Lerp(52f, 100f, _far);
            Color color = _pressed ? VrTheme.Accent : Colors.White;
            DrawArc(Vector2.Zero, radius, 0, Mathf.Tau, 48, new Color(0, 0, 0, 0.6f), 8f, true);
            DrawArc(Vector2.Zero, radius, 0, Mathf.Tau, 48, color with { A = Mathf.Lerp(1f, 0.35f, _far) }, 4f, true);
            if (_pressed)
                DrawCircle(Vector2.Zero, 8f, color);
        }
    }
}
