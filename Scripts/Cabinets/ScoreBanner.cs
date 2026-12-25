using System;
using Godot;
using Xrcade.GameState;

namespace Xrcade.Cabinets;

/// <summary>
/// Panel in the room that shows what the game draws below its round play field, such as the score
/// statistics, which the cabinet's opening hides. It opens while a song is played and fades away after it.
/// </summary>
public partial class ScoreBanner : MeshInstance3D
{
    public enum When { Never, WhilePlaying, Always }

    /// <summary>The ProcessCapture node (addons/gpu_capture).</summary>
    [Export] public Node Capture;
    /// <summary>Finds the play field and what is below it.</summary>
    [Export] public GameCircleFit Fit;
    [Export] public GameStateSource GameState;
    [Export] public Shader BannerShader;
    /// <summary>Width of the panel in metres; the height follows the picture. The node's origin is the middle of the lower edge.</summary>
    [Export] public float Width = 0.5f;
    [Export] public float MaxHeight = 0.3f;

    public When Mode
    {
        get => _show;
        set { _show = value; UpdateWatch(); }
    }

    private const float Padding = 0.014f;
    private const float OpenSeconds = 0.35f;
    private const float CloseSeconds = 0.7f;
    // The statistics stay readable for a moment after the last note.
    private const double LingerSeconds = 1.5;
    private const float Margin = 0.008f;

    private When _show = When.WhilePlaying;
    private ShaderMaterial _material;
    private QuadMesh _quad;
    private Rect2? _area;
    private bool _areaIsOld;
    private double _linger;
    private float _shown;

    private bool Wanted => _show == When.Always
        || (_show == When.WhilePlaying && GameState?.Phase == GamePhase.Playing);

    public override void _Ready()
    {
        _quad = new QuadMesh();
        _material = new ShaderMaterial { Shader = BannerShader };
        Mesh = _quad;
        MaterialOverride = _material;
        CastShadow = ShadowCastingSetting.Off;
        Visible = false;
        if (Capture == null || Fit == null || BannerShader == null)
        {
            GD.PushWarning($"{Name}: capture, circle fit or shader not set, the banner is off.");
            SetProcess(false);
            return;
        }
        Fit.Looked += OnLooked;
        if (GameState != null)
            GameState.phase_changed += OnPhase;
        UpdateWatch();
    }

    public override void _ExitTree()
    {
        if (Fit != null)
            Fit.Looked -= OnLooked;
        if (GameState != null)
            GameState.phase_changed -= OnPhase;
    }

    public override void _Process(double delta)
    {
        bool open = _area != null && Wanted;
        if (open)
            _linger = LingerSeconds;
        else if (_area != null && GameState?.Phase != GamePhase.NotRunning && _linger > 0)
        {
            _linger -= delta;
            open = _shown > 0f;
        }
        float before = _shown;
        _shown = Mathf.MoveToward(_shown, open ? 1f : 0f, (float)delta / (open ? OpenSeconds : CloseSeconds));
        if (_shown == before)
            return;
        Visible = _shown > 0f;
        _material.SetShaderParameter("shown", Mathf.SmoothStep(0f, 1f, _shown));
    }

    private void OnPhase(GamePhase old, GamePhase phase)
    {
        UpdateWatch();
        if (phase != GamePhase.Playing)
            return;
        // Keep last song's area so the panel opens at once, and measure again.
        _areaIsOld = true;
        Fit.LookNow();
    }

    private void UpdateWatch()
    {
        if (Fit != null)
            Fit.WatchClosely = Wanted;
    }

    private void OnLooked()
    {
        if (!Wanted || Fit.Below is not { } below)
            return;
        // Numbers come and go: the area only grows during a song, so the panel does not jump.
        Rect2 area = _area is { } known && !_areaIsOld ? known.Merge(below) : below;
        _areaIsOld = false;
        if (_area is { } same && same.IsEqualApprox(area))
            return;
        _area = area;
        Layout();
    }

    private void Layout()
    {
        var texture = Capture.Get("texture").As<Texture2D>();
        Vector2 frame = Capture.Call("get_frame_size").AsVector2();
        if (texture == null || frame.X <= 0 || _area is not { } area)
            return;
        area = area.Grow(Margin).Intersection(new Rect2(0, 0, 1, 1));
        float aspect = area.Size.Y * frame.Y / (area.Size.X * frame.X);
        float width = Width - 2 * Padding, height = width * aspect;
        if (height > MaxHeight - 2 * Padding)
        {
            height = MaxHeight - 2 * Padding;
            width = height / aspect;
        }
        _quad.Size = new Vector2(width + 2 * Padding, height + 2 * Padding);
        _quad.CenterOffset = new Vector3(0, _quad.Size.Y / 2, 0);
        _material.SetShaderParameter("picture", texture);
        _material.SetShaderParameter("size_m", _quad.Size);
        _material.SetShaderParameter("padding_m", Padding);
        _material.SetShaderParameter("crop", new Vector4(area.Position.X, area.Position.Y, area.Size.X, area.Size.Y));
        GD.Print($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [Screen] {Owner?.Name}: statistics below the play field, {area.Size.X * frame.X:0}x{area.Size.Y * frame.Y:0} px");
    }
}
