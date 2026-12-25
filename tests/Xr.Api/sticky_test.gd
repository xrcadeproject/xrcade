extends SceneTree

const SOLID_LAYER := 1 << 21
const HAND_LAYER := 1 << 17
const CELL_LAYER := 1 << 2
const OUT := Vector3(0, 0, 1)
const SIDE := Vector3(1, 0, 0)
const MESH_RADIUS := 0.035
const BALL_SCALE := 2.0 / 7.0
const BALL_RADIUS := 0.01
const HAND_AREA_RADIUS := 0.0135
const CELL_THICKNESS := 0.02
const WALL_THICKNESS := 0.1
const START_DISTANCE := 0.08
const PRESS_DEPTH := 0.001
const CONTACT_X := 0.02
const TOLERANCE := 0.001
# The ball may lag a little until the push points straight into the surface.
const SWIPE_LAG := 0.005

var _failed := 0
var _world: Node3D
var _panel: Control
var _api: Node
var _hand: Node3D
var _ball: MeshInstance3D
var _area: Area3D
var _spot: Area3D
var _solid: Node
var _cell: Area3D


func _initialize() -> void:
	_run.call_deferred()


func _check(passed: bool, description: String) -> void:
	print("PASS  " if passed else "FAIL  ", description)
	_failed += 0 if passed else 1


func _finish() -> void:
	if _failed == 0:
		print("All tests passed.")
		quit(0)
	else:
		print("FAILED: ", _failed)
		quit(1)


func _run() -> void:
	create_timer(60).timeout.connect(func() -> void:
		print("FAIL  timed out")
		quit(1)
	)
	_api = root.get_node("XRCade")
	_world = Node3D.new()
	_world.name = "HandsTest"
	root.add_child(_world)
	current_scene = _world
	_make_wall()

	var settings_origin := XROrigin3D.new()
	_world.add_child(settings_origin)
	var settings: Node = load("res://Scripts/Settings/PlayerSettings.cs").new()
	settings.Origin = settings_origin
	_world.add_child(settings)
	_panel = load("res://Scripts/Settings/SettingsPanel.cs").new()
	root.add_child(_panel)
	_panel.size = Vector2(1280, 720)
	var rows_ready: bool = await _rows_ready()
	if not rows_ready:
		_check(false, "Player / Hands settings rows are available")
		_finish()
		return
	await process_frame
	await process_frame
	var titles = _panel.TabTitles
	var tab_index: int = titles.find("Player / Hands")
	_panel.SelectTab(tab_index)
	await process_frame
	if not _set_bool("Hands stick to notes (experimental)", false) \
			or not _set_float("Touch area size", 0.0):
		_finish()
		return
	await _settle()

	await _new_case()
	await _move_to(Vector3(CONTACT_X, 0, -PRESS_DEPTH), 4)
	var free_contact := _ball.global_position
	await _move_to(_hand.global_position + SIDE * 0.04, 4)
	var follow_error := absf(_ball.global_position.x - _hand.global_position.x)
	var wall_drift := absf(_ball.global_position.z - free_contact.z)
	_check(_solid.IsTouching and _solid.StuckTo == null and follow_error <= SWIPE_LAG and wall_drift <= TOLERANCE,
		"without sticky the pressed ball follows sideways, follow error %.3f mm, wall drift %.3f mm" % [follow_error * 1000.0, wall_drift * 1000.0])

	_set_bool("Hands stick to notes (experimental)", true)
	await _settle()

	await _new_case()
	_api.SetNote(_cell, "hold")
	var hold_contact: Vector3 = await _press(CONTACT_X)
	var hold_started: bool = _solid.StuckTo == _cell
	# The hand came from the middle, 8 cm out: where its way met the surface.
	var way := (START_DISTANCE - BALL_RADIUS) / (START_DISTANCE + PRESS_DEPTH)
	var met_error := absf(hold_contact.x - CONTACT_X * way)
	_check(hold_started and met_error <= TOLERANCE, "sticks where the hand met the surface, %.3f mm off" % [met_error * 1000.0])
	await _move_to(_hand.global_position + SIDE * 0.04, 4)
	var hold_drift := _ball.global_position.distance_to(hold_contact)
	var centre_distance := _ball.global_position.distance_to(_cell.global_position)
	_check(hold_started and _solid.StuckTo == _cell and hold_drift <= TOLERANCE and centre_distance > 0.01,
		"hold at 4 cm keeps the contact point, drift %.3f mm, cell centre distance %.3f mm" % [hold_drift * 1000.0, centre_distance * 1000.0])
	await _move_to(_hand.global_position + SIDE * 0.03, 3)
	var hold_released: bool = _solid.StuckTo == null
	var hold_returned: bool = await _wait_returned()
	var hold_return_error := _ball.global_position.distance_to(_hand.global_position)
	_check(hold_released and hold_returned,
		"hold at 7 cm releases and returns, released %s, return error %.3f mm" % [hold_released, hold_return_error * 1000.0])

	await _new_case()
	_api.SetNote(_cell, "tap")
	var tap_contact: Vector3 = await _press(CONTACT_X)
	var tap_started: bool = _solid.StuckTo == _cell
	await _move_to(_hand.global_position + SIDE * 0.015, 3)
	var tap_drift := _ball.global_position.distance_to(tap_contact)
	_check(tap_started and _solid.StuckTo == _cell and tap_drift <= TOLERANCE,
		"tap at 1.5 cm stays stuck, drift %.3f mm" % [tap_drift * 1000.0])
	await _move_to(_hand.global_position + SIDE * 0.015, 3)
	var tap_released: bool = _solid.StuckTo == null
	var tap_returned: bool = await _wait_returned()
	var tap_return_error := _ball.global_position.distance_to(_hand.global_position)
	_check(tap_released and tap_returned,
		"tap at 3 cm releases with the default 2 cm limit, released %s, return error %.3f mm" % [tap_released, tap_return_error * 1000.0])

	await _new_case()
	await _press(CONTACT_X)
	var no_note_started: bool = _solid.StuckTo == null
	await _move_to(_hand.global_position + SIDE * 0.04, 4)
	var no_note_error := _ball.global_position.distance_to(_hand.global_position)
	_check(no_note_started and _solid.StuckTo == null and no_note_error <= TOLERANCE,
		"no note does not stick, follow error %.3f mm" % [no_note_error * 1000.0])

	await _new_case()
	_api.SetNote(_cell, "hold")
	await _press(CONTACT_X)
	await _move_to(_hand.global_position + SIDE * 0.01, 2)
	var clear_was_stuck: bool = _solid.StuckTo == _cell
	_api.SetNote(_cell, "")
	await _settle()
	var clear_released: bool = _solid.StuckTo == null
	var clear_returned: bool = await _wait_returned()
	var clear_return_error := _ball.global_position.distance_to(_hand.global_position)
	_check(clear_was_stuck and clear_released and clear_returned,
		"clearing the note releases the ball, was stuck %s, released %s, return error %.3f mm" % [clear_was_stuck, clear_released, clear_return_error * 1000.0])

	await _new_case()
	_api.SetNote(_cell, "hold")
	var deep_contact: Vector3 = await _press(CONTACT_X)
	await _move_to(_hand.global_position - OUT * 0.10, 10)
	var deep_drift := _ball.global_position.distance_to(deep_contact)
	_check(_solid.StuckTo == _cell and _solid.IsTouching and deep_drift <= TOLERANCE,
		"pushing 10 cm deeper keeps the hold, drift %.3f mm, hand z %.3f mm" % [deep_drift * 1000.0, _hand.global_position.z * 1000.0])

	await _new_case()
	_api.SetNote(_cell, "tap")
	await _press(CONTACT_X)
	await _move_to(_hand.global_position + OUT * 0.03, 3)
	var pull_released: bool = _solid.StuckTo == null
	var pull_returned: bool = await _wait_returned()
	var pull_return_error := _ball.global_position.distance_to(_hand.global_position)
	_check(pull_released and pull_returned,
		"pulling 3 cm straight away releases the tap, released %s, return error %.3f mm" % [pull_released, pull_return_error * 1000.0])

	_set_bool("Hands stick to notes (experimental)", false)
	load("res://Scripts/XR/SolidHand.cs").SetSolid(_world, false)
	await _settle()
	await _new_case()
	await _move_to(Vector3(CONTACT_X, 0, -0.02), 4)
	_check(not _solid.IsTouching and _ball.global_position.distance_to(_hand.global_position) <= TOLERANCE,
		"a cabinet that is switched off lets the hand through, ball z %.3f mm" % [_ball.global_position.z * 1000.0])

	_set_bool("Hands stick to notes (experimental)", true)
	await _settle()
	await _new_case()
	await _move_to(Vector3(CONTACT_X, 0, -0.02), 4)
	var solid_off_error := absf(_ball.global_position.z - BALL_RADIUS)
	_check(_solid.IsTouching and solid_off_error <= 0.005,
		"sticky on with the cabinet switched off still stops at the wall, ball z %.3f mm, hand z %.3f mm" % [_ball.global_position.z * 1000.0, _hand.global_position.z * 1000.0])

	_set_bool("Hands stick to notes (experimental)", false)
	load("res://Scripts/XR/SolidHand.cs").SetSolid(_world, true)
	_set_bool("Hands stick to notes (experimental)", true)
	_set_float("Touch area size", 4.0)
	await _settle()

	await _new_case(0.03, 0.04)
	_api.SetNote(_cell, "hold")
	await _move_to(Vector3(0, 0, -PRESS_DEPTH), 4)
	var spot_stuck: bool = await _wait_stuck(_cell, 8)
	await _settle()
	var spot_hand_overlap := _cell_overlaps(_area)
	var spot_area_overlap := _cell_overlaps(_spot)
	_check(spot_stuck and not spot_hand_overlap and spot_area_overlap and _solid.StuckTo == _cell,
		"4 cm touch area enters a cell whose edge is 1 cm away, hand overlap %s, spot overlap %s, stuck %s" % [spot_hand_overlap, spot_area_overlap, _solid.StuckTo == _cell])

	await _new_case(0.03, 0.04)
	_api.SetNote(_cell, "hold")
	await _move_to(Vector3(0.03, 0, 0.015), 4)
	await _settle()
	var hover_hand_overlap := _cell_overlaps(_area)
	var hover_spot_overlap := _cell_overlaps(_spot)
	_check(not _solid.IsTouching and not hover_hand_overlap and not hover_spot_overlap and _solid.StuckTo == null,
		"hovering enters nothing with the spot, hand overlap %s, spot overlap %s, touching %s" % [hover_hand_overlap, hover_spot_overlap, _solid.IsTouching])

	_set_float("Touch area size", 0.0)
	await _settle()
	await _new_case(0.03, 0.04)
	_api.SetNote(_cell, "hold")
	await _move_to(Vector3(0, 0, -PRESS_DEPTH), 4)
	var zero_stuck: bool = await _wait_stuck(_cell, 4)
	var zero_hand_overlap := _cell_overlaps(_area)
	var zero_spot_overlap := _cell_overlaps(_spot)
	_check(not zero_stuck and not zero_hand_overlap and not zero_spot_overlap and _solid.StuckTo == null,
		"0 cm touch area does not enter the cell 1 cm away, hand overlap %s, spot overlap %s, stuck %s" % [zero_hand_overlap, zero_spot_overlap, _solid.StuckTo == _cell])
	_finish()


func _make_wall() -> void:
	var wall := StaticBody3D.new()
	wall.name = "Wall"
	wall.collision_layer = SOLID_LAYER
	wall.collision_mask = 0
	var collision := CollisionShape3D.new()
	var box := BoxShape3D.new()
	box.size = Vector3(1, 1, WALL_THICKNESS)
	box.margin = 0.0
	collision.shape = box
	collision.position = Vector3(0, 0, -WALL_THICKNESS / 2.0)
	wall.add_child(collision)
	_world.add_child(wall)


func _new_case(center_x: float = 0.0, cell_width: float = 0.08) -> Area3D:
	if is_instance_valid(_hand):
		_hand.queue_free()
	if is_instance_valid(_cell):
		_cell.queue_free()
	await process_frame
	await process_frame

	_cell = Area3D.new()
	_cell.name = "Cell"
	_cell.position = Vector3(center_x, 0, 0)
	_cell.collision_layer = CELL_LAYER
	_cell.collision_mask = HAND_LAYER | _api.HandSpotMask
	_cell.monitoring = true
	_cell.monitorable = true
	var cell_collision := CollisionShape3D.new()
	var cell_box := BoxShape3D.new()
	cell_box.size = Vector3(cell_width, 0.08, CELL_THICKNESS)
	cell_box.margin = 0.0
	cell_collision.shape = cell_box
	cell_collision.position = Vector3(0, 0, -CELL_THICKNESS / 2.0)
	_cell.add_child(cell_collision)
	_world.add_child(_cell)

	_hand = Node3D.new()
	_hand.name = "Hand"
	_hand.position = Vector3(0, 0, START_DISTANCE)
	_ball = MeshInstance3D.new()
	_ball.name = "Ball"
	var mesh := SphereMesh.new()
	mesh.radius = MESH_RADIUS
	mesh.height = MESH_RADIUS * 2.0
	_ball.mesh = mesh
	_ball.scale = Vector3.ONE * BALL_SCALE
	_hand.add_child(_ball)
	_area = Area3D.new()
	_area.name = "HandArea"
	_area.collision_layer = HAND_LAYER
	_area.collision_mask = CELL_LAYER
	_area.monitoring = true
	_area.monitorable = true
	var area_collision := CollisionShape3D.new()
	var area_shape := SphereShape3D.new()
	area_shape.radius = HAND_AREA_RADIUS / BALL_SCALE
	area_shape.margin = 0.0
	area_collision.shape = area_shape
	_area.add_child(area_collision)
	_ball.add_child(_area)
	_solid = load("res://Scripts/XR/SolidHand.cs").new()
	_solid.name = "SolidHand"
	_ball.add_child(_solid)
	_world.add_child(_hand)
	await _settle()
	_spot = _ball.get_node_or_null("RSpot")
	await _settle()
	return _cell


func _press(contact_x: float) -> Vector3:
	await _move_to(Vector3(contact_x, 0, -PRESS_DEPTH), 4)
	# The first frame shows the ball beside the hand, the next one where the hand met the surface.
	await _settle()
	var contact := _ball.global_position
	var level := _hand.global_position
	level.z = contact.z
	await _move_to(level, 2)
	await _settle()
	return contact


func _move_to(target: Vector3, steps: int = 1) -> void:
	var from := _hand.global_position
	for step in range(1, steps + 1):
		await physics_frame
		_hand.global_position = from.lerp(target, float(step) / float(steps))
	await physics_frame


func _settle() -> void:
	await physics_frame
	await physics_frame


func _wait_stuck(cell: Area3D, frames: int) -> bool:
	for frame in frames:
		if _solid.StuckTo == cell:
			return true
		await physics_frame
	return _solid.StuckTo == cell


func _wait_returned() -> bool:
	for frame in 90:
		if not _solid.IsTouching and _ball.global_position.distance_to(_hand.global_position) <= TOLERANCE:
			return true
		await physics_frame
	return not _solid.IsTouching and _ball.global_position.distance_to(_hand.global_position) <= TOLERANCE


func _cell_overlaps(area: Area3D) -> bool:
	return area != null and _cell.overlaps_area(area)


func _rows_ready() -> bool:
	var deadline := Time.get_ticks_msec() + 5000
	while Time.get_ticks_msec() < deadline:
		var titles = _panel.TabTitles
		if "Player / Hands" in titles:
			return true
		await process_frame
	return false


func _set_bool(label: String, value: bool) -> bool:
	for button: BaseButton in _panel.find_children("*", "BaseButton", true, false):
		if button.accessibility_name == label:
			if button.button_pressed != value:
				button.button_pressed = value
			return true
	_check(false, "setting switch exists: " + label)
	return false


func _set_float(label: String, value: float) -> bool:
	for slider: HSlider in _panel.find_children("*", "HSlider", true, false):
		if slider.accessibility_name == label:
			if not is_equal_approx(slider.value, value):
				slider.value = value
			return true
	_check(false, "setting slider exists: " + label)
	return false
