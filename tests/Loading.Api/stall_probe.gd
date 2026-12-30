extends SceneTree
## Measures frame stalls while loading and changing rooms, cabinets and avatars.
## Needs a window (no headset). Run from the project folder with a scratch APPDATA:
##   godot --xr-mode off --audio-driver Dummy --path . --script res://tests/Loading.Api/stall_probe.gd -- --world=arcade --cabinets=washer,ring --out=build/loading/before.txt
## Logs every frame longer than 14 ms with the running step, and measures the parts of a load
## (resource load, Instantiate, AddChild+_Ready per script, first draw, free) on fresh copies.

const THRESHOLD_MS := 14.0
const IDLE := "idle"

var _failed := 0
var _step := IDLE
var _last_usec := 0
var _frames := {}       # step -> {max, over14, over20, count}
var _lines: PackedStringArray = []
var _out_path := ""
var _main: Node
var _menu: Node3D
var _panel: Control
var _worlds: Node3D
var _cabinet_root: Node3D
var _api: Node
var _player: Node
var _camera: Camera3D
var _tracking_nodes := false
var _node_records: Array = []
var _last_event_usec := 0
var _idle_baseline := 1.0


func _initialize() -> void:
	_run.call_deferred()


func _check(ok: bool, what: String) -> void:
	if not ok:
		_failed += 1
		print("FAIL  ", what)


func _on_frame() -> void:
	var now := Time.get_ticks_usec()
	if _last_usec > 0:
		var ms := (now - _last_usec) / 1000.0
		if not _frames.has(_step):
			_frames[_step] = {"max": 0.0, "over14": 0, "over20": 0, "count": 0}
		var entry: Dictionary = _frames[_step]
		entry["max"] = maxf(entry["max"], ms)
		entry["over14"] += 1 if ms > THRESHOLD_MS else 0
		entry["over20"] += 1 if ms > 20.0 else 0
		entry["count"] += 1
		if ms > THRESHOLD_MS:
			var line := "FRAME %6.1f ms  %s" % [ms, _step]
			_lines.append(line)
			print(line)
	_last_usec = now


func _set_step(name: String) -> void:
	_step = name


func _wait(seconds: float) -> void:
	var old := _step
	_step = IDLE
	await create_timer(seconds).timeout
	_step = old


func _idle(seconds: float) -> void:
	var old := _step
	_step = IDLE
	await create_timer(seconds).timeout
	_step = old


func _until(condition: Callable, seconds: float) -> bool:
	var started := Time.get_ticks_msec()
	while Time.get_ticks_msec() - started < int(seconds * 1000.0):
		if condition.call():
			return true
		await process_frame
	return condition.call()


func _control(name: String) -> Control:
	for node in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and (node.accessibility_name == name or node is Button and node.text == name):
			return node
	return null


func _card(name: String) -> Button:
	for node in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and node is Button and node.accessibility_name == name and node.custom_minimum_size.y > 200:
			return node
	return null


func _open(tab: String) -> void:
	var at: int = _panel.TabTitles.find(tab)
	_check(at >= 0, "tab '%s'" % tab)
	if at >= 0:
		_panel.SelectTab(at)
	await _idle(0.25)


func _run() -> void:
	for arg in OS.get_cmdline_user_args():
		if arg.begins_with("--out="):
			_out_path = arg.trim_prefix("--out=")
	DisplayServer.window_set_vsync_mode(DisplayServer.VSYNC_DISABLED)
	Engine.max_fps = 0
	process_frame.connect(_on_frame)
	node_added.connect(_on_node_added)
	create_timer(180).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	await process_frame
	await process_frame
	_idle_baseline = await _measure_idle()
	print("baseline idle frame: %.2f ms" % _idle_baseline)
	await _start()
	await _rooms()
	await _cabinet_changes()
	await _avatars()
	await _split()
	_report()
	quit(_failed)


func _measure_idle() -> float:
	var samples: Array[float] = []
	var last := Time.get_ticks_usec()
	for i in 30:
		await process_frame
		var now := Time.get_ticks_usec()
		samples.append((now - last) / 1000.0)
		last = now
	samples.sort()
	return samples[samples.size() / 2]


func _start() -> void:
	_set_step("start")
	var start: Node = load("res://Scenes/Start/start.tscn").instantiate()
	root.add_child(start)
	current_scene = start
	var loaded := await _until(func() -> bool:
		return (not is_instance_valid(start)) and current_scene != null and current_scene.name == "Main",
		25.0)
	_check(loaded, "start screen ended with main as current scene")
	_main = current_scene
	if _main == null:
		return
	_menu = _main.get_node("SceneRoot/SettingsPanel")
	_panel = _menu.get_node("Viewport/SettingsPanel")
	_worlds = _main.get_node("SceneRoot/WorldRoot")
	_cabinet_root = _main.get_node("SceneRoot/CabinetRoot")
	_api = root.get_node("XRCade")
	_player = _main.get_node("PlayerAvatar")
	_camera = _main.get_node("XROrigin3D/XRCamera3D")
	var ready := await _until(func() -> bool:
		return _worlds.get_child_count() > 0 and _api.GetCabinet("washer") != null and _api.GetCabinet("ring") != null,
		25.0)
	_check(ready, "room and both cabinets arrived")
	_step = "start"
	await create_timer(1.0).timeout


func _rooms() -> void:
	_open("Room / Rooms")
	var rooms := [["arcade", "arcade_room.tscn"], ["midnight", "midnight_grid.tscn"], ["plain", "plain_floor.tscn"]]
	for pass_index in [1, 2]:
		for pair in [["Midnight grid", "midnight"], ["Arcade room", "arcade"], ["Plain floor", "plain"], ["Arcade room", "arcade"]]:
			var label: String = pair[0]
			var id: String = pair[1]
			var expected := ""
			for room in rooms:
				if room[0] == id:
					expected = room[1]
			await _open("Room / Rooms")
			var step_name := "room->%s (%d)" % [id, pass_index]
			_set_step(step_name)
			var button := _control(label) as Button
			_check(button != null and not button.disabled, "room button '%s'" % label)
			if button == null:
				continue
			button.pressed.emit()
			var swapped := await _until(func() -> bool:
				if _worlds.get_child_count() == 0:
					return false
				var last: Node = _worlds.get_child(_worlds.get_child_count() - 1)
				return String(last.scene_file_path).ends_with(expected) and not _cabinet_root.IsBusy,
				20.0)
			_check(swapped, "room became %s" % id)
			await create_timer(0.6).timeout
			_step = IDLE
			await _idle(0.15)


func _cabinet_changes() -> void:
	# Plain floor has no spots, so the chooser is the row of check boxes.
	await _open("Room / Rooms")
	_set_step("room->plain (prep)")
	(_control("Plain floor") as Button).pressed.emit()
	await _until(func() -> bool:
		return _worlds.get_child_count() > 0 and String(_worlds.get_child(_worlds.get_child_count() - 1).scene_file_path).ends_with("plain_floor.tscn") and not _cabinet_root.IsBusy, 20.0)
	await _idle(0.5)
	_set_step(IDLE)
	await _open("Cabinets")
	for pass_index in [1, 2]:
		await _cabinet_change("remove washer (%d)" % pass_index, [["MaiDXR", false]], ["ring"])
		await _cabinet_change("add washer (%d)" % pass_index, [["MaiDXR", true]], ["ring", "washer"])
		await _cabinet_change("remove ring (%d)" % pass_index, [["WACVR", false]], ["washer"])
		await _cabinet_change("replace washer->ring (%d)" % pass_index, [["MaiDXR", false], ["WACVR", true]], ["ring"])
		await _cabinet_change("replace ring->washer (%d)" % pass_index, [["WACVR", false], ["MaiDXR", true]], ["washer"])
		await _cabinet_change("add ring (%d)" % pass_index, [["WACVR", true]], ["ring", "washer"])


func _cabinet_change(step_name: String, presses: Array, expected: Array) -> void:
	await _open("Cabinets")
	_set_step(step_name)
	for item in presses:
		var card := _card(item[0])
		_check(card != null and not card.disabled, "card '%s'" % item[0])
		if card != null:
			card.button_pressed = item[1]
	var apply := _control("Update room") as Button
	_check(apply != null and not apply.disabled, "Update room for %s" % step_name)
	if apply == null or apply.disabled:
		return
	apply.pressed.emit()
	var wanted := PackedStringArray(expected)
	var done := await _until(func() -> bool:
		if _cabinet_root.IsBusy:
			return false
		var ids: PackedStringArray = _api.GetCabinetIds()
		var sorted := Array(ids)
		sorted.sort()
		var target := Array(wanted)
		target.sort()
		return sorted == target, 20.0)
	_check(done, "cabinets became %s" % [expected])
	await create_timer(0.55).timeout
	_step = IDLE
	await _idle(0.15)


func _avatars() -> void:
	await _open("Player / Avatar")
	for pass_index in [1, 2]:
		await _avatar_change("Probe A", "avatar A (%d)" % pass_index)
		await _avatar_change("Probe B", "avatar B (%d)" % pass_index)


func _avatar_change(name: String, step_name: String) -> void:
	await _open("Player / Avatar")
	_set_step(step_name)
	var before: Node3D = _player.Model as Node3D
	var before_id: int = before.get_instance_id() if before != null else 0
	var card := _card(name)
	_check(card != null and not card.disabled, "avatar card '%s'" % name)
	if card == null:
		return
	card.button_pressed = true
	var done := await _until(func() -> bool:
		if _player.IsLoading:
			return false
		var model: Node3D = _player.Model as Node3D
		return model != null and model.get_instance_id() != before_id and model.is_visible_in_tree(), 20.0)
	_check(done, "avatar %s is shown" % name)
	await create_timer(0.6).timeout
	_step = IDLE
	await _idle(0.15)


func _split() -> void:
	_set_step("split")
	if _main == null:
		return
	# The real cabinets share serial ports and settings pages; take them out while adding fresh copies.
	var parked: Array = []
	var cabinet_root := _main.get_node("SceneRoot/CabinetRoot")
	for cabinet in cabinet_root.get_children():
		if cabinet.name in ["WasherCab", "RingCab"]:
			cabinet_root.remove_child(cabinet)
			parked.append([cabinet_root, cabinet])
	var saved_camera := _camera.global_transform
	_camera.global_transform = Transform3D(Basis.IDENTITY, Vector3(0, 1.6, 0))
	_camera.current = true
	var scenes := [
		["room arcade", "res://Scenes/Worlds/arcade_room.tscn", Vector3.ZERO],
		["room midnight", "res://Scenes/Worlds/midnight_grid.tscn", Vector3.ZERO],
		["room plain", "res://Scenes/Worlds/plain_floor.tscn", Vector3.ZERO],
		["cabinet washer", "res://mods/washer/washer_cab.tscn", Vector3(0, 0, -2.5)],
		["cabinet ring", "res://mods/ring/ring_cab.tscn", Vector3(0, 0, -2.5)],
	]
	for item in scenes:
		var label: String = item[0]
		var path: String = item[1]
		if not ResourceLoader.exists(path):
			continue
		await _split_one(label, path, item[2])
	_camera.global_transform = saved_camera
	for pair in parked:
		pair[0].add_child(pair[1])


func _split_one(label: String, path: String, at: Vector3) -> void:
	# Cold resource load, ignoring the cache.
	var t0 := Time.get_ticks_usec()
	var scene := ResourceLoader.load(path, "", ResourceLoader.CACHE_MODE_IGNORE) as PackedScene
	var load_ms := (Time.get_ticks_usec() - t0) / 1000.0
	if scene == null:
		_lines.append("SPLIT %s missing" % label)
		return
	t0 = Time.get_ticks_usec()
	var instance: Node3D = scene.instantiate()
	var instantiate_ms := (Time.get_ticks_usec() - t0) / 1000.0
	var holder := Node3D.new()
	holder.position = at
	root.add_child(holder)
	_node_records.clear()
	_tracking_nodes = true
	t0 = Time.get_ticks_usec()
	_last_event_usec = t0
	holder.add_child(instance)
	var add_ms := (Time.get_ticks_usec() - t0) / 1000.0
	_tracking_nodes = false
	var per_script := _ready_breakdown(add_ms)
	# First frames after it becomes visible.
	await process_frame
	var first_max := 0.0
	var last := Time.get_ticks_usec()
	for i in 6:
		await process_frame
		var now := Time.get_ticks_usec()
		first_max = maxf(first_max, (now - last) / 1000.0)
		last = now
	await RenderingServer.frame_post_draw
	var first_ms := maxf(0.0, first_max - _idle_baseline)
	var free_clock := Time.get_ticks_usec()
	holder.queue_free()
	var last_free := free_clock
	var free_max := 0.0
	while is_instance_valid(holder):
		await process_frame
		var now := Time.get_ticks_usec()
		free_max = maxf(free_max, (now - last_free) / 1000.0)
		last_free = now
	var free_ms := (Time.get_ticks_usec() - free_clock) / 1000.0
	var line := "SPLIT %s load=%.1f instantiate=%.1f add+ready=%.1f first_draw=%.1f free=%.1f (wall %.1f, frame max %.1f)" % [
		label, load_ms, instantiate_ms, add_ms, first_ms, free_ms, free_ms, free_max]
	_lines.append(line)
	print(line)
	for part in per_script:
		var pline := "  READY %s %.1f ms" % [part[0], part[1]]
		_lines.append(pline)
		print(pline)


func _on_node_added(node: Node) -> void:
	if not _tracking_nodes:
		return
	_last_event_usec = Time.get_ticks_usec()
	var record := {"node": node, "own": 0.0}
	_node_records.append(record)
	node.ready.connect(func() -> void:
		var now := Time.get_ticks_usec()
		record["own"] = (now - _last_event_usec) / 1000.0
		_last_event_usec = now)


func _ready_breakdown(add_ms: float) -> Array:
	var totals := {}
	for record in _node_records:
		if record["own"] <= 0.0:
			continue
		var node: Node = record["node"]
		var script: Script = node.get_script() as Script
		var key: String = script.resource_path.get_file() if script != null else node.get_class()
		totals[key] = totals.get(key, 0.0) + record["own"]
	var parts: Array = []
	for key in totals:
		if totals[key] >= 0.3:
			parts.append([key, totals[key]])
	parts.sort_custom(func(a, b) -> bool: return a[1] > b[1])
	return parts.slice(0, 8)


func _report() -> void:
	print("===== SUMMARY =====")
	_lines.append("===== SUMMARY =====")
	for step in _frames:
		if step == IDLE:
			continue
		var entry: Dictionary = _frames[step]
		var line := "STEP %-32s max=%6.1f ms  over14=%3d  over20=%3d  frames=%3d" % [
			step, entry["max"], entry["over14"], entry["over20"], entry["count"]]
		print(line)
		_lines.append(line)
	print("===== RESULT %s =====" % ("PASS" if _failed == 0 else "FAILED %d" % _failed))
	if _out_path.length() > 0:
		var file := FileAccess.open(_out_path, FileAccess.WRITE)
		if file != null:
			file.store_string("\n".join(_lines) + "\n")
			file.close()
