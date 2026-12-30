extends SceneTree
## Walking away from a cabinet pauses its game and coming back continues it, with a real program standing in for
## the game. Takes about 80 seconds, because a game is left alone in its first minute. Run with an empty settings
## folder as APPDATA:
##   godot --headless --xr-mode off --audio-driver Dummy --path . --script res://tests/Pause.Api/pause_test.gd -- --world=arcade --cabinets=washer,ring
## PAUSE_CABINET=ring tries WACVR instead of MaiDXR.
## With SHOT_OUT set to a folder and a window it also writes a picture of the paused cabinet there.

const FRONT := 0.55
# Main screens of each cabinet.
const SCREENS := {"washer": 2, "ring": 1}

var _failed := 0
var _id := "washer"
var _cabinet: Node3D
var _origin: Node3D
var _head: Node3D
var _game := 0


func _initialize() -> void:
	_run.call_deferred()


func _check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	_failed += 0 if ok else 1


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _finish(code: int) -> void:
	if _game > 0:
		OS.kill(_game)
	quit(code)


func _stand(metres: float) -> void:
	var spot: Vector3 = _cabinet.global_transform.orthonormalized() * Vector3(0, 0, FRONT + metres)
	var offset := spot - _head.global_position
	offset.y = 0
	_origin.global_position += offset


func _control(panel: Control, name: String) -> Control:
	for node in panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and node.accessibility_name == name and (node is BaseButton or node is Range):
			return node
	return null


func _signs() -> int:
	return _cabinet.find_children("PauseSign*", "Label3D", true, false).filter(
		func(sign: Node) -> bool: return not sign.is_queued_for_deletion()).size()


func _until_signs(count: int, seconds: float) -> bool:
	var end := Time.get_ticks_msec() + int(seconds * 1000)
	while Time.get_ticks_msec() < end:
		if _signs() == count:
			return true
		await process_frame
	return false


## The program writes five lines a second, a stopped one none.
func _log_size(path: String) -> int:
	var file := FileAccess.open(path, FileAccess.READ)
	return file.get_length() if file else -1


func _run() -> void:
	if not FileAccess.file_exists("res://mods/washer/manifest.json") or not FileAccess.file_exists("res://mods/ring/manifest.json"):
		print("SKIPPED: needs MaiDXR and WACVR in mods/")
		quit()
		return
	create_timer(105).timeout.connect(func() -> void: print("FAIL  timed out"); _finish(1))
	if OS.has_environment("PAUSE_CABINET"):
		_id = OS.get_environment("PAUSE_CABINET")
	var log_path := OS.get_user_data_dir() + "/pause_game.log"
	_game = OS.create_process("powershell.exe", ["-NoProfile", "-Command",
		"while ($true) { Add-Content -LiteralPath '%s' -Value x; Start-Sleep -Milliseconds 200 }" % log_path])
	var started := Time.get_ticks_msec()
	_check(_game > 0, "the program that stands in for the game runs")

	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(main)
	current_scene = main
	_origin = main.get_node("XROrigin3D")
	_head = _origin.get_node("XRCamera3D")
	await _wait(1.0)
	_cabinet = root.get_node("XRCade").GetCabinet(_id)
	var capture: Node
	for node in _cabinet.find_children("*", "Node", true, false):
		if node.has_signal("frame_received") and "pid" in node:
			capture = node
			break
	capture.set_process(false)
	capture.pid = _game
	# The screens show the game only while frames arrive.
	var frames := Timer.new()
	frames.timeout.connect(func() -> void: capture.emit_signal("frame_received"))
	root.add_child(frames)
	frames.start(0.5)
	var panel: Control = main.get_node("SceneRoot/SettingsPanel/Viewport/SettingsPanel")
	panel.SelectTab(panel.TabTitles.find("Sound"))
	await _wait(0.3)

	(_control(panel, "Pause games you walk away from (experimental)") as BaseButton).button_pressed = true
	await _wait(0.3)
	(_control(panel, "Pause after") as Range).value = 5
	_stand(9.0)
	_check(not await _until_signs(SCREENS[_id], 58.0 - (Time.get_ticks_msec() - started) / 1000.0), "a game is left alone in its first minute")
	_check(await _until_signs(SCREENS[_id], 8.0), "paused after it, with a sign on each main screen")
	frames.stop()
	_check(_cabinet.find_children("PauseDim*", "MeshInstance3D", true, false).size() >= SCREENS[_id], "the picture is dimmed")
	await _wait(1.0)
	var size := _log_size(log_path)
	if DisplayServer.get_name() != "headless" and OS.has_environment("SHOT_OUT"):
		await _shoot()
	await _wait(5.5)
	_check(size > 0 and _log_size(log_path) == size, "the program stands still")
	_check(_signs() == SCREENS[_id], "the signs stay")

	_stand(0.5)
	frames.start(0.5)
	_check(await _until_signs(0, 0.5), "continued at once on coming back")
	await _wait(1.0)
	_check(_log_size(log_path) > size, "the program runs again")
	_stand(9.0)
	_check(await _until_signs(SCREENS[_id], 12.0), "paused again after walking away again")
	(_control(panel, "Pause games you walk away from (experimental)") as BaseButton).button_pressed = false
	_check(await _until_signs(0, 0.5), "continued at once when the setting is turned off")
	print("PASS" if _failed == 0 else "FAILED: %d" % _failed)
	_finish(_failed)


func _shoot() -> void:
	var camera := Camera3D.new()
	root.add_child(camera)
	var pose: Transform3D = _cabinet.global_transform.orthonormalized()
	camera.look_at_from_position(pose * Vector3(0.5, 1.5, 2.2), pose * Vector3(0, 1.2, 0))
	camera.current = true
	await _wait(0.5)
	root.get_texture().get_image().save_png(OS.get_environment("SHOT_OUT") + "/paused_%s.png" % _id)
	camera.queue_free()
	_head.current = true
