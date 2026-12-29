using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Godot.Collections;
using Xrcade.Cabinets;
using Xrcade.GameState;

namespace Xrcade.Api;

/// <summary>
/// A place in a room where a cabinet can stand. The room's creator puts the spots, the player chooses
/// which cabinet stands in which one (see <see cref="Xrcade.Cabinets.CabinetLoader"/>). A room without
/// spots gets its cabinets in a row in the middle. See docs/creating-rooms.md.
///
/// The cabinet stands at this node's origin and faces its +Z side, where the player stands. Only the
/// position and the turn around the vertical axis count.
/// </summary>
[Tool, GlobalClass, Icon("res://addons/xrcade_kit/cabinet_spot.svg")]
public partial class CabinetSpot : Marker3D
{
    public const string Group = "xrcade_cabinet_spots";
    /// <summary>Height and depth of the outline in the editor, about those of a real cabinet.</summary>
    private static readonly Vector3 Outline = new(1f, 2f, 1.2f);

    private string _spotId = "";
    private string _label = "";
    private float _maxWidth;
    private MeshInstance3D _preview;

    /// <summary>Stable id, used to remember the player's choice. Empty: the node's name.</summary>
    [Export] public string SpotId { get => _spotId; set => _spotId = value ?? ""; }

    /// <summary>Name shown to the player, such as "Back wall". Empty: made from the node's name.</summary>
    [Export] public string Label { get => _label; set => _label = value ?? ""; }

    /// <summary>Widest cabinet that may stand here. 0: any.</summary>
    [Export(PropertyHint.Range, "0,5,0.05,suffix:m")]
    public float MaxWidth
    {
        get => _maxWidth;
        set { _maxWidth = value; DrawPreview(); }
    }

    /// <summary>Shown only while no cabinet stands here, e.g. a plant or a rope.</summary>
    [Export] public Array<Node3D> ShowWhenEmpty { get; set; } = new();

    /// <summary>Shown only while a cabinet stands here, e.g. a spotlight.</summary>
    [Export] public Array<Node3D> ShowWhenTaken { get; set; } = new();

    /// <summary>A cabinet was placed here.</summary>
    [Signal] public delegate void cabinet_arrivedEventHandler(string cabinet_id);
    /// <summary>The cabinet that stood here was taken away.</summary>
    [Signal] public delegate void cabinet_leftEventHandler(string cabinet_id);
    /// <summary>The game of the cabinet that stands here changed its phase. Values are <see cref="GamePhase"/>.</summary>
    [Signal] public delegate void phase_changedEventHandler(GamePhase old, GamePhase @new);
    /// <summary>The detail of that game changed.</summary>
    [Signal] public delegate void detail_changedEventHandler(Dictionary detail);

    /// <summary>Id of the cabinet that stands here, "" for none.</summary>
    public string CabinetId { get; private set; } = "";

    /// <summary>Root node of the cabinet that stands here, or null.</summary>
    public Node3D Cabinet { get; private set; }

    /// <summary>Phase of the cabinet's game; NotRunning without a cabinet.</summary>
    public GamePhase Phase => GameStates.Instance?.GetPhase(CabinetId) ?? GamePhase.NotRunning;

    /// <summary>The id in use: <see cref="SpotId"/> or the node's name, in a form that can be saved.</summary>
    public string GetId() => (SpotId.Trim().Length > 0 ? SpotId.Trim() : Name.ToString()).ToSnakeCase().Replace('.', '_').Replace(' ', '_');

    /// <summary>The name shown to the player.</summary>
    public string GetLabel()
    {
        if (Label.Trim().Length > 0)
            return Label.Trim();
        string words = Name.ToString().ToSnakeCase().Replace('_', ' ').Trim();
        return words.Length > 0 ? char.ToUpperInvariant(words[0]) + words[1..] : GetId();
    }

    /// <summary>Upright place of the cabinet in the world, without tilt and scale.</summary>
    internal Transform3D Place
    {
        get
        {
            Vector3 front = GlobalBasis.Z with { Y = 0 };
            float yaw = front.LengthSquared() > 1e-6f ? Mathf.Atan2(front.X, front.Z) : 0f;
            return new Transform3D(new Basis(Vector3.Up, yaw), GlobalPosition);
        }
    }

    /// <summary>The pose of this spot before a player moved it.</summary>
    internal AnchorPose FirstPose { get; private set; }
    internal bool HasFirstPose { get; private set; }

    internal void CaptureFirstPose()
    {
        if (HasFirstPose)
            return;
        FirstPose = GetAnchorPose();
        HasFirstPose = true;
    }

    internal AnchorPose GetAnchorPose()
    {
        Vector3 front = GlobalBasis.Z with { Y = 0 };
        float yaw = front.LengthSquared() > 1e-6f ? Mathf.Atan2(front.X, front.Z) : 0f;
        return new AnchorPose(GlobalPosition.X, GlobalPosition.Z, yaw);
    }

    /// <summary>Moves the node to a saved or edited place, keeping its height.</summary>
    internal void ApplyAnchorPose(AnchorPose pose) =>
        GlobalTransform = new Transform3D(new Basis(Vector3.Up, pose.Yaw), new Vector3(pose.X, GlobalPosition.Y, pose.Z));

    /// <summary>The spots of the room in scene order, without repeated ids.</summary>
    internal static List<CabinetSpot> In(SceneTree tree)
    {
        var spots = new List<CabinetSpot>();
        foreach (var spot in tree.GetNodesInGroup(Group).OfType<CabinetSpot>())
        {
            if (spots.Any(s => string.Equals(s.GetId(), spot.GetId(), StringComparison.OrdinalIgnoreCase)))
                GD.PushWarning($"{spot.GetPath()}: another spot already has the id '{spot.GetId()}', this one is not used");
            else
                spots.Add(spot);
        }
        return spots;
    }

    public override void _EnterTree()
    {
        if (Engine.IsEditorHint())
        {
            DrawPreview();
            return;
        }
        AddToGroup(Group);
        CaptureFirstPose();
        if (GameStates.Instance is not { } states)
            return;
        states.phase_changed += OnPhaseChanged;
        states.detail_changed += OnDetailChanged;
    }

    public override void _ExitTree()
    {
        if (Engine.IsEditorHint() || GameStates.Instance is not { } states)
            return;
        states.phase_changed -= OnPhaseChanged;
        states.detail_changed -= OnDetailChanged;
    }

    public override void _Ready()
    {
        CaptureFirstPose();
        ShowParts();
    }

    /// <summary>Called by the cabinet loader. "" and null: the spot is empty now.</summary>
    internal void SetCabinet(string id, Node3D cabinet)
    {
        Cabinet = cabinet;
        if (id == CabinetId)
            return;
        string old = CabinetId;
        CabinetId = id;
        ShowParts();
        if (old.Length > 0)
            EmitSignal(SignalName.cabinet_left, old);
        if (id.Length > 0)
            EmitSignal(SignalName.cabinet_arrived, id);
    }

    private bool _visited;

    /// <summary>The cabinet of another player stands here. For the room's own scripts the spot stays empty.</summary>
    internal void SetVisited(bool visited)
    {
        _visited = visited;
        ShowParts();
    }

    private void ShowParts()
    {
        if (Engine.IsEditorHint())
            return;
        bool taken = CabinetId.Length > 0 || _visited;
        foreach (var part in ShowWhenEmpty.Where(IsInstanceValid))
            part.Visible = !taken;
        foreach (var part in ShowWhenTaken.Where(IsInstanceValid))
            part.Visible = taken;
    }

    private bool IsHere(string cabinetId) => CabinetId.Length > 0 && string.Equals(cabinetId, CabinetId, StringComparison.OrdinalIgnoreCase);

    private void OnPhaseChanged(string cabinetId, GamePhase old, GamePhase phase)
    {
        if (IsHere(cabinetId))
            EmitSignal(SignalName.phase_changed, (int)old, (int)phase);
    }

    private void OnDetailChanged(string cabinetId, Dictionary detail)
    {
        if (IsHere(cabinetId))
            EmitSignal(SignalName.detail_changed, detail);
    }

    /// <summary>Editor only: the room a cabinet takes, with an arrow to where the player stands.</summary>
    private void DrawPreview()
    {
        if (!Engine.IsEditorHint() || !IsInsideTree())
            return;
        if (_preview == null)
        {
            _preview = new MeshInstance3D
            {
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
                MaterialOverride = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = new Color(1f, 0.45f, 0.72f),
                },
            };
            AddChild(_preview, false, InternalMode.Front);
        }
        float x = (_maxWidth > 0 ? _maxWidth : Outline.X) / 2, y = Outline.Y, z = Outline.Z / 2;
        var lines = new ImmediateMesh();
        lines.SurfaceBegin(Mesh.PrimitiveType.Lines);
        void Line(Vector3 a, Vector3 b) { lines.SurfaceAddVertex(a); lines.SurfaceAddVertex(b); }
        foreach (float h in new[] { 0f, y })
        {
            Line(new(-x, h, -z), new(x, h, -z));
            Line(new(x, h, -z), new(x, h, z));
            Line(new(x, h, z), new(-x, h, z));
            Line(new(-x, h, z), new(-x, h, -z));
        }
        foreach (float sx in new[] { -x, x })
        {
            Line(new(sx, 0, -z), new(sx, y, -z));
            Line(new(sx, 0, z), new(sx, y, z));
        }
        var tip = new Vector3(0, 0.02f, z + 0.8f);
        Line(new(0, 0.02f, z), tip);
        Line(tip, tip + new Vector3(-0.15f, 0, -0.2f));
        Line(tip, tip + new Vector3(0.15f, 0, -0.2f));
        lines.SurfaceEnd();
        _preview.Mesh = lines;
    }
}
