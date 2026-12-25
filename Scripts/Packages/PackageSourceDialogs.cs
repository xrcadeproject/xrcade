using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Xrcade.Settings;
using Xrcade.UI;

namespace Xrcade.Packages;

/// <summary>Packages from GitHub: adding one, looking for a new version and installing it. The same in every menu.</summary>
public static class PackageSourceDialogs
{
    /// <summary>Asks for the address of a repository. For pages of the settings panel.</summary>
    public static Button AddButton()
    {
        var button = new Button { Text = "Add from GitHub\u2026", CustomMinimumSize = new Vector2(232, 64), FocusMode = Control.FocusModeEnum.None }.Smooth();
        button.Pressed += () =>
        {
            if (NodeFinder.FindParent<SettingsPanel>(button) is { } panel)
                AskAddress(panel);
        };
        return button;
    }

    public static void AskAddress(IQuestionHost host) => host.AskText(new TextSetting
    {
        Label = "Add from GitHub", Placeholder = "github.com/owner/repository", MaxLength = 200, DoneText = "Continue",
        Read = () => "", Write = text => Add(host, GitHubRepository.Parse(text)),
        Problem = text => text.Length == 0 ? " " : GitHubRepository.Parse(text) == null ? "Type owner/repository or its address on github.com" : "",
    });

    /// <summary>Shows what the newest release of a repository is, loads it and asks whether to install it.</summary>
    public static async void Add(IQuestionHost host, GitHubRepository source)
    {
        host.Tell("Asking GitHub\u2026");
        PackageRelease release = null;
        string problem = "";
        try
        {
            var hub = PackageOrigins.GitHub();
            release = await Task.Run(() => hub.Latest(source, UpdateChecker.Channel));
            if (release.MinApi > Api.XRCadeApi.CurrentVersion)
                problem = $"{release.Name} {release.Version} needs a newer XRCade";
            else if (PackageStore.VersionOf(release.Id) == release.Version && source.IsSame(PackageStore.Find(release.Id)?.Source) && PackageStore.Find(release.Id).Problem.Length == 0)
                problem = $"{release.Name} {release.Version} is installed already";
        }
        catch (IOException e)
        {
            problem = e.Message;
            PackageStore.Log($"{source}: {e.InnerException?.Message ?? e.Message}", true);
        }
        if (!PackageDialogs.IsOpen(host))
            return;
        host.Tell("");
        if (problem.Length > 0)
            host.Ask("Nothing to install", problem, "", false, null);
        else
            Load(host, source, release);
    }

    /// <summary>Loads a release with its progress on screen, and offers it.</summary>
    public static async void Load(IQuestionHost host, GitHubRepository source, PackageRelease release)
    {
        using var stop = new CancellationTokenSource();
        var state = new Label { Text = "Downloading\u2026" };
        var content = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        content.AddThemeConstantOverride("separation", 16);
        content.AddChild(PackageDialogs.Text(string.Join("\n", new[]
        {
            release.Description, $"{PackageDialogs.KindName(release.Kind)} by {release.Author}, version {release.Version}, {PackageDialogs.Size(release.Size)}", $"github.com/{source}",
        }.Where(t => t.Length > 0))));
        content.AddChild(state);
        bool closed = false, done = false;
        content.TreeExiting += () =>
        {
            closed = true;
            if (!done)
                stop.Cancel();
        };
        host.Show(release.Name, content, new DialogButton("Cancel"));
        var progress = new Progress<double>(share =>
        {
            if (!closed && !done)
                state.Text = $"Downloading, {(int)(share * 100)} %";
        });
        PackageOffer offer = null;
        string problem = "";
        try
        {
            offer = await UpdateChecker.Fetch(source, release, progress, stop.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = e.Message;
            PackageStore.Log($"{source} {release.Version}: {e.InnerException?.Message ?? e.Message}", true);
        }
        done = true;
        if (closed || !PackageDialogs.IsOpen(host))
        {
            offer?.Dispose();
            return;
        }
        if (offer == null)
            host.Ask($"{release.Name} cannot be loaded", problem, "", false, null);
        else
            PackageDialogs.Question(host, offer, release.Name);
    }

    // ---- one installed package ---------------------------------------------------

    /// <summary>Version, source and updates of an installed package, and the way to remove it.</summary>
    public static void ShowDetails(IQuestionHost host, string id)
    {
        if (PackageStore.Find(id) is not { } package)
            return;
        var content = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        content.AddThemeConstantOverride("separation", 16);
        var lines = new List<string>();
        if (package.Manifest is { } manifest)
        {
            lines.Add($"Version {manifest.Version} by {manifest.Author}");
            lines.Add(manifest.Description);
        }
        lines.Add(package.Source != null ? $"github.com/{package.Source}" : "Installed from a file");
        if (PackageStore.NeedsRestart(id))
            lines.Add($"Version {PackageStore.VersionOf(id)} is used after the next start");
        else if (!package.Available)
            lines.Add(package.Problem);
        else if (PackageStore.CheckedReport(id) is { } report)
            lines.Add(PackageDialogs.CanDo(package.Manifest.Kind, report));
        content.AddChild(PackageDialogs.Text(string.Join("\n", lines.Where(l => l.Length > 0))));

        var buttons = new List<DialogButton> { new("Remove", () => PackageDialogs.AskRemove(host, package), Left: true) };
        Label running = null;
        if (package.Source != null)
        {
            var state = new Label { Text = Known(id), AutowrapMode = TextServer.AutowrapMode.WordSmart };
            content.AddChild(ChannelRow(host, id));
            content.AddChild(AutomaticRow(id));
            content.AddChild(state);
            running = UpdateChecker.IsChecking(id) ? state : null;
            if (UpdateChecker.UpdateOf(id) is { } update)
                buttons.Add(new DialogButton($"Update to {update.Version}", () => Load(host, package.Source, update), VrTheme.AccentButton));
            else
                buttons.Add(new DialogButton("Check now", () => CheckNow(host, id, state), KeepOpen: true));
        }
        buttons.Add(new DialogButton("Close"));
        host.Show(package.Name, content, buttons.ToArray());
        if (running != null)
            CheckNow(host, id, running);
    }

    private static string Known(string id) => UpdateChecker.UpdateOf(id) is { } found ? $"Version {found.Version} is available" : "";

    private static async void CheckNow(IQuestionHost host, string id, Label state)
    {
        state.Text = "Checking\u2026";
        string problem = await UpdateChecker.Check(id);
        if (!GodotObject.IsInstanceValid(state) || !state.IsInsideTree() || state.IsQueuedForDeletion())
            return;
        if (problem.Length == 0 && (UpdateChecker.UpdateOf(id) != null || PackageStore.NeedsRestart(id)))
            ShowDetails(host, id);
        else
            state.Text = problem.Length > 0 ? problem : "This is the newest version";
    }

    private static Control AutomaticRow(string id)
    {
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        const string text = "Update automatically";
        row.AddChild(new Label { Text = text, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter });
        var state = new Label { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        var toggle = new ToggleSwitch { AccessibilityName = text };
        void Show() => state.Text = UpdateChecker.IsAutomatic(id) ? "On" : "Off";
        toggle.SetOn(UpdateChecker.IsAutomatic(id));
        toggle.Toggled += on =>
        {
            UpdateChecker.SetAutomatic(id, on);
            Show();
        };
        Show();
        row.AddChild(state);
        row.AddChild(toggle);
        return row;
    }

    private static Control ChannelRow(IQuestionHost host, string id)
    {
        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Pass };
        const string text = "Update channel";
        row.AddChild(new Label { Text = text, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter });
        var options = new Segmented { AccessibilityName = text };
        options.Add("Release", 60);
        options.Add("Preview", 60);
        options.Select(UpdateChecker.ChannelOf(id) == UpdateChannel.Preview ? 1 : 0);
        options.Selected += index =>
        {
            UpdateChecker.SetChannel(id, index == 1 ? UpdateChannel.Preview : UpdateChannel.Release);
            // Without the button for an update from the other channel.
            Callable.From(() => ShowDetails(host, id)).CallDeferred();
        };
        row.AddChild(options);
        return row;
    }
}
