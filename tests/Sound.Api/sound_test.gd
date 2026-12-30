extends SceneTree
## The Sound settings page and the distance levels of GameSounds. Run from the project folder, with an empty
## settings folder as APPDATA:
##   godot --headless --xr-mode off --audio-driver Dummy --path . --script res://tests/Sound.Api/sound_test.gd -- --world=arcade --cabinets=washer,ring

const FAKE_PID := 987654
const FRONT := 0.55
const REACH := 6.0

var _failed := 0
var _main: Node
var _menu: Node3D
var _panel: Control
var _sounds: Node
var _api: Node
var _origin: Node3D
var _head: Node3D
var _cabinet: Node3D
var _capture: Node
var _events: Array = []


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


func _run() -> void:
	if not FileAccess.file_exists("res://mods/ring/manifest.json"):
		print("SKIPPED: needs WACVR in mods/ring")
		quit()
		return
	create_timer(55).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	_main = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(_main)
	current_scene = _main
	_menu = _main.get_node("SceneRoot/SettingsPanel")
	_panel = _menu.get_node("Viewport/SettingsPanel")
	_origin = _main.get_node("XROrigin3D")
	_head = _origin.get_node("XRCamera3D")
	_sounds = _main.get_node("GameSounds")
	_api = root.get_node("XRCade")
	await _wait(1.0)

	await _page_rows()
	await _levels()
	await _room_change()
	await _room_modes()
	await _game_stops()

	print("PASS" if _failed == 0 else "FAILED: %d" % _failed)
	quit(_failed)


func _page_holder() -> Control:
	var columns := _panel.get_child(0)
	var main := columns.get_child(1)
	return main.get_child(1) as Control


## A visible control of the open settings page, by accessible name or button text.
func _page_control(name: String) -> Control:
	for node in _page_holder().find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and (node.accessibility_name == name or node is Button and node.text == name):
			return node
	return null


## A visible control anywhere in the panel, including dialogs outside the page.
func _panel_control(name: String) -> Control:
	for node in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and (node.accessibility_name == name or node is Button and node.text == name):
			return node
	return null


func _page_label(text: String) -> Label:
	for node in _page_holder().find_children("*", "Label", true, false):
		if node.is_visible_in_tree() and node.text == text:
			return node
	return null


func _press_page(name: String) -> void:
	var button := _page_control(name) as BaseButton
	_check(button != null, "button '%s'" % name)
	if button:
		button.pressed.emit()
	await _wait(0.25)


func _page_rows() -> void:
	await _until(func() -> bool: return "Sound" in _panel.TabTitles, 60.0)
	var tabs: PackedStringArray = _panel.TabTitles
	var at := tabs.find("Sound")
	_check(at >= 0, "there is a Sound page")
	_check(tabs.find("Room / Rooms") >= 0 and tabs.find("Room / Rooms") < at, "Sound comes after Room")
	if at >= 0:
		_panel.SelectTab(at)
	await _wait(0.25)

	var title := _page_label("Game sound")
	_check(title != null and title.accessibility_name == "Game sound", "the Game sound row")
	var off := _page_control("Off") as BaseButton
	var simple := _page_control("Simple") as BaseButton
	var room := _page_control("Room") as BaseButton
	_check(off != null and simple != null and room != null, "Off, Simple and Room choices")
	if off and simple and room:
		var same_row: bool = off.get_parent() == simple.get_parent() and simple.get_parent() == room.get_parent()
		_check(same_row, "the three choices sit in one row")
		_check(simple.button_pressed and not off.button_pressed and not room.button_pressed, "Simple is the default")
		_check(not room.disabled, "Room is enabled when the sound DLLs are available")
		_check(room.tooltip_text == "Room mode", "Room tooltip says Room mode: %s" % room.tooltip_text)
		var hint := _page_control("Not ready yet") as Label
		_check(hint == null or not hint.is_visible_in_tree(), "the Not ready yet hint is hidden")
		_check(_page_control("Room effects") == null, "Room effects are hidden in Simple mode")

	var mute := _page_control("Mute games") as BaseButton
	_check(mute != null and not mute.disabled and not mute.button_pressed, "Mute games is on offer and off at first")
	var volume := _page_control("Volume") as HSlider
	_check(volume != null and _near(volume.min_value, 0.0) and _near(volume.max_value, 100.0)
		and _near(volume.step, 1.0) and _near(volume.value, 100.0), "Volume goes 0 to 100 percent, 100 at first")
	var reach := _page_control("Hearing distance") as HSlider
	_check(reach != null and _near(reach.min_value, 1.5) and _near(reach.max_value, 20.0)
		and _near(reach.step, 0.5) and _near(reach.value, 6.0), "Hearing distance goes 1.5 to 20 m in 0.5 steps, 6 at first")

	# Values survive a rebuild of the page.
	if volume and reach and mute:
		volume.value = 40
		reach.value = 3.0
		mute.button_pressed = true
		await _wait(0.25)
		await _press_page("Off")
		_check(_sounds.Mode == 0, "Off reaches GameSounds")
		var muted_off := _page_control("Mute games") as BaseButton
		_check(muted_off != null and muted_off.disabled, "Mute games is greyed out in Off mode")
		_check(_page_control("Room effects") == null, "Room effects stay hidden in Off mode")
		await _press_page("Simple")
		_check(_sounds.Mode == 1, "Simple reaches GameSounds again")
		volume = _page_control("Volume") as HSlider
		reach = _page_control("Hearing distance") as HSlider
		var mute_again := _page_control("Mute games") as BaseButton
		_check(volume != null and _near(volume.value, 40.0), "Volume 40 is kept")
		_check(reach != null and _near(reach.value, 3.0), "Hearing distance 3.0 is kept")
		_check(mute_again != null and not mute_again.disabled and mute_again.button_pressed, "Mute games is on and enabled again")
		# Back to the defaults for the level checks.
		mute_again.button_pressed = false
		volume.value = 100
		reach.value = 6.0
		await _wait(0.25)
		_check(_page_control("Mute games") != null and not (_page_control("Mute games") as BaseButton).button_pressed, "Mute games can be turned off again")

	# Room is enabled and its rows appear when chosen.
	var room_choice := _page_control("Room") as BaseButton
	if room_choice:
		_check(not room_choice.disabled, "Room button is enabled")
		await _press_page("Room")
		_check(_sounds.Mode == 2, "Room reaches GameSounds from the button")
		var sound_delay := _page_control("Sound delay") as HSlider
		_check(sound_delay != null and _near(sound_delay.min_value, 0.0)
			and _near(sound_delay.max_value, 150.0) and _near(sound_delay.step, 5.0)
			and _near(sound_delay.value, 0.0), "Sound delay goes 0 to 150 ms in 5 ms steps, 0 at first")
		_check(_page_control("Room effects") != null, "Room effects fold appears in Room mode")
		_check(_page_control("Reverb") == null, "Room effects are closed at first")
		var fold := _page_control("Room effects") as Button
		if fold:
			fold.button_pressed = true
			await _wait(0.25)
		_check(_page_label("Room") != null and _page_control("Arcade") != null, "Room row with Arcade as the default")
		var reverb := _page_control("Reverb") as HSlider
		var bass := _page_control("Bass") as HSlider
		var width := _page_control("Speaker width") as HSlider
		_check(reverb != null and _near(reverb.min_value, 0.0) and _near(reverb.max_value, 100.0)
			and _near(reverb.value, 50.0), "Reverb goes 0 to 100 percent, 50 at first")
		_check(bass != null and _near(bass.min_value, -6.0) and _near(bass.max_value, 6.0)
			and _near(bass.value, 0.0), "Bass goes -6 to +6 dB, 0 at first")
		_check(width != null and _near(width.min_value, 0.0) and _near(width.max_value, 100.0)
			and _near(width.value, 100.0), "Speaker width goes 0 to 100 percent, 100 at first")
		var hall := _page_control("Large hall") as BaseButton
		if hall == null:
			var picker := _page_control("Arcade") as BaseButton
			if picker:
				picker.pressed.emit()
				await _wait(0.25)
				hall = _panel_control("Large hall") as BaseButton
		_check(hall != null, "Large hall can be picked")
		if hall:
			hall.pressed.emit()
			await _wait(0.25)
			_check(_page_control("Large hall") != null, "Room keeps Large hall")
		if reverb and bass and width:
			reverb.value = 30
			bass.value = 2
			width.value = 60
			await _wait(0.25)
		await _press_page("Simple")
		_check(_sounds.Mode == 1, "Simple again")
		_check(_page_control("Room effects") == null, "Room effects disappear outside Room mode")
		_check(_page_control("Reverb") == null, "Reverb is gone outside Room mode")


func _room_modes() -> void:
	if _capture == null:
		return
	await _until(func() -> bool: return "Sound" in _panel.TabTitles, 60.0)
	_panel.SelectTab(_panel.TabTitles.find("Sound"))
	await _wait(0.2)
	await _press_page("Room")
	_check(_sounds.Mode == 2, "Room mode starts with the fake pid")
	var fallback: Label = null
	for step in 40:
		await _wait(0.1)
		for node in _page_holder().find_children("*", "Label", true, false):
			if node.is_visible_in_tree() and node.text.contains("simple sound"):
				fallback = node
				break
		if fallback != null:
			break
	_check(fallback != null, "a fallback line names the fake game and simple sound")
	var delay := _page_control("Sound delay") as HSlider
	_check(delay != null and _near(delay.max_value, 150.0) and _near(delay.step, 5.0),
		"Sound delay row stays in Room mode after a rebuild")
	await _press_page("Simple")
	_check(_sounds.Mode == 1, "Simple leaves Room with a fake pid")
	_check(_page_control("Sound delay") == null, "Sound delay disappears in Simple mode")
	await _press_page("Off")
	_check(_sounds.Mode == 0, "Off leaves Simple with a fake pid")
	await _press_page("Room")
	_check(_sounds.Mode == 2, "Room can be chosen again with a fake pid")
	await _press_page("Simple")
	_check(_sounds.Mode == 1, "Simple is restored for the stop check")


func _levels() -> void:
	await _until(func() -> bool: return _api.GetCabinet("washer") != null, 60.0)
	_cabinet = _api.GetCabinet("washer")
	_check(_cabinet != null, "there is the washer cabinet")
	if _cabinet == null:
		return
	for node in _cabinet.find_children("*", "Node", true, false):
		if node.has_signal("frame_received") and "pid" in node:
			_capture = node
			break
	_check(_capture != null, "the cabinet has a game capture")
	if _capture == null:
		return
	_capture.set_process(false)
	_capture.pid = FAKE_PID
	_sounds.AudibleChanged.connect(func(cabinet: String, audible: bool) -> void: _events.append([cabinet, audible]))
	await _wait(0.2)

	var pose: Transform3D = _cabinet.global_transform.orthonormalized()
	_stand_at(pose * Vector3(0, 0, FRONT + 0.5))
	await _wait(0.2)
	_check(_near(_sounds.LevelOf("washer"), 1.0, 0.002), "level 1 at the cabinet: %.4f" % _sounds.LevelOf("washer"))
	_check(_sounds.IsAudible("washer"), "audible at the cabinet")
	_check(_events == [["washer", true]], "AudibleChanged true at the cabinet: %s" % [_events])

	_stand_at(pose * Vector3(0, 0, FRONT + 2.5))
	await _wait(0.2)
	_check(_near(_sounds.LevelOf("washer"), 0.4, 0.002), "level 0.4 at 2 m: %.4f" % _sounds.LevelOf("washer"))
	_stand_at(pose * Vector3(0, 0, FRONT + 3.5))
	await _wait(0.2)
	_check(_near(_sounds.LevelOf("washer"), 0.2, 0.002), "level 0.2 at 3 m: %.4f" % _sounds.LevelOf("washer"))
	_check(_sounds.IsAudible("washer") and _events.size() == 1, "still audible while walking away")

	_stand_at(pose * Vector3(0, 0, FRONT + 7.5))
	await _wait(0.2)
	_check(_sounds.LevelOf("washer") < 0.0001, "level 0 beyond the hearing distance: %.5f" % _sounds.LevelOf("washer"))
	_check(_sounds.IsAudible("washer"), "silent only after one second: still audible at 0.2 s")
	await _wait(0.5)
	_check(_sounds.IsAudible("washer") and _events.size() == 1, "still audible at 0.7 s")
	await _wait(0.55)
	_check(not _sounds.IsAudible("washer"), "silent after one second below 0.001")
	_check(_events == [["washer", true], ["washer", false]], "AudibleChanged false after one second: %s" % [_events])

	_stand_at(pose * Vector3(0, 0, FRONT + 0.5))
	await _wait(0.15)
	_check(_near(_sounds.LevelOf("washer"), 1.0, 0.002), "level 1 again at the cabinet")
	_check(_sounds.IsAudible("washer"), "audible again at once")
	_check(_events == [["washer", true], ["washer", false], ["washer", true]], "AudibleChanged true at once: %s" % [_events])

	# A short dip below 0.001 does not make it silent.
	_stand_at(pose * Vector3(0, 0, FRONT + 7.5))
	await _wait(0.45)
	_stand_at(pose * Vector3(0, 0, FRONT + 0.5))
	await _wait(0.2)
	_check(_sounds.IsAudible("washer") and _events.size() == 3, "a short dip below 0.001 keeps it audible")


func _room_change() -> void:
	if _cabinet == null:
		return
	var pose_before: Transform3D = _cabinet.global_transform.orthonormalized()
	_stand_at(pose_before * Vector3(0, 0, FRONT + 3.5))
	await _wait(0.2)
	_check(_near(_sounds.LevelOf("washer"), 0.2, 0.002), "level 0.2 at 3 m before the room change")
	await _until(func() -> bool: return "Room / Rooms" in _panel.TabTitles, 60.0)
	_panel.SelectTab(_panel.TabTitles.find("Room / Rooms"))
	await _wait(0.25)
	var plain := _panel_control("Plain floor") as Button
	_check(plain != null, "there is the Plain floor room")
	if plain == null:
		return
	plain.pressed.emit()
	var moved := false
	for step in 30:
		await _wait(0.1)
		if _cabinet.global_transform.origin.distance_to(pose_before.origin) > 0.05:
			moved = true
			break
	_check(moved, "the cabinet moved to the other room")
	await _wait(0.25)
	var pose_after: Transform3D = _cabinet.global_transform.orthonormalized()
	var expected := _level_at(_head.global_position, pose_after)
	_check(abs(expected - 0.2) > 0.1, "the cabinet stands at another distance in the other room: %.4f" % expected)
	_check(_near(_sounds.LevelOf("washer"), expected, 0.003),
		"level follows the cabinet into the other room: got %.4f, expected %.4f" % [_sounds.LevelOf("washer"), expected])
	_stand_at(pose_after * Vector3(0, 0, FRONT + 0.5))
	await _wait(0.25)
	_check(_near(_sounds.LevelOf("washer"), 1.0, 0.002), "level 1 at the cabinet in the other room")
	_check(_sounds.IsAudible("washer"), "audible again at the cabinet in the other room")


func _game_stops() -> void:
	if _capture == null:
		return
	_capture.pid = 0
	await _wait(0.25)
	_check(_sounds.LevelOf("washer") < 0.0001, "level 0 when the game stops")
	_check(not _sounds.IsAudible("washer"), "silent at once when the game stops")
	_check(_events.back() == ["washer", false], "AudibleChanged false when the game stops: %s" % [_events])


func _stand_at(target: Vector3) -> void:
	_origin.global_position += Vector3(target.x - _head.global_position.x, 0, target.z - _head.global_position.z)


## The same formula as GameSounds.DistanceToCabinet for a head at local x = 0.
func _level_at(head: Vector3, pose: Transform3D) -> float:
	var nearest := pose * Vector3(0, 0, FRONT)
	var flat := Vector2(head.x - nearest.x, head.z - nearest.z).length()
	var distance: float = max(0.0, flat - 0.5)
	if distance <= 1.0:
		return 1.0
	return clamp((1.0 / distance - 1.0 / REACH) / (1.0 - 1.0 / REACH), 0.0, 1.0)


func _near(a: float, b: float, tolerance := 0.0005) -> bool:
	return abs(a - b) <= tolerance
