using Godot;
using Xrcade.Loading;

namespace Xrcade.UI;

/// <summary>Picture, name and tick of something to choose, e.g. a cabinet or a world.</summary>
public partial class ChoiceCard : Button
{
    private const int Padding = 12;

    private readonly bool _several;
    // Width of the picture when it is beside the name, else 0.
    private readonly float _wideWidth;
    private readonly Label _mark;
    private readonly Label _title;
    private readonly Label _note;
    private readonly TextureRect _picture;
    private readonly Control _frame;
    private LoadingSign2D _loadingSign;
    private bool _busy;
    private bool _loading;

    /// <param name="several">True: a tick box, more than one card can be chosen. False: one of many.</param>
    /// <param name="wide">Picture on the left of the name instead of above it.</param>
    public ChoiceCard(string title, string imagePath, Vector2 imageSize, bool several, bool wide = false)
        : this(title, new TextureRect
        {
            Texture = ResourceLoader.Exists(imagePath) ? GD.Load<Texture2D>(imagePath) : null,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
            MouseFilter = MouseFilterEnum.Ignore,
        }, imageSize, several, wide) { }

    /// <param name="picture">Fills the place of the picture.</param>
    public ChoiceCard(string title, Control picture, Vector2 imageSize, bool several = false, bool wide = false)
    {
        _several = several;
        _wideWidth = wide ? imageSize.X : 0f;
        ToggleMode = true;
        FocusMode = FocusModeEnum.None;
        ThemeTypeVariation = VrTheme.Card;
        AccessibilityName = title;
        SizeFlagsHorizontal = SizeFlags.ExpandFill;
        this.Smooth();

        var margin = new MarginContainer { MouseFilter = MouseFilterEnum.Ignore };
        margin.SetAnchorsPreset(LayoutPreset.FullRect);
        foreach (string side in new[] { "margin_left", "margin_top", "margin_right", "margin_bottom" })
            margin.AddThemeConstantOverride(side, Padding);
        AddChild(margin);
        BoxContainer box = wide ? new HBoxContainer() : new VBoxContainer();
        box.MouseFilter = MouseFilterEnum.Ignore;
        box.AddThemeConstantOverride("separation", wide ? 16 : 8);
        margin.AddChild(box);

        // The rounded panel clips the picture.
        var frame = new Panel { ClipChildren = ClipChildrenMode.Only, CustomMinimumSize = imageSize, MouseFilter = MouseFilterEnum.Ignore };
        frame.AddThemeStyleboxOverride("panel", VrTheme.Box(Colors.White, Colors.White, VrTheme.RadiusSmall, 0));
        _frame = frame;
        _picture = picture as TextureRect;
        picture.SetAnchorsPreset(LayoutPreset.FullRect);
        frame.AddChild(picture);
        box.AddChild(frame);

        var line = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        line.AddThemeConstantOverride("separation", 8);
        box.AddChild(line);
        var names = new VBoxContainer
        {
            MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill, Alignment = BoxContainer.AlignmentMode.Center,
        };
        names.AddThemeConstantOverride("separation", -6);
        line.AddChild(names);
        _title = new Label { Text = title, AutowrapMode = TextServer.AutowrapMode.WordSmart, MouseFilter = MouseFilterEnum.Ignore };
        names.AddChild(_title);
        _note = new Label { ThemeTypeVariation = VrTheme.Hint, Visible = false, MouseFilter = MouseFilterEnum.Ignore };
        names.AddChild(_note);
        _mark = VrTheme.Icon(several ? Icons.CheckboxOff : Icons.RadioOff, 32, VrTheme.TextDim);
        line.AddChild(_mark);

        Toggled += _ => UpdateMark();
    }

    /// <summary>Puts a small button on the top right corner of the picture.</summary>
    public void AddCorner(Button button)
    {
        Vector2 size = button.CustomMinimumSize;
        button.SetAnchorsPreset(_wideWidth > 0 ? LayoutPreset.TopLeft : LayoutPreset.TopRight);
        button.OffsetRight = _wideWidth > 0 ? Padding + _wideWidth - 8 : -Padding - 8;
        button.OffsetLeft = button.OffsetRight - size.X;
        button.OffsetTop = Padding + 8;
        button.OffsetBottom = button.OffsetTop + size.Y;
        AddChild(button);
    }

    /// <summary>Shows a picture that is no resource of XRCade, or an icon when there is none.</summary>
    public void SetPicture(Texture2D picture, string icon)
    {
        _picture.Texture = picture;
        if (picture != null)
            return;
        _frame.AddThemeStyleboxOverride("panel", VrTheme.Box(VrTheme.Surface, VrTheme.Surface, VrTheme.RadiusSmall, 0));
        var sign = VrTheme.Icon(icon, 72, VrTheme.TextDim);
        sign.HorizontalAlignment = HorizontalAlignment.Center;
        sign.VerticalAlignment = VerticalAlignment.Center;
        sign.SetAnchorsPreset(LayoutPreset.FullRect);
        _frame.AddChild(sign);
    }

    /// <summary>Second line below the name. Empty: hidden.</summary>
    public string Note
    {
        set
        {
            _note.Text = value;
            _note.Visible = value.Length > 0;
        }
    }

    /// <summary>Shows the choice without raising <c>Toggled</c>.</summary>
    public void SetChosen(bool on)
    {
        SetPressedNoSignal(on);
        UpdateMark();
    }

    /// <summary>Greys the card out while a change is running.</summary>
    public void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateDisabled();
    }

    /// <summary>Shows a small loading ring on a pressed card and disables its button meanwhile.</summary>
    public void SetLoading(bool on)
    {
        if (_loading == on)
            return;
        _loading = on;
        if (on)
        {
            if (_loadingSign == null || !IsInstanceValid(_loadingSign))
            {
                const float side = 34f;
                _loadingSign = new LoadingSign2D
                {
                    Name = "Loading",
                    AnchorLeft = 1f, AnchorRight = 1f, AnchorTop = 0f, AnchorBottom = 0f,
                    OffsetLeft = -Padding - side - 8f, OffsetRight = -Padding - 8f,
                    OffsetTop = Padding + 8f, OffsetBottom = Padding + 8f + side,
                    CustomMinimumSize = new Vector2(side, side),
                };
                AddChild(_loadingSign);
            }
            _loadingSign.Begin();
        }
        else
        {
            _loadingSign?.End();
        }
        UpdateDisabled();
    }

    public bool IsLoading => _loading;

    private void UpdateDisabled()
    {
        Disabled = _busy || _loading;
        _title.AddThemeColorOverride("font_color", Disabled ? VrTheme.TextDisabled : VrTheme.Text);
        UpdateMark();
    }

    private void UpdateMark()
    {
        _mark.Text = ButtonPressed ? (_several ? Icons.CheckboxOn : Icons.RadioOn) : (_several ? Icons.CheckboxOff : Icons.RadioOff);
        _mark.AddThemeColorOverride("font_color", Disabled ? VrTheme.TextDisabled : ButtonPressed ? VrTheme.Accent : VrTheme.TextDim);
    }
}
