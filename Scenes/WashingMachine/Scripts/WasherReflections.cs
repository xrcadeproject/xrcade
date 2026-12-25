using Godot;

/// <summary>
/// The room mirrored in the cabinet's glossy parts. It is captured once, because a live probe costs too
/// much in VR, and again whenever another world is loaded around the cabinet.
/// </summary>
public partial class WasherReflections : ReflectionProbe
{
    /// <summary>Frames to wait, so the new world's lights and meshes are drawn first.</summary>
    private const int SettleFrames = 3;

    private int _framesLeft;
    private float _reach;

    public override void _Ready()
    {
        _reach = MaxDistance;
        GetTree().NodeAdded += OnNodeAdded;
        Recapture();
    }

    public override void _ExitTree() => GetTree().NodeAdded -= OnNodeAdded;

    private void OnNodeAdded(Node node)
    {
        if (node is WorldEnvironment)
            Recapture();
    }

    private void Recapture()
    {
        _framesLeft = SettleFrames;
        SetProcess(true);
    }

    public override void _Process(double delta)
    {
        if (--_framesLeft > 0)
            return;
        SetProcess(false);
        // A changed property is what makes a probe in "once" mode render again.
        MaxDistance = Mathf.IsEqualApprox(MaxDistance, _reach) ? _reach + 0.01f : _reach;
    }
}
