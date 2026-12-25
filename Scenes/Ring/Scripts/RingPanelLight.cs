using Godot;
using Xrcade.IoBoard;

namespace Xrcade.Cabinets.Ring;

/// <summary>
/// The light lines of the control panel around the headphone socket. The game dims them through its I/O
/// board as red, green and blue; until it has sent a colour they glow white.
/// </summary>
public partial class RingPanelLight : Node
{
    private static readonly StringName PanelLight = "panel_light";

    [Export] public ShaderMaterial Material;
    [Export] public GameIoBoard Board;
    /// <summary>Which of the board's outputs carries the colour, and where its red byte is.</summary>
    [Export(PropertyHint.Enum, "General,Pwm,Unique")] public string Output = "Unique";
    [Export] public int FirstByte = 4;

    /// <summary>Follow the game. Otherwise the lines stay white.</summary>
    public bool UseGameColor { get; set; } = true;
    public float Brightness { get; set; } = 1f;

    private bool _gameDriving;
    private Vector3 _shown = -Vector3.One;

    public override void _Process(double delta)
    {
        Color color = Colors.White;
        if (UseGameColor && Board is { IsConnected: true })
        {
            Color sent = Board.GetOutputColor(Output, FirstByte);
            _gameDriving |= sent != Colors.Black;
            if (_gameDriving)
                color = sent;
        }
        else
        {
            _gameDriving = false;
        }
        Show(new Vector3(color.R, color.G, color.B) * Brightness);
    }

    // The material is shared with the next instance of the scene.
    public override void _ExitTree() => Show(Vector3.One);

    private void Show(Vector3 light)
    {
        if (light == _shown)
            return;
        _shown = light;
        Material?.SetShaderParameter(PanelLight, light);
    }
}
