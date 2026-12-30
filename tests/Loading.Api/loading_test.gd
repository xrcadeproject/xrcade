extends SceneTree
## Background loading: signs, room fade, cabinet and avatar changes, signal order, newest wins,
## failure keeping the old state, and 50 changes without leaked nodes.
## Run headless from the project folder with a scratch APPDATA (see build/brief-loading.md):
##   godot --headless --xr-mode off --audio-driver Dummy --path . --script res://tests/Loading.Api/loading_test.gd -- --world=arcade --cabinets=washer,ring

const MAIN := "res://Scenes/Main/main.tscn"
const BROKEN_HASH := "0000000000000000000000000000000000000000000000000000000000000001"

var _failed := 0
var _events: Array = []
var _main: Node
var _world: Node3D
var _cabinets: Node3D
var _panel: Control
var _api: Node
var _player: Node3D


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	create_timer(120).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	await _sign_timing()
	await _fade_timing()
	await _main_scene()
	print("loading: %s" % ("all checks passed" if _failed == 0 else "%d checks FAILED" % _failed))
	quit(_failed)


func _check(ok: bool, what: String) -> void:
	if not ok:
		_failed += 1
		print("FAIL  ", what)


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _until(condition: Callable, seconds: float) -> bool:
	var started := Time.get_ticks_msec()
	while Time.get_ticks_msec() - started < int(seconds * 1000.0):
		if condition.call():
			return true
		await process_frame
	return condition.call()


## The menu builds its pages and old nodes are freed over many frames.
func _settled_nodes() -> void:
	var last := -1.0
	for i in 20:
		await _wait(0.4)
		var now: float = Performance.get_monitor(Performance.OBJECT_NODE_COUNT)
		if now == last:
			return
		last = now


func _control(name: String) -> Control:
	for node in _panel.find_children("*", "Control", true, false):
		if not node.is_visible_in_tree():
			continue
		if node.accessibility_name == name or (node is Button and node.text == name):
			return node
	return null


func _card(name: String) -> Button:
	for node in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and node is Button and node.accessibility_name == name and node.custom_minimum_size.y > 200:
			return node
	return null


func _open(tab: String) -> void:
	var found := await _until(func() -> bool: return _panel.TabTitles.find(tab) >= 0, 8.0)
	_check(found, "tab '%s' exists" % tab)
	if found:
		_panel.SelectTab(_panel.TabTitles.find(tab))
	await process_frame
	await process_frame


func _count(name: String) -> int:
	return _events.filter(func(entry: String) -> bool: return entry == name).size()


func _index(name: String) -> int:
	return _events.find(name)


func _sorted_ids() -> Array:
	var ids := Array(_api.GetCabinetIds())
	ids.sort()
	return ids


func _sign_timing() -> void:
	var camera := Camera3D.new()
	camera.position = Vector3(0, 1.6, 2)
	root.add_child(camera)
	camera.current = true
	var sign: Node3D = load("res://Scripts/Loading/LoadingSign.cs").new()
	sign.position = Vector3(0, 1.2, 0)
	root.add_child(sign)
	await process_frame
	_check(is_equal_approx(sign.Width, 0.25), "cabinet sign is 0.25 m wide")
	_check(sign.AtCabinetPlace(Transform3D(Basis.IDENTITY, Vector3(1, 0, 2))).is_equal_approx(Vector3(1, 1.2, 2)),
		"cabinet sign stands 1.2 m high at its place")
	_check(not sign.Showing and not sign.Running, "sign is hidden before a job")

	var t0 := Time.get_ticks_usec()
	sign.Begin()
	_check(sign.Running and not sign.Showing, "sign waits at first")
	await _wait(0.12)
	_check(not sign.Showing, "sign is still hidden after 0.12 s")
	var shown := await _until(func() -> bool: return sign.Showing, 1.0)
	var shown_at := (Time.get_ticks_usec() - t0) / 1000000.0
	_check(shown and shown_at >= 0.22 and shown_at <= 0.45, "sign appears after about 0.25 s (%.3f s)" % shown_at)
	var toward := (camera.global_position - sign.global_position).normalized()
	_check((-sign.global_basis.z).dot(toward) > 0.99, "sign faces the player")
	sign.End()
	await _wait(0.2)
	_check(sign.Showing, "sign stays at least 0.4 s once shown")
	await _wait(0.3)
	_check(not sign.Showing and not sign.Running, "sign goes away after its minimum time")

	sign.Begin()
	await _wait(0.32)
	_check(sign.Showing, "second job shows the sign again")
	camera.position = sign.global_position + Vector3.DOWN
	await process_frame
	await process_frame
	var below := (camera.global_position - sign.global_position).normalized()
	_check((-sign.global_basis.z).dot(below) > 0.99, "sign faces the player from directly below")
	sign.HideNow()
	_check(not sign.Showing and not sign.Running, "failure hides the sign at once")

	sign.Begin()
	await _wait(0.05)
	sign.End()
	await _wait(0.3)
	_check(not sign.Showing, "a job shorter than 0.25 s never shows the sign")

	sign.queue_free()
	camera.queue_free()
	await process_frame


func _fade_timing() -> void:
	var camera := Camera3D.new()
	root.add_child(camera)
	camera.position = Vector3(0, 1.6, 1)
	camera.current = true
	var fade: Node3D = load("res://Scripts/Loading/RoomFade.cs").new()
	root.add_child(fade)
	await process_frame
	var colour: Color = fade.FadeColor
	_check(absf(colour.r - 0.1216) < 0.01 and absf(colour.r - colour.g) < 0.01 and absf(colour.g - colour.b) < 0.01,
		"fade is the start screen's dark grey")

	var t0 := Time.get_ticks_usec()
	fade.FadeOut()
	await _wait(0.05)
	_check(fade.IsActive and fade.IsFadingOut and not fade.IsOpaque, "fade out starts")
	var opaque := await _until(func() -> bool: return fade.IsOpaque, 1.0)
	var out_s := (Time.get_ticks_usec() - t0) / 1000000.0
	_check(opaque and out_s >= 0.12 and out_s <= 0.28, "fade out takes 0.15 s (%.3f s)" % out_s)
	_check(fade.WindowVisible and fade.EyeSphereVisible, "window and headset covers are shown")
	var eyes: Node = camera.find_child("FadeEyes", true, false)
	_check(eyes != null and eyes.get_parent() == camera, "the eye cover follows the head camera")

	var t1 := Time.get_ticks_usec()
	fade.FadeIn()
	await _wait(0.05)
	_check(fade.IsFadingIn and fade.IsActive, "fade in starts")
	var clear := await _until(func() -> bool: return not fade.IsActive, 1.0)
	var in_s := (Time.get_ticks_usec() - t1) / 1000000.0
	_check(clear and in_s >= 0.22 and in_s <= 0.4, "fade in takes 0.25 s (%.3f s)" % in_s)
	_check(not fade.WindowVisible and fade.Opacity < 0.01, "covers hide after the fade")

	fade.FadeOut()
	await _wait(0.05)
	fade.Reset()
	_check(not fade.IsActive and not fade.WindowVisible, "cancel resets the fade")
	fade.queue_free()
	camera.queue_free()
	await process_frame


func _make_broken_avatar() -> void:
	DirAccess.make_dir_recursive_absolute(ProjectSettings.globalize_path("user://avatars"))
	var bytes := PackedByteArray()
	bytes.resize(48)
	for i in bytes.size():
		bytes[i] = 65 + (i % 26)
	var file := FileAccess.open("user://avatars/%s.vrm" % BROKEN_HASH, FileAccess.WRITE)
	if file != null:
		file.store_buffer(bytes)
		file.close()
	var info := FileAccess.open("user://avatars/%s.json" % BROKEN_HASH, FileAccess.WRITE)
	if info != null:
		info.store_string('{"Hash":"%s","Name":"Broken","Author":"Test","License":"CC0"}' % BROKEN_HASH)
		info.close()


func _remove_broken_avatar() -> void:
	DirAccess.remove_absolute(ProjectSettings.globalize_path("user://avatars/%s.vrm" % BROKEN_HASH))
	DirAccess.remove_absolute(ProjectSettings.globalize_path("user://avatars/%s.json" % BROKEN_HASH))


func _connect_spots() -> void:
	if _world.get_child_count() == 0:
		return
	var room: Node = _world.get_child(_world.get_child_count() - 1)
	for node in room.find_children("*", "", true, false):
		if node.has_meta("loading_test_connected"):
			continue
		if node.has_signal("cabinet_arrived") and node.has_signal("cabinet_left"):
			node.set_meta("loading_test_connected", true)
			var spot := String(node.name)
			node.connect("cabinet_arrived", func(id: String) -> void: _events.append("spot_arrived:%s@%s" % [id, spot]))
			node.connect("cabinet_left", func(id: String) -> void: _events.append("spot_left:%s@%s" % [id, spot]))


func _main_scene() -> void:
	_make_broken_avatar()
	_api = root.get_node("XRCade")
	var states: Node = root.get_node("GameStates")
	states.connect("source_added", func(id: String) -> void: _events.append("state_added:" + id))
	states.connect("source_removed", func(id: String) -> void: _events.append("state_removed:" + id))
	_api.connect("cabinet_added", func(id: String) -> void: _events.append("api_added:" + id))
	_api.connect("cabinet_removed", func(id: String) -> void: _events.append("api_removed:" + id))
	_api.connect("room_changed", func(id: String) -> void: _events.append("room_changed:" + id))

	_main = load(MAIN).instantiate()
	_world = _main.get_node("SceneRoot/WorldRoot")
	_cabinets = _main.get_node("SceneRoot/CabinetRoot")
	_player = _main.get_node("PlayerAvatar")
	_world.connect("WorldLoaded", _on_world_loaded)
	_cabinets.connect("CabinetsLoaded", func() -> void: _events.append("cabinets_loaded"))
	root.add_child(_main)
	current_scene = _main
	_panel = _main.get_node("SceneRoot/SettingsPanel/Viewport/SettingsPanel")

	var settled := await _until(_initial_ready, 15.0)
	_check(settled, "room and both cabinets arrive")
	await _wait(0.55)
	_check(_count("cabinets_loaded") == 1, "CabinetsLoaded once for the first room (%d)" % _count("cabinets_loaded"))
	for id in ["washer", "ring"]:
		_check(_count("state_added:" + id) == 1, "GameStates source_added once for " + id)
		_check(_count("api_added:" + id) == 1, "cabinet_added once for " + id)
		_check(_index("state_added:" + id) < _index("api_added:" + id), "GameStates before cabinet_added for " + id)
		_check(_index("api_added:" + id) < _index("cabinets_loaded"), "cabinet_added before CabinetsLoaded for " + id)
	var arrived := _events.filter(func(entry: String) -> bool: return entry.begins_with("spot_arrived:"))
	_check(arrived.size() == 2, "two cabinets arrived in spots (%s)" % [arrived])
	_check(arrived.all(func(entry: String) -> bool: return _index(entry) < _index("cabinets_loaded")),
		"spot arrival before CabinetsLoaded")
	await _check_no_showing_signs("after the first load")

	# ---- arcade: remove and add a cabinet beside the one that stays ----
	var washer_node: Node = _api.GetCabinet("washer")
	var ring_node: Node = _api.GetCabinet("ring")
	_check(washer_node != null and ring_node != null, "both cabinets are in the API")
	await _open("Cabinets")
	var right := _spot_button("right")
	_check(right != null, "right spot button")
	if right != null:
		right.pressed.emit()
		await process_frame
		var empty := _control("Empty spot")
		_check(empty != null, "Empty spot button")
		if empty != null:
			empty.pressed.emit()
			await process_frame
			var apply := _control("Update room")
			_check(apply != null and not apply.disabled, "Update room after emptying the spot")
			_events.clear()
			if apply != null:
				apply.pressed.emit()
				_check(_cabinets.IsBusy, "cabinet removal is a job")
				await _wait_settled(["washer"])
				_check(_events.count("cabinets_loaded") == 1, "CabinetsLoaded once on removal (%s)" % [_events])
				_check(_index("api_removed:ring") >= 0 and _index("state_removed:ring") >= 0
					and _index("api_removed:ring") < _index("state_removed:ring")
					and _index("state_removed:ring") < _index("cabinets_loaded"),
					"removal order: cabinet_removed, GameStates, CabinetsLoaded (%s)" % [_events])
				_check(_events.any(func(entry: String) -> bool: return entry.begins_with("spot_left:")),
					"spot_left before CabinetsLoaded")
				_check(_api.GetCabinet("washer") == washer_node, "the staying cabinet is not reloaded")
				_check(_api.GetCabinet("ring") == null, "the removed cabinet is gone")

	# ---- add it back in the same spot ----
	await _open("Cabinets")
	right = _spot_button("right")
	if right != null:
		right.pressed.emit()
		await process_frame
		var card := _card("WACVR")
		_check(card != null and not card.disabled, "WACVR card")
		if card != null:
			card.button_pressed = true
			await process_frame
			var apply := _control("Update room")
			_check(apply != null and not apply.disabled, "Update room after choosing WACVR")
			if apply != null:
				_events.clear()
				apply.pressed.emit()
				var chosen := _card("WACVR")
				_check(chosen != null and chosen.IsLoading and chosen.disabled,
					"the chosen card shows a loading ring and is disabled")
				await _wait_settled(["washer", "ring"])
				_check(_events.count("cabinets_loaded") == 1, "CabinetsLoaded once on add (%s)" % [_events])
				_check(_index("state_added:ring") >= 0 and _index("api_added:ring") >= 0
					and _index("state_added:ring") < _index("api_added:ring")
					and _index("api_added:ring") < _index("cabinets_loaded"),
					"add order: GameStates, cabinet_added, CabinetsLoaded (%s)" % [_events])
				var arrived_again := _events.filter(func(entry: String) -> bool: return entry.begins_with("spot_arrived:ring@"))
				_check(arrived_again.size() == 1 and _index(arrived_again[0]) < _index("cabinets_loaded"),
					"spot arrival before CabinetsLoaded on add (%s)" % [_events])
				_check(_api.GetCabinet("washer") == washer_node, "the staying cabinet is still the same node")
				var ring_again: Node = _api.GetCabinet("ring")

				# ---- a new cabinet choice while loading: it follows when the running change is done ----
				await _open("Cabinets")
				right = _spot_button("right")
				if right != null:
					right.pressed.emit()
					await process_frame
					var empty_again := _control("Empty spot")
					if empty_again != null:
						empty_again.pressed.emit()
						await process_frame
						var first_apply := _control("Update room")
						if first_apply != null:
							_events.clear()
							first_apply.pressed.emit()
							_check(_cabinets.IsBusy, "first choice starts a job")
							var left := _spot_button("left")
							if left != null:
								left.pressed.emit()
								var card_again := _card("WACVR")
								_check(card_again != null and not card_again.disabled, "another cabinet card stays usable")
								if card_again != null:
									card_again.button_pressed = true
									_check(card_again.IsLoading and card_again.disabled,
										"a card pressed while loading shows a ring and is disabled")
									var second_apply := _control("Update room")
									if second_apply != null and not second_apply.disabled:
										second_apply.pressed.emit()
										await _wait_settled(["washer", "ring"])
										_check(_api.GetSpotOf("ring") == "left", "the newest choice put the ring in the left spot")
										_check(_events.count("cabinets_loaded") == 2,
											"newest choice: one change after the other (%s)" % [_events])
										_check(_events.count("api_removed:ring") == _events.count("api_added:ring"),
											"newest choice: one cabinet, one arrival (%s)" % [_events])
										_check(_api.GetCabinet("washer") == washer_node and _api.GetCabinet("ring") != null,
											"newest choice: the staying cabinet is not reloaded")

	# ---- a new room choice while loading: the newest wins ----
	await _open("Room / Rooms")
	var midnight := _control("Midnight grid")
	var plain := _control("Plain floor")
	_check(midnight != null and plain != null, "room cards")
	_events.clear()
	if midnight != null and plain != null:
		midnight.pressed.emit()
		plain.pressed.emit()
		var chosen_room := _control("Plain floor")
		_check(chosen_room != null and chosen_room.IsLoading and chosen_room.disabled,
			"the chosen room card shows a loading ring and is disabled")
		var saw_fade := await _until(_fade_showing, 4.0)
		_check(saw_fade, "room change fades in the window and for the eyes")
		var plain_room := await _until(_plain_room_ready, 8.0)
		_check(plain_room, "the newest room choice (plain floor) is loaded")
		var fx := root.get_node_or_null("XRCade/LoadingFx")
		var room_fade := fx.get_node_or_null("RoomFade") if fx != null else null
		if room_fade != null:
			await _until(func() -> bool: return not room_fade.IsActive, 3.0)
			_check(not room_fade.IsActive and not room_fade.WindowVisible, "the room fade ends and stops covering menus")
		_check(_count("room_changed:plain") == 1 and _count("world_loaded:plain") == 1,
			"only the newest room loaded (%s)" % [_events])
		_check(_count("room_changed:midnight") == 0 and _count("world_loaded:midnight") == 0,
			"the replaced room never loaded (%s)" % [_events])
		_check(_index("world_loaded:plain") < _index("room_changed:plain"), "WorldLoaded before RoomChanged")
		_check(_api.GetCabinet("washer") == washer_node, "room change keeps the cabinets")

	# ---- plain room: newest wins and 50 changes ----
	await _open("Cabinets")
	await _wait(0.1)
	await _settled_nodes()
	var before_nodes: float = Performance.get_monitor(Performance.OBJECT_NODE_COUNT)
	var before_orphans: float = Performance.get_monitor(Performance.OBJECT_ORPHAN_NODE_COUNT)
	_check(Array(_api.GetCabinetIds()).size() == 2, "two cabinets in the plain room")

	# 50 changes: removal and addition alternating.
	var changes := 0
	for i in 50:
		await _open("Cabinets")
		var card := _card("WACVR")
		var apply := _control("Update room")
		if card == null or apply == null:
			break
		card.button_pressed = not card.button_pressed
		await process_frame
		apply = _control("Update room")
		if apply == null or apply.disabled:
			break
		var want_ring: bool = card.button_pressed if is_instance_valid(card) else true
		apply.pressed.emit()
		var expected: Array = ["washer"]
		if want_ring:
			expected = ["washer", "ring"]
		if await _wait_settled(expected):
			changes += 1
	_check(changes == 50, "50 cabinet changes completed (%d)" % changes)
	await _settled_nodes()
	var after_nodes: float = Performance.get_monitor(Performance.OBJECT_NODE_COUNT)
	var after_orphans: float = Performance.get_monitor(Performance.OBJECT_ORPHAN_NODE_COUNT)
	_check(after_orphans <= before_orphans, "no orphan nodes after 50 changes (%d -> %d)" % [before_orphans, after_orphans])
	_check(after_nodes <= before_nodes + 120, "no leaked nodes after 50 changes (%d -> %d)" % [before_nodes, after_nodes])

	# ---- avatar: failure keeps the old figure, a newer choice cancels the load ----
	await _open("Player / Avatar")
	await _until(func() -> bool: return _card("Broken") != null, 10.0)
	var broken := _card("Broken")
	_check(broken != null, "the test avatar card is listed")
	if broken != null:
		var old_model: Object = _player.Model
		broken.button_pressed = true
		var failed := await _until(func() -> bool: return not _player.IsLoading and _player.LastError.length() > 0, 5.0)
		_check(failed, "a broken avatar reports its error")
		_check(_player.Model == old_model, "a failed avatar keeps the old figure")
		var avatar_sign: Node = _player.get_node_or_null("AvatarSign")
		_check(avatar_sign != null and not avatar_sign.Showing, "the avatar sign goes away on failure")
		await _wait(0.1)
		var error_card := _card("Broken")
		var note := ""
		if error_card != null:
			for label in error_card.find_children("*", "Label", true, false):
				if label.is_visible_in_tree() and label.text != "Broken" and label.text.length() > 0:
					note = label.text
		_check(note.length() > 0, "the panel shows the reason")

		# Choosing a figure while the broken avatar is still loading cancels it.
		broken = _card("Broken")
		if broken != null:
			broken.button_pressed = false
			broken.button_pressed = true
			var figure := _figure_card()
			_check(figure != null, "a built-in figure card")
			if figure != null:
				figure.pressed.emit()
				await _wait(0.3)
				_check(not _player.IsLoading and _player.LastError == "" and _player.Model == null,
					"a newer avatar choice cancels the pending load")
	_remove_broken_avatar()

	await process_frame
	var end_orphans: float = Performance.get_monitor(Performance.OBJECT_ORPHAN_NODE_COUNT)
	_check(end_orphans <= before_orphans, "no orphan nodes at the end (%d -> %d)" % [before_orphans, end_orphans])


func _spot_button(prefix: String) -> Button:
	for node in _panel.find_children("*", "Button", true, false):
		if node.is_visible_in_tree() and node.text.to_lower().begins_with(prefix + "\n"):
			return node
	return null


func _figure_card() -> Button:
	for node in _panel.find_children("*", "Button", true, false):
		if node.is_visible_in_tree() and node is Button and node.accessibility_name == "Classic" and node.custom_minimum_size.y > 200:
			return node
	return null


func _wait_settled(expected: Array) -> bool:
	var wanted := expected.duplicate()
	wanted.sort()
	var settled := await _until(func() -> bool: return not _cabinets.IsBusy and _sorted_ids() == wanted, 10.0)
	if settled:
		await process_frame
		await process_frame
	return settled


func _check_no_showing_signs(when: String) -> void:
	var fx := root.get_node_or_null("XRCade/LoadingFx")
	if fx == null:
		return
	for node in fx.find_children("*", "Node3D", true, false):
		var script: Script = node.get_script() as Script
		if script != null and script.resource_path.ends_with("LoadingSign.cs"):
			_check(not node.Showing, "no sign is shown " + when)


func _on_world_loaded(id: String) -> void:
	_events.append("world_loaded:" + id)
	_connect_spots()


func _initial_ready() -> bool:
	if _world.get_child_count() == 0 or _world.IsLoading or _cabinets.IsBusy:
		return false
	return _api.GetCabinet("washer") != null and _api.GetCabinet("ring") != null


func _fade_showing() -> bool:
	var fx := root.get_node_or_null("XRCade/LoadingFx")
	if fx == null:
		return false
	var room_fade := fx.get_node_or_null("RoomFade")
	return room_fade != null and room_fade.IsActive and room_fade.WindowVisible and room_fade.EyeSphereVisible


func _plain_room_ready() -> bool:
	if _world.get_child_count() == 0 or _world.IsLoading or _cabinets.IsBusy:
		return false
	var last: Node = _world.get_child(_world.get_child_count() - 1)
	return String(last.scene_file_path).ends_with("plain_floor.tscn")
