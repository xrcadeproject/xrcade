using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Xrcade.Cabinets;
using Xrcade.UI;

namespace Xrcade.Settings;

/// <summary>The folders of this PC as a dialog, for hands and lasers.</summary>
public partial class SettingsPanel
{
    /// <summary>
    /// Lets the player go through the folders to a file that starts a game, or paste its path. Folders are read in
    /// the background: a drive that has to wake up must not stop the picture in the headset.
    /// </summary>
    /// <param name="chosen">The file that is chosen now, empty for none.</param>
    /// <param name="near">A file to begin beside, empty for the drives.</param>
    /// <param name="automatic">Gives the choice back to XRCade.</param>
    public void ShowStartFiles(string title, string chosen, string near, Action automatic, Action<string> pick)
    {
        const float width = 1000, height = 452;
        var dialog = OpenDialog(title, "", width);
        string parent = null;
        int asked = 0;

        var bar = HBox(12);
        var status = new Label { ThemeTypeVariation = VrTheme.Hint, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis };
        var place = new Label { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter, ClipText = true };
        var list = VBox(4);
        list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(0, height) };
        scroll.AddChild(list);

        Button up = null;

        void Pick(string file)
        {
            CloseDialog();
            pick(file);
        }

        void Fill(StartFileBrowser.Listing found)
        {
            parent = found.Parent;
            up.Disabled = parent == null;
            place.Text = found.Folder.Length == 0 ? "This PC" : EndOf(found.Folder, place.Size.X);
            place.TooltipText = found.Folder;
            status.Text = found.Problem.Length > 0 ? found.Problem
                : found.Entries.Count == 0 ? "No folder and no start file here"
                : found.Left > 0 ? $"{found.Left} more are not shown" : "";
            Clear(list);
            foreach (var entry in found.Entries)
            {
                bool current = !entry.IsFolder && string.Equals(entry.Path, chosen, StringComparison.OrdinalIgnoreCase);
                var (button, line) = ListButton(entry.Name, current, () =>
                {
                    if (entry.IsFolder)
                        Go(entry.Path);
                    else
                        Pick(entry.Path);
                });
                line.AddChild(VrTheme.Icon(entry.IsFolder ? Icons.Folder : Icons.StartFile, 28, entry.IsFolder ? VrTheme.TextDim : VrTheme.Accent));
                line.AddChild(new Label
                {
                    Text = entry.Name, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkCenter,
                    TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                });
                if (entry.Detail.Length > 0)
                    line.AddChild(new Label { Text = entry.Detail, ThemeTypeVariation = VrTheme.Hint, SizeFlagsVertical = SizeFlags.ShrinkCenter });
                button.TooltipText = entry.Name;
                list.AddChild(button);
            }
            scroll.ScrollVertical = 0;
        }

        // What was asked for last counts, whatever is ready first.
        async void Go(string folder, bool orPlaces = false)
        {
            int number = ++asked;
            var found = await Task.Run(() =>
            {
                var listing = StartFileBrowser.Open(folder);
                return orPlaces && listing.Problem.Length > 0 ? StartFileBrowser.Open("") : listing;
            });
            if (number == asked && IsInstanceValid(list) && list.IsInsideTree())
                Fill(found);
        }

        async void Paste()
        {
            int number = ++asked;
            string text = OnScreenKeyboard.Clipboard();
            var (folder, file, problem) = await Task.Run(() => StartFileBrowser.Read(text));
            if (number != asked || !IsInstanceValid(list) || !list.IsInsideTree())
                return;
            if (file.Length > 0)
                Pick(file);
            else if (problem.Length > 0)
                status.Text = problem;
            else
                Go(folder);
        }

        up = IconButton(Icons.ArrowUp, "Folder above", () => Go(parent));
        bar.AddChild(up);
        bar.AddChild(place);
        var paste = MakeButton("Paste path", Paste);
        paste.CustomMinimumSize = new Vector2(168, ControlHeight);
        bar.AddChild(paste);
        dialog.AddChild(bar);
        dialog.AddChild(scroll);
        dialog.AddChild(status);
        _dialogScroll = scroll;

        var row = DialogButtons(dialog);
        if (chosen.Length > 0)
        {
            AddDialogButton(row, "Use automatic", automatic, VrTheme.GhostButton);
            row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        }
        AddDialogButton(row, "Cancel", null);
        Go(near.Length > 0 ? System.IO.Path.GetDirectoryName(near) ?? "" : "", true);
    }

    /// <summary>The end of a path that fits: which folder it is matters more than the drive.</summary>
    private string EndOf(string path, float width)
    {
        string text = path;
        var parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries).ToList();
        while (parts.Count > 1 && TextWidth(text) > width)
        {
            parts.RemoveAt(0);
            text = "\u2026\\" + string.Join('\\', parts);
        }
        return text;
    }
}
