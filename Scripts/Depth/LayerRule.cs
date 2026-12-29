using Godot;

namespace Xrcade.Depth;

/// <summary>
/// One rule that gives a draw of a flat game its layer. The first matching rule decides, in the order of
/// <see cref="GameDepth.LayerRules"/>. Written into the depth hook's shared block.
/// </summary>
[GlobalClass]
public partial class LayerRule : Resource
{
    /// <summary>0 any, 1 opaque, 2 source alpha 5/6, 3 premultiplied 1/6.</summary>
    [Export(PropertyHint.Enum, "Any,Opaque,Source alpha,Premultiplied")]
    public int Blend { get; set; }
    /// <summary>Texture 0, 0 means no limit.</summary>
    [Export] public int MinWidth { get; set; }
    [Export] public int MaxWidth { get; set; }
    [Export] public int MinHeight { get; set; }
    [Export] public int MaxHeight { get; set; }
    /// <summary>Vertex or index count, 0 means no limit.</summary>
    [Export] public int MinCount { get; set; }
    [Export] public int MaxCount { get; set; }
    /// <summary>Width divided by height, 0 means none.</summary>
    [Export] public float MinRatio { get; set; }
    /// <summary>0 always, 1 before the start, 2 after the start.</summary>
    [Export(PropertyHint.Enum, "Always,Before the start,After the start")]
    public int When { get; set; }
    /// <summary>Layer 0 to 4, -1 stays in the layer of the draw before it.</summary>
    [Export(PropertyHint.Range, "-1,4,1")]
    public int Layer { get; set; } = -1;
    /// <summary>This draw is the start of the frame's layer plan.</summary>
    [Export] public bool Starts { get; set; }

    internal DepthRule ToDepthRule() => new(
        (uint)Blend, (uint)MinWidth, (uint)MaxWidth, (uint)MinHeight, (uint)MaxHeight,
        (uint)MinCount, (uint)MaxCount, MinRatio, (uint)When, Layer, Starts ? 1u : 0u);
}
