extends SceneTree
## The settings menu, used through its own controls: play lock, avatar, room and the look of the cabinets.
## Run from the project folder, with an empty settings folder as APPDATA. Needs a window, so not --headless:
##   godot --xr-mode off --path . --script res://tests/Menu.Api/menu_test.gd -- --world=arcade --cabinets=washer,ring
## --part=look only opens every tab, --part=use does the rest, so that both can run at the same time. --part=windows
## tests the windows on the PC while a headset has the main one. It needs no headset.
## With SHOT_OUT set to a folder it also writes a picture of every tab there.

const HANDS := ["LeftHand/LHandBall", "RightHand/RHandBall"]
var _failed := 0
var _menu: Node3D
var _panel: Control
var _origin: Node3D


func _initialize() -> void:
	_run.call_deferred()


func _check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	_failed += 0 if ok else 1


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _until(condition: Callable, seconds := 8.0) -> bool:
	var end := Time.get_ticks_msec() + int(seconds * 1000)
	while not condition.call():
		if Time.get_ticks_msec() > end:
			return false
		await process_frame
	return true


## The control of the open page with this accessible name or text.
func _control(name: String) -> Control:
	for node in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and (node.accessibility_name == name or node is Button and node.text == name):
			return node
	return null


func _press(name: String) -> void:
	var button: BaseButton = _control(name)
	_check(button != null and not button.disabled, "button '%s'" % name)
	if button:
		button.pressed.emit()
	await _wait(0.2)


func _slide(name: String, value: float) -> void:
	var slider: HSlider = _control(name)
	_check(slider != null, "slider '%s'" % name)
	if slider:
		slider.value = value
	await _wait(0.1)


func _toggle(name: String) -> void:
	var toggle := _control(name) as BaseButton
	_check(toggle != null and not toggle.disabled, "switch '%s'" % name)
	if toggle:
		toggle.button_pressed = not toggle.button_pressed
	await _wait(0.3)


## Opens the fold with this bar title.
func _unfold(title: String) -> void:
	var bar := _control(title) as Button
	_check(bar != null and bar.toggle_mode, "the fold '%s'" % title)
	if bar:
		bar.button_pressed = true
	await _wait(0.2)


## The lights a cabinet's settings node switches on and off, by the name of its property.
func _lights_of(main: Node, cabinet_name: String, property: String) -> Array:
	var cabinet: Node = main.find_child(cabinet_name, true, false)
	_check(cabinet != null, "there is %s" % cabinet_name)
	var lights := []
	if cabinet:
		for node in cabinet.find_children("*", "Node", true, false):
			if property in node:
				lights.append(node.get(property))
	return lights


func _open(tab: String) -> void:
	await _until(func() -> bool: return tab in _panel.TabTitles, 60.0)
	var at: int = _panel.TabTitles.find(tab)
	_check(at >= 0, "tab '%s'" % tab)
	if at >= 0:
		_panel.SelectTab(at)
	await _wait(0.1)


func _shoot(name: String) -> void:
	var out := OS.get_environment("SHOT_OUT")
	if out.is_empty():
		return
	await _wait(0.4)
	await RenderingServer.frame_post_draw
	_menu.get_node("Viewport").get_texture().get_image().save_png(out.path_join(name + ".png"))


## The room as somebody who stands before the closed menu sees it.
func _shoot_room(name: String, distance := 0.9) -> void:
	var out := OS.get_environment("SHOT_OUT")
	if out.is_empty():
		return
	var camera := Camera3D.new()
	camera.fov = 50
	root.add_child(camera)
	camera.look_at_from_position(_menu.global_transform * Vector3(0.1, 0.05, distance), _menu.global_transform * Vector3(0.1, 0, 0))
	camera.current = true
	await _wait(0.3)
	await RenderingServer.frame_post_draw
	root.get_texture().get_image().save_png(out.path_join(name + ".png"))
	camera.queue_free()


func _run() -> void:
	create_timer(110).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(main)
	current_scene = main
	_menu = main.get_node("SceneRoot/SettingsPanel")
	_panel = _menu.get_node("Viewport/SettingsPanel")
	_origin = main.get_node("XROrigin3D")
	await _wait(1.5)

	var expected: Array = ["Cabinets", "Room / Rooms", "Room / Room settings", "Player / Avatar", "Player / Colours", "Player / Body", "Play together / Friends", "Voice / Microphone", "MaiDXR / Look", "Player / Menu"]
	if FileAccess.file_exists("res://mods/ring/manifest.json"):
		expected.append("WACVR / Look")
	await _until(func() -> bool: return expected.all(func(tab: String) -> bool: return tab in _panel.TabTitles), 60.0)
	var tabs: PackedStringArray = _panel.TabTitles
	print("     ", ", ".join(tabs))
	for tab in ["Cabinets", "Room / Rooms", "Room / Room settings", "Player / Avatar", "Player / Colours", "Player / Body", "Play together / Friends", "Voice / Microphone", "MaiDXR / Look", "WACVR / Look", "Player / Menu"]:
		if tab.begins_with("WACVR") and not FileAccess.file_exists("res://mods/ring/manifest.json"):
			continue
		_check(tab in tabs, "there is a tab '%s'" % tab)
	var part := ""
	for arg in OS.get_cmdline_user_args():
		if arg.begins_with("--part="):
			part = arg.trim_prefix("--part=")
	if part == "windows":
		await _windows()
	if part in ["", "look"]:
		for i in tabs.size():
			_panel.SelectTab(i)
			_check(_control("Turn play lock on") != null, "play lock is in reach on '%s'" % tabs[i])
			await _shoot("%02d %s" % [i, tabs[i].replace(" / ", "-")])
	if part in ["", "use"]:
		await _lights(main)
		await _lock()
		await _avatar()
		await _room(main)
		await _cabinets(main)
		await _size()
		await _join()
		await _start_file()
		await _voice()
		await _desktop()
	print("PASS" if _failed == 0 else "FAILED: %d" % _failed)
	quit(_failed)


func _click(button: Node3D, down: bool) -> void:
	var event := InputEventMouseButton.new()
	event.button_index = MOUSE_BUTTON_LEFT
	event.pressed = down
	button.get_node("PointerBody").input_event.emit(root.get_camera_3d(), event, button.global_position, Vector3.BACK, 0)


## The cabinet lights follow the phase of the game, unless the player switched them off.
func _lights(main: Node) -> void:
	var states := root.get_node("GameStates")
	var washer := _lights_of(main, "WasherCab", "body_light")
	_check(washer.size() == 2, "MaiDXR has a body light at each player (%d)" % washer.size())
	_check(washer.all(func(light: Light3D) -> bool: return not light.visible), "MaiDXR: the body lights are dark before any phase")
	_check(states.ForcePhase("washer", "Attract"), "MaiDXR: Attract can be forced")
	await _wait(0.3)
	_check(washer.all(func(light: Light3D) -> bool: return light.visible), "MaiDXR: the body lights come on in Attract")
	states.ForcePhase("washer", "NotRunning")
	await _wait(0.3)
	_check(washer.all(func(light: Light3D) -> bool: return not light.visible), "MaiDXR: they go dark when the game does not run")
	await _open("MaiDXR / Look")
	states.ForcePhase("washer", "Attract")
	await _wait(0.3)
	_check(washer.all(func(light: Light3D) -> bool: return light.visible), "MaiDXR: they come on again in Attract")
	await _toggle("Cabinet lights")
	_check(washer.all(func(light: Light3D) -> bool: return not light.visible), "MaiDXR: switched off, they stay dark in Attract")
	await _toggle("Cabinet lights")
	_check(washer.all(func(light: Light3D) -> bool: return light.visible), "MaiDXR: switched on again, they light up")
	states.ClearForcedPhase("washer")
	await _wait(0.3)
	_check(washer.all(func(light: Light3D) -> bool: return not light.visible), "MaiDXR: after the forced phase they are dark")

	if not FileAccess.file_exists("res://mods/ring/manifest.json"):
		print("SKIPPED: WACVR is not in mods/ring")
		return
	var ring := _lights_of(main, "RingCab", "cabinet_light")
	_check(ring.size() == 1, "WACVR has its cabinet light (%d)" % ring.size())
	_check(ring.all(func(light: Light3D) -> bool: return not light.visible), "WACVR: the cabinet light is dark before any phase")
	_check(states.ForcePhase("ring", "Attract"), "WACVR: Attract can be forced")
	await _wait(0.3)
	_check(ring.all(func(light: Light3D) -> bool: return light.visible), "WACVR: the cabinet light comes on in Attract")
	states.ForcePhase("ring", "NotRunning")
	await _wait(0.3)
	_check(ring.all(func(light: Light3D) -> bool: return not light.visible), "WACVR: it goes dark when the game does not run")
	await _open("WACVR / Look")
	states.ForcePhase("ring", "Attract")
	await _wait(0.3)
	_check(ring.all(func(light: Light3D) -> bool: return light.visible), "WACVR: it comes on again in Attract")
	await _toggle("Cabinet lights")
	_check(ring.all(func(light: Light3D) -> bool: return not light.visible), "WACVR: switched off, it stays dark in Attract")
	await _toggle("Cabinet lights")
	_check(ring.all(func(light: Light3D) -> bool: return light.visible), "WACVR: switched on again, it lights up")
	states.ClearForcedPhase("ring")
	await _wait(0.3)
	_check(ring.all(func(light: Light3D) -> bool: return not light.visible), "WACVR: after the forced phase it is dark")


func _lock() -> void:
	var button: Node3D = _menu.get_node("Lock")
	var body: Node = _origin.get_node("PlayerBody")
	_check(not button.visible, "no second lock button while the menu is open")
	await _press("Close")
	_check(not _menu.IsOpen and button.visible, "the closed menu leaves the lock button")
	await _shoot_room("closed")
	_click(button, true)
	_click(button, false)
	await _wait(0.2)
	_check(button.Locked and body.LocomotionLocked, "one press locks")
	_check(button.visible and not _menu.get_node("Handle").visible, "only the lock button stays")
	await _shoot_room("locked")
	_click(button, true)
	await _wait(0.2)
	_click(button, false)
	await _wait(0.6)
	_check(button.Locked, "a short press does not unlock")
	_click(button, true)
	await _wait(0.8)
	_click(button, false)
	_check(not button.Locked and not body.LocomotionLocked, "a hold unlocks")
	_menu.Open()
	await _press("Turn play lock on")
	_check(button.Locked and not _menu.IsOpen, "the button in the menu locks")
	_menu.Open()
	await _shoot("locked menu")
	await _press("Turn play lock off")
	_check(not button.Locked and _menu.IsOpen, "the button in the menu unlocks")


func _avatar() -> void:
	await _open("Player / Avatar")
	var body: Node = _origin.get_parent().get_node("PlayerAvatar/AvatarBody")
	var parts: int = body.get_node("Head").get_child_count()
	await _press("Robot")
	_check(body.get_node("Head").get_child_count() > parts, "another avatar has another head")
	await _open("Player / Colours")
	await _press("Teal")
	var colour: Color = body.get_node("Body").get_child(0).material_override.albedo_color
	_check(colour.is_equal_approx(Color(0.13, 0.62, 0.58)), "the body has the picked colour")
	await _slide("Size", 80)
	await _shoot("avatar changed")


func _room(main: Node) -> void:
	await _open("Room / Rooms")
	var worlds: Node = main.get_node("SceneRoot/WorldRoot")
	await _press("Plain floor")
	await _wait(0.3)
	_check(worlds.get_child(0).name.to_lower().contains("plain"), "another room (%s)" % worlds.get_child(0).name)
	await _press("Arcade room")
	await _wait(0.5)
	await _open("Room / Room settings")
	var environment: Environment = root.world_3d.environment if root.world_3d.environment else _environment(worlds)
	var before := environment.ambient_light_energy
	await _slide("Ambient light", 2.0)
	_check(is_equal_approx(environment.ambient_light_energy, before * 2), "ambient light")


func _environment(from: Node) -> Environment:
	return from.find_children("*", "WorldEnvironment", true, false)[0].environment


## Returns the material of its picture.
func _wacvr(probe: ReflectionProbe) -> StandardMaterial3D:
	await _open("WACVR / Look")
	_check(_control("Reflections") == null, "WACVR: Reflections is hidden while its fold is closed")
	await _unfold("Screen")
	_check(_control("Reflections") != null, "WACVR: opening the fold shows Reflections")
	var picture: StandardMaterial3D = load("res://mods/ring/ring_display_material.tres")
	await _slide("Picture brightness", 0.5)
	await _slide("Picture warmth", 100)
	_check(is_equal_approx(picture.emission_energy_multiplier, 0.5) and picture.emission.b < 0.7, "look of the WACVR picture")
	await _slide("Reflections", 0)
	var glass: ShaderMaterial = load("res://mods/ring/ring_glass_material.tres")
	_check(is_zero_approx(glass.get_shader_parameter("reflection_strength")), "reflections of WACVR")
	_check(is_equal_approx(probe.intensity, 1), "WACVR leaves the reflections of MaiDXR alone")
	return picture


func _cabinets(main: Node) -> void:
	var cabinets: Node = main.get_node("SceneRoot/CabinetRoot")
	var probe: ReflectionProbe = cabinets.find_children("*", "ReflectionProbe", true, false)[0]
	var wacvr: StandardMaterial3D = null
	if FileAccess.file_exists("res://mods/ring/manifest.json"):
		wacvr = await _wacvr(probe)
	else:
		print("SKIPPED: WACVR is not in mods/ring")
	await _open("MaiDXR / Look")
	_check(_control("Reflections") == null, "MaiDXR: Reflections is hidden while its fold is closed")
	await _unfold("Screen")
	_check(_control("Reflections") != null, "MaiDXR: opening the fold shows Reflections")
	await _slide("Picture brightness", 1.5)
	await _slide("Reflections", 0.5)
	_check(is_equal_approx(probe.intensity, 0.5), "reflections of MaiDXR")
	_check(wacvr == null or is_equal_approx(wacvr.emission_energy_multiplier, 0.5), "each cabinet has its own picture brightness")


func _size() -> void:
	await _open("Player / Menu")
	var medium: float = _menu.PanelSize.x
	var at: Vector3 = _menu.position
	_check(is_equal_approx(_menu.ExtraHalfWidth, 0), "medium at first")
	await _press("Large")
	_check(is_equal_approx(_menu.PanelSize.x, medium * 1.25) and _menu.IsOpen, "a larger menu")
	_check(_menu.position.distance_to(at) > 0.05, "it stays clear of the cabinet")
	_check(_menu.get_node("Content") != null and _menu.find_children("Content*", "Node3D", false, false).size() == 1, "one panel")
	await _shoot_room("large", 1.6)


func _clipboard(text: String) -> void:
	load("res://tests/Play.Api/FriendsTest.cs").new().SetClipboard(text)


func _join() -> void:
	await _open("Play together / Friends")
	await _press("Enter code\u2026")
	_check((_control("Join") as Button).disabled, "nothing to join without a code")
	_clipboard("12 34")
	await _press("Paste")
	await _press("5")
	var edit: LineEdit = _panel.find_children("*", "LineEdit", true, false).back()
	_check(edit.text.replace(" ", "") == "12345", "pasted and typed digits: " + edit.text)
	await _shoot("room code")
	await _press("Cancel")
	await _open("Player / Avatar")
	await _press("Your name")
	_clipboard("Bob ")
	await _press("Clear")
	await _press("Paste")
	await _shoot("keyboard")
	await _press("Done")
	_check(_panel.find_children("*", "Button", true, false).any(func(b: Button) -> bool: return b.text == "Bob"), "a pasted name")


## Looks for a start file in the folders, and pastes one.
func _start_file() -> void:
	var folder := OS.get_user_data_dir().path_join("start files").replace("/", "\\")
	DirAccess.make_dir_recursive_absolute(folder + "\\loader")
	for file in ["play.bat", "notes.txt", "loader\\start.bat"]:
		FileAccess.open(folder + "\\" + file, FileAccess.WRITE).store_string("@rem nothing\r\n")
	await _open("MaiDXR / Setup")
	await _press("Choose start file")
	# The first look at the drives takes seconds on a busy PC.
	var end := Time.get_ticks_msec() + 10000
	while _control("C:") == null and Time.get_ticks_msec() < end:
		await process_frame
	_check(_control("C:") != null and _control("Folder above").disabled, "it begins with the drives")
	await _shoot("start file drives")
	_clipboard("no path")
	await _press("Paste path")
	await _wait(0.3)
	_check(_panel.find_children("*", "Label", true, false).any(func(l: Label) -> bool: return l.text == "This path is not there"), "a wrong path is told")
	_clipboard('"%s"' % folder)
	await _press("Paste path")
	await _wait(0.5)
	_check(_control("loader") != null and _control("play.bat") != null and _control("notes.txt") == null, "a pasted folder opens, with folders and start files")
	await _shoot("start file folder")
	await _press("loader")
	await _wait(0.5)
	_check(_control("start.bat") != null and _control("play.bat") == null, "a press opens a folder")
	await _press("Folder above")
	await _wait(0.5)
	await _press("play.bat")
	_check(_chosen() == folder + "\\play.bat", "the picked file is saved: " + _chosen())
	await _press("Choose start file")
	await _wait(0.5)
	_check(_control("play.bat") != null and _control("play.bat").button_pressed, "it opens beside the chosen file and marks it")
	_clipboard('"%s\\loader\\start.bat"' % folder)
	await _press("Paste path")
	await _wait(0.5)
	_check(_chosen() == folder + "\\loader\\start.bat", "a pasted file is saved")
	await _press("Choose start file")
	await _wait(0.5)
	await _press("Use automatic")
	_check(_chosen() == "Automatic", "back to automatic")


## What the row of the start file shows.
func _chosen() -> String:
	return (_control("Start file") as Button).text


func _voice() -> void:
	await _open("Voice / Microphone")
	await _press("Turn microphone on")
	_check(_control("Turn microphone off") != null, "the button in the menu turns the microphone on")
	await _press("Hear yourself")
	_check(_control("Stop") != null, "the player hears the microphone")
	await _shoot("voice test")
	await _open("Voice / Other players")
	_check(not root.get_node("PlayRoom").Voice.IsTesting, "another tab ends the test")
	await _press("Turn microphone off")


func _key(code: Key) -> void:
	for down in [true, false]:
		var event := InputEventKey.new()
		event.keycode = code
		event.physical_keycode = code
		event.pressed = down
		Input.parse_input_event(event)
	await _wait(0.3)


func _mouse(at: Vector2) -> void:
	var move := InputEventMouseMotion.new()
	move.position = at
	root.push_input(move, true)
	for down in [true, false]:
		var event := InputEventMouseButton.new()
		event.button_index = MOUSE_BUTTON_LEFT
		event.position = at
		event.pressed = down
		root.push_input(event, true)
		await _wait(0.1)


func _on_desktop(name: String) -> Control:
	for node: Control in root.get_node("DesktopMenu").find_children("*", "Control", true, false):
		if node.accessibility_name == name and node.is_visible_in_tree():
			return node
	return null


func _shoot_desktop(name: String) -> void:
	var out := OS.get_environment("SHOT_OUT")
	await _wait(0.3)
	await RenderingServer.frame_post_draw
	if not out.is_empty():
		root.get_texture().get_image().save_png(out.path_join(name + ".png"))


func _desktop() -> void:
	await _press("Close")
	_check(not _menu.IsOpen, "the menu in the room is closed")
	await _shoot_desktop("desktop button")
	var open := _on_desktop("Settings (F8)")
	_check(open != null, "there is a settings button on the PC screen")
	if open == null:
		return
	await _mouse(open.get_global_rect().get_center())
	_check(_menu.IsOnScreen and not _menu.IsOpen, "it opens the settings there, not in the room")
	await _shoot_desktop("desktop menu")
	var picture: TextureRect = root.get_node("DesktopMenu").find_children("*", "TextureRect", true, false)[0]
	var nav := _control("Spectator")
	_check(nav != null, "the navigation has the spectator")
	var shown: Vector2 = nav.get_global_rect().get_center() / _panel.size * picture.size + picture.position
	await _mouse(shown)
	_check(_control("Settings button on PC") != null, "a mouse click opens a page")
	await _shoot_desktop("desktop spectator")
	await _key(KEY_ESCAPE)
	_check(not _menu.IsOnScreen, "Escape closes it")
	await _mouse(_on_desktop("Hide this button").get_global_rect().get_center())
	_check(_on_desktop("Settings (F8)") == null, "the button can be hidden")
	await _shoot_desktop("desktop hidden")
	await _key(KEY_F8)
	_check(_menu.IsOnScreen, "F8 opens the settings without the button")
	await _key(KEY_F8)
	_check(not _menu.IsOnScreen and _on_desktop("Settings (F8)") != null, "F8 closes them, and the button is back")


func _layer_window() -> Window:
	var layers := root.find_children("DesktopMenu", "CanvasLayer", true, false)
	return null if layers.is_empty() else layers[0].get_window()


func _layer_view() -> SubViewport:
	var layers := root.find_children("DesktopMenu", "CanvasLayer", true, false)
	if layers.is_empty() or not (layers[0].get_parent() is SubViewport):
		return null
	return layers[0].get_parent()


func _shoot_window(name: String) -> void:
	var out := OS.get_environment("SHOT_OUT")
	await _wait(0.4)
	await RenderingServer.frame_post_draw
	if out.is_empty():
		return
	if _layer_view():
		_layer_view().get_texture().get_image().save_png(out.path_join(name + ".png"))
	elif _layer_window():
		_layer_window().get_texture().get_image().save_png(out.path_join(name + ".png"))


func _windows() -> void:
	root.use_xr = true
	await _press("Close")
	await _wait(0.2)
	_check(_layer_window() == null, "nothing is drawn into the picture of the headset")
	await _key(KEY_F8)
	_check(_menu.IsOnScreen and _layer_window() != null and _layer_window().name == "SettingsWindow", "F8 opens a window for the settings")
	await _shoot_window("window settings")
	await _open("Spectator")
	await _press("First person")
	await _wait(0.5)
	_check(_menu.IsOnScreen and _layer_view() != null and _layer_view().name == "SpectatorView", "the spectator's view takes them over")
	await _shoot_window("window spectator menu")
	await _press("Close")
	await _key(KEY_F8)
	await _key(KEY_F8)
	_check(not _menu.IsOnScreen, "F8 closes them")
	await _shoot_window("window spectator")
	await _open("Spectator")
	await _press("Off")
	await _wait(0.3)
	_check(_layer_window() == null and _layer_view() == null, "without a spectator there is no window")
	root.use_xr = false
