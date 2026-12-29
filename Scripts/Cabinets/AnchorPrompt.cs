using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.GameState;
using Xrcade.Settings;
using Xrcade.UI;

namespace Xrcade.Cabinets;

/// <summary>
/// The small menu at an empty place: standing near it for a moment asks which cabinet shall stand
/// there. Opened once per stay; after a choice or "Not now" it stays closed until the player has
/// walked away.
/// </summary>
public partial class AnchorPrompt : Node3D, IPointerTarget
{
    public const float DwellSeconds = 0.6f;
    public const float NearDistance = 1.1f;
    public const float StayDistance = 1.6f;
    public const float PanelMiddleHeight = 1.3f;

    public static readonly Vector2 MaxPanelSize = new(0.82f, 0.492f);
    public static readonly Vector2I Resolution = new(900, 540);
    public Vector2 PanelSize { get; private set; } = MaxPanelSize;
    public Vector2I ViewSize { get; private set; } = Resolution;

    private const float RenderScale = 1.35f;
    private const float ScrollSpeed = 1100f;
    private const int PageMargin = 26;
    private static readonly Vector2 Nowhere = new(-1000, -1000);

    private CabinetAnchors _anchors;
    private XRController3D _touchHand;

    private SubViewport _viewport;
    private PanelContainer _root;
    private ScrollContainer _scroll;
    private VBoxContainer _list;
    private GridContainer _cardsGrid;
    private Label _title;
    private Label _error;
    private Button _notNow;
    private readonly Dictionary<string, ChoiceCard> _cards = new(StringComparer.OrdinalIgnoreCase);
    private Node3D _content;
    private MeshInstance3D _screen;
    private QuadMesh _quad;
    private RoundedPlate _back;
    private StaticBody3D _body;
    private BoxShape3D _bodyShape;
    private PokeSensor _poke;

    private XRCamera3D _head;
    private XROrigin3D _origin;

    private double _dwell;
    private string _dwellPlace = "";
    private bool _needLeave;
    private string _latchPlace = "";
    private AnchorPose _latchPose;
    private bool _pendingChoice;
    private bool _down;
    private Vector2 _lastPixel;
    private int _viewHeight = Resolution.Y;

    public bool IsOpen { get; private set; }
    public string PlaceId { get; private set; } = "";
    public string Title => _title?.Text ?? "";
    public SubViewport Viewport => _viewport;
    public Node3D Content => _content;
    public string Problem => _error?.Text ?? "";

    internal void Bind(CabinetAnchors anchors)
    {
        _anchors = anchors;
    }

    public override void _Ready()
    {
        BuildUi();
        BuildPanel();
        ApplyOpen(false);
    }

    private void BuildUi()
    {
        _viewport = new SubViewport
        {
            Name = "Viewport",
            Size = new Vector2I(Mathf.RoundToInt(Resolution.X * RenderScale), Mathf.RoundToInt(Resolution.Y * RenderScale)),
            Size2DOverride = ViewSize,
            Size2DOverrideStretch = true,
            Disable3D = true,
            GuiEmbedSubwindows = true,
            TransparentBg = false,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled,
        };
        AddChild(_viewport);

        _root = new PanelContainer
        {
            Name = "Prompt",
            Theme = VrTheme.Create(24),
        };
        _root.AddThemeStyleboxOverride("panel", VrTheme.Box(VrTheme.Background, VrTheme.Border, 0, 0));
        _root.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        _viewport.AddChild(_root);

        var margin = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        margin.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        foreach (string side in new[] { "margin_left", "margin_top", "margin_right", "margin_bottom" })
            margin.AddThemeConstantOverride(side, PageMargin);
        _root.AddChild(margin);

        _scroll = new ScrollContainer
        {
            Name = "Scroll",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            FocusMode = Control.FocusModeEnum.None,
            MouseFilter = Control.MouseFilterEnum.Pass,
        };
        margin.AddChild(_scroll);

        _list = new VBoxContainer
        {
            Name = "List",
            MouseFilter = Control.MouseFilterEnum.Pass,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkBegin,
        };
        _list.AddThemeConstantOverride("separation", 14);
        _scroll.AddChild(_list);
        _list.MinimumSizeChanged += UpdateHeight;

        _title = new Label
        {
            Name = "Title",
            ThemeTypeVariation = VrTheme.Title,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
        };
        _list.AddChild(_title);

        _cardsGrid = new GridContainer { Name = "Cards", Columns = 2, MouseFilter = Control.MouseFilterEnum.Pass };
        _cardsGrid.AddThemeConstantOverride("h_separation", 12);
        _cardsGrid.AddThemeConstantOverride("v_separation", 12);
        _list.AddChild(_cardsGrid);

        _error = new Label
        {
            Name = "Error",
            ThemeTypeVariation = VrTheme.Hint,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false,
        };
        _error.AddThemeColorOverride("font_color", VrTheme.Danger);
        _list.AddChild(_error);

        var footer = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        footer.AddThemeConstantOverride("separation", 12);
        footer.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });
        _notNow = new Button
        {
            Name = "NotNow",
            Text = "Not now",
            CustomMinimumSize = new Vector2(220, 64),
            FocusMode = Control.FocusModeEnum.None,
            ThemeTypeVariation = VrTheme.GhostButton,
        }.Smooth();
        _notNow.Pressed += NotNow;
        footer.AddChild(_notNow);
        _list.AddChild(footer);
    }

    private void BuildPanel()
    {
        _content = new Node3D { Name = "Content" };
        AddChild(_content);
        _quad = new QuadMesh { Size = PanelSize };
        _content.AddChild(_screen = new MeshInstance3D
        {
            Name = "Screen",
            Mesh = _quad,
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                AlbedoTexture = _viewport.GetTexture(),
                TextureFilter = BaseMaterial3D.TextureFilterEnum.Linear,
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        });
        RebuildBack();

        _body = new StaticBody3D { Name = "PointerBody", CollisionLayer = UiPointer.PointableLayer, CollisionMask = 0 };
        _bodyShape = new BoxShape3D { Size = new Vector3(PanelSize.X, PanelSize.Y, 0.01f) };
        _body.AddChild(new CollisionShape3D
        {
            Shape = _bodyShape,
            Position = new Vector3(0, 0, -0.005f),
        });
        _content.AddChild(_body);
        _body.InputEvent += OnBodyMouse;
        _body.MouseExited += () =>
        {
            if (!_down)
                SendMotion(Nowhere, false);
        };

        _poke = new PokeSensor { Name = "Poke", FaceSize = PanelSize };
        _content.AddChild(_poke);
        _poke.Moved += (hand, face, _) =>
        {
            _touchHand = hand;
            SendMotion(FaceToPixel(face), _down);
        };
        _poke.Pressed += (hand, face) =>
        {
            _touchHand = hand;
            Press(FaceToPixel(face));
            XRHands.Pulse(hand, XRHaptic.HapticType.Light);
        };
        _poke.Released += (_, face) => Release(FaceToPixel(face));
        _poke.Left += _ =>
        {
            _touchHand = null;
            if (!_down)
                SendMotion(Nowhere, false);
        };
    }

    private void RebuildBack()
    {
        if (_back != null && IsInstanceValid(_back))
        {
            if (_back.GetParent() == _content)
                _content.RemoveChild(_back);
            _back.QueueFree();
        }
        _back = new RoundedPlate(PanelSize + Vector2.One * 0.02f, 0.024f, 0.012f, VrTheme.Border, VrTheme.Border)
        {
            Name = "Back",
            Position = new Vector3(0, 0, -0.0015f),
        };
        _content.AddChild(_back);
        if (_screen != null && _screen.GetParent() == _content)
            _content.MoveChild(_back, Mathf.Min(1, _content.GetChildCount() - 1));
    }

    private void UpdateHeight()
    {
        if (_list == null || _scroll == null || !IsInsideTree())
            return;
        float height = Mathf.Ceil(_list.GetCombinedMinimumSize().Y + PageMargin * 2f);
        int pixels = Mathf.Clamp(Mathf.RoundToInt(Mathf.Max(1f, height)), 1, Resolution.Y);
        if (pixels == _viewHeight)
            return;
        _viewHeight = pixels;
        float scale = MaxPanelSize.X / Resolution.X;
        PanelSize = new Vector2(MaxPanelSize.X, pixels * scale);
        ViewSize = new Vector2I(Resolution.X, pixels);
        _viewport.Size2DOverride = ViewSize;
        _viewport.Size = new Vector2I(Mathf.RoundToInt(Resolution.X * RenderScale), Mathf.RoundToInt(pixels * RenderScale));
        if (_quad != null)
            _quad.Size = PanelSize;
        if (_bodyShape != null)
            _bodyShape.Size = new Vector3(PanelSize.X, PanelSize.Y, 0.01f);
        if (_poke != null)
        {
            _poke.FaceSize = PanelSize;
            foreach (Node child in _poke.GetChildren())
            {
                if (child is CollisionShape3D { Shape: BoxShape3D box })
                {
                    box.Size = new Vector3(PanelSize.X, PanelSize.Y, box.Size.Z);
                    break;
                }
            }
        }
        RebuildBack();
    }

    private void QueueHeight() => Callable.From(UpdateHeight).CallDeferred();

    private bool CanScroll =>
        _scroll != null && _scroll.GetVScrollBar().MaxValue > _scroll.GetVScrollBar().Page + 0.5;

    private void ScrollBy(float pixels)
    {
        if (_scroll == null)
            return;
        ScrollBar bar = _scroll.GetVScrollBar();
        float max = Mathf.Max(0f, (float)(bar.MaxValue - bar.Page));
        _scroll.ScrollVertical = Mathf.Clamp(Mathf.RoundToInt(_scroll.ScrollVertical + pixels), 0, Mathf.RoundToInt(max));
    }

    // ---- opening and closing ---------------------------------------------

    /// <summary>Room changed: close, forget the dwell and any latch.</summary>
    public void RoomReset()
    {
        CloseNow();
        _needLeave = false;
        _latchPlace = "";
        _pendingChoice = false;
    }

    /// <summary>Closes the menu without latching, e.g. when move mode starts.</summary>
    public void Dismiss()
    {
        CloseNow();
    }

    /// <summary>The board or the places changed while the menu may be open.</summary>
    public void OnPlacesChanged()
    {
        if (!IsOpen || _pendingChoice || _anchors == null)
        {
            if (_needLeave && _latchPlace.Length > 0 && _anchors != null && _anchors.FindAnchor(_latchPlace) == null)
            {
                _needLeave = false;
                _latchPlace = "";
            }
            return;
        }
        Anchor anchor = _anchors.FindAnchor(PlaceId);
        if (anchor == null || _anchors.FindClaim(PlaceId) != null)
        {
            CloseNow();
            return;
        }
        RefreshNotes();
    }

    private void Open(string placeId)
    {
        if (_anchors == null)
            return;
        Anchor anchor = _anchors.FindAnchor(placeId);
        if (anchor == null || _anchors.FindClaim(placeId) != null)
            return;
        PlaceId = placeId;
        _title.Text = anchor.Label;
        _error.Text = "";
        _error.Visible = false;
        _pendingChoice = false;
        _down = false;
        _dwell = 0;
        BuildCards(anchor);
        if (_scroll != null)
            _scroll.ScrollVertical = 0;
        GlobalPosition = new Vector3(anchor.Pose.X, PanelMiddleHeight, anchor.Pose.Z);
        XRCamera3D head = Head();
        if (head != null)
            Face(head.GlobalPosition);
        IsOpen = true;
        ApplyOpen(true);
    }

    private void BuildCards(Anchor anchor)
    {
        foreach (Node old in _cardsGrid.GetChildren())
        {
            _cardsGrid.RemoveChild(old);
            old.QueueFree();
        }
        _cards.Clear();
        var available = CabinetRegistry.All.Where(c => c.Available && (anchor.MaxWidth <= 0 || c.Width <= anchor.MaxWidth + 0.001f)).ToList();
        _cardsGrid.Columns = available.Count <= 1 ? 1 : 2;
        foreach (CabinetInfo info in available)
        {
            string id = info.Id;
            var card = new ChoiceCard(info.DisplayName, info.Thumbnail, new Vector2(78, 78), false, true)
            {
                CustomMinimumSize = new Vector2(0, 104),
            };
            if (!ResourceLoader.Exists(info.Thumbnail))
                card.SetPicture(null, Icons.Gamepad);
            card.Toggled += on =>
            {
                if (on && !_pendingChoice)
                    Choose(id);
            };
            _cards[id] = card;
            _cardsGrid.AddChild(card);
        }
        if (available.Count == 0)
        {
            var none = new Label
            {
                Text = "No cabinet fits this place",
                ThemeTypeVariation = VrTheme.Hint,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            _cardsGrid.AddChild(none);
        }
        RefreshNotes();
        SetBusy(false);
        UpdateHeight();
        QueueHeight();
    }

    private void RefreshNotes()
    {
        if (_anchors == null)
            return;
        foreach (var (id, card) in _cards)
            card.Note = _anchors.IsTakenElsewhere(id, PlaceId) ? "Moves here" : "";
    }

    private void Choose(string cabinet)
    {
        if (_pendingChoice || _anchors == null)
            return;
        _pendingChoice = true;
        _error.Visible = false;
        SetBusy(true);
        string place = PlaceId;
        _anchors.Take(place, cabinet, error =>
        {
            if (!IsInstanceValid(this))
                return;
            _pendingChoice = false;
            if (error.Length == 0)
            {
                LatchAndClose();
            }
            else
            {
                _error.Text = error;
                _error.Visible = true;
                UpdateHeight();
                QueueHeight();
                SetBusy(false);
                foreach (ChoiceCard card in _cards.Values)
                    card.SetChosen(false);
            }
        });
    }

    private void NotNow()
    {
        _dwell = 0;
        LatchAndClose();
    }

    private void LatchAndClose()
    {
        if (_anchors != null && _anchors.FindAnchor(PlaceId) is { } anchor)
        {
            _needLeave = true;
            _latchPlace = PlaceId;
            _latchPose = anchor.Pose;
        }
        CloseNow();
        _dwell = 0;
        _dwellPlace = "";
    }

    private void CloseNow()
    {
        IsOpen = false;
        PlaceId = "";
        _dwell = 0;
        _dwellPlace = "";
        _pendingChoice = false;
        if (_down && _viewport != null && IsInstanceValid(_viewport))
        {
            _down = false;
            SendMotion(Nowhere, true);
            SendButton(false, Nowhere);
        }
        _down = false;
        ApplyOpen(false);
    }

    private void ApplyOpen(bool open)
    {
        Visible = open;
        if (_content != null)
            _content.Visible = open;
        if (_body != null)
        {
            _body.CollisionLayer = open ? UiPointer.PointableLayer : 0;
            _body.InputRayPickable = open;
        }
        if (_poke != null)
            _poke.Enabled = open;
        if (_viewport != null)
            _viewport.RenderTargetUpdateMode = open ? SubViewport.UpdateMode.Always : SubViewport.UpdateMode.Disabled;
    }

    private void SetBusy(bool busy)
    {
        if (_notNow != null)
            _notNow.Disabled = busy;
        foreach (ChoiceCard card in _cards.Values)
            card.SetBusy(busy);
    }

    // ---- each frame ------------------------------------------------------

    private XRCamera3D Head()
    {
        if (_head != null && IsInstanceValid(_head) && _head.IsInsideTree())
            return _head;
        _origin = NodeFinder.FindFirst<XROrigin3D>(GetTree().CurrentScene ?? GetTree().Root);
        _head = _origin == null ? null : NodeFinder.FindFirst<XRCamera3D>(_origin);
        return _head;
    }

    private static Vector2 Flat(Vector3 a, Vector3 b) => new(a.X - b.X, a.Z - b.Z);

    private static float Distance(Vector3 head, AnchorPose pose) =>
        new Vector2(head.X - pose.X, head.Z - pose.Z).Length();

    private bool Blocked()
    {
        if (_anchors == null)
            return true;
        if (PlayerSettings.Locked.Value)
            return true;
        if (_anchors.MoveMode)
            return true;
        if (!CabinetLoader.AskAtPlaces.Value)
            return true;
        if (GetTree().GetFirstNodeInGroup(SettingsPanel3D.Group) is SettingsPanel3D panel && (panel.IsOpen || panel.IsOnScreen))
            return true;
        if (GameStates.Instance is { } states)
        {
            foreach (string id in _anchors.LoadedCabinetIds())
            {
                if (states.GetPhase(id) == GamePhase.Playing)
                    return true;
            }
        }
        return false;
    }

    public override void _Process(double delta)
    {
        if (_anchors == null)
            return;
        XRCamera3D head = Head();
        if (head == null)
        {
            if (IsOpen)
                CloseNow();
            _dwell = 0;
            _dwellPlace = "";
            return;
        }
        Vector3 headPosition = head.GlobalPosition;

        AnchorPose latched = _anchors.FindAnchor(_latchPlace)?.Pose ?? _latchPose;
        if (_needLeave && Distance(headPosition, latched) > StayDistance)
        {
            _needLeave = false;
            _latchPlace = "";
        }

        if (Blocked())
        {
            if (IsOpen)
                CloseNow();
            _dwell = 0;
            _dwellPlace = "";
            return;
        }

        if (IsOpen)
        {
            Anchor anchor = _anchors.FindAnchor(PlaceId);
            if (anchor == null || _anchors.FindClaim(PlaceId) != null)
            {
                CloseNow();
                return;
            }
            if (Distance(headPosition, anchor.Pose) > StayDistance)
            {
                CloseNow();
                _needLeave = false;
                _latchPlace = "";
                return;
            }
            Face(headPosition);
            return;
        }

        string near = "";
        AnchorPose nearPose = default;
        float nearDistance = float.MaxValue;
        foreach (Anchor anchor in _anchors.BoardAnchors)
        {
            if (_anchors.FindClaim(anchor.Id) != null)
                continue;
            float distance = Distance(headPosition, anchor.Pose);
            if (distance > NearDistance || distance >= nearDistance)
                continue;
            near = anchor.Id;
            nearPose = anchor.Pose;
            nearDistance = distance;
        }
        if (near.Length == 0)
        {
            _dwell = 0;
            _dwellPlace = "";
            return;
        }
        if (_needLeave && string.Equals(near, _latchPlace, StringComparison.OrdinalIgnoreCase))
            return;
        if (!string.Equals(near, _dwellPlace, StringComparison.OrdinalIgnoreCase))
        {
            _dwellPlace = near;
            _dwell = 0;
        }
        _dwell += delta;
        if (_dwell >= DwellSeconds)
            Open(near);
    }

    private void Face(Vector3 headPosition)
    {
        Vector3 toHead = headPosition - GlobalPosition;
        float flat = new Vector2(toHead.X, toHead.Z).Length();
        if (flat < 1e-3f)
            return;
        float yaw = Mathf.Atan2(toHead.X, toHead.Z);
        GlobalBasis = new Basis(Vector3.Up, yaw);
    }

    // ---- pointer, poke, mouse -------------------------------------------

    private Vector2 FaceToPixel(Vector2 face)
    {
        float u = Mathf.Clamp(face.X / PanelSize.X + 0.5f, 0f, 1f);
        float v = Mathf.Clamp(0.5f - face.Y / PanelSize.Y, 0f, 1f);
        return new Vector2(u * Resolution.X, v * ViewSize.Y);
    }

    private Vector2 WorldToPixel(Vector3 world)
    {
        Vector3 local = ToLocal(world);
        return FaceToPixel(new Vector2(local.X, local.Y));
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

    private void Press(Vector2 pixel)
    {
        if (_down)
            return;
        _down = true;
        SendMotion(pixel, false);
        SendButton(true, pixel);
    }

    private void Release(Vector2 pixel)
    {
        if (!_down)
            return;
        _down = false;
        SendMotion(pixel, true);
        SendButton(false, pixel);
    }

    public void PointerMove(UiPointer pointer, Vector3 point)
    {
        if (!IsOpen || _down)
            return;
        SendMotion(WorldToPixel(point), false);
    }

    public void PointerPress(UiPointer pointer, Vector3 point)
    {
        if (IsOpen)
            Press(WorldToPixel(point));
    }

    public void PointerRelease(UiPointer pointer, Vector3 point)
    {
        Release(WorldToPixel(point));
    }

    public void PointerExit(UiPointer pointer)
    {
        if (!_down)
            SendMotion(Nowhere, false);
    }

    public bool IsHandNear(XRController3D controller) => _poke.Tracks(controller);
    public bool WantsStick(UiPointer pointer) => IsOpen && CanScroll;
    public void PointerStick(UiPointer pointer, Vector2 stick, float delta)
    {
        if (IsOpen && Mathf.Abs(stick.Y) > Mathf.Abs(stick.X))
            ScrollBy(-stick.Y * ScrollSpeed * delta);
    }

    private void OnBodyMouse(Node camera, InputEvent ev, Vector3 position, Vector3 normal, long shapeIdx)
    {
        if (!IsOpen)
            return;
        Vector2 pixel = WorldToPixel(position);
        switch (ev)
        {
            case InputEventMouseMotion:
                SendMotion(pixel, _down);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } button:
                if (button.Pressed)
                    Press(pixel);
                else
                    Release(pixel);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                ScrollBy(80);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                ScrollBy(-80);
                break;
        }
    }

    public override void _Input(InputEvent ev)
    {
        if (_down && ev is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: false })
            Release(_lastPixel);
    }
}
