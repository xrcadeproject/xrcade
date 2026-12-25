using Godot;
using Xrcade.UI;

namespace Xrcade.Cards;

/// <summary>The front of a card, for the menu and for the card in the hand. Drawn at any size.</summary>
public partial class CardLook : Control
{
    /// <summary>Size of a real card held upright, in metres.</summary>
    public static readonly Vector2 Size3D = new(0.054f, 0.0856f);
    public const float Corner3D = 0.0032f;

    public static readonly (string Name, Color Colour)[] Colours =
    {
        ("Blue", new("1d6fb8")), ("Red", new("c93a3a")), ("Yellow", new("f2c230")), ("Green", new("2f8f5b")),
        ("Pink", new("ef7fb0")), ("White", new("ece8e1")), ("Orange", new("ee8432")), ("Black", new("2d2b29")),
    };

    private PlayerCard _card;
    private readonly Face _face;
    private readonly Panel _shape;

    public CardLook()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        _shape = new Panel { ClipChildren = ClipChildrenMode.Only, MouseFilter = MouseFilterEnum.Ignore };
        _shape.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_shape);
        _face = new Face(this) { MouseFilter = MouseFilterEnum.Ignore };
        _face.SetAnchorsPreset(LayoutPreset.FullRect);
        _shape.AddChild(_face);
        Resized += Round;
    }

    public PlayerCard Card
    {
        get => _card;
        set { _card = value; _face.QueueRedraw(); }
    }

    public static Color ColourOf(PlayerCard card) => Colours[Mathf.PosMod(card.Colour, Colours.Length)].Colour;

    private void Round() => _shape.AddThemeStyleboxOverride("panel",
        VrTheme.Box(Colors.White, Colors.White, Mathf.RoundToInt(Size.X * Corner3D / Size3D.X), 0));

    private sealed partial class Face : Control
    {
        private readonly CardLook _owner;

        public Face(CardLook owner) => _owner = owner;

        public override void _Draw()
        {
            if (_owner._card is not { } card)
                return;
            Color ground = ColourOf(card);
            Color ink = ground.Luminance > 0.3f ? new Color("1b1917") : Colors.White;
            Color shade = ground.Luminance > 0.3f ? ground.Darkened(0.12f) : ground.Lightened(0.12f);
            float unit = Size.X / 100f;
            DrawRect(new Rect2(Vector2.Zero, Size), ground);
            // Rings like the round screens of the cabinets, cut off by the edge.
            var centre = new Vector2(Size.X * 0.72f, Size.Y * 0.56f);
            foreach (float radius in new[] { 16f, 34f, 52f })
                DrawArc(centre, radius * unit, 0, Mathf.Tau, 96, shade, 9f * unit, true);

            float left = 9f * unit, width = Size.X - left * 2;
            var bold = VrTheme.TitleFont;
            int brand = Mathf.RoundToInt(8.5f * unit), name = Mathf.RoundToInt(14f * unit), number = Mathf.RoundToInt(11f * unit);
            DrawString(bold, new Vector2(left, 15f * unit), "XRCade", HorizontalAlignment.Left, width, brand, ink);
            DrawMultilineString(bold, new Vector2(left, 34f * unit), card.Name, HorizontalAlignment.Left, width, name, 2, ink,
                TextServer.LineBreakFlag.Mandatory | TextServer.LineBreakFlag.WordBound | TextServer.LineBreakFlag.Adaptive);
            DrawString(bold, new Vector2(left, Size.Y - 9f * unit), CardNumber.Short(card.Number), HorizontalAlignment.Left, width, number, ink);
        }
    }
}
