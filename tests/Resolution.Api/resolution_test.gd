extends SceneTree
## Custom resolution of the game's window: the switch, the slider, the sizes it gives, and the two Setup tabs.
## run.sh has started the test game once "from Windows", so that XRCade learns where it is.
## With SHOT_OUT set to a folder and a window it also writes pictures of both Setup tabs there.

const GAME := "xrcade_resolution_test_game.exe"
var _failed := 0
var _menu: Node3D
var _panel: Control
var _game := OS.get_environment("RESOLUTION_GAME")
var _log := ""


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	if not FileAccess.file_exists("res://mods/washer/manifest.json") or not FileAccess.file_exists("res://mods/ring/manifest.json"):
		print("SKIPPED: needs MaiDXR in mods/washer and WACVR in mods/ring")
		quit()
		return
	# A script error would otherwise leave the program running.
	create_timer(110).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	_log = _game.path_join("sizes.log")
	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(main)
	current_scene = main
	_menu = main.get_node("SceneRoot/SettingsPanel")
	_panel = _menu.get_node("Viewport/SettingsPanel")
	await _wait(1.0)

	# ---- the switch is off: nothing happens ----
	await _open("MaiDXR / Play")
	_check(await _until(func() -> bool: return _label("Running"), 15.0), "the test game started from Windows shows as running")
	await _open("MaiDXR / Setup")
	_check(_switch() != null, "the Setup tab has the switch 'Custom resolution'")
	_check(_switch() != null and not _switch().button_pressed, "the switch is off")
	_check(_slider() != null and not _slider().editable, "the row 'Resolution' is disabled")
	if _switch() == null or _slider() == null:
		print("%d failed" % _failed)
		quit(1)
		return
	var count := _sizes().size()
	await _wait(3.0)
	_check(_sizes().size() == count and _only("800x600"), "the game stays 800x600 for 3 s (last: %s)" % _last_size())

	# ---- switch on: the size of the cabinet ----
	_switch().button_pressed = true
	await _wait(0.3)
	_check(_slider() != null and _slider().editable, "the row 'Resolution' is enabled")
	_check(await _until(func() -> bool: return _last_size() == "2160x1920", 5.0), "switching it on makes the window 2160x1920 (last: %s)" % _last_size())
	_check(_label_contains("2160 × 1920"), "the row says the size 2160 × 1920")
	await _shoot("maidxr-setup")

	# ---- the slider: each value gives its size ----
	for pair in [[0.1, "216x192"], [0.5, "1080x960"]]:
		_check(await _slide(pair[0], pair[1]), "%d %% makes the window %s (last: %s)" % [roundi(pair[0] * 100), pair[1], _last_size()])

	# ---- a slider that moves: only where it rests ----
	count = _sizes().size()
	for value in [0.6, 0.7, 0.8]:
		_slider().value = value
		await _wait(0.2)
	await _wait(3.5)
	var added := _sizes().size() - count
	_check(added == 1 and _last_size() == "1728x1536",
		"a moving slider changes the window once, to 1728x1536 (%d WM_SIZE, last: %s)" % [added, _last_size()])

	for pair in [[0.75, "1620x1440"], [2.0, "4320x3840"], [4.0, "8640x7680"]]:
		_check(await _slide(pair[0], pair[1]), "%d %% makes the window %s (last: %s)" % [roundi(pair[0] * 100), pair[1], _last_size()])

	# ---- switch off: the size stays ----
	count = _sizes().size()
	_switch().button_pressed = false
	await _wait(2.0)
	_check(_sizes().size() == count and _last_size() == "8640x7680", "switching it off leaves the window as it is")

	# ---- switch on again, and the game started again ----
	_switch().button_pressed = true
	_check(await _slide(1.0, "2160x1920"), "switched on again, 100 %% is 2160x1920 (last: %s)" % _last_size())
	await _open("MaiDXR / Play")
	_press("Stop game")
	_check(await _until(func() -> bool: return _label("Stop game?")), "Stop game asks first")
	_press("Stop")
	_check(await _until(func() -> bool: return _label("Off") and _enabled("Start game"), 20.0), "the game stops")
	_check(await _until(func() -> bool: return not _running(), 10.0), "the test game's process is gone")
	count = _sizes().size()
	_press("Start game")
	_check(await _until(func() -> bool: return _running(), 15.0), "the game runs again")
	_check(await _until(func() -> bool: return _sizes().size() > count and _last_size() == "2160x1920", 20.0),
		"the game started again gets 2160x1920 without touching the menu (last: %s)" % _last_size())

	# ---- WACVR has its own rows and its own size ----
	await _open("WACVR / Setup")
	_check(_switch() != null, "WACVR has the switch 'Custom resolution' too")
	_check(_switch() != null and not _switch().button_pressed, "WACVR's switch is off")
	if _switch() == null or _slider() == null:
		print("%d failed" % _failed)
		quit(1)
		return
	_switch().button_pressed = true
	await _wait(0.3)
	_slider().value = 1.0
	_check(await _until(func() -> bool: return _label_contains("1080 × 1920"), 2.0), "WACVR shows 1080 × 1920 at 100 %")
	_slider().value = 2.0
	_check(await _until(func() -> bool: return _label_contains("2160 × 3840"), 2.0), "WACVR shows 2160 × 3840 at 200 %")
	await _shoot("wacvr-setup")

	# The program does not end while the test game runs, see run.sh: end the game first.
	FileAccess.open(_game.path_join("stop"), FileAccess.WRITE).close()
	await _until(func() -> bool: return not _running(), 10.0)
	print("%d failed" % _failed)
	quit(1 if _failed else 0)


func _open(tab: String) -> void:
	await _until(func() -> bool: return tab in _panel.TabTitles, 60.0)
	var at: int = _panel.TabTitles.find(tab)
	_check(at >= 0, "tab '%s'" % tab)
	if at >= 0:
		_panel.SelectTab(at)
	await _wait(0.2)


## The switch of the open Setup tab.
func _switch() -> BaseButton:
	for node: Control in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and node is BaseButton and node.toggle_mode and node.accessibility_name == "Custom resolution":
			return node as BaseButton
	return null


## The slider of the open Setup tab.
func _slider() -> HSlider:
	for node: Control in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and node is HSlider and node.accessibility_name == "Resolution":
			return node as HSlider
	return null


## Moves the slider and waits until the game's window has this size.
func _slide(value: float, size: String) -> bool:
	if _slider() == null:
		return false
	_slider().value = value
	return await _until(func() -> bool: return _last_size() == size, 5.0)


func _control(name: String) -> Control:
	for node: Control in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and (node.accessibility_name == name or node is Button and node.text == name):
			return node
	return null


func _button(name: String) -> Button:
	return _control(name) as Button


func _enabled(name: String) -> bool:
	return _button(name) != null and not _button(name).disabled


func _label(text: String) -> bool:
	return _panel.find_children("*", "Label", true, false).any(func(l: Label) -> bool: return l.is_visible_in_tree() and l.text == text)


func _label_contains(text: String) -> bool:
	return _panel.find_children("*", "Label", true, false).any(func(l: Label) -> bool: return l.is_visible_in_tree() and l.text.contains(text))


func _press(name: String) -> void:
	_check(_enabled(name), "button '%s'" % name)
	if _enabled(name):
		_button(name).pressed.emit()


## Whether the test game runs, as Windows sees it.
func _running() -> bool:
	var out: Array = []
	# CSV: the plain column cuts long names after 25 characters.
	OS.execute("tasklist", ["/FI", "IMAGENAME eq " + GAME, "/NH", "/FO", "CSV"], out, true)
	return not out.is_empty() and String(out[0]).contains(GAME)


func _sizes() -> PackedStringArray:
	return FileAccess.get_file_as_string(_log).split("\n", false)


func _last_size() -> String:
	var sizes := _sizes()
	return "" if sizes.is_empty() else sizes[-1]


func _only(size: String) -> bool:
	for each in _sizes():
		if each != size:
			return false
	return true


func _shoot(name: String) -> void:
	var out := OS.get_environment("SHOT_OUT")
	if out.is_empty() or DisplayServer.get_name() == "headless":
		return
	_reveal("Resolution")
	await _wait(0.4)
	await RenderingServer.frame_post_draw
	_menu.get_node("Viewport").get_texture().get_image().save_png(out.path_join(name + ".png"))


## Scrolls the page so that this row is in the picture.
func _reveal(text: String) -> void:
	for label: Label in _panel.find_children("*", "Label", true, false):
		if label.is_visible_in_tree() and label.text == text:
			var node: Node = label
			while node != null and not (node is ScrollContainer):
				node = node.get_parent()
			if node != null:
				(node as ScrollContainer).ensure_control_visible(label)
			return


func _until(condition: Callable, seconds := 8.0) -> bool:
	var end := Time.get_ticks_msec() + int(seconds * 1000)
	while not condition.call():
		if Time.get_ticks_msec() > end:
			return false
		await _wait(0.1)
	return true


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _check(ok: bool, what: String) -> void:
	print("ok    " if ok else "FAIL  ", what)
	_failed += 0 if ok else 1
