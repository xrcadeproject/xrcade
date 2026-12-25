using Godot;
using Xrcade.Serial;
using Xrcade.WashingMachine;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

/// <summary>One player's LED board: answers the game's setup and shows the colours the game sends on the ring buttons and the cabinet.</summary>
public partial class WasherLightSerial : Node
{
    /// <summary>LED board port: Hook transport into the game's COM21 (P1) / COM23 (P2), legacy com0com COM51 / COM53.</summary>
    [Export]
    public SerialEndpoint Endpoint;
    [Export]
    public Node3D ButtonsRoot;
    [Export]
    public Light3D BodyLight, DisplayLight, SideLight;
    [Export]
    public float ButtonEmissionMultiplier = 1.5f;
    /// <summary>How much near-white colours are dimmed, so they do not outshine the others.</summary>
    [Export(PropertyHint.Range, "0,1")]
    public float ButtonNormalizer = 0.2f;

    private const int ReadTimeoutMs = 200;
    /// <summary>The command that sets the cabinet's levels; every other one is about the buttons.</summary>
    private const byte CabinetLevelsCommand = 0x39;
    private static readonly StringName LedColor = "led_color", LedEnergy = "led_energy", RingLight = "ring_light";
    /// <summary>Body and side light until the game sends its own level.</summary>
    private static readonly Color IdleLight = new(0.6f, 0.6f, 0.6f);
    /// <summary>Ring buttons until the game sends its own colours.</summary>
    private static readonly Vector3 IdleButton = new(0.8f, 0.8f, 0.8f);

    private readonly ConcurrentQueue<byte[]> commands = new();
    private readonly WasherButtonLights lights = new();
    private readonly List<ShaderMaterial> buttons = new();
    private readonly Vector3[] buttonColors = new Vector3[WasherButtonLights.Count];
    private ISerialChannel serial;
    private Thread thread;
    private volatile bool running = true;
    private bool gameLightsButtons;

    /// <summary>What the ring buttons show, sRGB 0 to 1 before <see cref="ButtonEmissionMultiplier"/>; index 0 is button 1.</summary>
    public IReadOnlyList<Vector3> ButtonColors => buttonColors;

    public override async void _Ready()
    {
        if (ButtonsRoot == null || DisplayLight == null || BodyLight == null || SideLight == null)
        {
            GD.PushWarning($"{Name}: a light is not assigned, cabinet LEDs are disabled");
            return;
        }
        foreach (var button in ButtonsRoot.GetChildren().OfType<MeshInstance3D>())
        {
            // Own copy per button: both players share the meshes and the scene's button material.
            if (button.GetActiveMaterial(0)?.Duplicate() is not ShaderMaterial material)
            {
                GD.PushWarning($"{Name}: {button.Name} has no button material, its LED is disabled");
                continue;
            }
            material.SetShaderParameter(LedColor, IdleButton);
            material.SetShaderParameter(LedEnergy, ButtonEmissionMultiplier);
            button.SetSurfaceOverrideMaterial(0, material);
            buttons.Add(material);
            if (buttons.Count <= buttonColors.Length)
                buttonColors[buttons.Count - 1] = IdleButton;
        }
        BodyLight.LightColor = IdleLight;
        DisplayLight.LightColor = Colors.Black;
        SideLight.LightColor = IdleLight;
        OpenSerial();

        // The mask is lost when the light enters the tree, see github.com/godotengine/godot/issues/78253
        uint mask = DisplayLight.LightCullMask;
        await ToSignal(GetTree().CreateTimer(0.1f), SceneTreeTimer.SignalName.Timeout);
        if (IsInstanceValid(DisplayLight))
            DisplayLight.LightCullMask = mask;
    }

    /// <summary>Changes how bright the ring button LEDs glow (settings panel).</summary>
    public void SetButtonEmission(float multiplier)
    {
        ButtonEmissionMultiplier = multiplier;
        foreach (var material in buttons)
            material.SetShaderParameter(LedEnergy, multiplier);
    }

    /// <summary>The tape around the ring also shines into the buttons.</summary>
    public void SetRingLight(float level)
    {
        foreach (var material in buttons)
            material.SetShaderParameter(RingLight, level);
    }

    public override void _Process(double delta)
    {
        bool changed = lights.Advance((float)delta);
        while (commands.TryDequeue(out byte[] command))
        {
            lights.Execute(command);
            gameLightsButtons |= command[0] != CabinetLevelsCommand;
            changed = true;
        }
        if (!changed)
            return;
        for (int i = 0; gameLightsButtons && i < Math.Min(buttons.Count, WasherButtonLights.Count); i++)
        {
            buttonColors[i] = Dim(lights[i]);
            buttons[i].SetShaderParameter(LedColor, buttonColors[i]);
        }
        if (lights.Cabinet is { } level)
        {
            BodyLight.LightColor = new Color(level.X, level.X, level.X);
            DisplayLight.LightColor = new Color(level.Y, level.Y, level.Y);
            SideLight.LightColor = new Color(level.Z, level.Z, level.Z);
        }
    }

    /// <summary>Body, screen and side light, 0 to 1.</summary>
    public Vector3 Levels => BodyLight == null ? Vector3.Zero : new(BodyLight.LightColor.R, DisplayLight.LightColor.R, SideLight.LightColor.R);

    /// <summary>Shows lights that arrived from another PC.</summary>
    public void Show(IReadOnlyList<Vector3> colors, Vector3 levels)
    {
        for (int i = 0; i < Math.Min(buttons.Count, buttonColors.Length); i++)
        {
            if (buttonColors[i] == colors[i])
                continue;
            buttonColors[i] = colors[i];
            buttons[i].SetShaderParameter(LedColor, colors[i]);
        }
        if (BodyLight == null || levels == Levels)
            return;
        BodyLight.LightColor = new Color(levels.X, levels.X, levels.X);
        DisplayLight.LightColor = new Color(levels.Y, levels.Y, levels.Y);
        SideLight.LightColor = new Color(levels.Z, levels.Z, levels.Z);
    }

    /// <summary>What shows while no game sends lights.</summary>
    public void ShowIdle() => Show(Enumerable.Repeat(IdleButton, buttonColors.Length).ToArray(), new Vector3(IdleLight.R, 0, IdleLight.R));

    public override void _ExitTree()
    {
        running = false;
        // The game sends a colour only when it changes: keep them for the next start of XRCade.
        if (gameLightsButtons && serial is { IsOpen: true })
            serial.SessionNote = string.Join(' ', lights.Snapshot().Select(Convert.ToHexString));
        serial?.Dispose(); // also wakes the reader thread
        thread?.Join(500);
    }

    private void OpenSerial()
    {
        if (Endpoint == null)
        {
            GD.PushWarning($"{Name}: no serial Endpoint set, cabinet LEDs are disabled");
            return;
        }
        try
        {
            serial = SerialChannels.Create(Endpoint);
            serial.ReadTimeout = ReadTimeoutMs;
            serial.Open();
        }
        catch (Exception ex)
        {
            GD.PushWarning($"{Endpoint}: Failed to Open Serial Ports: {ex.Message}");
            return;
        }
        thread = new Thread(ReadCommands) { IsBackground = true, Name = $"LED {Endpoint}" };
        thread.Start();
    }

    private void ReadCommands()
    {
        var protocol = new WasherLightProtocol();
        var board = new WasherLightBoard();
        var buffer = new byte[256];
        var received = new List<WasherLightFrame>();
        bool restored = false;
        while (running)
        {
            try
            {
                if (!restored && serial.IsOpen)
                {
                    restored = true;
                    foreach (string command in (serial.SessionNote ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
                        commands.Enqueue(Convert.FromHexString(command));
                }
                int count = serial.Read(buffer, 0, buffer.Length);
                if (count <= 0)
                {
                    Thread.Sleep(5);
                    continue;
                }
                received.Clear();
                protocol.Receive(buffer.AsSpan(0, count), received);
                foreach (var frame in received)
                {
                    byte[] answer = board.Answer(frame);
                    if (answer.Length > 0)
                        serial.Write(answer, 0, answer.Length);
                    if (frame.Intact && frame.Command.Length > 0)
                        commands.Enqueue(frame.Command);
                }
            }
            catch (Exception ex) when (running)
            {
                // An unhandled exception on this thread would end XRCade.
                GD.PushWarning($"{Endpoint}: LED serial read failed: {ex.Message}");
                Thread.Sleep(1000);
            }
            catch (Exception)
            {
                return;
            }
        }
    }

    private Vector3 Dim(System.Numerics.Vector3 colour)
    {
        float excess = Math.Max(0f, colour.X + colour.Y + colour.Z - 2.5f) / 0.5f * ButtonNormalizer;
        return new Vector3(colour.X - excess, colour.Y - excess, colour.Z - excess);
    }
}
