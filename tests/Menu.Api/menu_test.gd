extends SceneTree
## The settings menu, used through its own controls: play lock, avatar, room and the look of the cabinets.
## Run from the project folder, with an empty settings folder as APPDATA. Needs a window, so not --headless:
##   godot --xr-mode off --path . --script res://tests/Menu.Api/menu_test.gd -- --world=arcade --cabinets=washer,ring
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


func _open(tab: String) -> void:
	var at: int = _panel.TabTitles.find(tab)
	_check(at >= 0, "tab '%s'" % tab)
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
	create_timer(100).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(main)
	current_scene = main
	_menu = main.get_node("SceneRoot/SettingsPanel")
	_panel = _menu.get_node("Viewport/SettingsPanel")
	_origin = main.get_node("XROrigin3D")
	await _wait(1.5)

	var tabs: PackedStringArray = _panel.TabTitles
	print("     ", ", ".join(tabs))
	for tab in ["Cabinets", "Room / Rooms", "Room / Room settings", "Avatar / Avatars", "Avatar / Colours", "Avatar / Body", "MaiDXR / Visuals", "WACVR / Visuals", "Player / Menu"]:
		_check(tab in tabs, "there is a tab '%s'" % tab)
	for i in tabs.size():
		_panel.SelectTab(i)
		_check(_control("Turn play lock on") != null, "play lock is in reach on '%s'" % tabs[i])
		await _shoot("%02d %s" % [i, tabs[i].replace(" / ", "-")])

	await _lock()
	await _avatar()
	await _room(main)
	await _cabinets(main)
	await _size()
	print("PASS" if _failed == 0 else "FAILED: %d" % _failed)
	quit(_failed)


func _click(button: Node3D, down: bool) -> void:
	var event := InputEventMouseButton.new()
	event.button_index = MOUSE_BUTTON_LEFT
	event.pressed = down
	button.get_node("PointerBody").input_event.emit(root.get_camera_3d(), event, button.global_position, Vector3.BACK, 0)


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
	await _open("Avatar / Avatars")
	var body: Node = _origin.get_parent().get_node("PlayerAvatar/AvatarBody")
	var parts: int = body.get_node("Head").get_child_count()
	await _press("Robot")
	_check(body.get_node("Head").get_child_count() > parts, "another avatar has another head")
	await _open("Avatar / Colours")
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


func _cabinets(main: Node) -> void:
	var cabinets: Node = main.get_node("SceneRoot/CabinetRoot")
	await _open("WACVR / Visuals")
	var ring_picture: StandardMaterial3D = load("res://Scenes/Ring/ring_display_material.tres")
	await _slide("Picture brightness", 0.5)
	await _slide("Picture warmth", 100)
	_check(is_equal_approx(ring_picture.emission_energy_multiplier, 0.5) and ring_picture.emission.b < 0.7, "look of the WACVR picture")
	await _slide("Reflections", 0)
	var probe: ReflectionProbe = cabinets.find_children("*", "ReflectionProbe", true, false)[0]
	_check(is_equal_approx(probe.intensity, 1), "WACVR leaves the reflections of MaiDXR alone")
	await _open("MaiDXR / Visuals")
	await _slide("Picture brightness", 1.5)
	await _slide("Reflections", 0.5)
	_check(is_equal_approx(probe.intensity, 0.5), "reflections of MaiDXR")
	_check(is_equal_approx(ring_picture.emission_energy_multiplier, 0.5), "each cabinet has its own picture brightness")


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
