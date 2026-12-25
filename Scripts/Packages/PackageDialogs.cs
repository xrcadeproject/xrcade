using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Xrcade.Settings;
using Xrcade.UI;

namespace Xrcade.Packages;

/// <summary>A menu that can ask the player something: the settings panel and the start-up menu.</summary>
public interface IQuestionHost
{
    /// <summary>A title, a text and two buttons. Without <paramref name="yes"/> there is only "Close".</summary>
    void Ask(string title, string text, string button, bool danger, Action yes);
    void Tell(string message);
    /// <summary>Lets the player type a text, which goes to <see cref="TextSetting.Value"/>.</summary>
    void AskText(TextSetting text);
    /// <summary>A title and buttons around something of one's own.</summary>
    void Show(string title, Control content, params DialogButton[] buttons);
}

/// <param name="Style">One of <see cref="VrTheme"/>'s kinds of buttons.</param>
/// <param name="Left">Apart from the others.</param>
public sealed record DialogButton(string Text, Action Run = null, string Style = "", bool Left = false, bool KeepOpen = false);

/// <summary>Import and removal of packages, the same in every menu.</summary>
public static class PackageDialogs
{
    private const string TrustText = "XRCade has checked it, but a check cannot find everything. Install it only if you trust the person it comes from.";

    // ---- parts of the settings panel's pages ---------------------------------

    /// <summary>Opens the list of package files. For pages of the settings panel.</summary>
    public static Button ImportButton()
    {
        var button = new Button { Text = "Import\u2026", CustomMinimumSize = new Vector2(148, 64), FocusMode = Control.FocusModeEnum.None }.Smooth();
        button.Pressed += () => NodeFinder.FindParent<SettingsPanel>(button)?.ShowPackageFiles();
        return button;
    }

    /// <summary>Opens the official list with everything of one type, see <see cref="PackageCatalog"/>.</summary>
    public static Button BrowseButton(string type)
    {
        var button = new Button { Text = "Browse\u2026", CustomMinimumSize = new Vector2(148, 64), FocusMode = Control.FocusModeEnum.None }.Smooth();
        button.Pressed += () => Browse(NodeFinder.FindParent<SettingsPanel>(button), type);
        return button;
    }

    private static async void Browse(SettingsPanel panel, string type)
    {
        if (panel == null)
            return;
        string kinds = type switch { "room" => "Rooms", "avatar" => "Avatars", _ => "Cabinets" };
        panel.Tell("Loading the list\u2026");
        IReadOnlyList<CatalogEntry> found = Array.Empty<CatalogEntry>();
        string problem = "";
        try
        {
            string address = Config.GetString("packages.list", PackageCatalog.Address);
            found = await Task.Run(() => PackageCatalog.Load(address));
        }
        catch (IOException e)
        {
            problem = e.Message;
            PackageStore.Log($"the list of packages: {e.InnerException?.Message ?? e.Message}", true);
        }
        if (!GodotObject.IsInstanceValid(panel) || !panel.IsInsideTree())
            return;
        panel.Tell("");
        panel.ShowList(kinds, problem.Length > 0 ? problem : "The list is still empty", found.Where(e => e.Type == type)
            .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).Select(e => (e.Name, Describe(e), (Action)(() => Fetch(panel, e)))).ToList());
    }

    private static string Describe(CatalogEntry entry)
    {
        string state = entry.Type == "avatar" ? Avatars.AvatarStore.Find(entry.Sha256.ToLowerInvariant()) != null ? "Installed" : ""
            : PackageStore.Find(entry.Id)?.Manifest is not { } installed ? ""
            : PackageCatalog.IsNewer(entry.Version, installed.Version) ? "Update to " + entry.Version : "Installed";
        if (entry.Source != null)
            state = PackageStore.Find(entry.Id) != null ? UpdateChecker.UpdateOf(entry.Id) is { } update ? "Update to " + update.Version : "Installed" : "";
        string size = entry.Source != null ? "" : Size(entry.Size);
        return string.Join(", ", new[] { state, entry.Description, "by " + entry.Author, size }.Where(t => t.Length > 0));
    }

    internal static string Size(long bytes) => bytes < 1e6 ? "under 1 MB" : $"{bytes / 1e6:0} MB";

    private static async void Fetch(SettingsPanel panel, CatalogEntry entry)
    {
        if (entry.Source != null)
        {
            PackageSourceDialogs.Add(panel, entry.Source);
            return;
        }
        string path = ProjectSettings.GlobalizePath($"{PackageStore.Folder}/{entry.Id}-{Guid.NewGuid():N}{(entry.Type == "avatar" ? Avatars.AvatarFile.Extension : PackageFile.Extension)}");
        int told = -1;
        var progress = new Progress<double>(share =>
        {
            int percent = (int)(share * 10) * 10;
            if (percent <= told || !GodotObject.IsInstanceValid(panel))
                return;
            told = percent;
            panel.Tell($"Downloading {entry.Name}, {percent} %");
        });
        string problem = "";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            await Task.Run(() => PackageCatalog.Download(entry, path, progress, System.Threading.CancellationToken.None));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = e.Message;
        }
        if (!GodotObject.IsInstanceValid(panel) || !panel.IsInsideTree())
            File.Delete(path);
        else if (problem.Length == 0 && entry.Type == "avatar")
            Avatars.AvatarPage.Import(panel, path, entry.Name);
        else if (problem.Length == 0)
            Offer(panel, path, true);
        else
        {
            panel.Tell("");
            panel.Ask($"{entry.Name} cannot be loaded", problem, "", false, null);
        }
    }

    public static SettingDef ImportRow(string type) => new CustomSetting
    {
        Build = () =>
        {
            var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
            row.AddThemeConstantOverride("separation", 16);
            row.AddChild(BrowseButton(type));
            row.AddChild(ImportButton());
            row.AddChild(PackageSourceDialogs.AddButton());
            var inset = new MarginContainer { MouseFilter = Control.MouseFilterEnum.Pass };
            inset.AddThemeConstantOverride("margin_top", 8);
            inset.AddThemeConstantOverride("margin_bottom", 16);
            inset.AddChild(row);
            return inset;
        },
    };

    /// <summary>Adds what a card of an imported cabinet or room needs. Other cards stay as they are.</summary>
    public static void FinishCard(ChoiceCard card, string id, IQuestionHost host = null)
    {
        if (PackageStore.Find(id) is not { } package)
            return;
        if (!package.Local)
        {
            var details = new Button { CustomMinimumSize = new Vector2(60, 60), FocusMode = card.FocusMode, TooltipText = "Details", AccessibilityName = "Details of " + package.Name }.Smooth();
            details.AddThemeFontOverride("font", VrTheme.IconFont);
            details.AddThemeFontSizeOverride("font_size", 28);
            details.Pressed += () => PackageSourceDialogs.ShowDetails(host ?? NodeFinder.FindParent<SettingsPanel>(card), id);
            card.AddCorner(details);
            void Show()
            {
                details.Text = UpdateChecker.UpdateOf(id) != null ? Icons.Update : Icons.Information;
                if (NoteOf(id) is { Length: > 0 } news)
                    card.Note = news;
            }
            card.TreeEntered += () => UpdateChecker.Changed += Show;
            card.TreeExiting += () => UpdateChecker.Changed -= Show;
            if (card.IsInsideTree())
                UpdateChecker.Changed += Show;
            Show();
        }
        if (NoteOf(id) is { Length: > 0 } note)
            card.Note = note;
        if (!package.Available)
        {
            card.SetBusy(true);
            card.TooltipText = package.Problem;
        }
    }

    /// <summary>What a card says about its package instead of anything else, "" for nothing.</summary>
    public static string NoteOf(string id) => PackageStore.Find(id) is not { } package ? "" : PackageStore.NeedsRestart(id) ? "Restart to update"
        : UpdateChecker.UpdateOf(id) is { } update ? "Update to " + update.Version : package.Available ? "" : "Cannot be loaded";

    // ---- questions -------------------------------------------------------------

    internal static bool IsOpen(IQuestionHost host) => host is Node node && GodotObject.IsInstanceValid(node) && node.IsInsideTree();

    internal static string KindName(PackageKind kind) => kind == PackageKind.Room ? "Room" : "Cabinet";

    /// <summary>A quiet text that wraps.</summary>
    internal static Label Text(string text)
    {
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        label.AddThemeColorOverride("font_color", VrTheme.TextDim);
        return label;
    }

    /// <summary>What a package can do on this PC, in one sentence.</summary>
    internal static string CanDo(PackageKind kind, PackageReport report)
    {
        string able = GuardPolicy.Describe(report.Abilities), name = KindName(kind).ToLowerInvariant();
        return able.Length > 0 ? $"This {name} can {able}{(report.HasScripts ? ". It has scripts" : "")}." : report.HasScripts ? $"This {name} has scripts." : $"This {name} has no scripts.";
    }

    internal static void AskRemove(IQuestionHost host, InstalledPackage package) =>
        host?.Ask($"Remove {package.Name}?", "Its settings are kept.", "Remove", true, () =>
        {
            PackageStore.Remove(package.Id);
            host.Tell($"{package.Name} removed");
        });

    /// <summary>Checks a file, asks, and imports it.</summary>
    /// <param name="downloaded">The file was only made for this import.</param>
    public static async void Offer(IQuestionHost host, string path, bool downloaded = false)
    {
        host.Tell("Checking\u2026");
        var offer = await Task.Run(() =>
        {
            var checkedFile = PackageStore.Inspect(path);
            if (downloaded)
                File.Delete(path);
            return checkedFile;
        });
        if (!IsOpen(host))
        {
            offer.Dispose();
            return;
        }
        host.Tell("");
        Question(host, offer, Path.GetFileName(path));
    }

    /// <summary>Asks whether to install a checked package, or says why it cannot be.</summary>
    /// <param name="name">What the player knows it as.</param>
    internal static void Question(IQuestionHost host, PackageOffer offer, string name)
    {
        if (!offer.Report.Ok)
        {
            PackageStore.Log($"{name} refused: {string.Join("; ", offer.Report.Errors)}", true);
            const int most = 3;
            int more = offer.Report.Errors.Count - most;
            host.Ask($"{name} cannot be installed", string.Join("\n", offer.Report.Errors.Take(most)) + (more > 0 ? $"\n{more} more in the log" : ""), "", false, null);
            return;
        }
        var manifest = offer.Report.Manifest;
        var old = offer.Replaces;
        bool update = old?.Source != null && old.Source.IsSame(offer.Source);
        if (update && !UpdateChecker.AddsAbilities(offer))
        {
            Import(host, offer);
            return;
        }
        var lines = new List<string>
        {
            manifest.Description, $"{KindName(manifest.Kind)} by {manifest.Author}, version {manifest.Version}, {Size(new FileInfo(offer.Draft).Length)}",
            offer.Source != null ? $"github.com/{offer.Source}" : "",
            old == null ? "" : $"Replaces {old.Name}{(old.Manifest == null ? "" : $" by {old.Manifest.Author}, version {old.Manifest.Version}")}",
            offer.DropsSource ? $"This is a file. {old.Name} will get no more updates from {old.Source}." : "",
            "\n" + CanDo(manifest.Kind, offer.Report),
            PackageOrigins.IsOfficial(offer.Source) || !offer.Report.HasScripts && offer.Report.Abilities == PackageAbilities.None ? "" : TrustText,
        };
        string text = string.Join("\n", lines.Where(l => l.Length > 0));
        string verb = update ? "Update" : offer.DropsSource ? "Replace" : "Install";
        // An offer nobody agrees to leaves a file behind, which the next start deletes.
        host.Ask($"{verb} {manifest.Name}?", text, verb, offer.DropsSource, () => Import(host, offer));
    }

    private static async void Import(IQuestionHost host, PackageOffer offer)
    {
        var manifest = offer.Report.Manifest;
        host.Tell("Installing\u2026");
        string problem = await PackageStore.Import(offer);
        // The settings panel builds its pages again after the import, which closes every dialog.
        for (int frame = 0; frame < 2 && IsOpen(host); frame++)
            await ((Node)host).ToSignal(((Node)host).GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!IsOpen(host))
            return;
        host.Tell("");
        if (problem.Length > 0)
            host.Ask($"{manifest.Name} cannot be installed", problem, "", false, null);
        else if (PackageStore.NeedsRestart(manifest.Id))
            host.Ask($"{manifest.Name} {manifest.Version} installed", "Restart XRCade to finish the update.", "", false, null);
        else
            host.Tell($"{manifest.Name} installed");
    }
}
