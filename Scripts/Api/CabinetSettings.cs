using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Packages;
using Xrcade.Serial;
using Xrcade.Settings;

namespace Xrcade.Api;

/// <summary>
/// The page of an imported cabinet on the settings panel: which game it plays, and the settings its
/// creator adds in the manifest, in the inspector (<see cref="Settings"/>) or from GDScript
/// (<c>AddBool</c> and the others, in _ready). Values are stored as <c>&lt;cabinet id&gt;.&lt;name&gt;</c>.
/// A cabinet without this node gets one when it is placed.
/// </summary>
[GlobalClass]
public partial class CabinetSettings : PackageSettings, ISettingsPage
{
    [ExportGroup("Own capture and ports")]
    /// <summary>A ProcessCapture node that shall follow the chosen game. GameScreen does so by itself.</summary>
    [Export] public Node Capture { get; set; }
    /// <summary>Serial endpoints that shall follow the chosen game. GameSerialPort does so by itself.</summary>
    [Export] public SerialEndpoint[] Endpoints { get; set; } = Array.Empty<SerialEndpoint>();

    /// <summary>Settings section when the scene runs on its own, outside of XRCade's room.</summary>
    private const string TestSection = "cabinet_test";
    private const string SolidHandsName = "solid_hands";
    private const string FrameLimitName = ".capture_fps_limit";
    private static readonly int[] FrameLimits = { 0, 30, 60, 90, 120, 144 };

    private GameProgram _game;
    private Node _handsOf;

    /// <summary>The settings node of the cabinet that contains a node, or null.</summary>
    public static CabinetSettings Of(Node node) => NodeFinder.FindFirst<CabinetSettings>(CabinetContext.RootOf(node) ?? node.Owner);

    // ---- page --------------------------------------------------------------

    private CabinetInfo Info => CabinetRegistry.Find(Section);
    public string SettingsTitle => Info?.DisplayName ?? "Cabinet";
    public string SettingsIcon => PageIcons.GetValueOrDefault(PageIcon, UI.Icons.Gamepad);
    public int SettingsOrder => Math.Max(PageOrder, FirstOrder);
    public string SettingsSection => Section;

    public IEnumerable<SettingDef> GetSettings()
    {
        if (LaidOut() is { } laidOut)
            return laidOut;
        var list = new List<SettingDef> { new TabBreak("Play"), _game.PlayRow };
        list.AddRange(HoldRows());
        list.AddRange(ButtonRows());
        var options = Own.Where(o => o.Row is not KeySetting).Select(o => o.Row).Concat(HandRows()).ToList();
        if (options.Count > 0)
            list.AddRange(options.Prepend(new TabBreak("Options")));
        list.Add(new TabBreak("Setup"));
        list.AddRange(_game.SetupRows());
        var keys = Own.Select(o => o.Row).OfType<KeySetting>().ToList();
        if (keys.Count > 0)
            list.AddRange(keys.Prepend<SettingDef>(new FoldSetting("Button keys")));
        if (_board != null)
            list.AddRange(_board.BoardRows());
        list.Add(new FoldSetting("Advanced"));
        list.Add(_game.EnglishNumbersRow);
        list.Add(FrameLimit(Section));
        if (Endpoints.Length > 0 || NodeFinder.FindFirst<GameSerialPort>(CabinetContext.RootOf(this)) != null)
            list.Add(_game.BaudRow);
        return list;
    }

    private static ChoiceSetting FrameLimit(string section) => new()
    {
        Path = section + FrameLimitName, Label = "Capture frame limit",
        Options = FrameLimits.Select(f => f == 0 ? "Unlimited" : f.ToString()).ToArray(), Default = 0,
        Hint = "Takes effect the next time the game starts.",
    };

    // Up to 0.2.0 there was one switch for all cabinets. What the player chose there is where each one starts.
    private BoolSetting SolidHands => new()
    {
        Path = $"{Section}.{SolidHandsName}", Label = "Hands stop at the cabinet", Default = Config.GetBool("player.solid_hands", true),
        Hint = "When off, your hands go through the cabinet. Touch works either way. Always on while hands stick to notes.",
        Enabled = () => !PlayerSettings.StickyHands.Value,
    };

    private Node Cabinet => CabinetContext.RootOf(this) ?? Owner;

    private IEnumerable<SettingDef> HandRows() => Cabinet is { } cabinet && SolidHand.HasSurface(cabinet) ? new[] { SolidHands } : Array.Empty<SettingDef>();

    /// <summary>Frames per second the player allows the captured game, 0 for no limit.</summary>
    internal static int FrameLimitOf(string section) => section.Length == 0 ? 0 : FrameLimits[FrameLimit(section).Value];

    public override void _EnterTree()
    {
        string id = CabinetContext.IdOf(this);
        if (id.Length == 0)
            id = TestSection;
        _game = new GameProgram(id, EnglishNumbers, GameResolution, MinResolutionScale);
        Open(id, id);
        AddToGroup(ISettingsPage.Group);
        Placed.Add(this);
        Apply();
        // The cabinet's bodies are not in the tree yet.
        Callable.From(ApplyHands).CallDeferred();
    }

    public override void _ExitTree()
    {
        base._ExitTree();
        Placed.Remove(this);
        _game.Release();
        if (_handsOf != null)
            SolidHand.SetSolid(_handsOf, true);
        _handsOf = null;
        ForgetLayout();
    }

    public override void _Process(double delta) => _game.Tick(delta);

    private protected override void OnSectionChanged()
    {
        Apply();
        ApplyHands();
    }

    private void ApplyHands()
    {
        if (!IsInsideTree() || (_handsOf ??= Cabinet) == null)
            return;
        SolidHand.SetSolid(_handsOf, SolidHands.Value);
    }

    private void Apply()
    {
        _game.Apply(Capture, Endpoints);
        Capture?.Set("target_fps_limit", FrameLimitOf(Section));
        _board?.Apply();
    }
}
