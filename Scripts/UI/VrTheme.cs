using System;
using Godot;

namespace Xrcade.UI;

/// <summary>
/// Colours, type and control styles of XRCade's menus: the VR settings panel, the bar below it and
/// the desktop start-up menu. Controls that a theme cannot express are next to this file
/// (<see cref="Segmented"/>, <see cref="ToggleSwitch"/>, <see cref="ChoiceCard"/>).
///
/// Neutral surfaces, one accent. The accent marks what is selected, focused or the main action, and
/// is never a large fill except on the one primary button. All states of a button share the same
/// geometry, so <see cref="Motion.Smooth"/> can blend between them.
///
/// At the settings panel's 13 px per cm the default 26 px text is 2 cm and a 60 px control 4.5 cm.
/// </summary>
public static class VrTheme
{
    // ---- colours ----
    public static readonly Color Background = new("151412");
    /// <summary>Side navigation, dialogs and the slab behind the 3D panel's edge.</summary>
    public static readonly Color Raised = new("1e1c1a");
    /// <summary>Controls at rest.</summary>
    public static readonly Color Surface = new("2a2825");
    public static readonly Color SurfaceHover = new("393632");
    public static readonly Color SurfacePressed = new("4a4640");
    /// <summary>Line between rows.</summary>
    public static readonly Color Hairline = new("2b2926");
    /// <summary>Outline of floating layers and of the 3D panel.</summary>
    public static readonly Color Border = new("4a4640");
    /// <summary>Outline that has to be seen to find a control: slider track, switch, empty field.</summary>
    public static readonly Color Outline = new("7d766c");
    public static readonly Color Text = new("f3f0eb");
    public static readonly Color TextDim = new("b0a99f");
    public static readonly Color TextDisabled = new("77716a");
    /// <summary>The pink of the arcade room's neon sign.</summary>
    public static readonly Color Accent = new("ff6fb5");
    public static readonly Color OnAccent = new("22091a");
    public static readonly Color Danger = new("f0604d");
    public static readonly Color OnDanger = new("240805");
    public static readonly Color Success = new("4fc98a");

    // ---- theme type variations, set with ThemeTypeVariation ----
    public const string Hint = "HintLabel";
    public const string Heading = "HeadingLabel";
    public const string Title = "TitleLabel";
    public const string NavButton = "NavButton";
    public const string GhostButton = "GhostButton";
    public const string AccentButton = "AccentButton";
    public const string DangerButton = "DangerButton";
    /// <summary>One of several options, outlined in the accent when it is the current one.</summary>
    public const string OptionButton = "ChoiceButton";
    /// <summary>Button that opens a list, with room for the arrow on the right.</summary>
    public const string PickerButton = "PickerButton";
    /// <summary>Looks like a text field and opens the keyboard.</summary>
    public const string FieldButton = "FieldButton";
    public const string SegmentButton = "SegmentButton";
    public const string Card = "CardButton";
    public const string Dialog = "DialogPanel";
    public const string DisabledSlider = "DisabledSlider";

    // One radius scale: controls, then cards and floating layers.
    public const int RadiusSmall = 8;
    public const int RadiusLarge = 12;
    private const int LineWidth = 2;

    private const string RegularFont = "res://Fonts/Saira/SairaSemiCondensed-Medium.ttf";
    private const string BoldFont = "res://Fonts/Saira/SairaSemiCondensed-SemiBold.ttf";
    // Window titles can be in any language.
    private const string FallbackFont = "res://Fonts/SourceHanSansSC/SourceHanSansSC-Medium.otf";
    private const string IconFontPath = "res://addons/material-design-icons/fonts/material_design_icons.ttf";

    private static Font _body, _bold;

    /// <summary>The menu text font, also for 3D labels. Contains the icons too.</summary>
    public static Font BodyFont => _body ??= LoadFont(RegularFont);
    public static Font TitleFont => _bold ??= LoadFont(BoldFont);
    public static Font IconFont => GD.Load<Font>(IconFontPath);

    /// <summary>Builds the theme. <paramref name="fontSize"/> is the body text size in pixels.</summary>
    public static Theme Create(int fontSize = 26)
    {
        var t = new Theme { DefaultFont = BodyFont, DefaultFontSize = fontSize };
        int small = Math.Max(12, fontSize * 24 / 26);
        int pad = fontSize * 3 / 4;
        int padY = fontSize / 4;

        // ---- text ----
        t.SetColor("font_color", "Label", Text);
        t.SetConstant("line_spacing", "Label", -fontSize / 5);
        LabelType(t, Hint, TextDim, small, BodyFont);
        LabelType(t, Heading, TextDim, small, TitleFont);
        LabelType(t, Title, Text, fontSize * 36 / 26, TitleFont);

        // ---- panels ----
        t.SetStylebox("panel", "PanelContainer", Box(Background, Background, 0, 0));
        t.SetStylebox("panel", "Panel", Box(Background, Background, 0, 0));
        t.SetTypeVariation(Dialog, "PanelContainer");
        t.SetStylebox("panel", Dialog, Floating(Box(Raised, Border, RadiusLarge, fontSize, fontSize)));
        t.SetStylebox("panel", "TooltipPanel", Floating(Box(Surface, Border, RadiusSmall, pad, padY)));
        t.SetColor("font_color", "TooltipLabel", Text);
        t.SetFontSize("font_size", "TooltipLabel", small);

        // ---- buttons ----
        var clear = Colors.Transparent;
        ButtonType(t, "Button", null, pad, padY, (Surface, clear), (SurfaceHover, clear), (SurfacePressed, clear), (Raised, Hairline));
        t.SetFontSize("font_size", "Button", fontSize);
        ButtonType(t, GhostButton, "Button", pad, padY, (Surface with { A = 0 }, clear), (Surface, clear), (SurfaceHover, clear), (clear, clear));
        ButtonType(t, NavButton, "Button", pad, padY, (Surface with { A = 0 }, clear), (Surface, clear), (SurfaceHover, clear), (clear, clear));
        ButtonType(t, SegmentButton, "Button", SegmentPadding, padY, (clear, clear), (clear, clear), (clear, clear), (clear, clear));
        foreach (string quiet in new[] { NavButton, SegmentButton })
            t.SetColor("font_color", quiet, TextDim);
        ButtonType(t, OptionButton, "Button", pad, padY, (Surface, clear), (SurfaceHover, clear), (SurfaceHover, Accent), (Raised, Hairline));
        ButtonType(t, PickerButton, "Button", pad, padY, (Surface, clear), (SurfaceHover, clear), (SurfacePressed, clear), (Raised, Hairline));
        ButtonType(t, FieldButton, "Button", pad, padY, (Background, Outline), (Raised, Text), (Raised, Accent), (Raised, Hairline));
        foreach (string state in ButtonStates)
            t.GetStylebox(state, PickerButton).ContentMarginRight = fontSize * 2;
        ButtonType(t, Card, "Button", 0, 0, (Raised, Hairline), (Surface, Border), (Surface, Accent), (Raised, Hairline), RadiusLarge, 3);
        ButtonType(t, AccentButton, "Button", pad, padY, (Accent, Accent), (Accent.Lightened(0.22f), Text), (Accent.Darkened(0.2f), Text), (Raised, Hairline));
        ButtonType(t, DangerButton, "Button", pad, padY, (Danger, Danger), (Danger.Lightened(0.22f), Text), (Danger.Darkened(0.2f), Text), (Raised, Hairline));
        foreach (var (type, color) in new[] { (AccentButton, OnAccent), (DangerButton, OnDanger) })
        {
            foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
                t.SetColor(state, type, color);
            t.SetFont("font", type, TitleFont);
        }

        // ---- slider ----
        int track = Math.Max(4, fontSize / 4);
        int knob = fontSize * 32 / 26;
        t.SetTypeVariation(DisabledSlider, "HSlider");
        foreach (var (type, line, fill, dot) in new[] { ("HSlider", Border, TextDim, Text), (DisabledSlider, Surface, Surface, Border) })
        {
            t.SetStylebox("slider", type, Bar(line, track));
            t.SetStylebox("grabber_area", type, Bar(fill, track));
            t.SetStylebox("grabber_area_highlight", type, Bar(dot, track));
            t.SetIcon("grabber", type, Circle(knob, dot, Background));
            t.SetIcon("grabber_highlight", type, Circle(knob, dot, line == Surface ? Background : Accent));
            t.SetIcon("grabber_disabled", type, Circle(knob, dot, Background));
        }

        // ---- scrolling: a slim bar centred in the gutter beside the content ----
        t.SetStylebox("scroll", "VScrollBar", ScrollBox(clear, ScrollGutter));
        t.SetStylebox("scroll_focus", "VScrollBar", new StyleBoxEmpty());
        t.SetStylebox("grabber", "VScrollBar", ScrollBox(Border, ScrollGutter));
        t.SetStylebox("grabber_highlight", "VScrollBar", ScrollBox(Outline, ScrollGutter));
        t.SetStylebox("grabber_pressed", "VScrollBar", ScrollBox(TextDim, ScrollGutter));
        t.SetStylebox("panel", "ScrollContainer", new StyleBoxEmpty());

        // ---- text entry ----
        t.SetStylebox("normal", "LineEdit", Box(Background, Outline, RadiusSmall, pad, padY));
        t.SetStylebox("read_only", "LineEdit", Box(Raised, Hairline, RadiusSmall, pad, padY));
        t.SetStylebox("focus", "LineEdit", Box(clear, Accent, RadiusSmall, pad, padY));
        t.SetColor("font_color", "LineEdit", Text);
        t.SetColor("font_placeholder_color", "LineEdit", TextDim);
        t.SetColor("caret_color", "LineEdit", Accent);
        t.SetColor("selection_color", "LineEdit", SurfacePressed);
        t.SetFontSize("font_size", "LineEdit", fontSize);
        return t;
    }

    /// <summary>Space left and right of the text of a segment or tab, in pixels.</summary>
    public const int SegmentPadding = 16;

    /// <summary>Width of the vertical scroll bar's column, in pixels.</summary>
    public const int ScrollGutter = 24;

    /// <summary>Style states of a Godot button.</summary>
    internal static readonly string[] ButtonStates = { "normal", "hover", "pressed", "hover_pressed", "disabled" };

    /// <summary>A label showing one icon of <see cref="Icons"/>.</summary>
    public static Label Icon(string glyph, int size, Color? color = null)
    {
        var label = new Label
        {
            Text = glyph,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        label.AddThemeFontOverride("font", IconFont);
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color ?? Text);
        return label;
    }

    /// <summary>Flat box with an antialiased outline.</summary>
    public static StyleBoxFlat Box(Color fill, Color line, int radius, int padX, int padY = 0, int lineWidth = LineWidth)
    {
        var s = new StyleBoxFlat
        {
            BgColor = fill, BorderColor = line, AntiAliasing = true,
            ContentMarginLeft = padX, ContentMarginRight = padX,
            ContentMarginTop = padY, ContentMarginBottom = padY,
        };
        s.SetBorderWidthAll(lineWidth);
        s.SetCornerRadiusAll(radius);
        return s;
    }

    private static Font LoadFont(string path) => new FontVariation
    {
        BaseFont = GD.Load<Font>(path),
        Fallbacks = new Godot.Collections.Array<Font> { IconFont, GD.Load<Font>(FallbackFont) },
    };

    private static void LabelType(Theme t, string name, Color color, int size, Font font)
    {
        t.SetTypeVariation(name, "Label");
        t.SetColor("font_color", name, color);
        t.SetFontSize("font_size", name, size);
        t.SetFont("font", name, font);
    }

    private static void ButtonType(Theme t, string name, string parent, int padX, int padY,
        (Color Fill, Color Line) normal, (Color Fill, Color Line) hover, (Color Fill, Color Line) pressed, (Color Fill, Color Line) disabled,
        int radius = RadiusSmall, int lineWidth = LineWidth)
    {
        if (parent != null)
            t.SetTypeVariation(name, parent);
        // Without an outline the border takes the fill's colour; a transparent one would leave a seam.
        StyleBoxFlat Make((Color Fill, Color Line) c) => Box(c.Fill, c.Line.A > 0 ? c.Line : c.Fill, radius, padX, padY, lineWidth);
        t.SetStylebox("normal", name, Make(normal));
        t.SetStylebox("hover", name, Make(hover));
        t.SetStylebox("pressed", name, Make(pressed));
        t.SetStylebox("hover_pressed", name, Make((pressed.Fill.Lightened(0.06f), pressed.Line)));
        t.SetStylebox("disabled", name, Make(disabled));
        var focus = Box(Colors.Transparent, Accent, radius + 4, 0);
        focus.DrawCenter = false;
        focus.SetExpandMarginAll(4);
        t.SetStylebox("focus", name, focus);
        foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color" })
            t.SetColor(state, name, Text);
        t.SetColor("font_disabled_color", name, TextDisabled);
    }

    /// <summary>Floating layers are the only ones with a shadow.</summary>
    private static StyleBoxFlat Floating(StyleBoxFlat box)
    {
        box.ShadowColor = new Color(0, 0, 0, 0.4f);
        box.ShadowSize = 20;
        box.ShadowOffset = new Vector2(0, 6);
        return box;
    }

    private static StyleBoxFlat Bar(Color color, int thickness)
    {
        var s = new StyleBoxFlat { BgColor = color, AntiAliasing = true, ContentMarginTop = thickness / 2f, ContentMarginBottom = thickness / 2f };
        s.SetCornerRadiusAll(thickness / 2);
        return s;
    }

    private static StyleBoxFlat ScrollBox(Color color, int width)
    {
        // The transparent border keeps the whole gutter grabbable while only the middle is painted.
        int side = (width - 8) / 2;
        var s = new StyleBoxFlat
        {
            BgColor = color, BorderColor = Colors.Transparent,
            BorderWidthLeft = side, BorderWidthRight = side,
            ContentMarginLeft = width / 2f, ContentMarginRight = width / 2f,
        };
        s.SetCornerRadiusAll(side + 4);
        return s;
    }

    private static DpiTexture Circle(int size, Color fill, Color ring)
    {
        string c = (size / 2f).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string r = (size / 2f - 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return DpiTexture.CreateFromString(
            $"<svg xmlns='http://www.w3.org/2000/svg' width='{size}' height='{size}'>"
            + $"<circle cx='{c}' cy='{c}' r='{r}' fill='#{fill.ToHtml(false)}' stroke='#{ring.ToHtml(false)}' stroke-width='4'/></svg>");
    }
}

/// <summary>Glyphs of the bundled Material Design Icons font (addons/material-design-icons), by icon name.</summary>
public static class Icons
{
    public const string Account = "\U000F0013";          // account-outline
    public const string Alert = "\U000F05D6";            // alert-circle-outline
    public const string ArrowUp = "\U000F005D";          // arrow-up
    public const string Backspace = "\U000F0B5C";        // backspace-outline
    public const string Box = "\U000F15DD";              // circle-box-outline
    public const string Cards = "\U000F0DAB";            // card-account-details-outline
    public const string Check = "\U000F012C";            // check
    public const string CheckboxOff = "\U000F0131";      // checkbox-blank-outline
    public const string CheckboxOn = "\U000F0132";      // checkbox-marked
    public const string ChevronDown = "\U000F0140";      // chevron-down
    public const string ChevronLeft = "\U000F0141";      // chevron-left
    public const string ChevronRight = "\U000F0142";     // chevron-right
    public const string ChevronUp = "\U000F0143";        // chevron-up
    public const string Close = "\U000F0156";            // close
    public const string Cog = "\U000F08BB";              // cog-outline
    public const string Delete = "\U000F09E7";           // delete-outline
    public const string Folder = "\U000F0256";           // folder-outline
    public const string Gamepad = "\U000F0B83";          // controller-classic-outline
    public const string Graphics = "\U000F0E0C";         // palette-outline
    public const string Help = "\U000F0625";             // help-circle-outline
    public const string Information = "\U000F02FD";      // information-outline
    public const string Lock = "\U000F0341";             // lock-outline
    public const string LockOpen = "\U000F0340";         // lock-open-outline
    public const string Microphone = "\U000F036C";       // microphone
    public const string MicrophoneOff = "\U000F036D";    // microphone-off
    public const string Minus = "\U000F0374";            // minus
    public const string People = "\U000F0B58";           // account-group-outline
    public const string Move = "\U000F01BE";             // cursor-move
    public const string Plus = "\U000F0415";             // plus
    public const string RadioOff = "\U000F043D";         // radiobox-blank
    public const string RadioOn = "\U000F043E";          // radiobox-marked
    public const string Power = "\U000F0425";            // power
    public const string Reset = "\U000F099B";            // restore
    public const string Ring = "\U000F0E95";             // circle-double
    public const string Shift = "\U000F0636";            // apple-keyboard-shift
    public const string ShiftLocked = "\U000F0632";      // apple-keyboard-caps
    public const string Room = "\U000F156D";             // sofa-outline
    public const string Shirt = "\U000F053F";            // tshirt-crew-outline
    public const string Sound = "\U000F057E";            // volume-high
    public const string StartFile = "\U000F1728";        // script-text-play-outline
    public const string Tune = "\U000F062E";             // tune
    public const string Update = "\U000F0CE2";           // arrow-up-circle-outline
    public const string Video = "\U000F0BDC";            // video-outline
}
