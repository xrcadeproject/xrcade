extends SceneTree
## Imports the sample cabinet and room through the desktop menu and uses them. It needs an empty
## settings folder and is run three times by run.sh, because an update and a removal end at the next start:
##   --step=import | update | remove   --files=<folder with the packages>

var _failed := 0
var _step := ""
var _files := ""
var _menu: Control
var _events: Array = []


func _initialize() -> void:
	for argument in OS.get_cmdline_user_args():
		if argument.begins_with("--step="):
			_step = argument.trim_prefix("--step=")
		elif argument.begins_with("--files="):
			_files = argument.trim_prefix("--files=")
	_run.call_deferred()


func _run() -> void:
	# A script error would otherwise leave the program running.
	create_timer(40).timeout.connect(func() -> void:
		print("FAIL  timed out")
		quit(1))
	if _steps().has(_step):
		await _steps()[_step].call()
	else:
		_check(false, "--step is one of " + ", ".join(_steps().keys()))
	print("packages %s: %s" % [_step, "all checks passed" if _failed == 0 else "%d checks FAILED" % _failed])
	quit(_failed)


func _steps() -> Dictionary:
	return {"import": _import, "update": _update, "remove": _remove}


func _import() -> void:
	await _open_menu()
	_check(_find("Sample cabinet") == null, "not in the menu before the import")

	await _drop("hostile.xrcade", "cannot be installed")
	_check(_find("Install", "Button", true) == null, "a bad package has no Install button")
	await _press("Close")

	await _drop("sample_cabinet.xrcade", "Install Sample cabinet?")
	_check(_find("a check cannot find everything") != null, "warns about scripts")
	_check(not ResourceLoader.exists("res://mods/sample_cabinet/cabinet.tscn"), "nothing is loaded before the answer")
	await _press("Cancel")
	_check(_find("Sample cabinet") == null, "Cancel imports nothing")

	await _drop("sample_cabinet.xrcade", "Install Sample cabinet?")
	await _press("Install")
	await _until(func() -> bool: return _card("Sample cabinet") != null)
	_check(ResourceLoader.exists("res://mods/sample_cabinet/cabinet.tscn"), "loaded without a restart")

	await _drop("second_room.xrcade", "Install Second room?")
	_check(_find("has no scripts") != null, "a room without scripts says so")
	await _press("Install")
	await _until(func() -> bool: return _card("Second room") != null)

	await _drop("sample_room.xrcade", "Install Sample room?")
	_check(_find("a check cannot find everything") != null, "a room from the template has a script and says so")
	await _press("Install")
	await _until(func() -> bool: return _card("Sample room") != null)

	_card("Sample cabinet").button_pressed = true
	if _card("MaiDXR") != null:
		_card("MaiDXR").button_pressed = false
	_card("Sample room").pressed.emit()
	await _enter_room()
	await _use_cabinet()
	await _use_room()


func _use_cabinet() -> void:
	var api := root.get_node("XRCade")
	var states := root.get_node("GameStates")
	var cabinet: Node3D = api.GetCabinet("sample_cabinet")
	_check(cabinet != null, "the imported cabinet is in the room")
	_check(current_scene.find_child("StripBack", true, false) != null, "the imported room is loaded")
	if cabinet == null:
		return

	_check(api.ApiVersion == 3 and api.Has("room_settings") and api.Has("RoomSettings"), "ApiVersion and feature")
	_check(api.GetSpotIds().size() == 3 and api.GetSpotOf("sample_cabinet") == "middle", "the imported cabinet stands in a spot of the imported room")
	_check(api.Has("screen") and api.Has("GameKeys") and api.Has("phases"), "Has knows features and classes")
	_check(not api.Has("teleport") and not api.Has(""), "Has refuses unknown names")
	_check("settings" in api.GetFeatures(), "GetFeatures")
	_check(api.GetCabinetIds() == PackedStringArray(["sample_cabinet"]), "GetCabinetIds")
	_check(api.GetCabinetId(cabinet.get_node("Start/Cap")) == "sample_cabinet", "GetCabinetId from a deep node")
	_check(api.GetCabinetId(root) == "", "GetCabinetId outside")
	_check(api.GetGameProgram(cabinet) == "" and not api.IsGameRunning(cabinet), "no game chosen")
	api.HapticPulse("left", "light")
	api.Log(cabinet, "log line")

	var settings: Node = cabinet.get_node("CabinetSettings")
	settings.setting_changed.connect(func(name: String, value: Variant) -> void: _events.append([name, value]))
	_check(settings.GetValue("light") == 1.0, "number default from the manifest")
	_check(settings.GetValue("start_key") == "Enter", "key default from the manifest")
	_check(settings.SetValue("light", 2), "SetValue")
	_check(_events == [["light", 2.0]], "setting_changed once")
	_check(is_equal_approx(cabinet.get_node("SignLight").light_energy, 1.0), "the cabinet's script uses the value")
	_check(not settings.SetValue("light", "much"), "a wrong type is refused")
	_check(settings.GetValue("nothing") == null, "an unknown name is null")
	settings.AddBool("attract", "Attract lights", true)
	settings.AddChoice("colour", "Colour", ["Red", "Green"], "Green")
	settings.AddBool("attract", "Again", true)
	settings.AddKey("bad_key", "Bad", "NoSuchKey")
	_check(settings.GetValue("attract") == true and settings.GetValue("colour") == "Green", "settings from GDScript")
	_check(settings.SetValue("colour", "Red") and not settings.SetValue("colour", "Blue"), "choice by its text")
	_check(settings.GetValue("bad_key") == null, "a bad default is refused")

	var pressed: Array = []
	var start: Area3D = cabinet.get_node("Start")
	start.pressed.connect(func(hand: String) -> void: pressed.append("in " + hand))
	start.released.connect(func(hand: String) -> void: pressed.append("out " + hand))
	var hand := XRController3D.new()
	hand.tracker = "left_hand"
	var area := Area3D.new()
	var shape := CollisionShape3D.new()
	shape.shape = SphereShape3D.new()
	shape.shape.radius = 0.02
	area.add_child(shape)
	hand.add_child(area)
	current_scene.add_child(hand)
	area.global_position = start.global_position + Vector3.UP
	await _wait(0.2)
	area.global_position = start.global_position
	await _until(func() -> bool: return pressed.size() == 1)
	area.global_position = start.global_position + Vector3.UP
	await _until(func() -> bool: return pressed.size() == 2)
	_check(pressed == ["in left", "out left"], "PressArea tells the hand")

	var keys: Node = load("res://Scripts/Api/GameKeys.cs").new()
	cabinet.add_child(keys)
	_check(not keys.Press("F13"), "no key without a game")
	keys.GameProgramOverride = "no_such_program_for_the_test.exe"
	keys.Press("F13")
	keys.Release("F13")
	_check(not keys.IsPressed("F13"), "released")
	_check(not keys.Press("Banana"), "an unknown key is refused")

	var port: Node = load("res://Scripts/Api/GameSerialPort.cs").new()
	port.PortName = "COM77"
	port.GameProgramOverride = "no_such_program_for_the_test.exe"
	cabinet.add_child(port)
	await _wait(0.2)
	port.Send(PackedByteArray([1, 2, 3]))
	_check(not port.IsOpen, "the port is closed without a game")
	port.queue_free()

	var light: OmniLight3D = current_scene.find_child("LightFront", true, false)
	var before := light.light_energy
	states.ForcePhase("sample_cabinet", "Playing")
	await _wait(3.0)
	_check(light.light_energy < before * 0.6, "the imported room reacts to the game")
	_check(cabinet.get_node("Screen").GetFrameSize() == Vector2i.ZERO and not cabinet.get_node("Screen").IsLive, "GameScreen waits")


## The settings of the imported room, on the "World" page.
func _use_room() -> void:
	var loader: Node = current_scene.find_children("*", "Node3D", true, false).filter(func(n: Node) -> bool: return n.has_signal("WorldLoaded"))[0]
	var room: Node = loader.get_child(0)
	var settings: Node = room.get_node("RoomSettings")
	var strip: Node3D = room.get_node("StripBack")
	_check(settings.GetValue("strips") == true and strip.visible, "the template's switch is on")
	var seen: Array = []
	settings.setting_changed.connect(func(name: String, value: Variant) -> void: seen.append([name, value]))
	_check(settings.SetValue("strips", false) and seen == [["strips", false]], "setting_changed arrives in GDScript")
	_check(not strip.visible, "the room's script uses it")
	_check(not settings.SetValue("strips", "no") and settings.GetValue("nothing") == null, "a wrong type and an unknown name are refused")
	_check(settings.GetValue("sign") == 2.0 and settings.GetValue("tint") == "Warm", "settings from the manifest")
	settings.AddBool("extra", "Extra", true)

	var panel: Control = current_scene.get_node("SceneRoot/SettingsPanel/Viewport").find_children("*", "PanelContainer", true, false)[0]
	await _wait(0.2)
	_check(_has_row(panel, "Light strips") and _has_row(panel, "Sign glow") and _has_row(panel, "Extra"), "the rows are on the panel")
	_check(_has_heading(panel, "Sample room"), "below the room's name")

	# The same names in another room are other values.
	panel.SelectTab(Array(panel.TabTitles).find("Room / Rooms"))
	await _wait(0.2)
	# Low enough that the page has to scroll.
	var height := panel.size.y
	panel.set_anchors_preset(Control.PRESET_TOP_LEFT)
	panel.size.y = height - 300
	await _wait(0.2)
	_world_scroll(panel).scroll_vertical = 150
	var scrolled := _world_scroll(panel).scroll_vertical
	_choose_world(panel, "Second room")
	await _wait(0.5)
	_check(scrolled > 0 and _world_scroll(panel).scroll_vertical == scrolled, "the page stays where the player scrolled to")
	var second: Node = loader.get_child(loader.get_child_count() - 1)
	var other: Node = second.get_node_or_null("RoomSettings")
	_check(other != null, "a room with manifest settings and without the node gets one")
	_check(other != null and other.GetValue("strips") == true, "rooms do not share a value")
	_check(_has_row(panel, "Other strips") and not _has_row(panel, "Light strips") and not _has_row(panel, "Sign glow"), "the rows are swapped")
	_choose_world(panel, "Plain floor")
	await _wait(0.5)
	_check(not _has_row(panel, "Other strips") and not _has_heading(panel, "Plain floor"), "no rows without settings")
	_choose_world(panel, "Sample room")
	await _wait(0.5)
	room = loader.get_child(loader.get_child_count() - 1)
	_check(room.get_node("RoomSettings").GetValue("strips") == false and not room.get_node("StripBack").visible, "the value survives a change of room")

	# "Reset" on the page: the room's values and then the choice of the room.
	var reset := panel.find_children("*", "Button", true, false).filter(func(b: Button) -> bool: return b.text.ends_with("Reset"))
	reset[0].pressed.emit()
	await _wait(0.1)
	panel.find_children("*", "Button", true, false).filter(func(b: Button) -> bool: return b.text == "Reset").back().pressed.emit()
	await _wait(0.5)
	_choose_world(panel, "Sample room")
	await _wait(0.5)
	room = loader.get_child(loader.get_child_count() - 1)
	_check(room.get_node("RoomSettings").GetValue("strips") == true, "Reset brings the room's defaults back")
	room.get_node("RoomSettings").SetValue("strips", false)
	await _wait(1.5)


func _world_scroll(panel: Control) -> ScrollContainer:
	var node: Node = _labels(panel, "Plain floor")[0]
	while not node is ScrollContainer:
		node = node.get_parent()
	return node


func _choose_world(panel: Control, title: String) -> void:
	for node: Node in _labels(panel, title):
		while node != null and not node is Button:
			node = node.get_parent()
		if node != null:
			node.pressed.emit()
			return
	_check(false, "no card " + title)


func _labels(panel: Control, text: String) -> Array:
	return panel.find_children("*", "Label", true, false).filter(func(l: Label) -> bool: return l.text == text and not l.is_queued_for_deletion())


func _has_heading(panel: Control, text: String) -> bool:
	return _labels(panel, text).any(func(l: Label) -> bool: return l.theme_type_variation == &"HeadingLabel")


func _has_row(panel: Control, text: String) -> bool:
	return not _labels(panel, text).is_empty()


func _update() -> void:
	await _open_menu()
	_check(_card("Sample cabinet") != null and _card("Sample cabinet").button_pressed, "still imported and chosen after a restart")
	_check(_card("Sample room") != null and _card("Sample room").button_pressed, "the room too")
	var saved: Dictionary = JSON.parse_string(FileAccess.get_file_as_string("user://settings.json"))
	_check(saved.rooms.sample_room.strips == false, "the room's value is saved")
	await _drop("sample_room_2.xrcade", "Install Sample room")
	await _press("Install")
	await _until(func() -> bool: return _find("Restart XRCade to finish the update.") != null)
	await _press("Close")
	await _drop("sample_cabinet_2.xrcade", "Install Sample cabinet")
	_check(_find("Replaces Sample cabinet") != null, "says what it replaces")
	await _press("Install")
	await _until(func() -> bool: return _find("Restart XRCade to finish the update.") != null)
	_check(FileAccess.get_file_as_string("res://mods/sample_cabinet/manifest.json").contains("1.0.0"), "the old one stays until then")
	await _press("Close")
	await _enter_room()
	_check(root.get_node("XRCade").GetCabinet("sample_cabinet") != null, "the old one still works")


func _remove() -> void:
	_check(FileAccess.get_file_as_string("res://mods/sample_cabinet/manifest.json").contains("2.0.0"), "the update is in use")
	await _open_menu()
	await _enter_room()
	var room_settings := current_scene.find_child("RoomSettings", true, false)
	_check(room_settings != null and room_settings.GetValue("strips") == false, "an update and a restart keep the value")
	_check(room_settings != null and room_settings.GetValue("fog") == true, "a new setting of the update has its default")
	_check(room_settings != null and room_settings.GetValue("sign") == 2.0 and room_settings.GetValue("tint") == "Warm", "a wrong type in the file gives the default")
	await _open_menu()
	for title in ["Sample cabinet v2", "Sample room"]:
		var card := _card(title)
		_check(card != null, title + " is listed")
		if card == null:
			continue
		await _details(title)
		_check(_find("Installed from a file") != null and _find("Check now", "Button", true) == null, title + " has no source")
		await _press("Remove")
		await _press("Remove")
		await _wait(0.1)
		_check(_card(title) == null, title + " is gone from the menu")
	await _enter_room()
	_check(not "sample_cabinet" in root.get_node("XRCade").GetCabinetIds(), "and from the room")


# ---- helpers ---------------------------------------------------------------

func _open_menu() -> void:
	change_scene_to_file("res://Scenes/UI/start_up_menu.tscn")
	await _wait(0.3)
	_menu = current_scene


## Opens the page of an installed package.
func _details(title: String) -> void:
	var button := _card(title).find_children("*", "Button", true, false).filter(func(b: Button) -> bool: return b.tooltip_text == "Details")
	_check(button.size() == 1 and button[0].custom_minimum_size.x >= 60, title + " has a Details button")
	button[0].pressed.emit()
	await _wait(0.1)


func _drop(file: String, question: String) -> void:
	root.files_dropped.emit(PackedStringArray([_files.path_join(file)]))
	await _until(func() -> bool: return _find(question) != null)
	_check(_find(question) != null, "%s: \"%s\"" % [file, question])


func _press(text: String) -> void:
	var button := _find(text, "Button", true)
	_check(button != null, "button " + text)
	if button != null:
		button.pressed.emit()
	await _wait(0.1)


func _enter_room() -> void:
	await _press("Enter room")
	await _wait(2.0)


## The newest control with this text: dialogs are added last.
func _find(text: String, type := "", exact := false) -> Control:
	var found := _menu.find_children("*", type, true, false).filter(func(c: Node) -> bool:
		return "text" in c and not c.is_queued_for_deletion() and c.is_visible_in_tree() and (c.text == text if exact else text in c.text))
	return null if found.is_empty() else found.back()


func _card(title: String) -> BaseButton:
	var label := _find(title, "Label", true) if title.begins_with("Sample") or title.begins_with("Second") else _find(title, "Label")
	var node: Node = label
	while node != null and not (node is Button):
		node = node.get_parent()
	return node


func _until(done: Callable) -> void:
	for i in 100:
		if done.call():
			return
		await _wait(0.05)
	_check(false, "waited too long")


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _check(ok: bool, what: String) -> void:
	if not ok:
		_failed += 1
		print("FAIL  ", what)
