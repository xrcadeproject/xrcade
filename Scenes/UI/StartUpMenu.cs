using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Xrcade.Avatars;
using Xrcade.Cabinets;
using Xrcade.Packages;
using Xrcade.Settings;
using Xrcade.UI;
using Xrcade.Worlds;

/// <summary>Desktop menu before entering the room: which cabinets, which world, then go in.</summary>
public partial class StartUpMenu : Control, IQuestionHost
{
	private const string MainScene = "res://Scenes/Main/main.tscn";
	private const int Inset = 48;
	private const int ContentWidth = 1184;
	private const int ListHeight = 408;

	private readonly Dictionary<string, ChoiceCard> _cabinets = new();
	private readonly List<ChoiceCard> _worlds = new();
	private readonly Dictionary<string, ChoiceCard> _cards = new();
	private HashSet<string> _shown;
	private HBoxContainer _columns;
	private Label _message;
	private Control _question;
	private HBoxContainer _footer;
	private Button _appUpdate;

	public override void _Ready()
	{
		Theme = VrTheme.Create(22);
		var background = new ColorRect { Color = VrTheme.Background, MouseFilter = MouseFilterEnum.Ignore };
		background.SetAnchorsPreset(LayoutPreset.FullRect);
		AddChild(background);
		var centre = new CenterContainer();
		centre.SetAnchorsPreset(LayoutPreset.FullRect);
		AddChild(centre);
		var page = Box(new VBoxContainer(), 24);
		page.CustomMinimumSize = new Vector2(ContentWidth, 0);
		centre.AddChild(page);

		page.AddChild(new Label { Text = "XRCade", ThemeTypeVariation = VrTheme.Title });
		_columns = Box(new HBoxContainer(), Inset);
		page.AddChild(_columns);
		BuildChoices();

		var footer = Box(new HBoxContainer(), 16);
		page.AddChild(footer);
		_footer = footer;
		string version = ProjectSettings.GetSetting("application/config/version", "").AsString();
		var versionLabel = new Label { Text = version.Length > 0 ? "v" + version : "", ThemeTypeVariation = VrTheme.Hint };
		versionLabel.AddThemeColorOverride("font_color", VrTheme.TextDisabled);
		footer.AddChild(versionLabel);
		_message = new Label
		{
			ThemeTypeVariation = VrTheme.Hint, SizeFlagsHorizontal = SizeFlags.ExpandFill, HorizontalAlignment = HorizontalAlignment.Right,
			TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
		};
		footer.AddChild(_message);
		var import = new Button { Text = "Import\u2026", CustomMinimumSize = new Vector2(132, 60) }.Smooth();
		import.Pressed += ChooseFile;
		footer.AddChild(import);
		var add = new Button { Text = "Add from GitHub\u2026", CustomMinimumSize = new Vector2(204, 60) }.Smooth();
		add.Pressed += () => PackageSourceDialogs.AskAddress(this);
		footer.AddChild(add);
		var enter = new Button { Text = "Enter room", ThemeTypeVariation = VrTheme.AccentButton, CustomMinimumSize = new Vector2(200, 60) }.Smooth();
		enter.Pressed += () => GetTree().ChangeSceneToFile(MainScene);
		footer.AddChild(enter);
		enter.GrabFocus();

		PackageStore.Changed += BuildChoices;
		UpdateChecker.Changed += ShowAppUpdate;
		UpdateChecker.News += ShowNews;
		GetWindow().FilesDropped += OnFilesDropped;
		ShowAppUpdate();
		ShowNews();
	}

	private void ShowNews()
	{
		if (UpdateChecker.TakeNews() is { Length: > 0 } news)
			Tell(news);
	}

	private void ShowAppUpdate()
	{
		string version = UpdateChecker.AppUpdate;
		if (version == null)
		{
			if (_appUpdate != null)
			{
				_appUpdate.QueueFree();
				_appUpdate = null;
			}
			return;
		}
		if (_appUpdate == null)
		{
			_appUpdate = new Button { CustomMinimumSize = new Vector2(160, 60) }.Smooth();
			_appUpdate.Pressed += () =>
			{
				if (UpdateChecker.AppUpdate is { } checkedVersion)
					OS.ShellOpen($"https://github.com/xrcadeproject/xrcade/releases/tag/v{checkedVersion}");
			};
			_footer.AddChild(_appUpdate);
			_footer.MoveChild(_appUpdate, 2);
		}
		_appUpdate.Text = $"Get {version}";
	}

	public override void _ExitTree()
	{
		PackageStore.Changed -= BuildChoices;
		UpdateChecker.Changed -= ShowAppUpdate;
		UpdateChecker.News -= ShowNews;
		GetWindow().FilesDropped -= OnFilesDropped;
	}

	private void BuildChoices()
	{
		var before = _shown;
		_shown = CabinetRegistry.All.Select(c => c.Id).Concat(WorldRegistry.All.Select(w => w.Id)).ToHashSet();
		foreach (Node old in _columns.GetChildren())
		{
			_columns.RemoveChild(old);
			old.QueueFree();
		}
		_cabinets.Clear();
		_worlds.Clear();
		_cards.Clear();
		_columns.AddChild(BuildCabinets());
		_columns.AddChild(BuildWorlds());
		if (before != null && _shown.Except(before).FirstOrDefault() is string added)
			ShowCard(_cards[added]);
	}

	/// <summary>Scrolls to a card that was just imported.</summary>
	private async void ShowCard(ChoiceCard card)
	{
		// The list has its size after the next layout.
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
		if (IsInstanceValid(card) && card.IsInsideTree() && card.GetParent().GetParent() is ScrollContainer scroll)
			scroll.EnsureControlVisible(card);
	}

	private static T Box<T>(T box, int separation) where T : BoxContainer
	{
		box.AddThemeConstantOverride("separation", separation);
		return box;
	}

	private static VBoxContainer Column(string title, float stretch)
	{
		var column = Box(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = stretch }, 12);
		column.AddChild(new Label { Text = title, ThemeTypeVariation = VrTheme.Heading });
		return column;
	}

	/// <summary>A few choices fit; more of them scroll.</summary>
	private static void AddList(Control column, Control list, bool scrolls)
	{
		if (!scrolls)
		{
			column.AddChild(list);
			return;
		}
		var scroll = new ScrollContainer
		{
			HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(0, ListHeight), FollowFocus = true,
		};
		column.AddChild(scroll);
		list.SizeFlagsHorizontal = SizeFlags.ExpandFill;
		scroll.AddChild(list);
	}

	/// <summary>One card per registered cabinet; choosing several puts them side by side.</summary>
	private Control BuildCabinets()
	{
		const int gap = 16;
		bool many = CabinetRegistry.All.Count > 2;
		int pictureHeight = many ? 264 : 324;
		var column = Column("Cabinets", 2);
		var grid = new GridContainer { Columns = many ? 3 : 2 };
		grid.AddThemeConstantOverride("h_separation", gap);
		grid.AddThemeConstantOverride("v_separation", gap);
		AddList(column, grid, many);
		if (CabinetRegistry.All.Count == 0)
			grid.AddChild(new Label { Text = "No cabinets installed" });
		var selected = CabinetSelection.Load();
		foreach (var cabinet in CabinetRegistry.All)
		{
			var card = new ChoiceCard(cabinet.DisplayName, cabinet.Thumbnail, new Vector2(0, pictureHeight), true)
			{
				CustomMinimumSize = new Vector2(0, pictureHeight + (many ? 108 : 84)),
				FocusMode = FocusModeEnum.All,
			};
			card.SetChosen(selected.Contains(cabinet.Id));
			card.Toggled += _ => OnCabinetToggled(card);
			_cabinets[cabinet.Id] = _cards[cabinet.Id] = card;
			grid.AddChild(card);
			PackageDialogs.FinishCard(card, cabinet.Id, this);
		}
		return column;
	}

	private void OnCabinetToggled(ChoiceCard changed)
	{
		var ids = _cabinets.Where(p => p.Value.ButtonPressed).Select(p => p.Key).ToList();
		if (ids.Count == 0)
		{
			// At least one cabinet stays selected.
			changed.SetChosen(true);
			return;
		}
		CabinetSelection.Save(ids);
	}

	private Control BuildWorlds()
	{
		var column = Column("World", 1);
		bool many = WorldRegistry.All.Count > 3;
		var list = Box(new VBoxContainer(), 12);
		AddList(column, list, many);
		for (int i = 0; i < WorldRegistry.All.Count; i++)
		{
			int index = i;
			var world = WorldRegistry.All[i];
			var card = new ChoiceCard(world.DisplayName, world.Thumbnail, new Vector2(156, 0), false, wide: true)
			{
				CustomMinimumSize = new Vector2(0, 125),
				FocusMode = FocusModeEnum.All,
			};
			card.Pressed += () => { WorldSelection.Setting.Value = index; MarkWorld(); };
			_worlds.Add(card);
			_cards[world.Id] = card;
			list.AddChild(card);
			PackageDialogs.FinishCard(card, world.Id, this);
		}
		MarkWorld();
		return column;
	}

	private void MarkWorld()
	{
		for (int i = 0; i < _worlds.Count; i++)
			_worlds[i].SetChosen(i == WorldSelection.Setting.Value);
	}

	// ---- import ------------------------------------------------------------

	private void ChooseFile()
	{
		var error = DisplayServer.FileDialogShow("Import", OS.GetSystemDir(OS.SystemDir.Downloads), "", false, DisplayServer.FileDialogMode.OpenFile,
			new[] { $"*{PackageFile.Extension},*{AvatarFile.Extension};Cabinets, rooms and avatars" }, Callable.From((bool ok, string[] paths, int _) =>
			{
				if (ok && paths.Length > 0)
					Import(paths[0]);
			}));
		if (error != Error.Ok)
			Tell("The file dialog cannot be opened. Drop the file onto this window");
	}

	private void OnFilesDropped(string[] files)
	{
		string file = Array.Find(files, f => f.EndsWith(PackageFile.Extension, StringComparison.OrdinalIgnoreCase)
			|| f.EndsWith(AvatarFile.Extension, StringComparison.OrdinalIgnoreCase));
		if (file != null)
			Import(file);
		else
			Tell($"That is not an {PackageFile.Extension} or {AvatarFile.Extension} file");
	}

	private void Import(string file)
	{
		if (file.EndsWith(AvatarFile.Extension, StringComparison.OrdinalIgnoreCase))
			AvatarPage.Import(this, file);
		else
			PackageDialogs.Offer(this, file);
	}

	public void Tell(string message) => _message.Text = message;

	public void Ask(string title, string text, string button, bool danger, Action yes)
	{
		var body = PackageDialogs.Text(text);
		if (yes == null)
			Show(title, body, new DialogButton("Close"));
		else
			Show(title, body, new DialogButton("Cancel"), new DialogButton(button, yes, danger ? VrTheme.DangerButton : VrTheme.AccentButton));
	}

	public void AskText(TextSetting text)
	{
		var content = Box(new VBoxContainer(), 8);
		var edit = new LineEdit { PlaceholderText = text.Placeholder, MaxLength = text.MaxLength, CustomMinimumSize = new Vector2(0, 56), AccessibilityName = text.Label };
		content.AddChild(edit);
		var problem = new Label { ThemeTypeVariation = VrTheme.Hint };
		content.AddChild(problem);
		void Check() => problem.Text = text.Problem?.Invoke(text.Clean(edit.Text)) ?? "";
		void Save()
		{
			Check();
			if (problem.Text.Length > 0)
				return;
			CloseQuestion();
			text.Value = text.Clean(edit.Text);
		}
		edit.TextChanged += _ => Check();
		edit.TextSubmitted += _ => Save();
		Show(text.Label, content, new DialogButton("Cancel"), new DialogButton(text.DoneText, Save, VrTheme.AccentButton, KeepOpen: true));
		edit.GrabFocus();
	}

	public void Show(string title, Control content, params DialogButton[] buttons)
	{
		CloseQuestion();
		_question = new Control { MouseFilter = MouseFilterEnum.Stop };
		_question.SetAnchorsPreset(LayoutPreset.FullRect);
		AddChild(_question);
		var scrim = new ColorRect { Color = Colors.Black with { A = 0.7f }, MouseFilter = MouseFilterEnum.Ignore };
		scrim.SetAnchorsPreset(LayoutPreset.FullRect);
		_question.AddChild(scrim);
		var centre = new CenterContainer();
		centre.SetAnchorsPreset(LayoutPreset.FullRect);
		_question.AddChild(centre);
		var dialog = new PanelContainer { ThemeTypeVariation = VrTheme.Dialog, CustomMinimumSize = new Vector2(620, 0) };
		centre.AddChild(dialog);
		var list = Box(new VBoxContainer(), 16);
		dialog.AddChild(list);
		list.AddChild(new Label { Text = title, ThemeTypeVariation = VrTheme.Title, AutowrapMode = TextServer.AutowrapMode.WordSmart });
		list.AddChild(content);
		var row = Box(new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End }, 12);
		list.AddChild(row);
		Button first = null;
		foreach (var b in buttons)
		{
			var button = new Button { Text = b.Text, ThemeTypeVariation = b.Style, CustomMinimumSize = new Vector2(148, 60) }.Smooth();
			button.Pressed += () =>
			{
				if (!b.KeepOpen)
					CloseQuestion();
				b.Run?.Invoke();
			};
			row.AddChild(button);
			if (b.Left)
				row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
			else
				first ??= button;
		}
		first?.GrabFocus();
	}

	private void CloseQuestion()
	{
		_question?.QueueFree();
		_question = null;
	}

	public override void _UnhandledKeyInput(InputEvent @event)
	{
		if (_question != null && @event.IsActionPressed("ui_cancel"))
			CloseQuestion();
	}
}
