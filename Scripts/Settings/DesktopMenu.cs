using Godot;
using Xrcade.UI;

namespace Xrcade.Settings;

/// <summary>
/// The settings on the PC screen, for the mouse: a small button in the corner of the desktop view, and the menu in the
/// middle of it. F8 opens and closes it, also when the button is hidden, and brings the button back.
///
/// It shows the same menu as <see cref="SettingsPanel3D"/> does in the room, so there is only one. It draws where the
/// PC shows XRCade: in the main window, or in the spectator's view while a headset has the main one. When the
/// spectator is off then, F8 opens a window for it.
/// </summary>
public partial class DesktopMenu : Node
{
    private const Key Shortcut = Key.F8;
    private const int Edge = 16, ButtonHeight = 44, LayerNumber = 50;
    private const float ScrimAlpha = 0.6f;
    private const double MessageSeconds = 5;
    private static readonly Vector2I OwnWindowSize = new(1000, 750);

    public static readonly BoolSetting ButtonOn = new()
    {
        Path = "spectator.settings_button", Label = "Settings button on PC", Default = true,
        Hint = "F8 opens the settings on the PC screen, also without the button, and brings the button back.",
    };

    private readonly SettingsPanel3D _menu;
    private readonly CanvasLayer _layer = new() { Name = "DesktopMenu", Layer = LayerNumber };
    private Surface _surface;
    private Window _own;

    public DesktopMenu() { }
    public DesktopMenu(SettingsPanel3D menu) => _menu = menu;

    public bool IsOpen => _menu.IsOnScreen;

    public override void _Ready()
    {
        _surface = new Surface(this, _menu);
        _layer.AddChild(_surface);
        Config.Changed += OnConfigChanged;
        SpectatorCamera.ViewChanged += Place;
        Callable.From(Place).CallDeferred();
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        SpectatorCamera.ViewChanged -= Place;
        if (IsInstanceValid(_layer) && _layer.GetParent() != this)
            _layer.QueueFree();
    }

    private void OnConfigChanged(string path) => _surface.Refresh();

    // The spectator comes and goes with the headset and its setting.
    public override void _Process(double delta) => Place();

    private void Place()
    {
        Node at = GetWindow();
        if (GetWindow().UseXR)
        {
            SubViewport view = SpectatorCamera.Instance?.View;
            at = view != null ? view : _own;
        }
        if (at != _own && _own != null)
        {
            _own.QueueFree();
            _own = null;
        }
        if (!IsInstanceValid(_layer))
            return;
        var parent = _layer.GetParent();
        if (parent == at)
            return;
        parent?.RemoveChild(_layer);
        if (at == null)
            _menu.IsOnScreen = false;
        else
            at.AddChild(_layer);
    }

    public override void _Input(InputEvent ev)
    {
        // A SubViewport gets no input by itself: the main window's events go there.
        if (_layer.GetParent() is SubViewport view && view == SpectatorCamera.Instance?.View)
        {
            bool menuOpen = _menu.IsOnScreen;
            view.PushInput(ev.XformedBy(GetWindow().GetFinalTransform()));
            // The mouse is over the spectator's picture: it must not press what is there for the headset's camera.
            // While the menu is open it owns the keys; closed, only F8 is ours, the rest stays with the game.
            if (ev is InputEventMouse || ev is InputEventKey pressedKey && (menuOpen || pressedKey is { Keycode: Shortcut, Pressed: true }))
                GetViewport().SetInputAsHandled();
            return;
        }
        // The surface hears the keys of its own window.
        if (_layer.GetParent() != GetWindow() && ev is InputEventKey key)
            Handle(key, GetViewport());
    }

    private void Handle(InputEventKey key, Viewport from)
    {
        if (key is not { Keycode: Shortcut, Pressed: true, Echo: false })
            return;
        from.SetInputAsHandled();
        Toggle();
    }

    public void Toggle()
    {
        if (!IsOpen)
        {
            ButtonOn.Value = true;
            if (_layer.GetParent() == null)
                OpenOwnWindow();
        }
        _menu.IsOnScreen = !IsOpen;
        if (!IsOpen && _own != null)
            CloseOwnWindow();
    }

    private void OpenOwnWindow()
    {
        // A real window of the PC, not one drawn into the picture for the headset.
        GetViewport().GuiEmbedSubwindows = false;
        _own = new Window { Name = "SettingsWindow", Title = "XRCade settings", Size = OwnWindowSize, Transient = false };
        _own.CloseRequested += CloseOwnWindow;
        AddChild(_own);
        _own.AddChild(_layer);
        _own.Show();
    }

    private void CloseOwnWindow()
    {
        _menu.IsOnScreen = false;
        _own?.RemoveChild(_layer);
        _own?.QueueFree();
        _own = null;
    }

    private void Hide()
    {
        ButtonOn.Value = false;
        _surface.Tell("F8 opens the settings");
    }

    /// <summary>What is drawn over the desktop view.</summary>
    private sealed partial class Surface : Control
    {
        private readonly DesktopMenu _owner;
        private readonly SettingsPanel3D _menu;
        private HBoxContainer _corner;
        private ColorRect _scrim;
        private TextureRect _picture;
        private Label _message;
        private double _messageLeft;

        public Surface() { }

        public Surface(DesktopMenu owner, SettingsPanel3D menu)
        {
            (_owner, _menu) = (owner, menu);
            Theme = VrTheme.Create(18);
            MouseFilter = MouseFilterEnum.Ignore;
            SetAnchorsPreset(LayoutPreset.FullRect);

            AddChild(_corner = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore });
            _corner.AddThemeConstantOverride("separation", 4);
            _corner.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight, LayoutPresetMode.Minsize, Edge);
            _corner.GrowHorizontal = GrowDirection.Begin;
            _corner.AddChild(IconButton(Icons.Cog, "Settings (F8)", owner.Toggle));
            _corner.AddChild(IconButton(Icons.Close, "Hide this button", owner.Hide));

            AddChild(_message = new Label { MouseFilter = MouseFilterEnum.Ignore, HorizontalAlignment = HorizontalAlignment.Right });
            _message.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight, LayoutPresetMode.Minsize, Edge);
            _message.GrowHorizontal = GrowDirection.Begin;
            _message.AddThemeStyleboxOverride("normal", VrTheme.Box(VrTheme.Raised, VrTheme.Border, VrTheme.RadiusSmall, 16, 10));

            AddChild(_scrim = new ColorRect { Color = Colors.Black with { A = ScrimAlpha } });
            _scrim.SetAnchorsPreset(LayoutPreset.FullRect);
            _scrim.GuiInput += ev =>
            {
                if (ev is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
                    owner.Toggle();
            };
            AddChild(_picture = new TextureRect
            {
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.Scale,
                TextureFilter = TextureFilterEnum.LinearWithMipmaps, MouseFilter = MouseFilterEnum.Stop,
            });
            _picture.GuiInput += OnPictureInput;
            _picture.MouseExited += menu.ScreenLeave;
            Resized += Arrange;
        }

        public override void _EnterTree()
        {
            _menu.ScreenChanged += Refresh;
            Refresh();
        }

        public override void _ExitTree() => _menu.ScreenChanged -= Refresh;

        private static Button IconButton(string icon, string name, System.Action run)
        {
            var button = new Button
            {
                Text = icon, TooltipText = name, AccessibilityName = name, FocusMode = FocusModeEnum.None, CustomMinimumSize = new Vector2(ButtonHeight, ButtonHeight),
            };
            button.AddThemeFontOverride("font", VrTheme.IconFont);
            button.AddThemeFontSizeOverride("font_size", 24);
            button.AddThemeConstantOverride("h_separation", 0);
            button.Pressed += run;
            return button;
        }

        public void Refresh()
        {
            if (!IsInsideTree())
                return;
            bool open = _menu.IsOnScreen;
            _picture.Texture = _menu.Viewport.GetTexture();
            _scrim.Visible = _picture.Visible = open;
            _corner.Visible = !open && ButtonOn.Value;
            if (_corner.Visible)
                Tell("");
            Arrange();
        }

        public void Tell(string message)
        {
            _message.Text = message;
            _message.Visible = message.Length > 0;
            _message.ResetSize();
            _messageLeft = MessageSeconds;
        }

        /// <summary>As large as the window allows, but never larger than it is sharp.</summary>
        private void Arrange()
        {
            Vector2 full = _menu.Resolution;
            float scale = Mathf.Min(Mathf.Min((Size.X - Edge * 2) / full.X, (Size.Y - Edge * 2) / full.Y), _menu.RenderScale);
            _picture.Size = (full * Mathf.Max(scale, 0.1f)).Round();
            _picture.Position = ((Size - _picture.Size) / 2).Round();
        }

        public override void _Process(double delta)
        {
            if (_message.Visible && (_messageLeft -= delta) <= 0)
                Tell("");
        }

        private void OnPictureInput(InputEvent ev)
        {
            if (ev is not InputEventMouse mouse)
                return;
            _menu.ScreenInput(mouse, mouse.Position / _picture.Size * _menu.Resolution);
            _picture.AcceptEvent();
        }

        public override void _Input(InputEvent ev)
        {
            if (ev is not InputEventKey key)
                return;
            _owner.Handle(key, GetViewport());
            if (!_menu.IsOnScreen || GetViewport().IsInputHandled())
                return;
            if (_menu.TakeKey(key))
                GetViewport().SetInputAsHandled();
            else if (key is { Keycode: Key.Escape, Pressed: true })
            {
                GetViewport().SetInputAsHandled();
                _owner.Toggle();
            }
        }
    }
}
