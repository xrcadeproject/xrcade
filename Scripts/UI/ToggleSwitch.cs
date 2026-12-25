using Godot;

namespace Xrcade.UI;

/// <summary>On/off switch, drawn at the right end of its touch target. The knob slides.</summary>
public partial class ToggleSwitch : BaseButton
{
    private static readonly Vector2 Track = new(76, 42);
    private const float KnobInset = 7f;

    private readonly StyleBoxFlat _track = VrTheme.Box(VrTheme.Surface, VrTheme.Outline, (int)Track.Y / 2, 0);
    private float _position;
    private bool _drawn;
    private Tween _tween;

    public ToggleSwitch()
    {
        ToggleMode = true;
        FocusMode = FocusModeEnum.None;
        CustomMinimumSize = new Vector2(120, 60);
    }

    public override void _Ready() => Toggled += _ => Slide();

    /// <summary>Shows a value that was changed elsewhere, without raising <c>Toggled</c>.</summary>
    public void SetOn(bool on)
    {
        SetPressedNoSignal(on);
        Slide();
    }

    private void Slide()
    {
        float target = ButtonPressed ? 1f : 0f;
        _tween?.Kill();
        if (!_drawn || !IsInsideTree())
        {
            _position = target;
            QueueRedraw();
            return;
        }
        _tween = CreateTween().SetEase(Tween.EaseType.Out).SetTrans(Tween.TransitionType.Cubic);
        _tween.TweenMethod(Callable.From<float>(p => { _position = p; QueueRedraw(); }), _position, target, Motion.Normal);
    }

    public override void _Draw()
    {
        _drawn = true;
        bool hover = !Disabled && IsHovered();
        Color off = hover ? VrTheme.SurfacePressed : VrTheme.Surface;
        Color on = hover ? VrTheme.Accent.Lightened(0.22f) : VrTheme.Accent;
        _track.BgColor = Disabled ? VrTheme.Raised : off.Lerp(on, _position);
        _track.BorderColor = Disabled ? VrTheme.Border : (hover ? VrTheme.Text : VrTheme.Outline).Lerp(on, _position);
        var rect = new Rect2(Size.X - Track.X, (Size.Y - Track.Y) / 2, Track);
        DrawStyleBox(_track, rect);
        float radius = Track.Y / 2 - KnobInset;
        float left = rect.Position.X + Track.Y / 2, right = rect.End.X - Track.Y / 2;
        Color knob = Disabled ? VrTheme.TextDisabled : VrTheme.Text.Lerp(VrTheme.OnAccent, _position);
        DrawCircle(new Vector2(Mathf.Lerp(left, right, _position), rect.GetCenter().Y), radius, knob, true, -1f, true);
    }
}
