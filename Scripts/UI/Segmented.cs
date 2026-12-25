using System;
using System.Collections.Generic;
using Godot;

namespace Xrcade.UI;

/// <summary>
/// A row of options of which one is current: either a segmented control for a setting or, with
/// <see cref="Underlined"/>, the tabs of a page. The marker slides to the chosen option.
/// </summary>
public partial class Segmented : HBoxContainer
{
    /// <summary>Tabs: a bar below the current option instead of a filled segment. The first tab's text,
    /// not its touch target, is meant to line up with the page, so place the strip
    /// <see cref="VrTheme.SegmentPadding"/> further left.</summary>
    public bool Underlined;
    public event Action<int> Selected;

    private const int Inset = 4;
    private const int BarHeight = 4;

    private readonly StyleBoxFlat _track = VrTheme.Box(VrTheme.Surface, Colors.Transparent, VrTheme.RadiusSmall, 0);
    private readonly StyleBoxFlat _marker = VrTheme.Box(VrTheme.SurfacePressed, VrTheme.Accent, VrTheme.RadiusSmall - Inset, 0);
    private readonly List<Button> _buttons = new();
    private Rect2 _shown;
    private Tween _tween;
    private bool _disabled;

    public int Current { get; private set; } = -1;
    public IReadOnlyList<Button> Buttons => _buttons;

    public bool Disabled
    {
        get => _disabled;
        set
        {
            _disabled = value;
            foreach (var button in _buttons)
                button.Disabled = value;
            QueueRedraw();
        }
    }

    public Segmented()
    {
        AddThemeConstantOverride("separation", 0);
        MouseFilter = MouseFilterEnum.Pass;
        SortChildren += () => Callable.From(Snap).CallDeferred();
    }

    public void Add(string text, int height)
    {
        int index = _buttons.Count;
        var button = new Button
        {
            Text = text,
            ToggleMode = true,
            ThemeTypeVariation = VrTheme.SegmentButton,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(height, height),
            SizeFlagsHorizontal = Underlined ? SizeFlags.Fill : SizeFlags.ExpandFill,
        };
        button.Pressed += () =>
        {
            Select(index);
            Selected?.Invoke(index);
        };
        _buttons.Add(button);
        AddChild(button);
    }

    /// <summary>Marks an option without raising <see cref="Selected"/>.</summary>
    public void Select(int index)
    {
        bool moved = index != Current;
        Current = index;
        for (int i = 0; i < _buttons.Count; i++)
            _buttons[i].SetPressedNoSignal(i == index);
        if (!moved || !IsVisibleInTree() || _shown.Size == Vector2.Zero)
        {
            Snap();
            return;
        }
        Rect2 from = _shown, to = Target();
        _tween?.Kill();
        _tween = CreateTween().SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        _tween.TweenMethod(Callable.From<float>(t =>
        {
            _shown = new Rect2(from.Position.Lerp(to.Position, t), from.Size.Lerp(to.Size, t));
            QueueRedraw();
        }), 0f, 1f, Motion.Normal);
    }

    private void Snap()
    {
        if (_tween != null && _tween.IsRunning())
            return;
        _shown = Target();
        QueueRedraw();
    }

    private Rect2 Target()
    {
        if (Current < 0 || Current >= _buttons.Count)
            return default;
        Rect2 r = _buttons[Current].GetRect();
        return Underlined ? new Rect2(r.Position.X + VrTheme.SegmentPadding, Size.Y - BarHeight, r.Size.X - VrTheme.SegmentPadding * 2, BarHeight) : r.Grow(-Inset);
    }

    public override void _Draw()
    {
        var all = new Rect2(Vector2.Zero, Size);
        if (Underlined)
        {
            DrawRect(new Rect2(VrTheme.SegmentPadding, Size.Y - 2, Size.X - VrTheme.SegmentPadding, 2), VrTheme.Hairline);
            if (Current >= 0)
                DrawRect(_shown, VrTheme.Accent);
            return;
        }
        DrawStyleBox(_track, all);
        if (Current < 0)
            return;
        _marker.BorderColor = _disabled ? VrTheme.Border : VrTheme.Accent;
        _marker.BgColor = _disabled ? VrTheme.Surface : VrTheme.SurfacePressed;
        DrawStyleBox(_marker, _shown);
    }
}
