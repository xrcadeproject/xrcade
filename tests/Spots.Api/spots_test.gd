extends SceneTree
## Cabinets in the spots of a room: placement, a change of room, and what rooms and scripts see of it.
## Run from the project folder, with an empty settings folder as APPDATA:
##   godot --headless --xr-mode off --path . --script res://tests/Spots.Api/spots_test.gd -- --world=arcade --cabinets=washer,ring@left

var _failed := 0
var _events: Array = []
var _api: Node
var _states: Node
var _worlds: Node3D
var _cabinets: Node3D
var _head: Node3D
var _origin: Node3D


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	if not FileAccess.file_exists("res://mods/ring/manifest.json"):
		print("SKIPPED: needs WACVR in mods/ring")
		quit()
		return
	# A script error would otherwise leave the program running.
	create_timer(120).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	_api = root.get_node("XRCade")
	_states = root.get_node("GameStates")
	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(main)
	current_scene = main
	_worlds = main.get_node("SceneRoot/WorldRoot")
	_cabinets = main.get_node("SceneRoot/CabinetRoot")
	_origin = main.get_node("XROrigin3D")
	_head = _origin.get_node("XRCamera3D")
	await _until(func() -> bool: return not _cabinets.IsBusy and _at("washer", "middle") and _at("ring", "left"), 60.0)

	_check(_api.ApiVersion >= 2 and _api.Has("spots"), "ApiVersion and feature")
	_check(_api.GetSpotIds() == PackedStringArray(["middle", "right", "left"]), "GetSpotIds in scene order")
	_check(_at("washer", "middle") and _at("ring", "left"), "the command line names a spot, the other cabinet takes the first")
	_check(_api.GetSpot("nowhere") == null and _api.GetSpotOf("nobody") == "", "unknown ids")

	var middle: Node = _api.GetSpot("middle")
	var right: Node = _api.GetSpot("right")
	_check(middle.CabinetId == "washer" and middle.Cabinet == _api.GetCabinet("washer"), "the spot knows its cabinet")
	_check(right.CabinetId == "" and right.Cabinet == null and right.Phase == GamePhase.NotRunning, "an empty spot")
	var lamp := Node3D.new()
	var plant := Node3D.new()
	right.add_child(lamp)
	right.add_child(plant)
	right.ShowWhenTaken.append(lamp)
	right.ShowWhenEmpty.append(plant)
	var light := OmniLight3D.new()
	right.add_child(light)
	var effects: Node = load("res://Scripts/GameState/PhaseEffects.cs").new()
	var look: Resource = load("res://Scripts/GameState/PhaseLook.cs").new()
	look.Phase = GamePhase.Playing
	look.LightEnergy = 3.0
	look.FadeSeconds = 0.3
	effects.Follow = 2
	effects.Spot = right
	effects.Lights = [light]
	effects.Looks = [look]
	right.add_child(effects)
	for spot: Node in [middle, right]:
		var id: String = spot.GetId()
		spot.cabinet_arrived.connect(func(cabinet: String) -> void: _events.append("%s arrived %s" % [cabinet, id]))
		spot.cabinet_left.connect(func(cabinet: String) -> void: _events.append("%s left %s" % [cabinet, id]))
		spot.phase_changed.connect(func(_old: int, new: int) -> void: _events.append("%s phase %d" % [id, new]))

	var ring: Node = _api.GetCabinet("ring")
	_put("right", "WACVR")
	await _until(func() -> bool: return not _cabinets.IsBusy and _at("ring", "right") and _api.GetCabinet("ring") == ring, 15.0)
	_check(_at("ring", "right") and _api.GetCabinet("ring") == ring, "moved without loading it again")
	_check(_events == ["ring arrived right"], "cabinet_arrived once: %s" % [_events])
	_check(lamp.visible and not plant.visible, "ShowWhenTaken and ShowWhenEmpty")
	_events.clear()
	_states.ForcePhase("washer", "Playing")
	await _wait(0.8)
	_check(is_equal_approx(light.light_energy, 1.0), "OneSpot ignores the other cabinet")
	_states.ForcePhase("ring", "Playing")
	await _until(func() -> bool: return is_equal_approx(light.light_energy, 3.0) and right.Phase == GamePhase.Playing, 15.0)
	_check(is_equal_approx(light.light_energy, 3.0), "OneSpot follows its own cabinet")
	_check(right.Phase == GamePhase.Playing, "the spot's phase")
	_check(_events == ["middle phase %d" % GamePhase.Playing, "right phase %d" % GamePhase.Playing], "phase_changed of each spot: %s" % [_events])
	_events.clear()

	_put("right", "MaiDXR")
	await _until(func() -> bool: return not _cabinets.IsBusy and _at("washer", "right") and _at("ring", "middle"), 15.0)
	_check(_at("washer", "right") and _at("ring", "middle"), "two cabinets change places")

	# A new room with a wall spot and a narrow one, while the player stands at the ring.
	_stand_at(_api.GetCabinet("ring"))
	await _wait(0.2)
	_load_room([["wall", Vector3(-3, 0, 1), 90.0, 0.0], ["narrow", Vector3(2, 0, -1), 0.0, 1.2]])
	_cabinets_changed()
	await _until(func() -> bool: return not _cabinets.IsBusy and _at("washer", "wall") and _at("ring", "narrow"), 15.0)
	_check(_api.GetSpotIds() == PackedStringArray(["wall", "narrow"]), "the new room's spots")
	_check(_at("washer", "wall") and _at("ring", "narrow"), "both found a spot that fits")
	_check(_api.GetCabinet("ring") == ring, "the change of room keeps the cabinet")
	_check(absf(rad_to_deg(_api.GetCabinet("washer").global_rotation.y) - 90) < 0.1, "turned with its spot")
	var at: Vector3 = _api.GetCabinet("ring").global_transform.affine_inverse() * _head.global_position
	_check(Vector2(at.x, at.z - 1.3).length() < 0.05, "the player still stands at the ring: %s" % at)

	# Hands reach the parts of a cabinet that was turned.
	_put("wall", "WACVR")
	await _until(func() -> bool: return not _cabinets.IsBusy and _at("ring", "wall") and _api.GetSpotOf("washer") == "", 15.0)
	_check(_at("ring", "wall") and _api.GetSpotOf("washer") == "", "the wide one does not fit in the narrow spot and leaves")
	var areas: Array[Node] = ring.find_children("*", "Area3D", true, false).filter(func(a: Area3D) -> bool:
		return a.monitoring and a.find_children("*", "CollisionShape3D", true, false).any(func(s: CollisionShape3D) -> bool: return s.shape is ConvexPolygonShape3D))
	_check(areas.size() >= 200, "the ring has its touch cells: %d" % areas.size())
	var finger := Area3D.new()
	var ball := CollisionShape3D.new()
	ball.shape = SphereShape3D.new()
	ball.shape.radius = 0.01
	finger.add_child(ball)
	finger.collision_layer = 0xFFFFF
	current_scene.add_child(finger)
	var cell: Area3D = areas[60]
	var shape: CollisionShape3D = cell.find_children("*", "CollisionShape3D", true, false)[0]
	var centre := Vector3.ZERO
	for point: Vector3 in shape.shape.points:
		centre += point / shape.shape.points.size()
	finger.global_position = shape.global_transform * centre
	await _until(func() -> bool: return cell.overlaps_area(finger), 10.0)
	_check(cell.overlaps_area(finger), "a finger reaches a touch cell of a turned cabinet")
	finger.queue_free()

	# A room without spots: a row as before.
	_load_room([])
	await _until(func() -> bool: return not _cabinets.IsBusy and _api.GetSpotIds().is_empty() and is_zero_approx(_api.GetCabinet("ring").global_position.x) and is_zero_approx(_api.GetCabinet("ring").global_rotation.y), 15.0)
	_check(_api.GetSpotIds().is_empty() and is_zero_approx(_api.GetCabinet("ring").global_position.x), "without spots a single cabinet stands in the middle")
	_check(is_zero_approx(_api.GetCabinet("ring").global_rotation.y), "and faces the player")

	print("spots: %s" % ("all checks passed" if _failed == 0 else "%d checks FAILED" % _failed))
	quit(_failed)


## Chooses a cabinet for a spot on the settings panel, as the player does.
func _put(spot: String, cabinet: String) -> void:
	var view: Node = current_scene.get_node("SceneRoot/SettingsPanel/Viewport")
	for button: Button in view.find_children("*", "Button", true, false):
		if button.text.to_lower().begins_with(spot + "\n"):
			button.pressed.emit()
	for card: Button in view.find_children("*", "Button", true, false):
		if card.accessibility_name == cabinet and card.custom_minimum_size.y > 200:
			card.button_pressed = true
	for button: Button in view.find_children("*", "Button", true, false):
		if button.text == "Update room":
			_check(not button.disabled, "Update room can be pressed for %s in %s" % [cabinet, spot])
			button.pressed.emit()


## Puts a room with these spots (id, position, turn, width) in place of the current one.
func _load_room(spots: Array) -> void:
	var old := _worlds.get_child(0)
	_worlds.remove_child(old)
	old.queue_free()
	var room := Node3D.new()
	for spot: Array in spots:
		var node: Marker3D = load("res://Scripts/Api/CabinetSpot.cs").new()
		node.SpotId = spot[0]
		node.position = spot[1]
		node.rotation_degrees.y = spot[2]
		node.MaxWidth = spot[3]
		room.add_child(node)
	var floor_body := StaticBody3D.new()
	var floor_shape := CollisionShape3D.new()
	floor_shape.shape = WorldBoundaryShape3D.new()
	floor_body.add_child(floor_shape)
	room.add_child(floor_body)
	_worlds.add_child(room)
	_worlds.emit_signal("WorldLoaded", "test")


func _cabinets_changed() -> void:
	_check(_api.GetSpotOf("ring") != "", "placed in the frame of the change")


func _stand_at(cabinet: Node3D) -> void:
	var goal := cabinet.global_transform * Vector3(0, 0, 1.3)
	_origin.global_position += Vector3(goal.x - _head.global_position.x, 0, goal.z - _head.global_position.z)


func _at(cabinet: String, spot: String) -> bool:
	var node: Node3D = _api.GetCabinet(cabinet)
	var place: Node3D = _api.GetSpot(spot)
	return node != null and place != null and _api.GetSpotOf(cabinet) == spot and node.global_position.distance_to(place.global_position) < 0.01


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _until(condition: Callable, seconds: float) -> bool:
	var started := Time.get_ticks_msec()
	while Time.get_ticks_msec() - started < int(seconds * 1000.0):
		if condition.call():
			return true
		await process_frame
	return condition.call()


func _check(ok: bool, what: String) -> void:
	if not ok:
		_failed += 1
		print("FAIL  ", what)
