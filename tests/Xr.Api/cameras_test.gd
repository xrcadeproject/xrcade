extends SceneTree
## Third-person spectator cameras in the room: models, previews, grabbing, per-room saving,
## selection, layers, room changes and play lock.
## Needs a window, so not --headless:
##   godot --xr-mode off --path . --script res://tests/Xr.Api/cameras_test.gd -- --world=arcade --cabinets=ring

const OWN_EYES := 1 << 21
const CAMERA_ONLY := 1 << 20
const VIEW_LAYERS := 0xFFFFF

var _failed := 0
var _main: Node
var _menu: Node3D
var _panel: Control
var _spectator: Node
var _head: XRCamera3D
var _origin: XROrigin3D
var _hand: XRController3D
var _left: XRController3D
var _tracker := XRControllerTracker.new()
var _left_tracker := XRControllerTracker.new()
var _photo: Camera3D


func _initialize() -> void:
	_run.call_deferred()


func _check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	_failed += 0 if ok else 1


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _until(condition: Callable, seconds := 3.0) -> bool:
	var end := Time.get_ticks_msec() + int(seconds * 1000)
	while not condition.call():
		if Time.get_ticks_msec() > end:
			return false
		await process_frame
	return true


func _open(tab: String) -> void:
	var at: int = _panel.TabTitles.find(tab)
	if at < 0:
		for i in _panel.TabTitles.size():
			if _panel.TabTitles[i].begins_with(tab + " / "):
				at = i
				break
	_check(at >= 0, "tab '%s'" % tab)
	_panel.SelectTab(at)
	await _wait(0.2)


func _button(name: String, any := false) -> Button:
	for node in _panel.find_children("*", "Control", true, false):
		if node is Button and (any or node.is_visible_in_tree()) and (node.text == name or node.accessibility_name == name):
			return node
	return null


func _press(name: String, any := false) -> bool:
	var button := _button(name, any)
	if button == null:
		_check(false, "button '%s'" % name)
		return false
	button.pressed.emit()
	await _wait(0.35)
	return true


func _toggle_button(name: String) -> BaseButton:
	for node in _panel.find_children("*", "BaseButton", true, false):
		if node is BaseButton and node.is_visible_in_tree() and node.accessibility_name == name:
			return node
	return null


func _toggle(name: String) -> void:
	var toggle := _toggle_button(name)
	if toggle == null:
		_check(false, "toggle '%s'" % name)
		return
	toggle.button_pressed = not toggle.button_pressed
	await _wait(0.25)


func _choice_names() -> Array[String]:
	var names: Array[String] = []
	for node in _panel.find_children("*", "Control", true, false):
		if node is Button and node.is_visible_in_tree() and node.theme_type_variation != &"PickerButton" and node.text.begins_with("Camera ") and node.text.length() == 8:
			names.append(node.text)
	if not names.is_empty():
		return names
	var picker: Button = null
	for node in _panel.find_children("*", "Control", true, false):
		if node is Button and node.is_visible_in_tree() and node.theme_type_variation == &"PickerButton" and node.text.begins_with("Camera ") and node.text.length() == 8:
			picker = node
			break
	if picker == null:
		return names
	picker.pressed.emit()
	await _wait(0.2)
	for node in _panel.find_children("*", "Control", true, false):
		if node is Button and node.is_visible_in_tree() and node.accessibility_name.begins_with("Camera "):
			names.append(node.accessibility_name)
	_panel.CloseDialog()
	await _wait(0.1)
	return names


func _select_camera(index: int) -> void:
	var name := "Camera %d" % (index + 1)
	for node in _panel.find_children("*", "Control", true, false):
		if node is Button and node.is_visible_in_tree() and node.theme_type_variation != &"PickerButton" and node.text == name:
			node.pressed.emit()
			await _wait(0.35)
			return
	var picker: Button = null
	for node in _panel.find_children("*", "Control", true, false):
		if node is Button and node.is_visible_in_tree() and node.theme_type_variation == &"PickerButton" and node.text.begins_with("Camera ") and node.text.length() == 8:
			picker = node
			break
	if picker == null:
		_check(false, "camera picker for '%s'" % name)
		return
	picker.pressed.emit()
	await _wait(0.2)
	var option: Button = null
	for node in _panel.find_children("*", "Control", true, false):
		if node is Button and node.is_visible_in_tree() and node.accessibility_name == name:
			option = node
			break
	if option == null:
		_check(false, "camera option '%s'" % name)
		_panel.CloseDialog()
		return
	option.pressed.emit()
	await _wait(0.35)


func _saved() -> Dictionary:
	if not FileAccess.file_exists("user://settings.json"):
		return {}
	var data = JSON.parse_string(FileAccess.get_file_as_string("user://settings.json"))
	return data if data is Dictionary else {}


func _saved_raw_cameras(room: String) -> String:
	var spectator: Dictionary = _saved().get("spectator", {})
	var cameras: Dictionary = spectator.get("cameras", {})
	return str(cameras.get(room, ""))


func _saved_cameras(room: String) -> Array:
	var result := []
	var text := _saved_raw_cameras(room)
	if text.is_empty():
		return result
	for part in text.split(";"):
		var fields := part.split(",")
		if fields.size() != 7:
			return []
		var values: Array[float] = []
		for field in fields:
			values.append(field.to_float())
		result.append({
			"origin": Vector3(values[0], values[1], values[2]),
			"rotation": Quaternion(values[3], values[4], values[5], values[6]),
		})
	return result


func _saved_selected(room: String) -> int:
	var spectator: Dictionary = _saved().get("spectator", {})
	var selected: Dictionary = spectator.get("selected", {})
	return int(selected.get(room, -1))


func _preview_sum() -> int:
	var total := 0
	for i in _spectator.Rig.ModelCount:
		total += int(_spectator.Rig.ModelAt(i).PreviewRenders)
	return total


func _brightness(image: Image) -> float:
	return image.compute_image_metrics(Image.create_empty(image.get_width(), image.get_height(), false, Image.FORMAT_RGB8), false).mean


func _set_head(position: Vector3, yaw: float, pitch: float, roll: float) -> void:
	_head.transform = Transform3D(Basis.from_euler(Vector3(pitch, yaw, roll)), position)
	await _wait(0.15)


func _place(controller: XRController3D, tracker: XRControllerTracker, point: Vector3, turn := Basis.IDENTITY) -> void:
	var origin: Node3D = controller.get_parent()
	var ball_name := "RHandBall" if controller.name == "RightHand" else "LHandBall"
	var ball: Vector3 = controller.get_node(ball_name).position
	var pose := origin.global_transform.affine_inverse() * Transform3D(turn, point - turn * ball)
	tracker.set_pose("default", pose, Vector3.ZERO, Vector3.ZERO, XRPose.XR_TRACKING_CONFIDENCE_HIGH)


func _squeeze(amount: float) -> void:
	_tracker.set_input("grip", amount)


func _place_camera(index: int, position: Vector3, yaw: float, pitch: float) -> void:
	await _set_head(position, yaw, pitch, 0.0)
	await _select_camera(index)
	await _press("Place camera here")
	await _wait(0.15)


func _run() -> void:
	create_timer(120).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	_tracker.name = &"right_hand"
	_left_tracker.name = &"left_hand"
	XRServer.add_tracker(_tracker)
	XRServer.add_tracker(_left_tracker)
	_main = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(_main)
	current_scene = _main
	root.always_on_top = true
	_menu = _main.get_node("SceneRoot/SettingsPanel")
	_panel = _menu.get_node("Viewport/SettingsPanel")
	_spectator = _main.get_node("XrcadeSettings/SpectatorCamera")
	_origin = _main.get_node("XROrigin3D")
	_head = _main.get_node("XROrigin3D/XRCamera3D")
	_hand = _main.get_node("XROrigin3D/RightHand")
	_left = _main.get_node("XROrigin3D/LeftHand")
	await _wait(1.2)
	_check(_spectator.Camera != null and _spectator.RoomId == "arcade", "the spectator starts in the arcade room")
	_check(_spectator.CameraCount == 1 and _spectator.SelectedIndex == 0, "one camera at first")
	_check(_spectator.Rig.ModelCount == 1, "one camera model at first")
	_check(not _spectator.Rig.visible, "models are hidden while the camera is off")
	_check((_spectator.Head.cull_mask & OWN_EYES) != 0, "the eyes see the camera models' layer")

	# ---- rows ----
	await _open("Spectator")
	var expected := ["Camera", "Third person camera", "Add camera", "Remove camera", "Show cameras in the room", "Camera preview"]
	var seen: Array[String] = []
	for node in _panel.find_children("*", "Label", true, false):
		if node is Label and node.is_visible_in_tree() and node.text in expected and not seen.has(node.text):
			seen.append(node.text)
	_check(seen == expected, "the camera rows follow Mode directly: %s" % [seen])
	_check(_button("Add camera") != null and not _button("Add camera").disabled, "Add camera is enabled at one")
	_check(_button("Remove camera") != null and _button("Remove camera").disabled, "Remove camera is disabled at one")
	_check(_toggle_button("Show cameras in the room") != null and _toggle_button("Show cameras in the room").button_pressed, "Show cameras in the room is on by default")
	_check(_toggle_button("Camera preview") != null and _toggle_button("Camera preview").button_pressed, "Camera preview is on by default")

	# ---- add ----
	_origin.global_position = Vector3.ZERO
	await _set_head(Vector3(0, 1.6, 0), 0.35, -0.1, 0.12)
	var first_head := _head.global_transform
	await _press("Add camera")
	_check(_spectator.CameraCount == 2 and _spectator.SelectedIndex == 1, "Add camera adds and selects the new camera")
	var added: Transform3D = _spectator.CameraTransform(1)
	var forward := -first_head.basis.z
	var flat := Vector3(forward.x, 0, forward.z).normalized()
	var expected_pos := first_head.origin + flat * 0.5
	_check(added.origin.distance_to(expected_pos) < 0.01, "the added camera is half a metre ahead: %s vs %s" % [added.origin, expected_pos])
	_check(absf(added.origin.y - first_head.origin.y) < 0.01, "the added camera is at eye height")
	var added_q: Quaternion = added.basis.get_rotation_quaternion()
	var head_q: Quaternion = first_head.basis.orthonormalized().get_rotation_quaternion()
	_check(absf(added_q.dot(head_q)) > 0.999, "the added camera looks where the head looks, roll kept")
	_check(_spectator.Rig.ModelAt(1).BadgeText == "LIVE" and _spectator.Rig.ModelAt(1).DotVisible, "the new camera is marked LIVE")
	_check(_spectator.Rig.ModelAt(0).BadgeText == "1" and not _spectator.Rig.ModelAt(0).DotVisible, "the others keep their number")

	await _set_head(Vector3(0.8, 1.5, 0.2), 0.0, 0.0, 0.0)
	await _press("Add camera")
	await _set_head(Vector3(-0.8, 1.4, 0.4), 0.0, 0.0, 0.0)
	await _press("Add camera")
	_check(_spectator.CameraCount == 4 and _spectator.SelectedIndex == 3, "up to four cameras, the last selected")
	_check(_button("Add camera") != null and _button("Add camera").disabled, "Add camera is disabled at four")
	_check(_button("Remove camera") != null and not _button("Remove camera").disabled, "Remove camera is enabled at four")
	var names := await _choice_names()
	_check(names == ["Camera 1", "Camera 2", "Camera 3", "Camera 4"], "the camera choice lists four cameras: %s" % [names])

	# ---- remove and selection after remove ----
	await _select_camera(1)
	_check(_spectator.SelectedIndex == 1, "the camera choice selects Camera 2")
	var old_third: Transform3D = _spectator.CameraTransform(2)
	await _press("Remove camera")
	_check(_spectator.CameraCount == 3 and _spectator.SelectedIndex == 1, "removing keeps the same place selected")
	_check(_spectator.CameraTransform(1).origin.distance_to(old_third.origin) < 0.01, "the next camera takes the removed place")
	_check(await _choice_names() == ["Camera 1", "Camera 2", "Camera 3"], "the rows follow a removal")
	_check(_button("Add camera") != null and not _button("Add camera").disabled, "Add camera is enabled again")

	# ---- modes and selection change the view ----
	await _press("First person")
	_check(not _spectator.Rig.visible, "models are hidden in first person")
	await _place_camera(0, Vector3(0, 1.5, 0.8), 0.0, 0.0)
	var pose0: Transform3D = _spectator.CameraTransform(0)
	_check(_spectator.Rig.visible, "Place camera here switches to third person and shows the models")
	_check(pose0.origin.distance_to(Vector3(0, 1.5, 0.8)) < 0.02, "Place camera here moves Camera 1 to the head: %s" % pose0.origin)
	await _wait(0.1)
	_check(_spectator.Camera.global_position.distance_to(pose0.origin) < 0.01, "third person shows the selected camera")
	await _place_camera(1, Vector3(0.4, 1.4, 0.0), -0.25, 0.0)
	var pose1: Transform3D = _spectator.CameraTransform(1)
	await _wait(0.1)
	_check(_spectator.Camera.global_position.distance_to(pose1.origin) < 0.01, "selecting Camera 2 moves the view")
	_check(pose0.origin.distance_to(pose1.origin) > 0.1, "the two cameras are apart")
	await _select_camera(0)
	await _wait(0.1)
	_check(_spectator.SelectedIndex == 0, "Camera 1 is selected")
	_check(_spectator.Camera.global_position.distance_to(pose0.origin) < 0.01, "selecting Camera 1 moves the view back")

	# ---- hand grab, move, view follows, save once on release ----
	var body0: Node3D = _spectator.Rig.ModelAt(0)
	var start_pos: Vector3 = body0.global_position
	_place(_hand, _tracker, start_pos)
	await _wait(0.12)
	_squeeze(0.0)
	await _wait(0.05)
	_squeeze(1.0)
	await _wait(0.15)
	_check(body0.IsHeld, "a fresh squeeze grabs the camera by hand")
	var held_offset: Transform3D = _hand.global_transform.affine_inverse() * body0.global_transform
	await _wait(1.2)
	var saved_while_held := _saved_raw_cameras("arcade")
	var hand_turn := Basis(Vector3.UP, 0.5)
	_place(_hand, _tracker, start_pos + Vector3(0.15, 0.05, -0.1), hand_turn)
	await _wait(0.2)
	var expected_held: Transform3D = _hand.global_transform * held_offset
	_check(body0.global_position.distance_to(expected_held.origin) < 0.01, "the camera keeps its offset to the hand")
	_check(absf(body0.global_basis.get_rotation_quaternion().dot(expected_held.basis.get_rotation_quaternion())) > 0.999, "the camera turns with the hand")
	await _wait(0.1)
	_check(_spectator.Camera.global_transform.origin.distance_to(body0.global_position) < 0.005, "the view follows a held selected camera without lag")
	_check(_saved_raw_cameras("arcade") == saved_while_held, "the camera is not saved while it is held")
	var moved_pos: Vector3 = body0.global_position
	_squeeze(0.0)
	await _wait(0.2)
	_check(not body0.IsHeld, "letting go releases the camera")
	_check(body0.global_position.distance_to(moved_pos) < 0.005, "the camera stays where it was let go")
	await _wait(1.2)
	var saved := _saved_cameras("arcade")
	_check(saved.size() == 3, "three cameras are saved")
	_check(saved.size() > 0 and saved[0].origin.distance_to(moved_pos) < 0.01, "the let-go pose is saved")
	_check(_saved_selected("arcade") == 0, "the selected camera is saved")

	# ---- short press selects ----
	var body1: Node3D = _spectator.Rig.ModelAt(1)
	var press_pos: Vector3 = body1.global_position
	_place(_hand, _tracker, press_pos)
	await _wait(0.1)
	_squeeze(0.0)
	await _wait(0.04)
	_squeeze(1.0)
	await _wait(0.05)
	_check(body1.IsHeld, "the hand takes Camera 2")
	_squeeze(0.0)
	await _wait(0.15)
	_check(not body1.IsHeld, "Camera 2 is let go")
	_check(body1.global_position.distance_to(press_pos) < 0.02, "a short press barely moves it")
	_check(_spectator.SelectedIndex == 1, "a short press selects Camera 2")
	_check(body1.BadgeText == "LIVE" and body1.DotVisible, "Camera 2 now shows LIVE")
	_check(not body0.DotVisible and body0.BadgeText == "1", "Camera 1 shows its number again")
	await _wait(0.2)
	_check(_spectator.Camera.global_position.distance_to(body1.global_position) < 0.005, "the view snaps to the selected camera")
	await _wait(1.2)
	_check(_saved_selected("arcade") == 1, "the new selection is saved")

	# ---- previews ----
	await _select_camera(1)
	await _wait(0.3)
	var pbody: Node3D = _spectator.Rig.ModelAt(1)
	_check(pbody.PreviewView is SubViewport, "the preview is a SubViewport")
	_check(pbody.PreviewView.size == Vector2i(480, 270), "the preview is 480x270")
	_check(is_same(pbody.PreviewView.get_world_3d(), _spectator.Camera.get_world_3d()), "the preview shares the room's World3D")
	_check(await _until(func() -> bool: return pbody.PreviewRenders > 0, 2.0), "the preview renders")
	_check(is_equal_approx(pbody.PreviewCamera.fov, _spectator.Camera.fov), "the preview has the third-person Fov")
	_check(pbody.PreviewCamera.cull_mask == _spectator.Camera.cull_mask, "the preview has the third-person CullMask")
	await RenderingServer.frame_post_draw
	var preview_image: Image = pbody.PreviewView.get_texture().get_image()
	preview_image.convert(Image.FORMAT_RGB8)
	_check(preview_image.get_width() == 480 and _brightness(preview_image) > 0.5, "the preview is a picture (%.2f)" % _brightness(preview_image))

	var before_counts: Array[int] = []
	var last_total := 0
	for i in _spectator.Rig.ModelCount:
		var count: int = int(_spectator.Rig.ModelAt(i).PreviewRenders)
		before_counts.append(count)
		last_total += count
	var max_step := 0
	var start_ms := Time.get_ticks_msec()
	while Time.get_ticks_msec() - start_ms < 700:
		await process_frame
		var total := _preview_sum()
		max_step = maxi(max_step, total - last_total)
		last_total = total
	var elapsed := (Time.get_ticks_msec() - start_ms) / 1000.0
	_check(max_step <= 1, "at most one preview renders per frame (max %d)" % max_step)
	for i in _spectator.Rig.ModelCount:
		var rendered: int = int(_spectator.Rig.ModelAt(i).PreviewRenders) - before_counts[i]
		_check(rendered <= int(ceil(elapsed * 15.0)) + 1, "camera %d renders at most 15/s (%d in %.2fs)" % [i + 1, rendered, elapsed])

	await _toggle("Show cameras in the room")
	var hidden_base := _preview_sum()
	_check(not _spectator.Rig.visible, "the models hide when the switch is off")
	_check(not _spectator.Rig.ModelAt(0).is_visible_in_tree(), "a hidden model is not visible")
	_check(_spectator.Rig.ModelAt(0).get_node("PointerBody").collision_layer == 0, "a hidden model cannot be picked")
	await _wait(0.35)
	_check(_preview_sum() == hidden_base, "no preview renders while the models are hidden")
	await _toggle("Show cameras in the room")
	_check(await _until(func() -> bool: return _preview_sum() > hidden_base, 2.0), "previews render again when the models show")

	await _toggle("Camera preview")
	var off_base := _preview_sum()
	_check(not pbody.get_node("PreviewScreen").visible, "the preview screen hides when previews are off")
	await _wait(0.35)
	_check(_preview_sum() == off_base, "no preview renders while previews are off")
	await _toggle("Camera preview")
	_check(await _until(func() -> bool: return _preview_sum() > off_base, 2.0), "previews render again when turned on")

	# ---- layers ----
	for i in _spectator.Rig.ModelCount:
		var body: Node3D = _spectator.Rig.ModelAt(i)
		var visuals := body.find_children("*", "VisualInstance3D", true, false)
		var wrong := 0
		for visual in visuals:
			if (visual as VisualInstance3D).layers != OWN_EYES:
				wrong += 1
		_check(visuals.size() > 4 and wrong == 0, "camera %d: all %d visuals are only on OwnEyesLayer" % [i + 1, visuals.size()])
	_check((_spectator.Camera.cull_mask & OWN_EYES) == 0, "the third-person camera does not film the cameras")
	_check((_spectator.Head.cull_mask & OWN_EYES) != 0, "the eyes do film the cameras")
	_check(pbody.PreviewCamera.cull_mask == _spectator.Camera.cull_mask and (pbody.PreviewCamera.cull_mask & OWN_EYES) == 0, "the preview camera does not film the cameras")

	# ---- mouse drag ----
	await _select_camera(0)
	await _wait(0.25)
	var target: Node3D = _spectator.Rig.ModelAt(1)
	var at: Vector2 = _spectator.Camera.unproject_position(target.global_position)
	_check(not _spectator.Camera.is_position_behind(target.global_position) and at.x > 0 and at.x < root.size.x and at.y > 0 and at.y < root.size.y, "Camera 2 is on screen")
	Input.warp_mouse(at)
	await _wait(0.1)
	var move_event := InputEventMouseMotion.new()
	move_event.position = at
	Input.parse_input_event(move_event)
	await _wait(0.05)
	var down := InputEventMouseButton.new()
	down.button_index = MOUSE_BUTTON_LEFT
	down.position = at
	down.pressed = true
	Input.parse_input_event(down)
	await _wait(0.15)
	_check(target.IsHeld, "mouse down grabs the camera")
	var camera_forward: Vector3 = -_spectator.Camera.global_basis.z.normalized()
	var before_drag: Vector3 = target.global_position
	var to: Vector2 = at + Vector2(140, -70)
	Input.warp_mouse(to)
	var drag_event := InputEventMouseMotion.new()
	drag_event.position = to
	Input.parse_input_event(drag_event)
	await _wait(0.25)
	var drag_delta: Vector3 = target.global_position - before_drag
	_check(target.IsHeld and drag_delta.length() > 0.02, "mouse drag moves the camera")
	_check(absf(drag_delta.dot(camera_forward)) < 0.01, "mouse drag runs parallel to the view plane (dot %.3f)" % drag_delta.dot(camera_forward))
	var up := InputEventMouseButton.new()
	up.button_index = MOUSE_BUTTON_LEFT
	up.position = to
	up.pressed = false
	Input.parse_input_event(up)
	await _wait(0.2)
	_check(not target.IsHeld, "mouse release lets go")
	var mouse_pos: Vector3 = target.global_position
	await _wait(1.2)
	var after_mouse := _saved_cameras("arcade")
	_check(after_mouse.size() == 3 and after_mouse[1].origin.distance_to(mouse_pos) < 0.01, "the mouse pose is saved")

	# ---- laser grab, stick push and release ----
	await _place_camera(1, Vector3(0.4, 1.4, 0.0), -0.25, 0.0)
	await _select_camera(0)
	await _wait(0.2)
	var lbody: Node3D = _spectator.Rig.ModelAt(1)
	var lbody_basis: Basis = lbody.global_basis.orthonormalized()
	var front: Vector3 = lbody.global_position + lbody_basis.z * 0.55
	var lorigin: Node3D = _left.get_parent()
	_left_tracker.set_pose("default", lorigin.global_transform.affine_inverse() * Transform3D(lbody_basis, front), Vector3.ZERO, Vector3.ZERO, XRPose.XR_TRACKING_CONFIDENCE_HIGH)
	await _wait(0.2)
	_left_tracker.set_input("trigger", 0.0)
	await _wait(0.05)
	_left_tracker.set_input("trigger", 1.0)
	await _wait(0.2)
	_check(lbody.IsHeld and lbody.HeldByLaser, "holding the laser trigger grabs the camera")
	var laser_before: Vector3 = lbody.global_position
	var moved_front := front + Vector3(0.1, 0.05, 0)
	_left_tracker.set_pose("default", lorigin.global_transform.affine_inverse() * Transform3D(lbody_basis, moved_front), Vector3.ZERO, Vector3.ZERO, XRPose.XR_TRACKING_CONFIDENCE_HIGH)
	await _wait(0.2)
	_check((lbody.global_position - laser_before).distance_to(Vector3(0.1, 0.05, 0)) < 0.02, "the laser keeps the camera's offset to the controller")
	_left_tracker.set_input("primary", Vector2(0, 0))
	await _wait(0.1)
	var push_before: Vector3 = lbody.global_position
	_left_tracker.set_input("primary", Vector2(0, 1))
	await _wait(0.35)
	_left_tracker.set_input("primary", Vector2(0, 0))
	var push_delta: Vector3 = lbody.global_position - push_before
	_check(push_delta.length() > 0.2 and push_delta.dot(-_left.global_basis.z) > 0.2, "stick up pushes the camera out along the laser")
	_left_tracker.set_input("trigger", 0.0)
	await _wait(0.2)
	_check(not lbody.IsHeld, "letting go of the trigger releases the laser grab")
	var laser_pos: Vector3 = lbody.global_position
	await _wait(1.2)
	var after_laser := _saved_cameras("arcade")
	_check(after_laser.size() == 3 and after_laser[1].origin.distance_to(laser_pos) < 0.01, "the laser pose is saved")

	# ---- lock ----
	await _place_camera(1, Vector3(0.4, 1.4, 0.0), -0.25, 0.0)
	await _select_camera(0)
	await _wait(0.2)
	await _open("Spectator")
	await _press("Turn play lock on")
	await _wait(0.3)
	_check(_button("Turn play lock off", true) != null, "the lock is on")
	_check(_button("Add camera", true).disabled and _button("Remove camera", true).disabled, "Add and Remove are disabled while locked")
	_check(_button("Camera 1", true).disabled and _button("Camera 2", true).disabled, "the camera choice is disabled while locked")
	_spectator.SelectCamera(1)
	await _wait(0.1)
	_check(_spectator.SelectedIndex == 0, "SelectCamera does nothing while locked")
	var locked_body: Node3D = _spectator.Rig.ModelAt(1)
	var locked_pos: Vector3 = locked_body.global_position
	_place(_hand, _tracker, locked_pos)
	await _wait(0.1)
	_squeeze(0.0)
	await _wait(0.04)
	_squeeze(1.0)
	await _wait(0.15)
	_check(not locked_body.IsHeld, "a hand cannot grab while locked")
	_squeeze(0.0)
	await _wait(0.1)
	var locked_at: Vector2 = _spectator.Camera.unproject_position(locked_pos)
	if not _spectator.Camera.is_position_behind(locked_pos):
		Input.warp_mouse(locked_at)
		await _wait(0.1)
		var lock_move := InputEventMouseMotion.new()
		lock_move.position = locked_at
		Input.parse_input_event(lock_move)
		var lock_down := InputEventMouseButton.new()
		lock_down.button_index = MOUSE_BUTTON_LEFT
		lock_down.position = locked_at
		lock_down.pressed = true
		Input.parse_input_event(lock_down)
		await _wait(0.15)
		var lock_up := InputEventMouseButton.new()
		lock_up.button_index = MOUSE_BUTTON_LEFT
		lock_up.position = locked_at
		lock_up.pressed = false
		Input.parse_input_event(lock_up)
		await _wait(0.1)
	_check(not locked_body.IsHeld and locked_body.global_position.distance_to(locked_pos) < 0.01, "the mouse cannot drag while locked")
	var lock_basis: Basis = locked_body.global_basis.orthonormalized()
	var lock_front: Vector3 = locked_pos + lock_basis.z * 0.55
	_left_tracker.set_pose("default", lorigin.global_transform.affine_inverse() * Transform3D(lock_basis, lock_front), Vector3.ZERO, Vector3.ZERO, XRPose.XR_TRACKING_CONFIDENCE_HIGH)
	await _wait(0.15)
	_left_tracker.set_input("trigger", 0.0)
	await _wait(0.04)
	_left_tracker.set_input("trigger", 1.0)
	await _wait(0.15)
	_check(not locked_body.IsHeld, "the laser cannot grab while locked")
	_left_tracker.set_input("trigger", 0.0)
	await _wait(0.1)
	await _press("Turn play lock off", true)
	await _wait(0.2)
	_spectator.SelectCamera(1)
	await _wait(0.15)
	_check(_spectator.SelectedIndex == 1, "selection works again after unlocking")
	await _select_camera(0)
	await _wait(0.15)

	# ---- picture ----
	await _place_camera(0, Vector3(0, 1.5, 0.8), 0.0, 0.0)
	await _wait(0.3)
	await _save_picture()

	# ---- room change while holding a camera ----
	var held_body: Node3D = _spectator.Rig.ModelAt(0)
	var room_start: Vector3 = held_body.global_position
	_place(_hand, _tracker, room_start)
	await _wait(0.1)
	_squeeze(0.0)
	await _wait(0.04)
	_squeeze(1.0)
	await _wait(0.15)
	_check(held_body.IsHeld, "the camera is held before the room changes")
	_place(_hand, _tracker, room_start + Vector3(0.12, 0, 0))
	await _wait(0.15)
	var held_pos: Vector3 = held_body.global_position
	_check(held_pos.distance_to(room_start) > 0.05, "the held camera moved")
	await _open("Room")
	await _press("Midnight grid")
	await _wait(1.0)
	_check(_spectator.RoomId == "midnight", "the new room is loaded")
	_check(not _spectator.Rig.ModelAt(0).IsHeld, "a held camera is let go before the room changes")
	_check(_spectator.CameraCount == 1 and _spectator.SelectedIndex == 0, "the new room has one camera at first")
	_check(_spectator.Rig.ModelCount == 1, "the new room has one model")
	_check(_spectator.CameraTransform(0).origin.distance_to(Vector3(0.9, 1.75, 0.9)) < 0.01, "the new room starts at the default camera")
	await _wait(0.1)
	_check(_spectator.Camera.global_position.distance_to(Vector3(0.9, 1.75, 0.9)) < 0.01, "the view shows the new room's camera")
	_squeeze(0.0)
	await _wait(1.2)
	var arcade_saved := _saved_cameras("arcade")
	_check(arcade_saved.size() == 3 and arcade_saved[0].origin.distance_to(held_pos) < 0.01, "the held pose was saved to the old room")
	_check(_saved_raw_cameras("midnight").is_empty(), "nothing is saved for the new room yet")
	await _open("Room")
	await _press("Arcade room")
	await _wait(1.0)
	_check(_spectator.RoomId == "arcade" and _spectator.CameraCount == 3 and _spectator.SelectedIndex == 0, "arcade reloads its cameras and selection")
	_check(_spectator.CameraTransform(0).origin.distance_to(held_pos) < 0.01, "arcade reloads the saved pose")
	_check(_spectator.Rig.ModelCount == 3, "the three models are back")
	await _wait(0.15)
	_check(_spectator.Camera.global_position.distance_to(held_pos) < 0.01, "the view shows the reloaded camera")

	print("PASS" if _failed == 0 else "FAILED: %d" % _failed)
	quit(_failed)


func _save_picture() -> void:
	var body: Node3D = _spectator.Rig.ModelAt(0)
	var eye: Vector3 = body.global_transform * Vector3(0.11, 0.05, 0.52)
	var at: Vector3 = body.global_transform * Vector3(0.11, 0.0, 0.0)
	_photo = Camera3D.new()
	_photo.fov = 50
	_photo.near = 0.02
	_photo.cull_mask = VIEW_LAYERS | CAMERA_ONLY | OWN_EYES
	root.add_child(_photo)
	_photo.global_position = eye
	_photo.look_at(at, Vector3.UP)
	_photo.make_current()
	for i in 4:
		await process_frame
	await _wait(0.35)
	await RenderingServer.frame_post_draw
	var image := root.get_texture().get_image()
	image.convert(Image.FORMAT_RGB8)
	var folder := ProjectSettings.globalize_path("res://build")
	DirAccess.make_dir_recursive_absolute(folder)
	var path := folder.path_join("spectator.png")
	var error := image.save_png(path)
	_check(error == OK and FileAccess.file_exists(path), "saved build/spectator.png")
	_check(_brightness(image) > 3.0, "the picture is not black (%.1f)" % _brightness(image))
	_spectator.Camera.make_current()
	_photo.queue_free()
	_photo = null
	await _wait(0.1)
