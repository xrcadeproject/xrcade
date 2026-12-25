using Godot;

namespace Xrcade.UI;

/// <summary>Icon and text side by side, together in the middle of a button in the room.</summary>
public sealed partial class PlateLabel : Node3D
{
    private const float PixelSize = 0.00025f, Gap = 0.009f;
    private const int TextSize = 96, IconSize = 116;

    private readonly Label3D _icon, _text;

    public PlateLabel()
    {
        AddChild(_icon = new Label3D { Name = "Icon", Font = VrTheme.IconFont, FontSize = IconSize, PixelSize = PixelSize, OutlineSize = 0 });
        AddChild(_text = new Label3D { Name = "Text", Font = VrTheme.BodyFont, FontSize = TextSize, PixelSize = PixelSize, OutlineSize = 0 });
    }

    /// <summary>Width of both with the gap between them, in metres.</summary>
    public float Width { get; private set; }

    public Color Colour
    {
        set => _icon.Modulate = _text.Modulate = value;
    }

    public void Show(string icon, string text)
    {
        if (_icon.Text == icon && _text.Text == text)
            return;
        (_icon.Text, _text.Text) = (icon, text);
        float iconWidth = _icon.Font.GetStringSize(icon, HorizontalAlignment.Left, -1, IconSize).X * PixelSize;
        float textWidth = _text.Font.GetStringSize(text, HorizontalAlignment.Left, -1, TextSize).X * PixelSize;
        Width = iconWidth + Gap + textWidth;
        _icon.Position = new Vector3((iconWidth - Width) / 2, 0, 0);
        _text.Position = new Vector3((Width - textWidth) / 2, 0, 0);
    }
}
