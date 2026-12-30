extends SceneTree
## Starting a game from the menu. run.sh has started the test game once "from Windows", so that XRCade learns where it is.
## With SHOT_OUT set to a folder and a window it also writes pictures of the page there.

var _failed := 0
var _menu: Node3D
var _panel: Control
var _game := OS.get_environment("START_TEST_GAME")


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	if not FileAccess.file_exists("res://mods/washer/manifest.json"):
		print("SKIPPED: needs MaiDXR in mods/washer")
		quit()
		return
	# A script error would otherwise leave the program running.
	create_timer(80).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(main)
	current_scene = main
	_menu = main.get_node("SceneRoot/SettingsPanel")
	_panel = _menu.get_node("Viewport/SettingsPanel")
	await _wait(1.0)

	await _open("MaiDXR / Play")
	_check(await _until(func() -> bool: return _label("Running"), 15.0), "a game started from Windows shows as running")
	_check(_button("Stop game") != null and not _button("Stop game").disabled, "it can be stopped")
	await _shoot("running")

	# ---- stop game asks first ----
	_press("Stop game")
	_check(await _until(func() -> bool: return _label("Stop game?") and _button("Cancel") != null and _button("Stop") != null), "Stop game asks first")
	await _shoot("stop ask")
	_press("Cancel")
	_check(await _until(func() -> bool: return _label("Running") and _button("Stop game") != null), "Cancel leaves the game running")
	_check(_test_game_running(), "the game still runs after Cancel")

	# ---- play lock ----
	_press("Turn play lock on")
	await _wait(0.3)
	_check(not _menu.IsOpen, "the play lock closes the menu")
	_menu.Open()
	await _wait(0.3)
	_check(_button("Stop game") != null and _button("Stop game").disabled, "the play lock keeps the running game from being stopped")
	await _shoot("play lock")
	_press("Turn play lock off")
	_check(_button("Stop game") != null and not _button("Stop game").disabled, "without the play lock it can be stopped")

	# ---- stop game ----
	_press("Stop game")
	_check(await _until(func() -> bool: return _label("Stop game?")), "Stop game asks again")
	_press("Stop")
	_check(await _until(func() -> bool: return _label("Off") and _enabled("Start game"), 20.0), "stopped from the menu: Off, and it can be started")
	_check(await _until(func() -> bool: return not _test_game_running(), 10.0), "the test game's process is gone")
	await _shoot("stopped")

	# ---- one start file ----
	_press("Start game")
	_check(_label("Starting") and _button("Start game") != null and _button("Start game").disabled, "while it starts the button is 'Start game', disabled")
	_check(await _until(func() -> bool: return _label("Running") and _button("Stop game") != null, 15.0), "the game runs")
	_check(await _until(func() -> bool: return _starts().size() == 2) and _last_start() == "-from one|bin", "once, through its batch file, in its folder: '%s'" % _last_start())
	await _end_game()
	await _until(func() -> bool: return _enabled("Start game"))

	# ---- two start files ----
	var two := FileAccess.open(_game.path_join("two.bat"), FileAccess.WRITE)
	two.store_string("@echo off\r\ncd /d %~dp0\r\nxrcade_start_test_game.exe -from two\r\n")
	two.close()
	_press("Start game")
	await _wait(0.3)
	_check(_starts().size() == 2 and _ending("one.bat") != null and _ending("two.bat") != null, "with two start files it asks which one")
	await _shoot("choose")
	if _ending("two.bat"):
		_ending("two.bat").pressed.emit()
	_check(await _until(func() -> bool: return _label("Running"), 15.0), "the game runs again")
	_check(await _until(func() -> bool: return _starts().size() == 3) and _last_start() == "-from two|bin", "through the chosen file: '%s'" % _last_start())
	await _end_game()
	await _until(func() -> bool: return _enabled("Start game"))
	_press("Start game")
	_check(await _until(func() -> bool: return _starts().size() == 4, 15.0) and _last_start() == "-from two|bin", "the choice is kept")
	await _until(func() -> bool: return _label("Running"))
	await _end_game()
	await _until(func() -> bool: return _enabled("Start game"))

	# ---- the file is gone ----
	DirAccess.remove_absolute(_game.path_join("two.bat"))
	_press("Start game")
	await _wait(0.3)
	_check(_enabled("Start game") and _label("The start file is not there"), "a missing start file is said, and nothing starts")

	# ---- another game that XRCade never saw ----
	if FileAccess.file_exists("res://mods/ring/manifest.json"):
		await _open("WACVR / Play")
		await _wait(0.2)
		_press("Start game")
		_check(await _until(func() -> bool: return _label("Choose start file") and _button("C:") != null), "an unknown game opens the folders")
		await _shoot("unknown")

	print("%d failed" % _failed)
	quit(1 if _failed else 0)


func _open(tab: String) -> void:
	await _until(func() -> bool: return tab in _panel.TabTitles, 60.0)
	var at: int = _panel.TabTitles.find(tab)
	_check(at >= 0, "tab '%s'" % tab)
	if at >= 0:
		_panel.SelectTab(at)


## The control of the open page with this accessible name or text.
func _control(name: String) -> Control:
	for node: Control in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and (node.accessibility_name == name or node is Button and node.text == name):
			return node
	return null


func _button(name: String) -> Button:
	return _control(name) as Button


func _enabled(name: String) -> bool:
	return _button(name) != null and not _button(name).disabled


## A line of the open list.
func _ending(name: String) -> Button:
	for node: Button in _panel.find_children("*", "Button", true, false):
		if node.is_visible_in_tree() and node.accessibility_name.ends_with(name):
			return node
	return null


func _label(text: String) -> bool:
	return _panel.find_children("*", "Label", true, false).any(func(l: Label) -> bool: return l.is_visible_in_tree() and l.text == text)


func _press(name: String) -> void:
	_check(_enabled(name), "button '%s'" % name)
	if _enabled(name):
		_button(name).pressed.emit()


## Whether a test game runs, as Windows sees it.
func _test_game_running() -> bool:
	var out: Array = []
	OS.execute("tasklist", ["/FI", "IMAGENAME eq xrcade_start_test_game.exe", "/NH"], out, true)
	return not out.is_empty() and String(out[0]).contains("xrcade_start_test_game")


func _starts() -> PackedStringArray:
	return FileAccess.get_file_as_string(_game.path_join("starts.log")).split("\n", false)


func _last_start() -> String:
	return "" if _starts().is_empty() else _starts()[-1]


func _end_game() -> void:
	var stop := _game.path_join("stop")
	FileAccess.open(stop, FileAccess.WRITE).close()
	await _until(func() -> bool: return _label("Off"))
	DirAccess.remove_absolute(stop)


func _shoot(name: String) -> void:
	var out := OS.get_environment("SHOT_OUT")
	if out.is_empty() or DisplayServer.get_name() == "headless":
		return
	await _wait(0.4)
	await RenderingServer.frame_post_draw
	_menu.get_node("Viewport").get_texture().get_image().save_png(out.path_join(name + ".png"))


func _until(condition: Callable, seconds := 8.0) -> bool:
	var end := Time.get_ticks_msec() + int(seconds * 1000)
	while not condition.call():
		if Time.get_ticks_msec() > end:
			return false
		await process_frame
	return true


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _check(ok: bool, what: String) -> void:
	print("ok    " if ok else "FAIL  ", what)
	_failed += 0 if ok else 1
