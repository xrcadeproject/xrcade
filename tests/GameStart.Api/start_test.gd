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

	_open("MaiDXR / Game")
	_check(await _until(func() -> bool: return _button("Running") != null), "a game started from Windows shows as running")
	_check(_button("Running") != null and _button("Running").disabled, "it cannot be started twice")
	await _shoot("running")
	await _end_game()
	_check(await _until(func() -> bool: return _enabled("Start game")), "after it ended it can be started")
	await _shoot("stopped")

	# ---- one start file ----
	_press("Start game")
	_check(_button("Starting") != null and _button("Starting").disabled, "the button says that it starts")
	_check(await _until(func() -> bool: return _button("Running") != null, 15.0), "the game runs")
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
	_check(await _until(func() -> bool: return _button("Running") != null, 15.0), "the game runs again")
	_check(await _until(func() -> bool: return _starts().size() == 3) and _last_start() == "-from two|bin", "through the chosen file: '%s'" % _last_start())
	await _end_game()
	await _until(func() -> bool: return _enabled("Start game"))
	_press("Start game")
	_check(await _until(func() -> bool: return _starts().size() == 4, 15.0) and _last_start() == "-from two|bin", "the choice is kept")
	await _until(func() -> bool: return _button("Running") != null)
	await _end_game()
	await _until(func() -> bool: return _enabled("Start game"))

	# ---- the file is gone ----
	DirAccess.remove_absolute(_game.path_join("two.bat"))
	_press("Start game")
	await _wait(0.3)
	_check(_enabled("Start game") and _label("The start file is not there"), "a missing start file is said, and nothing starts")

	# ---- another game that XRCade never saw ----
	if FileAccess.file_exists("res://mods/ring/manifest.json"):
		_open("WACVR / Game")
		await _wait(0.2)
		_press("Start game")
		await _wait(0.3)
		_check(_label("No start file found. Start the game once from Windows, then it is listed here."), "an unknown game says what to do")
		await _shoot("unknown")

	print("%d failed" % _failed)
	quit(1 if _failed else 0)


func _open(tab: String) -> void:
	var at: int = _panel.TabTitles.find(tab)
	_check(at >= 0, "tab '%s'" % tab)
	_panel.SelectTab(at)


func _button(name: String) -> Button:
	for node: Button in _panel.find_children("*", "Button", true, false):
		if node.is_visible_in_tree() and node.text == name:
			return node
	return null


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


func _starts() -> PackedStringArray:
	return FileAccess.get_file_as_string(_game.path_join("starts.log")).split("\n", false)


func _last_start() -> String:
	return "" if _starts().is_empty() else _starts()[-1]


func _end_game() -> void:
	var stop := _game.path_join("stop")
	FileAccess.open(stop, FileAccess.WRITE).close()
	await _until(func() -> bool: return _button("Running") == null)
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
