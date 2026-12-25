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
    private protected virtual bool EnglishNumbersByDefault => false;
    private const string FrameLimitName = ".capture_fps_limit";
    private static readonly int[] FrameLimits = { 0, 30, 60, 90, 120, 144 };

    private protected GameProgram Game;

    /// <summary>The settings node of the cabinet that contains a node, or null.</summary>
    public static CabinetSettings Of(Node node) => NodeFinder.FindFirst<CabinetSettings>(CabinetContext.RootOf(node) ?? node.Owner);

    // ---- page --------------------------------------------------------------

    private CabinetInfo Info => CabinetRegistry.Find(Section);
    public string SettingsTitle => Info?.DisplayName ?? "Cabinet";
    public virtual string SettingsIcon => UI.Icons.Gamepad;
    public virtual int SettingsOrder => 120;
    public string SettingsSection => Section;

    public virtual IEnumerable<SettingDef> GetSettings()
    {
        var list = new List<SettingDef> { new TabBreak("Game") };
        list.AddRange(Game.Rows());
        list.Add(FrameLimit(Section));
        var options = Own.Where(o => o.Row is not KeySetting).Select(o => o.Row).ToList();
        if (options.Count > 0)
            list.AddRange(options.Prepend(new TabBreak("Options")));
        var keys = Own.Select(o => o.Row).OfType<KeySetting>().ToList();
        if (keys.Count > 0)
            list.AddRange(keys.Prepend<SettingDef>(new TabBreak("Button keys")));
        if (Endpoints.Length > 0 || NodeFinder.FindFirst<GameSerialPort>(CabinetContext.RootOf(this)) != null)
            list.AddRange(Game.SerialRows().Prepend(new TabBreak("Ports")));
        return list;
    }

    private protected static ChoiceSetting FrameLimit(string section) => new()
    {
        Path = section + FrameLimitName, Label = "Capture frame limit",
        Options = FrameLimits.Select(f => f == 0 ? "Unlimited" : f.ToString()).ToArray(), Default = 0,
        Hint = "Takes effect the next time the game starts.",
    };

    /// <summary>Frames per second the player allows the captured game, 0 for no limit.</summary>
    internal static int FrameLimitOf(string section) => section.Length == 0 ? 0 : FrameLimits[FrameLimit(section).Value];

    public override void _EnterTree()
    {
        string id = CabinetContext.IdOf(this);
        if (id.Length == 0)
            id = TestSection;
        Game = new GameProgram(id, EnglishNumbersByDefault);
        Open(id, id);
        AddToGroup(ISettingsPage.Group);
        Apply();
    }

    public override void _ExitTree()
    {
        base._ExitTree();
        Game.Release();
    }

    private protected override void OnSectionChanged() => Apply();

    private void Apply()
    {
        Game.Apply(Capture, Endpoints);
        Capture?.Set("target_fps_limit", FrameLimitOf(Section));
    }
}
