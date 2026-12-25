using Godot;
using Xrcade.UI;

namespace Xrcade.Play;

/// <summary>Row of the "Voice" page: how loud the microphone is, and a button to hear it.</summary>
public sealed partial class MicrophoneTest : HBoxContainer
{
    private const int RowHeight = 78, ButtonWidth = 160, BarHeight = 16;
    private readonly VoiceChat _voice;
    private readonly Control _bar = new() { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
    private Button _button;
    private float _level, _threshold;

    public MicrophoneTest() { }

    public MicrophoneTest(VoiceChat voice)
    {
        _voice = voice;
        CustomMinimumSize = new Vector2(0, RowHeight);
        AddThemeConstantOverride("separation", 20);
        AddChild(new Label { Text = "Level", CustomMinimumSize = new Vector2(120, 0), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        AddChild(_bar);
        _bar.Draw += DrawBar;
        AddChild(_button = new Button { FocusMode = FocusModeEnum.None, CustomMinimumSize = new Vector2(ButtonWidth, 60), SizeFlagsVertical = SizeFlags.ShrinkCenter });
        _button.Pressed += () => _voice.Test(!_voice.IsTesting);
    }

    public override void _Notification(int what)
    {
        // Nobody should hear itself for longer than it looks at this page.
        if ((what == NotificationExitTree || what == NotificationVisibilityChanged && !IsVisibleInTree()) && _voice is { IsTesting: true } && IsInstanceValid(_voice))
            _voice.Test(false);
    }

    public override void _Process(double delta)
    {
        if (_voice == null || !IsVisibleInTree())
            return;
        string text = _voice.IsTesting ? "Stop" : "Hear yourself";
        if (_button.Text != text)
            _button.Text = text;
        // It falls slowly, like the needle of a meter. The menu is only drawn again when something moves.
        float level = Mathf.Max(_voice.Level, _level - (float)delta * 80), threshold = VoiceChat.Threshold.Value;
        if (Mathf.Abs(level - _level) < 0.5f && Mathf.IsEqualApprox(threshold, _threshold) && (level > 0 || _level <= 0))
            return;
        (_level, _threshold) = (level, threshold);
        _bar.QueueRedraw();
    }

    private void DrawBar()
    {
        float top = (_bar.Size.Y - BarHeight) / 2, width = _bar.Size.X, mark = width * _threshold / 100;
        _bar.DrawRect(new Rect2(0, top, width, BarHeight), VrTheme.Surface);
        _bar.DrawRect(new Rect2(0, top, width * _level / 100, BarHeight), _level > _threshold ? VrTheme.Accent : VrTheme.TextDim);
        _bar.DrawRect(new Rect2(Mathf.Clamp(mark - 2, 0, width - 4), top - 8, 4, BarHeight + 16), VrTheme.Text);
    }
}
