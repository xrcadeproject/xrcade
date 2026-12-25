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
}

/// <summary>Import and removal of packages, the same in every menu.</summary>
public static class PackageDialogs
{
    private const string TrustText = "This package contains scripts. They can do anything on this PC that a program can. Import it only if you trust the person it comes from.";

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
        string size = entry.Size < 1e6 ? "under 1 MB" : $"{entry.Size / 1e6:0} MB";
        return string.Join(", ", new[] { state, entry.Description, "by " + entry.Author, size }.Where(t => t.Length > 0));
    }

    private static async void Fetch(SettingsPanel panel, CatalogEntry entry)
    {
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
            var remove = new Button
            {
                Text = Icons.Delete, CustomMinimumSize = new Vector2(60, 60), FocusMode = card.FocusMode,
                TooltipText = "Remove", AccessibilityName = "Remove " + package.Name,
            }.Smooth();
            remove.AddThemeFontOverride("font", VrTheme.IconFont);
            remove.AddThemeFontSizeOverride("font_size", 28);
            remove.Pressed += () => AskRemove(host ?? NodeFinder.FindParent<SettingsPanel>(card), package);
            card.AddCorner(remove);
        }
        string note = PackageStore.NeedsRestart(id) ? "Restart to update" : package.Available ? "" : "Cannot be loaded";
        if (note.Length > 0)
            card.Note = note;
        if (!package.Available)
        {
            card.SetBusy(true);
            card.TooltipText = package.Problem;
        }
    }

    // ---- questions -------------------------------------------------------------

    private static void AskRemove(IQuestionHost host, InstalledPackage package) =>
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
        if (host is not Node node || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
        {
            offer.Dispose();
            return;
        }
        host.Tell("");
        if (!offer.Report.Ok)
        {
            string name = Path.GetFileName(path);
            PackageStore.Log($"{name} refused: {string.Join("; ", offer.Report.Errors)}", true);
            var shown = offer.Report.Errors.Take(3).ToList();
            if (offer.Report.Errors.Count > shown.Count)
                shown.Add($"{offer.Report.Errors.Count - shown.Count} more in the log");
            host.Ask($"{name} cannot be imported", string.Join("\n", shown), "", false, null);
            return;
        }
        var manifest = offer.Report.Manifest;
        var lines = new List<string> { $"{(manifest.Kind == PackageKind.Room ? "Room" : "Cabinet")} by {manifest.Author}, version {manifest.Version}" };
        if (offer.Replaces is { } old)
            lines.Add($"Replaces {old.Name}{(old.Manifest == null ? "" : $" by {old.Manifest.Author}, version {old.Manifest.Version}")}");
        lines.Add(offer.Report.HasScripts ? TrustText : "This package contains no scripts.");
        // An offer nobody agrees to leaves a file behind, which the next start deletes.
        host.Ask($"Import {manifest.Name}?", string.Join("\n", lines), "Import", false, () => Import(host, offer));
    }

    private static async void Import(IQuestionHost host, PackageOffer offer)
    {
        var manifest = offer.Report.Manifest;
        host.Tell("Importing\u2026");
        string problem = await PackageStore.Import(offer);
        if (host is not Node node || !GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            return;
        host.Tell("");
        if (problem.Length > 0)
            host.Ask($"{manifest.Name} cannot be imported", problem, "", false, null);
        else if (PackageStore.NeedsRestart(manifest.Id))
            host.Ask($"{manifest.Name} {manifest.Version} imported", "Restart XRCade to finish the update.", "", false, null);
        else
            host.Tell($"{manifest.Name} imported");
    }
}
