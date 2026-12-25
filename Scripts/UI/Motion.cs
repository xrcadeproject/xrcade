using Godot;

namespace Xrcade.UI;

/// <summary>Short transitions shared by the menus.</summary>
public static class Motion
{
    /// <summary>State changes of a control, in seconds.</summary>
    public const float Quick = 0.12f;
    /// <summary>Pages, dialogs and moving markers, in seconds.</summary>
    public const float Normal = 0.16f;

    /// <summary>
    /// Blends between a button's hover, pressed and disabled looks instead of switching.
    /// All its states must be <see cref="StyleBoxFlat"/> with the same geometry (see <see cref="VrTheme"/>).
    /// Call before the button enters the tree.
    /// </summary>
    public static T Smooth<T>(this T button) where T : Button
    {
        button.Ready += () => Attach(button);
        return button;
    }

    private static void Attach(Button button)
    {
        var looks = new (Color Fill, Color Line)[VrTheme.ButtonStates.Length];
        StyleBoxFlat shown = null;
        for (int i = 0; i < looks.Length; i++)
        {
            if (button.GetThemeStylebox(VrTheme.ButtonStates[i]) is not StyleBoxFlat box)
                return;
            looks[i] = (box.BgColor, box.BorderColor);
            shown ??= (StyleBoxFlat)box.Duplicate();
        }
        foreach (string state in VrTheme.ButtonStates)
            button.AddThemeStyleboxOverride(state, shown);

        int current = -1;
        Tween tween = null;
        // A button redraws itself whenever its state changes.
        button.Draw += () =>
        {
            int next = (int)StateOf(button);
            if (next == current)
                return;
            bool first = current < 0;
            current = next;
            tween?.Kill();
            tween = button.CreateTween().SetParallel();
            float time = first ? 0.001f : Quick;
            tween.TweenProperty(shown, "bg_color", looks[next].Fill, time);
            tween.TweenProperty(shown, "border_color", looks[next].Line, time);
        };
    }

    // Same order as VrTheme.ButtonStates.
    private static int StateOf(Button button) => button.GetDrawMode() switch
    {
        BaseButton.DrawMode.Hover => 1,
        BaseButton.DrawMode.Pressed => 2,
        BaseButton.DrawMode.HoverPressed => 3,
        BaseButton.DrawMode.Disabled => 4,
        _ => 0,
    };

    /// <summary>Fades a page or dialog in.</summary>
    public static void FadeIn(CanvasItem item)
    {
        item.Modulate = Colors.White with { A = 0f };
        item.CreateTween().TweenProperty(item, "modulate:a", 1f, Normal);
    }
}
