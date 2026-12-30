using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Xrcade.Cabinets;
using Xrcade.Packages;
using Xrcade.UI;

namespace Xrcade.Settings;

/// <summary>
/// 2D settings UI: one page per <see cref="ISettingsPage"/> node in the tree, listed on the left,
/// with the page's <see cref="TabBreak"/>s as tabs above its rows. Every control writes straight to
/// <see cref="Config"/>; the page nodes listen to <see cref="Config.Changed"/> and apply the value.
///
/// Built for VR hands and lasers: targets are at least 60 px (4.5 cm on the 3D panel), text at least
/// 24 px, lists and keys open as a dialog of big buttons, and text is typed on an <see cref="OnScreenKeyboard"/>.
/// Look: <see cref="VrTheme"/>.
/// </summary>
public partial class SettingsPanel : PanelContainer, IQuestionHost
{
    [Export] public string Title = "XRCade";
    [Export] public int FontSize = 26;
    /// <summary>Height of buttons, sliders and other targets.</summary>
    [Export] public int ControlHeight = 60;

    private const int NavWidth = 284;
    private const int NavInset = 12;
    private const int SideIconWidth = 46;
    private const int PageInset = 32;
    private const int HeaderHeight = 100;
    private const int RowPadding = 9;
    private const int ControlsWidth = 440;
    private const int ValueWidth = 104;
    private const int ScrimAlphaPercent = 70;
    private const double MessageSeconds = 5;

    /// <summary>The close button was pressed.</summary>
    public event Action CloseRequested;

    private static event Action RebuildRequested;

    /// <summary>For pages whose rows changed.</summary>
    public static void RequestRebuild() => RebuildRequested?.Invoke();

    private sealed record Page(string Title, string Section, string[] MoreSections, Button Nav, Label NavIcon, Control Root, Segmented Tabs, List<Tab> Content, bool ResetByTab);
    private sealed record Tab(string Id, string Title, ScrollContainer Scroll, string[] Paths);

    private readonly List<Page> _pages = new();
    private readonly List<(string path, Action refresh)> _refreshers = new();
    // Rows that are greyed out depending on other settings.
    private readonly List<Action> _availability = new();
    private readonly List<HoldKeyButton> _holdButtons = new();
    private readonly Dictionary<string, string> _lastTab = new();
    private readonly HashSet<string> _openFolds = new();
    private string _currentId;
    // The player opened a page. Until then the panel shows the first one, also when that appears later.
    private bool _picked;
    private bool _rebuildScheduled;

    private VBoxContainer _nav;
    private ScrollContainer _navScroll;
    private Control _pageHolder;
    private Label _title;
    private Button _reset;
    private Label _message;
    private Button _lock, _unlock, _microphone;
    private ulong _messageNumber;
    private Control _overlay;
    private ColorRect _scrim;
    private Control _dialogHolder;
    private Control _popoverHolder;
    private ScrollContainer _dialogScroll;
    private Action<VirtualKeyCode> _keyPicked;
    private LineEdit _typing;

    public override void _Ready()
    {
        Theme = VrTheme.Create(FontSize);
        var columns = HBox(0);
        AddChild(columns);
        columns.AddChild(BuildNavigation());

        // ---- page column: title and actions above the page ----
        var main = VBox(0);
        main.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        columns.AddChild(main);
        var header = HBox(12);
        header.CustomMinimumSize = new Vector2(0, HeaderHeight);
        // The close icon, not its touch target, ends where the rows end.
        main.AddChild(Inset(header, PageInset, 0, PageInset - 20, 0));
        _title = new Label { ThemeTypeVariation = VrTheme.Title, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        header.AddChild(_title);
        _message = new Label
        {
            ThemeTypeVariation = VrTheme.Hint,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalAlignment = HorizontalAlignment.Right,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        header.AddChild(_message);
        _reset = MakeButton(Icons.Reset + "  Reset", ConfirmReset, VrTheme.GhostButton);
        _reset.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        header.AddChild(_reset);
        var close = IconButton(Icons.Close, "Close", () => CloseRequested?.Invoke());
        close.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        header.AddChild(close);


        _pageHolder = new Control
        {
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ExpandFill,
            ClipContents = true,
            MouseFilter = MouseFilterEnum.Pass,
        };
        main.AddChild(_pageHolder);

        // ---- dialogs and help cover everything ----
        _overlay = new Control { Visible = false, MouseFilter = MouseFilterEnum.Stop };
        AddChild(_overlay);
        _scrim = new ColorRect { Color = Colors.Black with { A = ScrimAlphaPercent / 100f }, MouseFilter = MouseFilterEnum.Ignore };
        _scrim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _overlay.AddChild(_scrim);
        _dialogHolder = new CenterContainer { MouseFilter = MouseFilterEnum.Ignore };
        _dialogHolder.SetAnchorsPreset(LayoutPreset.FullRect);
        _overlay.AddChild(_dialogHolder);
        _popoverHolder = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _popoverHolder.SetAnchorsPreset(LayoutPreset.FullRect);
        _overlay.AddChild(_popoverHolder);
        _overlay.GuiInput += ev =>
        {
            // Help closes with a press anywhere; a dialog needs an answer.
            if (ev is InputEventMouseButton { Pressed: true } && _popoverHolder.GetChildCount() > 0)
                CloseDialog();
        };

        Config.Changed += OnConfigChanged;
        // Pages come and go with cabinets (CabinetLoader instances them at runtime):
        // rebuild once per frame when one enters or leaves the tree.
        GetTree().NodeAdded += OnTreeNodeChanged;
        GetTree().NodeRemoved += OnTreeNodeChanged;
        RebuildRequested += ScheduleRebuild;
        PackageStore.Changed += ScheduleRebuild;
        UpdateChecker.News += ShowNews;
        ScheduleRebuild();
    }

    public override void _ExitTree()
    {
        Config.Changed -= OnConfigChanged;
        GetTree().NodeAdded -= OnTreeNodeChanged;
        GetTree().NodeRemoved -= OnTreeNodeChanged;
        RebuildRequested -= ScheduleRebuild;
        PackageStore.Changed -= ScheduleRebuild;
        UpdateChecker.News -= ShowNews;
    }

    /// <summary>Play lock has its own area below the pages of the navigation, in reach from every page.</summary>
    private Control BuildLockArea()
    {
        var area = VBox(0);
        area.AddChild(new ColorRect { Color = VrTheme.Border, CustomMinimumSize = new Vector2(0, 2), MouseFilter = MouseFilterEnum.Pass });
        var line = HBox(4);
        _lock = MakeButton("", () => PlayerSettings.Locked.Value = true);
        _lock.AccessibilityName = "Turn play lock on";
        AddCentred(_lock, Icons.Lock, "Lock", VrTheme.Text);
        _unlock = MakeButton("", () => PlayerSettings.Locked.Value = false, VrTheme.AccentButton);
        _unlock.AccessibilityName = "Turn play lock off";
        AddCentred(_unlock, Icons.LockOpen, "Unlock", VrTheme.OnAccent);
        foreach (var button in new[] { _lock, _unlock })
        {
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.CustomMinimumSize = new Vector2(0, ControlHeight + 12);
            line.AddChild(button);
        }
        _microphone = IconButton(Icons.Microphone, "Microphone", () => Play.VoiceChat.MicrophoneOn.Value = !Play.VoiceChat.MicrophoneOn.Value, "");
        _microphone.CustomMinimumSize = new Vector2(ControlHeight, ControlHeight + 12);
        line.AddChild(_microphone);
        Button help = null;
        help = IconButton(Icons.Help, "Help for play lock", () => ShowHelp(help, PlayerSettings.Locked.Hint));
        help.TooltipText = "Help";
        help.AddThemeColorOverride("font_color", VrTheme.TextDim);
        help.AddThemeFontSizeOverride("font_size", 28);
        Tighten(help);
        Tighten(_microphone);
        help.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        line.AddChild(help);
        area.AddChild(Inset(line, NavInset, 16, NavInset, 20));
        ShowLock();
        return area;
    }

    /// <summary>Less room beside the icon, so that the longest text of the lock button keeps its distance.</summary>
    private void Tighten(Button button)
    {
        foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed" })
        {
            var box = (StyleBox)GetThemeStylebox(state, button.ThemeTypeVariation.IsEmpty ? "Button" : button.ThemeTypeVariation).Duplicate();
            box.ContentMarginLeft = box.ContentMarginRight = 4;
            button.AddThemeStyleboxOverride(state, box);
        }
        button.CustomMinimumSize = new Vector2(SideIconWidth, button.CustomMinimumSize.Y);
    }

    private void ShowLock()
    {
        _unlock.Visible = PlayerSettings.Locked.Value;
        _lock.Visible = !_unlock.Visible;
        bool on = Play.VoiceChat.MicrophoneOn.Value;
        _microphone.Text = on ? Icons.Microphone : Icons.MicrophoneOff;
        _microphone.AccessibilityName = _microphone.TooltipText = on ? "Turn microphone off" : "Turn microphone on";
        _microphone.AddThemeColorOverride("font_color", on ? VrTheme.Text : VrTheme.TextDim);
    }

    /// <summary>Icon and text as one group in the middle of a button. In one string the icon would sit on the line of the text.</summary>
    private static void AddCentred(Button button, string icon, string text, Color colour)
    {
        var line = HBox(10);
        line.MouseFilter = MouseFilterEnum.Ignore;
        line.Alignment = BoxContainer.AlignmentMode.Center;
        line.SetAnchorsPreset(LayoutPreset.FullRect);
        var picture = VrTheme.Icon(icon, 30, colour);
        var name = new Label { Text = text, VerticalAlignment = VerticalAlignment.Center };
        name.AddThemeColorOverride("font_color", colour);
        name.SizeFlagsVertical = picture.SizeFlagsVertical = SizeFlags.Fill;
        line.AddChild(picture);
        line.AddChild(name);
        button.AddChild(line);
    }

    private Control BuildNavigation()
    {
        var side = new PanelContainer { CustomMinimumSize = new Vector2(NavWidth, 0), MouseFilter = MouseFilterEnum.Pass };
        side.AddThemeStyleboxOverride("panel", VrTheme.Box(VrTheme.Raised, VrTheme.Raised, 0, 0, 0, 0));
        var column = VBox(0);
        side.AddChild(column);
        var brand = HBox(10);
        brand.CustomMinimumSize = new Vector2(0, HeaderHeight);
        brand.AddChild(new Label { Text = Title, ThemeTypeVariation = VrTheme.Title, SizeFlagsVertical = SizeFlags.ShrinkCenter });
        string version = ProjectSettings.GetSetting("application/config/version", "").AsString();
        var versionLabel = new Label
        {
            Text = version.Length > 0 ? "v" + version : "", ThemeTypeVariation = VrTheme.Hint, SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        versionLabel.AddThemeColorOverride("font_color", VrTheme.TextDisabled);
        brand.AddChild(versionLabel);
        column.AddChild(Inset(brand, NavInset * 2, 0, NavInset, 0));

        _navScroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever,
            SizeFlagsVertical = SizeFlags.ExpandFill,
        };
        column.AddChild(_navScroll);
        _nav = VBox(0);
        var inset = Inset(_nav, NavInset, 0, NavInset, 0);
        inset.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _navScroll.AddChild(inset);

        column.AddChild(BuildLockArea());
        return side;
    }

    private void OnTreeNodeChanged(Node node)
    {
        if (node is ISettingsPage)
            ScheduleRebuild();
    }

    private void ScheduleRebuild()
    {
        if (_rebuildScheduled)
            return;
        _rebuildScheduled = true;
        Callable.From(Rebuild).CallDeferred();
    }

    /// <summary>Re-reads all page nodes and rebuilds every page. The open tab stays open.</summary>
    public void Rebuild()
    {
        _rebuildScheduled = false;
        if (!IsInsideTree())
            return;
        CloseDialog(); // it may belong to a page that is gone
        var scrolled = _pages.SelectMany(p => p.Content).ToDictionary(t => t.Id, t => t.Scroll.ScrollVertical);
        foreach (var parent in new Node[] { _nav, _pageHolder })
            Clear(parent);
        _pages.Clear();
        _refreshers.Clear();
        _availability.Clear();
        _holdButtons.Clear();

        var nodes = GetTree().GetNodesInGroup(ISettingsPage.Group)
            .Where(n => n.IsInsideTree() && !n.IsQueuedForDeletion() && n is ISettingsPage)
            .OrderBy(n => ((ISettingsPage)n).SettingsOrder).ThenBy(n => ((ISettingsPage)n).SettingsTitle).ToList();
        // The cabinets come first: their games are what players open the menu for.
        var cabinets = nodes.Where(BelongsToCabinet).ToList();
        foreach (var node in cabinets)
            BuildPage((ISettingsPage)node);
        if (cabinets.Count > 0)
            _nav.AddChild(Inset(new ColorRect { Color = VrTheme.Border, CustomMinimumSize = new Vector2(0, 2), MouseFilter = MouseFilterEnum.Pass }, NavInset, 8, NavInset, 8));
        foreach (var node in nodes.Except(cabinets))
            BuildPage((ISettingsPage)node);
        UpdateAvailability();

        var tabs = _pages.SelectMany(p => p.Content).ToList();
        if (tabs.Count > 0)
            Select((tabs.Find(t => _picked && t.Id == _currentId) ?? tabs[0]).Id, false);
        // Rows can change while the player reads them, for example with the room: stay where they were.
        // The new rows have their height only in the next frame.
        GetTree().Connect(SceneTree.SignalName.ProcessFrame, Callable.From(() =>
        {
            foreach (var tab in tabs)
            {
                if (IsInstanceValid(tab.Scroll) && scrolled.TryGetValue(tab.Id, out int at))
                    tab.Scroll.ScrollVertical = at;
            }
        }), (uint)ConnectFlags.OneShot);
    }

    /// <summary>Pages of the cabinets in the room are a group of their own in the navigation.</summary>
    private static bool BelongsToCabinet(Node node)
    {
        for (var parent = node.GetParent(); parent != null; parent = parent.GetParent())
        {
            if (parent is CabinetLoader)
                return true;
        }
        return false;
    }

    private static void Clear(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    /// <summary>All tabs of all pages in order, as "Page" or "Page / Tab".</summary>
    public string[] TabTitles => _pages.SelectMany(p => p.Content.Select(t => p.Content.Count > 1 ? $"{p.Title} / {t.Title}" : p.Title)).ToArray();

    /// <summary>Settings section of the page that is open now, "" when there is none.</summary>
    public string CurrentSection =>
        _pages.Find(p => p.Content.Exists(t => t.Id == _currentId))?.Section ?? "";

    /// <summary>Title of the tab that is open now, "" when there is none.</summary>
    public string CurrentTabTitle => _pages.SelectMany(p => p.Content).FirstOrDefault(t => t.Id == _currentId)?.Title ?? "";

    /// <summary>Opens a tab by its position in <see cref="TabTitles"/>.</summary>
    public void SelectTab(int index)
    {
        var tabs = _pages.SelectMany(p => p.Content).ToList();
        if (index < 0 || index >= tabs.Count)
            return;
        _picked = true;
        Select(tabs[index].Id, false);
    }

    private void Select(string id, bool animate)
    {
        bool changed = id != _currentId;
        _currentId = id;
        foreach (var page in _pages)
        {
            int index = page.Content.FindIndex(t => t.Id == id);
            bool on = index >= 0;
            page.Root.Visible = on;
            page.Nav.SetPressedNoSignal(on);
            page.NavIcon.AddThemeColorOverride("font_color", on ? VrTheme.Accent : VrTheme.TextDim);
            if (!on)
                continue;
            _lastTab[page.Title] = id;
            _title.Text = page.Title;
            _reset.Visible = page.ResetByTab ? page.Content[index].Paths.Length > 0 : page.Section.Length > 0;
            page.Tabs?.Select(index);
            for (int i = 0; i < page.Content.Count; i++)
                page.Content[i].Scroll.Visible = i == index;
            if (animate && changed)
                Motion.FadeIn(page.Content[index].Scroll);
        }
    }

    private Tab CurrentTab => _pages.SelectMany(p => p.Content).FirstOrDefault(t => t.Id == _currentId);

    private void OnConfigChanged(string path)
    {
        ShowLock();
        // A whole section may have been reset: refresh everything below it.
        foreach (var (key, refresh) in _refreshers.ToArray())
        {
            if (key == path || key.StartsWith(path + ".", StringComparison.Ordinal))
                refresh();
        }
        UpdateAvailability();
    }

    private void UpdateAvailability()
    {
        foreach (var update in _availability)
            update();
    }

    /// <summary>Shows a short message beside the page title for a few seconds.</summary>
    public void ShowMessage(string text, bool stay = false)
    {
        _message.Text = text;
        ulong number = ++_messageNumber;
        if (stay || text.Length == 0)
            return;
        GetTree().CreateTimer(MessageSeconds).Timeout += () =>
        {
            if (IsInstanceValid(this) && number == _messageNumber)
                _message.Text = "";
        };
    }

    // ---- input from SettingsPanel3D ---------------------------------------

    /// <summary>A text field is waiting for keys.</summary>
    public bool IsTyping => GetViewport().GuiGetFocusOwner() is LineEdit;

    /// <summary>Key on the PC keyboard. True when a waiting key picker took it.</summary>
    public bool HandleKey(InputEventKey key)
    {
        if (_typing != null && key is { Pressed: true, Keycode: Key.Escape })
        {
            CloseDialog();
            return true;
        }
        if (_keyPicked == null)
            return false;
        if (!key.Pressed || key.Echo)
            return true;
        if (key.Keycode == Key.Escape)
            CloseDialog();
        else if (KeyNames.FromGodot(key.Keycode) is VirtualKeyCode vk)
            _keyPicked(vk);
        return true;
    }

    /// <summary>Something was clicked: leave the text field unless it is that one.</summary>
    public void OnPress(Control control)
    {
        // The keys of the keyboard type into the field that has the focus.
        if (control is not LineEdit && _typing == null)
            GetViewport().GuiReleaseFocus();
    }

    /// <summary>The 3D panel was closed.</summary>
    public void OnHidden()
    {
        _hidden = true;
        if (_overlay == null)
            return;
        foreach (var button in _holdButtons)
            button.Cancel();
        GetViewport().GuiReleaseFocus();
        CloseDialog();
        ShowMessage("");
    }

    /// <summary>Whether a drag that starts on this control scrolls the page (not on sliders and text).</summary>
    public bool CanDragScrollAt(Vector2 pixel, Control hovered) =>
        hovered is not (Slider or ScrollBar or LineEdit) && CanScrollAt(pixel);

    public bool CanScrollAt(Vector2 pixel) =>
        ScrollAt(pixel) is ScrollContainer s && s.GetVScrollBar().MaxValue > s.GetVScrollBar().Page;

    public void ScrollBy(Vector2 pixel, float amount)
    {
        if (ScrollAt(pixel) is not ScrollContainer s)
            return;
        // Through the bar's own value: it keeps fractions, so slow scrolling stays smooth.
        var bar = s.GetVScrollBar();
        bar.Value += amount;
    }

    private ScrollContainer ScrollAt(Vector2 pixel)
    {
        if (_overlay.Visible)
            return _dialogScroll != null && _dialogScroll.GetGlobalRect().HasPoint(pixel) ? _dialogScroll : null;
        if (_navScroll.GetGlobalRect().HasPoint(pixel))
            return _navScroll;
        return _pageHolder.GetGlobalRect().HasPoint(pixel) ? CurrentTab?.Scroll : null;
    }

    // ---- page building ----------------------------------------------------

    private void BuildPage(ISettingsPage page)
    {
        // Split the settings into tabs first.
        var groups = new List<(string Title, List<SettingDef> Rows)>();
        foreach (var def in page.GetSettings())
        {
            if (def is TabBreak tab)
                groups.Add((tab.Label, new List<SettingDef>()));
            else
            {
                if (groups.Count == 0)
                    groups.Add(("General", new List<SettingDef>()));
                groups[^1].Rows.Add(def);
            }
        }
        if (groups.Count == 0)
            return;

        var root = VBox(0);
        root.SetAnchorsPreset(LayoutPreset.FullRect);
        _pageHolder.AddChild(root);
        Segmented strip = null;
        if (groups.Count > 1)
        {
            strip = new Segmented { Underlined = true };
            root.AddChild(Inset(strip, PageInset - VrTheme.SegmentPadding, 0, PageInset, 0));
        }

        string first = null;
        var content = new List<Tab>();
        foreach (var (title, rows) in groups)
        {
            string id = page.SettingsTitle + "/" + title;
            first ??= id;
            strip?.Add(title, ControlHeight);
            var list = VBox(0);
            var scroll = Scroll(list);
            scroll.SizeFlagsVertical = SizeFlags.ExpandFill;
            root.AddChild(scroll);
            content.Add(new Tab(id, title, scroll, rows.Select(r => r.Path).Where(path => path.Length > 0).ToArray()));
            FillList(list, rows, id);
        }
        if (strip != null)
            strip.Selected += index => { _picked = true; Select(content[index].Id, true); };

        var nav = MakeButton(page.SettingsShortTitle, null, VrTheme.NavButton);
        nav.ToggleMode = true;
        nav.Alignment = HorizontalAlignment.Left;
        nav.CustomMinimumSize = new Vector2(0, ControlHeight);
        nav.AddThemeConstantOverride("align_to_largest_stylebox", 0);
        nav.Text = "";
        var icon = VrTheme.Icon(page.SettingsIcon, 30);
        var name = new Label
        {
            Text = page.SettingsShortTitle, VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
        };
        var line = HBox(14);
        line.MouseFilter = MouseFilterEnum.Ignore;
        line.SetAnchorsPreset(LayoutPreset.FullRect);
        line.OffsetLeft = NavInset;
        line.AddChild(icon);
        name.SizeFlagsVertical = icon.SizeFlagsVertical = SizeFlags.Fill;
        line.AddChild(name);
        nav.AddChild(line);
        nav.AccessibilityName = nav.TooltipText = page.SettingsTitle;
        nav.Pressed += () =>
        {
            _picked = true;
            Select(_lastTab.TryGetValue(page.SettingsTitle, out string last) && content.Exists(t => t.Id == last) ? last : first, true);
        };
        _nav.AddChild(nav);

        _pages.Add(new Page(page.SettingsTitle, page.SettingsSection ?? "", page.SettingsMoreSections, nav, icon, root, strip, content, page.SettingsResetByTab));
    }

    private void FillList(VBoxContainer page, List<SettingDef> rows, string id)
    {
        var list = page;
        list.AddChild(new Control { CustomMinimumSize = new Vector2(0, 12) });
        bool divide = false;
        for (int i = 0; i < rows.Count; i++)
        {
            var def = rows[i];
            if (def is FoldSetting fold)
            {
                divide = false;
                // Its rows may not be there, for example those of an I/O board that the cabinet does not have.
                if (i + 1 < rows.Count && rows[i + 1] is not (FoldSetting or HeaderSetting))
                    list = AddFold(page, fold.Label, id + "/" + fold.Label);
                continue;
            }
            if (def is HeaderSetting header)
            {
                list = page;
                var label = new Label { Text = header.Label, ThemeTypeVariation = VrTheme.Heading };
                list.AddChild(Inset(label, 0, i == 0 ? 8 : 28, 0, 4));
                divide = false;
                continue;
            }
            if (def is KeySetting)
            {
                // Keys are short: two columns if there are several.
                var keys = rows.Skip(i).TakeWhile(r => r is KeySetting).Cast<KeySetting>().ToList();
                i += keys.Count - 1;
                var grid = Grid(Math.Min(keys.Count, 2), 40, 0);
                foreach (var key in keys)
                    grid.AddChild(KeyRow(key));
                list.AddChild(grid);
                divide = true;
                continue;
            }
            if (def is HoldKeySetting)
            {
                var holds = rows.Skip(i).TakeWhile(r => r is HoldKeySetting).Cast<HoldKeySetting>().ToList();
                i += holds.Count - 1;
                // Four or two in two columns, anything else in three.
                var grid = Grid(holds.Count is 2 or 4 ? 2 : 3, 16, 16);
                foreach (var hold in holds)
                    grid.AddChild(HoldButton(hold));
                list.AddChild(Inset(grid, 0, 4, 0, 4));
                divide = true;
                continue;
            }
            Control row = def switch
            {
                FloatSetting f => FloatRow(f),
                BoolSetting b => BoolRow(b),
                ChoiceSetting { Images: not null } c => CardRow(c),
                ChoiceSetting { Swatches: not null } c => SwatchRow(c),
                ChoiceSetting c => ChoiceRow(c),
                TextSetting t => TextRow(t),
                ListSetting l => ListRow(l),
                ActionSetting a => ActionRow(a),
                CustomSetting x => x.Build?.Invoke(),
                _ => null,
            };
            if (row == null)
                continue;
            if (divide)
                list.AddChild(new ColorRect { Color = VrTheme.Hairline, CustomMinimumSize = new Vector2(0, 2), MouseFilter = MouseFilterEnum.Pass });
            list.AddChild(row);
            divide = true;
        }
        page.AddChild(new Control { CustomMinimumSize = new Vector2(0, 24) });
    }

    /// <summary>A bar that shows and hides what is added to the returned list. It stays as the player left it while XRCade runs.</summary>
    private VBoxContainer AddFold(VBoxContainer page, string title, string id)
    {
        var bar = MakeButton("", null);
        bar.ToggleMode = true;
        bar.CustomMinimumSize = new Vector2(0, ControlHeight + 4);
        bar.AccessibilityName = title;
        // Open and closed look the same but for the arrow: the fill of a pressed button means something else here.
        foreach (var (state, like) in new[] { ("pressed", "normal"), ("hover_pressed", "hover") })
            bar.AddThemeStyleboxOverride(state, GetThemeStylebox(like, "Button"));
        var line = HBox(12);
        line.MouseFilter = MouseFilterEnum.Ignore;
        line.SetAnchorsPreset(LayoutPreset.FullRect);
        line.OffsetLeft = 20;
        line.OffsetRight = -14;
        line.AddChild(new Label { Text = title, SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.Fill, VerticalAlignment = VerticalAlignment.Center });
        var arrow = VrTheme.Icon(Icons.ChevronDown, 28, VrTheme.TextDim);
        line.AddChild(arrow);
        bar.AddChild(line);
        page.AddChild(Inset(bar, 0, 12, 0, 0));
        var list = VBox(0);
        page.AddChild(list);

        void Show(bool open)
        {
            list.Visible = open;
            arrow.Text = open ? Icons.ChevronUp : Icons.ChevronDown;
        }
        bar.SetPressedNoSignal(_openFolds.Contains(id));
        Show(bar.ButtonPressed);
        bar.Toggled += open =>
        {
            if (open)
                _openFolds.Add(id);
            else
                _openFolds.Remove(id);
            Show(open);
            if (open)
                ShowOpened(bar, list);
        };
        return list;
    }

    /// <summary>Scrolls so far that the rows of an opened fold can be seen, but not past its bar.</summary>
    private void ShowOpened(Control bar, Control list)
    {
        // The rows have their height only in the next frame.
        GetTree().Connect(SceneTree.SignalName.ProcessFrame, Callable.From(() =>
        {
            if (!IsInstanceValid(list) || CurrentTab?.Scroll is not { } scroll || !scroll.IsAncestorOf(list))
                return;
            Rect2 view = scroll.GetGlobalRect();
            float below = list.GetGlobalRect().End.Y - view.End.Y, above = bar.GetGlobalRect().Position.Y - view.Position.Y;
            if (below > 0)
                scroll.ScrollVertical += (int)Math.Min(below + 16, Math.Max(0, above));
        }), (uint)ConnectFlags.OneShot);
    }

    private static VBoxContainer VBox(int separation)
    {
        var box = new VBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        box.AddThemeConstantOverride("separation", separation);
        return box;
    }

    private static HBoxContainer HBox(int separation)
    {
        var box = new HBoxContainer { MouseFilter = MouseFilterEnum.Pass };
        box.AddThemeConstantOverride("separation", separation);
        return box;
    }

    private static MarginContainer Inset(Control child, int left, int top, int right, int bottom)
    {
        var margin = new MarginContainer { MouseFilter = MouseFilterEnum.Pass };
        margin.AddThemeConstantOverride("margin_left", left);
        margin.AddThemeConstantOverride("margin_top", top);
        margin.AddThemeConstantOverride("margin_right", right);
        margin.AddThemeConstantOverride("margin_bottom", bottom);
        margin.AddChild(child);
        return margin;
    }

    /// <summary>Scrolls a page's rows. The bar sits in the page's right inset, so the rows end at the
    /// same edge with and without it.</summary>
    private static ScrollContainer Scroll(Control content)
    {
        var scroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Reserve,
        };
        var pad = Inset(content, PageInset, 0, PageInset - VrTheme.ScrollGutter, 0);
        pad.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(pad);
        return scroll;
    }

    private Button MakeButton(string text, Action pressed, string variation = "")
    {
        var button = new Button
        {
            Text = text,
            CustomMinimumSize = new Vector2(ControlHeight, ControlHeight),
            FocusMode = FocusModeEnum.None,
            ThemeTypeVariation = variation,
        }.Smooth();
        if (pressed != null)
            button.Pressed += pressed;
        return button;
    }

    private Button IconButton(string icon, string name, Action pressed, string variation = VrTheme.GhostButton)
    {
        var button = MakeButton(icon, pressed, variation);
        button.AddThemeFontOverride("font", VrTheme.IconFont);
        button.AddThemeFontSizeOverride("font_size", 32);
        button.AccessibilityName = name;
        button.TooltipText = name;
        return button;
    }

    /// <summary>One setting: name on the left, help and control on the right.</summary>
    private (Control row, HBoxContainer controls) Row(SettingDef def, int width = ControlsWidth)
    {
        var row = HBox(12);
        var name = new Label
        {
            Text = def.Label,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        row.AddChild(name);
        if (!string.IsNullOrEmpty(def.Hint))
        {
            Button help = null;
            help = IconButton(Icons.Help, "Help for " + def.Label, () => ShowHelp(help, def.Hint));
            help.TooltipText = "Help";
            help.AddThemeColorOverride("font_color", VrTheme.TextDim);
            help.AddThemeFontSizeOverride("font_size", 28);
            help.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            row.AddChild(help);
        }
        var controls = HBox(8);
        controls.CustomMinimumSize = new Vector2(width, ControlHeight);
        controls.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        controls.Alignment = BoxContainer.AlignmentMode.End;
        row.AddChild(controls);
        if (def.Enabled != null)
            _availability.Add(() => SetAvailable(name, controls, def.Enabled()));
        return (Inset(row, 0, RowPadding, 0, RowPadding), controls);
    }

    private static void SetAvailable(Label name, Container controls, bool on)
    {
        name.AddThemeColorOverride("font_color", on ? VrTheme.Text : VrTheme.TextDisabled);
        foreach (Node child in controls.GetChildren())
        {
            switch (child)
            {
                case BaseButton button:
                    button.Disabled = !on;
                    break;
                case Segmented options:
                    options.Disabled = !on;
                    break;
                case HSlider slider:
                    slider.Editable = on;
                    slider.ThemeTypeVariation = on ? "" : VrTheme.DisabledSlider;
                    break;
                case Label label:
                    label.AddThemeColorOverride("font_color", on ? VrTheme.Text : VrTheme.TextDisabled);
                    break;
            }
        }
    }

    private void OnRefresh(string path, Action refresh)
    {
        _refreshers.Add((path, refresh));
        refresh();
    }

    private Control FloatRow(FloatSetting f)
    {
        var (row, c) = Row(f);
        Label detail = null;
        if (f.Detail != null)
        {
            var line = (HBoxContainer)row.GetChild(0);
            var name = (Label)line.GetChild(0);
            line.RemoveChild(name);
            var texts = VBox(2);
            texts.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            texts.AddChild(name);
            detail = new Label { ThemeTypeVariation = VrTheme.Hint };
            texts.AddChild(detail);
            line.AddChild(texts);
            line.MoveChild(texts, 0);
            if (f.Enabled != null)
                _availability.Add(() => detail.AddThemeColorOverride("font_color", f.Enabled() ? VrTheme.TextDim : VrTheme.TextDisabled));
        }
        var value = new Label
        {
            CustomMinimumSize = new Vector2(ValueWidth, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        var slider = new HSlider
        {
            MinValue = f.Min, MaxValue = f.Max, Step = f.Step,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.Fill,
            CustomMinimumSize = new Vector2(0, ControlHeight),
            FocusMode = FocusModeEnum.None,
            Scrollable = false,
            AccessibilityName = f.Label,
        };
        c.AddChild(value);
        c.AddChild(new Control { MouseFilter = MouseFilterEnum.Pass });
        c.AddChild(IconButton(Icons.Minus, "Less", () => f.Value -= f.Step, ""));
        c.AddChild(slider);
        c.AddChild(IconButton(Icons.Plus, "More", () => f.Value += f.Step, ""));

        slider.ValueChanged += v => f.Value = (float)v;
        OnRefresh(f.Path, () =>
        {
            slider.SetValueNoSignal(f.Value);
            value.Text = f.Display(f.Value);
            if (detail != null)
                detail.Text = f.Detail(f.Value);
        });
        return row;
    }

    private Control BoolRow(BoolSetting b)
    {
        var (row, c) = Row(b);
        if (b.OnText.Length > 0)
        {
            var options = Options(new[] { b.OffText, b.OnText });
            options.Selected += i => b.Value = i == 1;
            c.AddChild(options);
            OnRefresh(b.Path, () => options.Select(b.Value ? 1 : 0));
            return row;
        }
        var toggle = new ToggleSwitch { AccessibilityName = b.Label, CustomMinimumSize = new Vector2(120, ControlHeight) };
        var state = new Label { SizeFlagsVertical = SizeFlags.ShrinkCenter };
        c.AddThemeConstantOverride("separation", 0);
        c.AddChild(state);
        c.AddChild(toggle);
        toggle.Toggled += on => b.Value = on;
        OnRefresh(b.Path, () =>
        {
            toggle.SetOn(b.Value);
            state.Text = b.Value ? "On" : "Off";
        });
        return row;
    }

    private Segmented Options(string[] names)
    {
        var options = new Segmented { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        foreach (string name in names)
            options.Add(name, ControlHeight);
        return options;
    }

    private Control ChoiceRow(ChoiceSetting s)
    {
        var (row, c) = Row(s);
        // Up to four short options sit side by side, anything else opens a list.
        if (s.Options.Length is >= 2 and <= 4 && s.Options.Sum(o => TextWidth(o) + VrTheme.SegmentPadding * 2) <= ControlsWidth)
        {
            var options = Options(s.Options);
            options.Selected += i => s.Value = i;
            c.AddChild(options);
            OnRefresh(s.Path, () => options.Select(s.Value));
            return row;
        }
        var open = Picker(() => ShowOptions(s));
        c.AddChild(open);
        OnRefresh(s.Path, () => open.Text = s.Options.Length > 0 ? s.Options[s.Value] : "");
        return row;
    }

    private Control SwatchRow(ChoiceSetting s)
    {
        const int gap = 8, inset = 8;
        var (row, c) = Row(s, s.Options.Length * (ControlHeight + gap) - gap);
        var swatches = new List<Button>();
        for (int i = 0; i < s.Options.Length; i++)
        {
            int index = i;
            var swatch = MakeButton("", () => { s.Value = index; Mark(); }, VrTheme.OptionButton);
            swatch.ToggleMode = true;
            swatch.AccessibilityName = swatch.TooltipText = s.Options[i];
            var colour = new Panel { MouseFilter = MouseFilterEnum.Ignore };
            colour.AddThemeStyleboxOverride("panel", VrTheme.Box(s.Swatches[i], VrTheme.Outline, VrTheme.RadiusSmall / 2, 0));
            colour.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, LayoutPresetMode.Minsize, inset);
            swatch.AddChild(colour);
            swatches.Add(swatch);
            c.AddChild(swatch);
        }
        void Mark()
        {
            for (int i = 0; i < swatches.Count; i++)
                swatches[i].SetPressedNoSignal(i == s.Value);
        }
        OnRefresh(s.Path, Mark);
        return row;
    }

    private float TextWidth(string text) => VrTheme.BodyFont.GetStringSize(text, HorizontalAlignment.Left, -1, FontSize).X;

    /// <summary>Options with pictures: a full-width row of cards.</summary>
    private Control CardRow(ChoiceSetting s)
    {
        const int gap = 16, columns = 3, pictureHeight = 164;
        var grid = Grid(columns, gap, gap);
        var cards = new List<ChoiceCard>();
        for (int i = 0; i < s.Options.Length; i++)
        {
            int index = i;
            var card = new ChoiceCard(s.Options[i], i < s.Images.Length ? s.Images[i] : "", new Vector2(0, pictureHeight), false)
            {
                CustomMinimumSize = new Vector2(0, pictureHeight + 88),
            };
            card.Pressed += () => { s.Value = index; Mark(); };
            cards.Add(card);
            grid.AddChild(card);
            if (s.Values != null)
                PackageDialogs.FinishCard(card, s.Values[i]);
        }
        void Mark()
        {
            for (int i = 0; i < cards.Count; i++)
                cards[i].SetChosen(i == s.Value);
        }
        OnRefresh(s.Path, Mark);
        return Inset(grid, 0, 4, 0, 16);
    }

    private Control HoldButton(HoldKeySetting hold)
    {
        var button = new HoldKeyButton(hold)
        {
            Text = hold.Label,
            CustomMinimumSize = new Vector2(0, ControlHeight * 8 / 5),
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            FocusMode = FocusModeEnum.None,
            ThemeTypeVariation = VrTheme.OptionButton,
        }.Smooth();
        _holdButtons.Add(button);
        if (hold.Enabled != null)
            _availability.Add(() => button.SetAvailable(hold.Enabled()));
        return button;
    }

    private Control KeyRow(KeySetting k)
    {
        var (row, c) = Row(k, 176);
        row.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var open = Picker(() => ShowKeyPicker(k));
        c.AddChild(open);
        OnRefresh(k.Path, () => open.Text = KeyNames.Name(k.Value));
        return row;
    }

    /// <summary>Button showing the current value that opens a list of others.</summary>
    private Button Picker(Action pressed)
    {
        var button = MakeButton("", pressed, VrTheme.PickerButton);
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.Alignment = HorizontalAlignment.Left;
        button.ClipText = true;
        var arrow = VrTheme.Icon(Icons.ChevronDown, 28, VrTheme.TextDim);
        arrow.SetAnchorsPreset(LayoutPreset.RightWide);
        arrow.OffsetLeft = -46;
        arrow.OffsetRight = -14;
        button.AddChild(arrow);
        return button;
    }

    private Control ListRow(ListSetting l)
    {
        var (row, c) = Row(l, 580);
        var open = Picker(() =>
        {
            var dialog = OpenDialog(l.Label, "", 880);
            AddDialogList(dialog, l.Options().Prepend("").Select(value => (value.Length > 0 ? value : l.EmptyText, "", value == l.Value, (Action)(() => l.Value = value))));
            AddDialogButton(DialogButtons(dialog), "Cancel", null);
        });
        open.AccessibilityName = l.Label;
        c.AddChild(open);
        OnRefresh(l.Path, () => open.TooltipText = open.Text = l.Value.Length > 0 ? l.Value : l.EmptyText);
        return row;
    }

    private Control TextRow(TextSetting t)
    {
        var (row, c) = Row(t, 580);
        var field = MakeButton("", () => ShowKeyboard(t), VrTheme.FieldButton);
        field.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        field.Alignment = HorizontalAlignment.Left;
        field.ClipText = true;
        field.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        field.AccessibilityName = t.Label;
        c.AddChild(field);
        if (t.Suggestions != null)
        {
            var choose = MakeButton("Choose\u2026", () => ShowSuggestions(t));
            choose.CustomMinimumSize = new Vector2(132, ControlHeight);
            choose.AccessibilityName = choose.TooltipText = t.SuggestionsTitle;
            c.AddChild(choose);
        }
        OnRefresh(t.Path, () =>
        {
            bool empty = t.Value.Length == 0;
            field.Text = !empty ? t.Display(t.Value) : t.Placeholder.Length > 0 ? t.Placeholder : t.Default;
            field.TooltipText = empty ? "" : field.Text;
            foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color" })
                field.AddThemeColorOverride(state, empty ? VrTheme.TextDim : VrTheme.Text);
        });
        return row;
    }

    /// <summary>A text field with keys below it. Nothing is saved before its button or Enter.</summary>
    public void ShowKeyboard(TextSetting t)
    {
        var dialog = OpenDialog(t.Label, "", t.DigitsOnly ? 620 : 1100);
        var edit = new LineEdit
        {
            Text = t.Display(t.Value),
            PlaceholderText = t.Placeholder,
            CustomMinimumSize = new Vector2(0, ControlHeight + 4),
            MaxLength = t.DigitsOnly ? 0 : t.MaxLength,
            ContextMenuEnabled = false,
            VirtualKeyboardEnabled = false,
            AccessibilityName = t.Label,
        };
        dialog.AddChild(edit);
        var problem = new Label { ThemeTypeVariation = VrTheme.Hint, Visible = t.Problem != null };
        dialog.AddChild(problem);
        dialog.AddChild(new OnScreenKeyboard(edit, t.DigitsOnly, ControlHeight + 8, t.Pasted));

        void Save()
        {
            string value = t.Clean(edit.Text);
            if ((t.Problem?.Invoke(value) ?? "").Length > 0)
                return;
            CloseDialog();
            t.Value = value;
        }
        Button done = null;
        var row = DialogButtons(dialog);
        if (t.Generate != null)
        {
            row.AddChild(MakeButton(t.GenerateText, () => { edit.Text = t.Display(t.Generate()); edit.CaretColumn = edit.Text.Length; Check(); }, VrTheme.GhostButton));
            row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        }
        AddDialogButton(row, "Cancel", null);
        done = MakeButton(t.DoneText, Save, VrTheme.AccentButton);
        done.CustomMinimumSize = new Vector2(148, ControlHeight + 4);
        row.AddChild(done);

        void Check()
        {
            problem.Text = t.Problem?.Invoke(t.Clean(edit.Text)) ?? "";
            done.Disabled = problem.Text.Length > 0;
        }
        edit.TextChanged += _ =>
        {
            if (t.DigitsOnly)
                FormatDigits(edit, t);
            Check();
        };
        edit.TextSubmitted += _ => Save();
        Check();
        _typing = edit;
        edit.Edit();
        edit.CaretColumn = edit.Text.Length;
    }

    /// <summary>Drops what is no digit and writes the groups again, with the caret behind the same digit.</summary>
    private static void FormatDigits(LineEdit edit, TextSetting t)
    {
        int before = edit.Text[..edit.CaretColumn].Count(char.IsAsciiDigit);
        string digits = t.Clean(edit.Text);
        if (t.MaxLength > 0 && digits.Length > t.MaxLength)
        {
            // Full: the digits that were just typed go, not the last ones.
            int extra = digits.Length - t.MaxLength;
            before = Math.Max(0, before - extra);
            digits = digits.Remove(before, extra);
        }
        string text = t.Display(digits);
        if (text != edit.Text)
            edit.Text = text;
        int caret = 0;
        for (int seen = 0; caret < text.Length && seen < before; caret++)
        {
            if (char.IsAsciiDigit(text[caret]))
                seen++;
        }
        edit.CaretColumn = caret;
    }

    private Control ActionRow(ActionSetting a)
    {
        var (row, c) = Row(a);
        var button = MakeButton(a.ButtonText, () =>
        {
            a.Run?.Invoke();
            ShowMessage(a.DoneText);
        });
        c.AddChild(button);
        return row;
    }

    // ---- dialogs and help ---------------------------------------------------

    private VBoxContainer OpenDialog(string title, string text, float width)
    {
        CloseDialog();
        var dialog = new PanelContainer { ThemeTypeVariation = VrTheme.Dialog, CustomMinimumSize = new Vector2(width, 0) };
        var list = VBox(16);
        dialog.AddChild(list);
        list.AddChild(new Label { Text = title, ThemeTypeVariation = VrTheme.Title });
        if (!string.IsNullOrEmpty(text))
        {
            var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };
            label.AddThemeColorOverride("font_color", VrTheme.TextDim);
            list.AddChild(label);
        }
        _dialogHolder.AddChild(dialog);
        _scrim.Visible = true;
        _overlay.Visible = true;
        Motion.FadeIn(_overlay);
        return list;
    }

    public void CloseDialog()
    {
        _keyPicked = null;
        _typing = null;
        _dialogScroll = null;
        _overlay.Visible = false;
        Clear(_dialogHolder);
        Clear(_popoverHolder);
    }

    /// <summary>Help text beside its "?" button. Any press closes it.</summary>
    private void ShowHelp(Control anchor, string text)
    {
        CloseDialog();
        const float width = 460, gap = 8, edge = 24;
        var box = new PanelContainer { ThemeTypeVariation = VrTheme.Dialog, CustomMinimumSize = new Vector2(width, 0), MouseFilter = MouseFilterEnum.Ignore };
        // A wrapping label reports its height for the width it has, so it needs the width up front.
        float inset = GetThemeStylebox("panel", VrTheme.Dialog).GetMinimumSize().X;
        box.AddChild(new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(width - inset, 0) });
        _popoverHolder.AddChild(box);
        _scrim.Visible = false;
        _overlay.Visible = true;
        Rect2 at = anchor.GetGlobalRect();
        void Place()
        {
            Vector2 size = box.Size;
            float x = Mathf.Clamp(at.GetCenter().X - size.X / 2, edge, Size.X - size.X - edge);
            bool below = at.End.Y + gap + size.Y < Size.Y - edge;
            box.Position = new Vector2(x, below ? at.End.Y + gap : at.Position.Y - gap - size.Y);
        }
        // The first height is a guess; shrink to the real one once the text has wrapped.
        box.MinimumSizeChanged += () => box.ResetSize();
        box.Resized += Place;
        Place();
        Motion.FadeIn(_overlay);
    }

    private HBoxContainer DialogButtons(VBoxContainer dialog)
    {
        var row = HBox(12);
        row.Alignment = BoxContainer.AlignmentMode.End;
        dialog.AddChild(Inset(row, 0, 8, 0, 0));
        return row;
    }

    private void AddDialogButton(HBoxContainer row, string text, Action pressed, string variation = "")
    {
        var button = MakeButton(text, () => { CloseDialog(); pressed?.Invoke(); }, variation);
        button.CustomMinimumSize = new Vector2(148, ControlHeight + 4);
        row.AddChild(button);
    }

    /// <summary>Package files to import. In VR nobody can type a path or browse folders.</summary>
    public void ShowPackageFiles() => ShowFiles(PackageFile.Extension, path => PackageDialogs.Offer(this, path));

    /// <summary>Lets the player pick a file from the folders where downloads usually are.</summary>
    public void ShowFiles(string extension, Action<string> pick)
    {
        var files = PackageStore.FindFiles(extension);
        var dialog = OpenDialog("Import", files.Count == 0 ? $"No {extension} file in Downloads or on the desktop" : "", 880);
        AddDialogList(dialog, files.Select(f => (System.IO.Path.GetFileNameWithoutExtension(f.Path),
            $"{System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(f.Path))}, {f.Changed:yyyy-MM-dd HH:mm}", false,
            (Action)(() => pick(f.Path)))));
        AddDialogButton(DialogButtons(dialog), "Cancel", null);
    }

    /// <summary>A list the player picks one entry of. <paramref name="empty"/> is shown when there is none.</summary>
    public void ShowList(string title, string empty, IReadOnlyList<(string Name, string Detail, Action Pick)> items)
    {
        var dialog = OpenDialog(title, items.Count == 0 ? empty : "", 880);
        AddDialogList(dialog, items.Select(i => (i.Name, i.Detail, false, i.Pick)));
        AddDialogButton(DialogButtons(dialog), items.Count == 0 ? "Close" : "Cancel", null);
    }

    public void Ask(string title, string text, string button, bool danger, Action yes)
    {
        var dialog = OpenDialog(title, text, 760);
        var row = DialogButtons(dialog);
        AddDialogButton(row, yes == null ? "Close" : "Cancel", null);
        if (yes != null)
            AddDialogButton(row, button, yes, danger ? VrTheme.DangerButton : VrTheme.AccentButton);
    }

    public void Tell(string message) => ShowMessage(message);

    public void AskText(TextSetting text) => ShowKeyboard(text);

    public void Show(string title, Control content, params DialogButton[] buttons)
    {
        var dialog = OpenDialog(title, "", 760);
        dialog.AddChild(content);
        var row = DialogButtons(dialog);
        foreach (var b in buttons)
        {
            var button = MakeButton(b.Text, () =>
            {
                if (!b.KeepOpen)
                    CloseDialog();
                b.Run?.Invoke();
            }, b.Style);
            button.CustomMinimumSize = new Vector2(148, ControlHeight + 4);
            row.AddChild(button);
            if (b.Left)
                row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        }
    }

    /// <summary>The player can see the panel.</summary>
    public void OnShown()
    {
        _hidden = false;
        ShowNews();
    }

    private bool _hidden;

    private void ShowNews()
    {
        if (!_hidden && IsInsideTree() && UpdateChecker.TakeNews() is { Length: > 0 } news)
            ShowMessage(news);
    }

    private void ConfirmReset()
    {
        var page = _pages.Find(p => p.Content.Exists(t => t.Id == _currentId));
        if (page == null || page.Section.Length == 0)
            return;
        if (page.ResetByTab)
        {
            var tab = CurrentTab;
            Ask($"Reset {tab.Title}?", "All settings of this tab go back to their defaults.", "Reset", true, () =>
            {
                foreach (string path in tab.Paths)
                    Config.Remove(path);
                ShowMessage("Defaults restored");
            });
            return;
        }
        string[] all = page.Content.Select(t => t.Title).ToArray();
        string scope = all.Length > 1 ? $"All settings under {string.Join(", ", all[..^1])} and {all[^1]} go back to their defaults."
            : "All settings on this page go back to their defaults.";
        var dialog = OpenDialog($"Reset {page.Title}?", scope, 640);
        var row = DialogButtons(dialog);
        AddDialogButton(row, "Cancel", null);
        AddDialogButton(row, "Reset", () =>
        {
            foreach (string more in page.MoreSections)
                Config.Remove(more);
            Config.ResetSection(page.Section);
            ShowMessage("Defaults restored");
        }, VrTheme.DangerButton);
    }

    /// <summary>Lines of a list dialog: name, optional detail, tick on the current one. Scrolls when long.</summary>
    private void AddDialogList(VBoxContainer dialog, IEnumerable<(string Name, string Detail, bool Current, Action Pick)> items)
    {
        const float maxHeight = 580;
        var list = VBox(4);
        var all = items.ToList();
        foreach (var (name, detail, current, pick) in all)
        {
            var (button, line) = ListButton(name, current, () => { CloseDialog(); pick(); });
            line.AddChild(new Label { Text = name, SizeFlagsVertical = SizeFlags.ShrinkCenter });
            var more = new Label
            {
                Text = detail,
                ThemeTypeVariation = VrTheme.Hint,
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                SizeFlagsVertical = SizeFlags.ShrinkCenter,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            };
            line.AddChild(more);
            if (detail.Length > 0)
                button.TooltipText = detail;
            if (current)
                line.AddChild(VrTheme.Icon(Icons.Check, 28, VrTheme.Accent));
            list.AddChild(button);
        }
        float height = all.Count * (ControlHeight + 4) + Math.Max(0, all.Count - 1) * 4;
        if (height <= maxHeight)
        {
            dialog.AddChild(list);
            return;
        }
        _dialogScroll = new ScrollContainer
        {
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            CustomMinimumSize = new Vector2(0, maxHeight),
        };
        list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _dialogScroll.AddChild(list);
        dialog.AddChild(_dialogScroll);
    }

    /// <summary>One line of a list dialog, with the row for what stands in it.</summary>
    private (Button Button, HBoxContainer Line) ListButton(string name, bool current, Action pressed)
    {
        var button = MakeButton("", pressed, VrTheme.OptionButton);
        button.ToggleMode = true;
        button.SetPressedNoSignal(current);
        button.AccessibilityName = name;
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        button.CustomMinimumSize = new Vector2(0, ControlHeight + 4);
        var line = HBox(16);
        line.MouseFilter = MouseFilterEnum.Ignore;
        line.SetAnchorsPreset(LayoutPreset.FullRect);
        line.OffsetLeft = 20;
        line.OffsetRight = -16;
        button.AddChild(line);
        return (button, line);
    }

    private void ShowOptions(ChoiceSetting s)
    {
        var dialog = OpenDialog(s.Label, "", 560);
        AddDialogList(dialog, s.Options.Select((name, i) => (name, "", i == s.Value, (Action)(() => s.Value = i))));
        AddDialogButton(DialogButtons(dialog), "Cancel", null);
    }

    /// <summary>The list of <see cref="TextSetting.Suggestions"/>. The picked one is saved.</summary>
    public void ShowSuggestions(TextSetting t)
    {
        var found = t.Suggestions();
        if (found.Count == 0 && t.Browse != null)
        {
            t.Browse(this);
            return;
        }
        var dialog = OpenDialog(t.SuggestionsTitle, found.Count == 0 ? t.NoSuggestions : "", 880);
        AddDialogList(dialog, found.Select(item => (t.SuggestionName?.Invoke(item.Value) ?? item.Value, item.Detail,
            string.Equals(item.Value, t.Value, StringComparison.OrdinalIgnoreCase), (Action)(() =>
            {
                t.Value = item.Value;
                ShowMessage(t.PickedText);
            }))));
        var row = DialogButtons(dialog);
        if (t.Browse != null)
        {
            AddDialogButton(row, "Browse\u2026", () => t.Browse(this), VrTheme.GhostButton);
            row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        }
        AddDialogButton(row, "Cancel", null);
    }

    private static GridContainer Grid(int columns, int gapX, int gapY)
    {
        var grid = new GridContainer { Columns = columns, SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Pass };
        grid.AddThemeConstantOverride("h_separation", gapX);
        grid.AddThemeConstantOverride("v_separation", gapY);
        return grid;
    }

    private void ShowKeyPicker(KeySetting k)
    {
        const int gap = 8, rows = 4;
        var dialog = OpenDialog(k.Label, "Press a key on the PC keyboard or pick one.", 1040);

        void Pick(VirtualKeyCode key)
        {
            CloseDialog();
            k.Value = key;
        }
        _keyPicked = Pick;

        var groups = new Segmented { Underlined = true };
        foreach (var group in KeyNames.Groups)
            groups.Add(group.Name, ControlHeight);
        dialog.AddChild(Inset(groups, -VrTheme.SegmentPadding, 0, 0, 0));
        // Fixed height for the biggest group, so buttons don't jump when switching groups.
        var gridHolder = new MarginContainer { CustomMinimumSize = new Vector2(0, rows * ControlHeight + (rows - 1) * gap) };
        dialog.AddChild(gridHolder);

        void ShowGroup(int index)
        {
            Clear(gridHolder);
            var keys = KeyNames.Groups[index].Keys;
            var grid = Grid(keys.Length > 18 ? 7 : keys.Length > 15 ? 6 : 5, gap, gap);
            grid.SizeFlagsVertical = SizeFlags.ShrinkBegin;
            foreach (var key in keys)
            {
                var button = MakeButton(KeyNames.Name(key), () => Pick(key), VrTheme.OptionButton);
                button.ToggleMode = true;
                button.SetPressedNoSignal(key == k.Value);
                button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                grid.AddChild(button);
            }
            gridHolder.AddChild(grid);
        }
        groups.Selected += ShowGroup;
        int start = Math.Max(0, Array.FindIndex(KeyNames.Groups, g => g.Keys.Contains(k.Value)));
        groups.Select(start);
        ShowGroup(start);

        var row = DialogButtons(dialog);
        AddDialogButton(row, "No key", () => k.Value = VirtualKeyCode.NULL, VrTheme.GhostButton);
        AddDialogButton(row, $"Default ({KeyNames.Name(k.Default)})", () => k.Value = k.Default, VrTheme.GhostButton);
        row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        AddDialogButton(row, "Cancel", null);
    }
}
