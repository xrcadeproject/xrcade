extends SceneTree
## The start screen: it shows, skips, ends early, passes arguments on, becomes current_scene
## afterwards, frees itself, never starts OpenXR twice, and reports a broken main scene.
## Run from the project folder, with an empty settings folder as APPDATA:
##   godot --headless --xr-mode off --audio-driver Dummy --path . --script res://tests/Start.Api/start_screen_test.gd -- --world=arcade --cabinets=washer,ring

const START := "res://Scenes/Start/start.tscn"
const MAIN := "res://Scenes/Main/main.tscn"

var _failed := 0


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	create_timer(90).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	await _show_and_load()
	await _skips()
	await _ends_early(true)
	await _ends_early(false)
	await _broken_main()
	await _headset_pose()
	print("start screen: %s" % ("all checks passed" if _failed == 0 else "%d checks FAILED" % _failed))
	quit(_failed)


func _check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	if not ok:
		_failed += 1


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _until(condition: Callable, seconds: float) -> bool:
	var started := Time.get_ticks_msec()
	while Time.get_ticks_msec() - started < int(seconds * 1000.0):
		if condition.call():
			return true
		await process_frame
	return condition.call()


func _until_gone(instance: Object, seconds: float) -> bool:
	var reference: WeakRef = weakref(instance)
	var started := Time.get_ticks_msec()
	while Time.get_ticks_msec() - started < int(seconds * 1000.0):
		if reference.get_ref() == null:
			return true
		await process_frame
	return reference.get_ref() == null


func _current_name() -> String:
	return current_scene.name if current_scene != null and is_instance_valid(current_scene) else "null"


func _new_start(options: Dictionary = {}, allow_headless := true) -> Node:
	var start: Node = load(START).instantiate()
	start.AllowHeadless = allow_headless
	for key: String in options:
		start.set(key, options[key])
	root.add_child(start)
	if current_scene == null:
		current_scene = start
	return start


func _release_scene() -> void:
	var nodes: Array[Node] = []
	for child in root.get_children():
		if child.name == "Main" or child.name == "Start" or child.has_node("SceneRoot"):
			nodes.append(child)
	if current_scene != null and is_instance_valid(current_scene) and not nodes.has(current_scene):
		nodes.append(current_scene)
	for node in nodes:
		if is_instance_valid(node) and not node.is_queued_for_deletion():
			node.queue_free()
	await process_frame
	await process_frame
	await _wait(0.08)
	current_scene = null


func _show_and_load() -> void:
	var started := Time.get_ticks_msec()
	var start: Node = _new_start()
	_check(current_scene == start, "the start scene is current at first")
	_check(start.get_node("XRStartup") != null and start.get_node("XROrigin3D/XRCamera3D") is XRCamera3D,
		"the start scene owns its XR bootstrap, origin and camera")

	var title: Label = start.get_node("StartWindow/WindowRoot/Content/Title")
	var version_label: Label = start.get_node("StartWindow/WindowRoot/Content/Version")
	var expected_version := "v" + str(ProjectSettings.get_setting("application/config/version", ""))
	_check(title.text == "XRCade", "title text")
	_check(version_label.text == expected_version, "version comes from project settings: %s" % version_label.text)
	var title_font := title.get_theme_font("font")
	_check(title_font is FontVariation and (title_font as FontVariation).base_font != null
		and (title_font as FontVariation).base_font.resource_path.ends_with("SairaSemiCondensed-SemiBold.ttf"),
		"title uses the project's Saira title face")
	_check(title.get_theme_color("font_color").r > 0.85 and title.get_theme_color("font_color").g > 0.85,
		"title is off-white")
	_check(not start.ProgressVisible, "progress line is hidden before the minimum time")
	_check(FileAccess.file_exists("res://Images/Start/grid.svg"), "the window floor is an SVG file")
	var svg := FileAccess.get_file_as_string("res://Images/Start/grid.svg")
	_check(svg.begins_with("<svg") and svg.contains("<line") and svg.contains("stroke-opacity")
		and not svg.contains("<image") and not svg.contains("<filter"),
		"the floor is a vector grid with opacity fades, no pictures or glow")
	var imported_grid := load("res://Images/Start/grid.svg") as Texture2D
	_check(imported_grid != null and imported_grid.get_width() >= 2560,
		"the imported grid texture is ready as the exported-build fallback")

	await _wait(0.25)
	_check(not start.IsFadingOut, "the screen holds for its minimum time")
	var became_current := await _until(func() -> bool:
		return is_instance_valid(start) and start.MainLoaded and current_scene != null and current_scene.name == "Main",
		5.0)
	_check(became_current, "the main scene becomes current_scene while the start screen is still up")
	var main: Node = current_scene
	if not became_current or main == null:
		await _release_scene()
		return

	_check(start.MainScene == main, "the loaded scene is the main scene")
	var main_origin: XROrigin3D = main.get_node("XROrigin3D")
	var main_camera: XRCamera3D = main.get_node("XROrigin3D/XRCamera3D")
	_check(main_origin.current and not start.get_node("XROrigin3D").current, "the headset stands at the room's place, not at the start screen's")
	main_origin.global_transform = Transform3D(Basis(Vector3.UP, 1.0), Vector3(3, 0, -2))
	await process_frame
	await process_frame
	_check(is_instance_valid(start) and start.global_transform.is_equal_approx(main_origin.global_transform.orthonormalized()), "the grid and title stay with the player when the room moves them")
	_check(start.IsFadingOut or main_camera.environment != null, "the room's glow and tone mapping stay off the start screen")
	var start_xr: Node = start.get_node("XRStartup")
	var main_xr: Node = main.get_node("XRStartup")
	_check(start_xr != null and main_xr != null and start_xr != main_xr, "start and main have their own XR bootstrap")
	_check(main_xr.GetInitializeAttempts() <= 1 and main_xr.GetInitializeAttempts() == start_xr.GetInitializeAttempts(),
		"OpenXR is initialized at most once across start and main (%d)" % main_xr.GetInitializeAttempts())

	var world: Node = main.get_node("SceneRoot/WorldRoot")
	var wanted_world := ""
	var wanted_cabinets := ""
	for arg in OS.get_cmdline_user_args():
		if arg.begins_with("--world="):
			wanted_world = arg.trim_prefix("--world=")
		elif arg.begins_with("--cabinets="):
			wanted_cabinets = arg.trim_prefix("--cabinets=")
	var world_loaded := await _until(func() -> bool: return is_instance_valid(world) and world.get_child_count() > 0, 3.0)
	_check(world_loaded, "the main scene loaded its world")
	if wanted_world != "":
		var world_scenes := {
			"arcade": "arcade_room.tscn",
			"midnight": "midnight_grid.tscn",
			"plain": "plain_floor.tscn",
		}
		var loaded_scene := ""
		if world.get_child_count() > 0:
			loaded_scene = world.get_child(0).scene_file_path
		var expected_scene: String = world_scenes.get(wanted_world, "")
		if expected_scene != "":
			_check(loaded_scene.ends_with(expected_scene),
				"the world argument reaches the main scene: %s" % loaded_scene)
		else:
			_check(loaded_scene != "", "the world argument reaches the main scene: %s" % loaded_scene)
	if wanted_cabinets != "":
		var api: Node = root.get_node("XRCade")
		for item in wanted_cabinets.split(","):
			var id := item.split("@")[0].strip_edges()
			if FileAccess.file_exists("res://mods/%s/manifest.json" % id):
				_check(await _until(func() -> bool: return api.GetCabinet(id) != null and api.GetSpotOf(id) != "", 3.0),
					"the cabinet argument reaches the main scene: %s" % id)

	var freed := await _until_gone(start, 6.0)
	var elapsed := (Time.get_ticks_msec() - started) / 1000.0
	_check(freed, "the start screen frees itself")
	_check(main_camera.environment == null, "the room's own look is back afterwards")
	_check(elapsed >= 1.98, "at least 2.0 s in all before it is gone (%.3f s)" % elapsed)
	_check(current_scene != null and current_scene == main and current_scene.name == "Main",
		"current_scene is still the main scene after the start screen frees itself")
	_check(main.get_node_or_null("SceneRoot") != null and main.is_inside_tree(), "the main scene stays in the tree")
	await _release_scene()


func _skips() -> void:
	var start_script := load("res://Scripts/Start/StartScreen.cs")
	_check(start_script.ShouldSkip(["--world=arcade", "--no-start-screen"], "Windows"), "--no-start-screen skips")
	_check(not start_script.ShouldSkip(["--world=arcade"], "Windows"), "normal runs show the screen")
	_check(start_script.ShouldSkip([], "headless"), "headless runs skip")

	var start: Node = _new_start({"Skip": true})
	var opened := await _until_gone(start, 5.0)
	_check(opened and current_scene != null and current_scene.name == "Main",
		"skipping opens the main scene directly and frees the start scene (%s)" % _current_name())
	_check(current_scene != null and current_scene.get_node_or_null("SceneRoot") != null, "the main scene is usable after skipping")
	await _release_scene()

	if DisplayServer.get_name() == "headless":
		var headless_start: Node = _new_start({}, false)
		var direct := await _until_gone(headless_start, 5.0)
		_check(direct and current_scene != null and current_scene.name == "Main",
			"a headless run opens the main scene directly (%s)" % _current_name())
		await _release_scene()


func _ends_early(key: bool) -> void:
	var started := Time.get_ticks_msec()
	var start: Node = _new_start({"MinimumSeconds": 8.0, "FadeInSeconds": 0.1, "FadeOutSeconds": 0.2})
	var drawn := await _until(func() -> bool:
		return is_instance_valid(start) and start.MainFramesDrawn >= 3 and not start.IsFadingOut, 4.0)
	_check(drawn, "the main scene has drawn its frames before the trigger")
	await _wait(0.15)
	_check(is_instance_valid(start) and not start.IsFadingOut, "the screen is still holding its minimum time")
	var event: InputEvent
	if key:
		var key_event := InputEventKey.new()
		key_event.keycode = KEY_SPACE
		key_event.physical_keycode = KEY_SPACE
		key_event.pressed = true
		event = key_event
	else:
		var mouse_event := InputEventMouseButton.new()
		mouse_event.button_index = MOUSE_BUTTON_LEFT
		mouse_event.pressed = true
		event = mouse_event
	Input.parse_input_event(event)
	var freed := await _until_gone(start, 3.0)
	var elapsed := (Time.get_ticks_msec() - started) / 1000.0
	_check(freed and elapsed < 8.0, "%s ends the minimum time early (%.3f s)" % ["a key" if key else "a mouse button", elapsed])
	_check(current_scene != null and current_scene.name == "Main",
		"main is current after the early exit (%s)" % _current_name())
	await _release_scene()


func _broken_main() -> void:
	var start: Node = _new_start({"MainScenePath": "res://Scenes/Start/missing_main_scene.tscn", "FailureSeconds": 30.0})
	var failed := await _until(func() -> bool: return is_instance_valid(start) and start.IsFailed, 2.0)
	_check(failed, "a missing main scene is reported")
	if failed:
		_check(start.ErrorMessage.length() > 0, "a broken main scene has a screen message")
		_check(start.LastLogLine.contains("[Start]") and start.LastLogLine.contains("missing_main_scene.tscn"),
			"a broken main scene writes a log line")
		var error_label: Label = start.get_node("StartWindow/WindowRoot/Content/Error")
		_check(error_label.visible and error_label.text == start.ErrorMessage and error_label.modulate.a > 0.99,
			"the message is on the screen")
		_check(not start.ProgressVisible, "a broken main scene does not show a loading line")
	await _release_scene()

	var broken_path := "user://start_broken_scene.tscn"
	var file := FileAccess.open(broken_path, FileAccess.WRITE)
	file.store_string("[not a scene")
	file.close()
	var second: Node = _new_start({"MainScenePath": broken_path, "FailureSeconds": 30.0})
	var failed_again := await _until(func() -> bool: return is_instance_valid(second) and second.IsFailed, 2.0)
	_check(failed_again, "a malformed main scene is reported too")
	if failed_again:
		_check(second.ErrorMessage.length() > 0 and second.LastLogLine.contains(broken_path),
			"the malformed scene is logged with its path")
	await _release_scene()
	DirAccess.remove_absolute(ProjectSettings.globalize_path(broken_path))


func _headset_pose() -> void:
	var start: Node = _new_start({"Preview3D": true, "MinimumSeconds": 60.0})
	await _wait(0.5)
	var camera: XRCamera3D = start.get_node("XROrigin3D/XRCamera3D")
	_check(camera.position.is_equal_approx(Vector3(0, 1.6, 0)),
		"the 3D start is checked with a normal camera at 1.6 m")
	_check(not start.IsHeadsetMode and start.get_node("StartWindow").visible == false,
		"the 3D preview shows the headset version without the window layer")
	var title: Label3D = start.get_node("TitlePanel/Title3D")
	var version_label: Label3D = start.get_node("TitlePanel/Version3D")
	var floor_mesh: MeshInstance3D = start.get_node("Floor")
	var floor_material := floor_mesh.material_override as ShaderMaterial
	_check(floor_mesh.visible and floor_material != null, "the headset floor is a shader")
	if floor_material != null:
		var shader_code := floor_material.shader.code
		_check(shader_code.contains("fwidth") and shader_code.contains("fade_distance = 12.0"),
			"the floor shader uses screen derivatives and fades at 12 m")
	_check(floor_mesh.global_position.y == 0.0 and (floor_mesh.mesh as PlaneMesh).size.x >= 24.0,
		"the floor is a real floor at floor height in all directions")
	var expected_version := "v" + str(ProjectSettings.get_setting("application/config/version", ""))
	_check(title.text == "XRCade" and version_label.text == expected_version, "the 3D title and version")
	var width := title.get_aabb().size.x
	_check(width > 0.9 and width < 1.1, "the title is about 1 m wide (%.2f m)" % width)
	_check(title.font is FontVariation and (title.font as FontVariation).base_font.resource_path.ends_with("SairaSemiCondensed-SemiBold.ttf"),
		"the 3D title uses the project's Saira title face")
	_check(title.billboard == BaseMaterial3D.BILLBOARD_DISABLED, "the 3D title is not billboarded")

	var panel: Node3D = start.get_node("TitlePanel")
	_check(panel.global_position.distance_to(Vector3(0, 1.55, -2.5)) < 0.001,
		"the title stands 2.5 m ahead at 1.55 m by default: %s" % panel.global_position)

	var tail := Vector3(1, 1.6, 2)
	start.SetInitialHeadPose(Transform3D(Basis(Vector3.UP, deg_to_rad(90.0)), tail))
	var expected := Vector3(-1.5, 1.55, 2.0)
	_check(panel.global_position.distance_to(expected) < 0.001,
		"2.5 m ahead at 1.55 m in the initial head direction: %s" % panel.global_position)
	var toward_head := (tail - panel.global_position)
	toward_head.y = 0
	toward_head = toward_head.normalized()
	_check(panel.global_transform.basis.z.dot(toward_head) > 0.999, "the title faces where the head looked at first")

	var frozen := panel.global_transform
	camera.position = Vector3(1.8, 1.7, 1.0)
	camera.rotation_degrees = Vector3(-10, 35, 0)
	await _wait(0.25)
	_check(panel.global_transform.is_equal_approx(frozen), "the title stays still in the room, not stuck to the head")
	await _until(func() -> bool: return start.MainLoaded and start.MainFramesDrawn >= 3, 3.0)
	await _release_scene()
