using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using Xrcade.Api;
using Xrcade.Cabinets;
using Xrcade.UI;

namespace Xrcade.Cards;

/// <summary>
/// The place on a cabinet where a card is held. Put the node on the middle of the printed field, +Z out of the
/// cabinet. A card there is written to the file the game's emulated reader takes its number from; then the reader's
/// key is held for as long as the card stays, because such a reader only sees a card while its key is down.
/// </summary>
public partial class CardReader : Node3D
{
    /// <summary>The field on the cabinet, in metres.</summary>
    [Export] public Vector2 FieldSize = new(0.052f, 0.081f);

    private const float Reach = 0.045f, Behind = 0.04f, Margin = 0.02f, LeaveMargin = 0.02f;
    private const float LightHeight = 0.002f;
    // The game asks its reader a few times a second. A quick tap has to be long enough for it to notice.
    private const double MinHoldSeconds = 1.0, MaxHoldSeconds = 5.0;
    private const double ResultSeconds = 1.5, ProblemSeconds = 5;
    private const float LightAlpha = 0.55f;

    /// <summary>Readers of all cabinets in the room.</summary>
    public static readonly List<CardReader> All = new();

    /// <summary>A card was handed to the game (true) or not, with the reason.</summary>
    [Signal] public delegate void CardReadEventHandler(string cardId, bool ok, string problem);

    private MeshInstance3D _light;
    private StandardMaterial3D _lightMaterial;
    private Label3D _label;
    private HeldKeys _keys;
    private string _present = "";
    private bool _busy;
    private ulong _shown;

    /// <summary>On while the game runs on another PC: its cards are read there.</summary>
    public bool GameIsElsewhere { get; set; }

    public override void _EnterTree() => All.Add(this);

    public override void _ExitTree()
    {
        All.Remove(this);
        _present = "";
        _keys?.ReleaseAll();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest)
            _keys?.ReleaseAll();
    }

    public override void _Ready()
    {
        _keys = new HeldKeys(this);
        _lightMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        };
        _light = new MeshInstance3D
        {
            Name = "Light", Mesh = new QuadMesh { Size = FieldSize }, MaterialOverride = _lightMaterial, Visible = false,
            Position = new Vector3(0, 0, LightHeight), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        };
        AddChild(_light);
        _label = new Label3D
        {
            Name = "Problem", Font = VrTheme.BodyFont, FontSize = 72, PixelSize = 0.00025f, OutlineSize = 24,
            OutlineModulate = VrTheme.Background, Modulate = VrTheme.Text, Visible = false,
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled, NoDepthTest = true,
            Position = new Vector3(0, FieldSize.Y / 2 + 0.02f, 0.06f),
        };
        AddChild(_label);
    }

    /// <summary>Whether a card held like this is at the reader: its middle or one of its ends.</summary>
    /// <param name="stays">The card is there already: it may move a little without leaving.</param>
    public bool Senses(Transform3D card, bool stays)
    {
        float margin = Margin + (stays ? LeaveMargin : 0);
        Transform3D local = GlobalTransform.AffineInverse() * card;
        foreach (float along in new[] { 0f, 0.4f, -0.4f })
        {
            Vector3 p = local * new Vector3(0, along * CardLook.Size3D.Y, 0);
            if (Mathf.Abs(p.X) < FieldSize.X / 2 + margin && Mathf.Abs(p.Y) < FieldSize.Y / 2 + margin
                && p.Z > -Behind && p.Z < Reach + (stays ? LeaveMargin : 0))
                return true;
        }
        return false;
    }

    /// <summary>Call for every card in a hand, every physics frame. True when the card was just noticed.</summary>
    public bool Offer(string cardId, Transform3D card)
    {
        bool here = _present == cardId;
        if (!Senses(card, here))
        {
            if (here)
                _present = "";
            return false;
        }
        if (here || _busy || _present.Length > 0)
            return false;
        _present = cardId;
        Read(cardId);
        return true;
    }

    /// <summary>The card was let go.</summary>
    public void Withdraw(string cardId)
    {
        if (_present == cardId)
            _present = "";
    }

    private async void Read(string cardId)
    {
        _busy = true;
        Show(VrTheme.Text, "", 0);
        string problem;
        try { problem = await HandOver(cardId); }
        catch (Exception e) { problem = "The card file cannot be written"; GD.PushWarning($"Card reader: {e.Message}"); }
        _busy = false;
        if (!IsInstanceValid(this) || !IsInsideTree())
            return;
        string cabinet = CabinetRegistry.Find(CabinetContext.IdOf(this))?.DisplayName ?? Name;
        GD.Print($"[{DateTime.Now:HH:mm:ss}] {cabinet}: card '{CardStore.Find(cardId)?.Name}' " + (problem.Length == 0 ? "read" : $"not read: {problem}"));
        if (problem.Length > 0)
            Show(VrTheme.Danger, problem, ProblemSeconds);
        else
            Show(VrTheme.Success, "", ResultSeconds);
        EmitSignal(SignalName.CardRead, cardId, problem.Length == 0, problem);
    }

    /// <summary>Gives the card to the game. Returns what went wrong, empty when nothing did.</summary>
    private async Task<string> HandOver(string cardId)
    {
        string section = CabinetContext.IdOf(this);
        string program = GameProgram.Of(section);
        var card = CardStore.Find(cardId);
        if (card == null || !CardNumber.IsValid(card.Number))
            return "The card has no number";
        if (GameIsElsewhere)
            return "The game runs on another PC";
        if (program.Length == 0)
            return "No program chosen for this cabinet";

        var settings = new CardReaderSettings(section);
        var (running, files) = await Task.Run(() => CardReaderSettings.Look(program));
        if (!IsInstanceValid(this) || !IsInsideTree())
            return "The cabinet is gone";
        if (!running)
            return "The game is not running";
        string file = settings.File;
        if (file.Length == 0)
        {
            if (files.Count != 1)
                return files.Count == 0 ? "No card file found" : "Several card files found, choose one";
            file = files[0];
        }
        else if (!Path.IsPathFullyQualified(file) || !Directory.Exists(Path.GetDirectoryName(file)))
        {
            return "The card file's folder does not exist";
        }

        var (state, old) = CardFile.Read(file);
        if (state == CardFile.State.Other)
            return "The chosen file is not a card file";
        if (state == CardFile.State.Card && CardStore.Keep(old, (CabinetRegistry.Find(section)?.DisplayName ?? section) + " card") is { } kept)
            GD.Print($"[{DateTime.Now:HH:mm:ss}] The card number the game had is saved as '{kept.Name}'");
        if (old != card.Number)
            CardFile.Write(file, card.Number);

        var key = settings.Key;
        if (!_keys.Press(key, program))
            return "No card key chosen";
        ulong start = Time.GetTicksMsec();
        double Held() => (Time.GetTicksMsec() - start) / 1000.0;
        while (IsInstanceValid(this) && IsInsideTree() && (Held() < MinHoldSeconds || (_present == cardId && Held() < MaxHoldSeconds)))
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        _keys.Release(key);
        return "";
    }

    /// <param name="seconds">0: until the next call.</param>
    private async void Show(Color light, string text, double seconds)
    {
        ulong shown = ++_shown;
        _lightMaterial.AlbedoColor = light with { A = LightAlpha };
        _light.Visible = true;
        _label.Text = text;
        _label.Visible = text.Length > 0;
        if (seconds <= 0)
            return;
        await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);
        if (!IsInstanceValid(this) || shown != _shown)
            return;
        _light.Visible = false;
        _label.Visible = false;
    }
}
