extends SceneTree
## Movable cabinet places: defaults, moving, overlap, adding, removing, resetting, plain rooms,
## room changes, the prompt at an empty place and broken saved places.
## Run from the project folder, with an empty settings folder as APPDATA:
##   godot --headless --xr-mode off --path . --script res://tests/Spots.Api/anchors_test.gd -- --world=arcade --cabinets=washer,ring@left

const ACCENT := Color("#ff6fb5")
const DANGER := Color("#f0604d")
const DIM := Color("#7d766c")

var _failed := 0
var _api: Node
var _states: Node
var _worlds: Node3D
var _cabinets: Node3D
var _anchors: Node3D
var _menu: Node3D
var _panel: Control
var _origin: Node3D
var _head: Node3D
var _left_hand: XRController3D
var _tracker := XRControllerTracker.new()
var _prompt: Node3D
var _pointer: Node3D
var _camera: Camera3D


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	if not FileAccess.file_exists("res://mods/ring/manifest.json"):
		print("SKIPPED: needs WACVR in mods/ring")
		quit()
		return
	create_timer(120).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	_tracker.name = &"left_hand"
	XRServer.add_tracker(_tracker)
	_api = root.get_node("XRCade")
	_states = root.get_node("GameStates")
	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(main)
	current_scene = main
	_worlds = main.get_node("SceneRoot/WorldRoot")
	_cabinets = main.get_node("SceneRoot/CabinetRoot")
	_menu = main.get_node("SceneRoot/SettingsPanel")
	_panel = _menu.get_node("Viewport/SettingsPanel")
	_origin = main.get_node("XROrigin3D")
	_head = _origin.get_node("XRCamera3D")
	_left_hand = _origin.get_node("LeftHand")
	_pointer = _origin.get_node("RightHand/UiPointer")
	_camera = Camera3D.new()
	root.add_child(_camera)
	_camera.fov = 60
	_camera.look_at_from_position(Vector3(2.1, 2.5, 1.0), Vector3(2.1, 0, -1.8))
	# Cabinets load in the background, on a slow PC for longer than the wait.
	var loaded_by := Time.get_ticks_msec() + 60000
	while (_cabinets.IsBusy or _api.GetCabinet("ring") == null or _api.GetCabinet("washer") == null) and Time.get_ticks_msec() < loaded_by:
		await process_frame
	await _wait(0.7)
	_anchors = _cabinets.Anchors
	_prompt = _anchors.Prompt
	var ring: Node3D = _api.GetCabinet("ring")
	var washer: Node3D = _api.GetCabinet("washer")
	_check(ring != null and washer != null, "both cabinets in the room")

	# Nothing saved, nothing touched: the room behaves as before.
	_check(_anchors.RoomId == "arcade", "starts in the arcade room")
	_check(_same_ids(_anchors.GetAnchorIds(), ["middle", "right", "left"]), "own places in scene order")
	_check(_same_ids(_api.GetSpotIds(), ["middle", "right", "left"]), "the API sees the same spots")
	_check(_api.GetSpotOf("washer") == "middle" and _api.GetSpotOf("ring") == "left", "cabinets stay where they stood")
	_near_point(ring.global_position, Vector3(-2.1, 0, -1.52163), "ring at its spot")
	_near_point(washer.global_position, Vector3(0, 0, -1.52163), "washer at its spot")
	_check(_anchors.GetAnchorPosition("middle").distance_to(Vector3(0, 0, -1.52163)) < 0.01, "middle place unchanged")
	_check(_anchors.GetAnchorPosition("right").distance_to(Vector3(2.1, 0, -1.52163)) < 0.01, "right place unchanged")
	_check(_anchors.GetAnchorPosition("left").distance_to(Vector3(-2.1, 0, -1.52163)) < 0.01, "left place unchanged")
	_check(not _anchors.MoveMode, "move mode starts off")
	_check(_anchors.GetSavedText("arcade") == "" and _anchors.GetSavedText("plain") == "", "nothing saved")
	_check(_anchors.SavedTextWarnings == 0, "no broken-place warning")
	_check(not _prompt.IsOpen and _prompt.Title == "", "prompt starts closed")
	var h_middle: Node = _anchors.GetHandle("middle")
	var h_right: Node = _anchors.GetHandle("right")
	var h_left: Node = _anchors.GetHandle("left")
	_check(h_middle != null and h_right != null and h_left != null, "one handle per place")
	_check(not h_middle.OutlineVisible and not h_middle.BarVisible, "a taken place shows nothing")
	_check(not h_left.OutlineVisible and not h_left.BarVisible, "another taken place shows nothing")
	_check(h_right.OutlineVisible and not h_right.BarVisible and not h_right.RemoveVisible, "an empty place shows only its outline")
	_color_near(h_right.OutlineColor, Color(DIM.r, DIM.g, DIM.b, 0.65), "the empty outline is thin and dim")
	var idle_outline := _outline_aabb(h_right)
	_check(idle_outline.size.y < 0.1 and idle_outline.end.z < 0.75, "an empty place outside move mode has no arrow or post: %s" % idle_outline)

	# The Places fold on the Cabinets page.
	_menu.Open()
	await _wait(0.15)
	_open_tab("Cabinets")
	_check(_button("Add place") == null, "Places is folded at first")
	_unfold("Places")
	var move_switch := _switch("Move cabinets")
	var ask_switch := _switch("Ask at empty places")
	_check(move_switch != null and not move_switch.button_pressed, "Move cabinets starts off")
	_check(ask_switch != null and ask_switch.button_pressed, "Ask at empty places is on by default")
	_check(_button("Add place") != null and _button("Reset places") != null, "Add place and Reset places exist")

	# Move mode shows bars and accent outlines, also on a taken place.
	_toggle("Move cabinets")
	_check(_anchors.MoveMode, "the switch turns move mode on")
	_check(h_right.BarVisible and h_right.OutlineVisible, "empty place bar and outline in move mode")
	_check(h_middle.BarVisible and h_middle.OutlineVisible, "taken place bar and outline in move mode")
	_color_near(h_right.OutlineColor, ACCENT, "allowed outline is the accent")
	var full_outline := _outline_aabb(h_right)
	_check(full_outline.size.y > 0.9 and full_outline.end.z > 1.3, "move mode adds the arrow and the 1 m post: %s" % full_outline)
	_check(absf(h_right.BarPosition.y - _anchors.GetAnchorPosition("right").y - 1.0) < 0.02, "bar is 1 m high")
	_check(absf(h_right.BarPosition.z - (_anchors.GetAnchorPosition("right").z + 0.6)) < 0.02, "bar sits at the front edge")
	_toggle("Move cabinets")
	_check(not _anchors.MoveMode, "the switch turns move mode off")
	_check(not h_right.BarVisible and h_right.OutlineVisible, "empty place is only outlined again")
	_check(not h_middle.OutlineVisible and not h_middle.BarVisible, "taken place is hidden again")
	_toggle("Move cabinets")
	_check(_anchors.MoveMode, "move mode on for dragging")
	_menu.Close()
	await _wait(0.15)

	# Laser drag of a claimed place: the outline follows, the cabinet waits for the release.
	var start_left: Vector3 = _anchors.GetAnchorPosition("left")
	var start_ring := ring.global_position
	var saved_before_move: String = _anchors.GetSavedText("arcade")
	var offset := _laser_grab(h_left)
	await _physics(2)
	_check(h_left.IsDragging, "laser grabs the bar")
	await _laser_to(offset, -2.5, -2.5)
	_check(h_left.PreviewAllowed, "the new place is allowed")
	_near_point(h_left.PreviewPosition, Vector3(-2.5, 0, -2.5), "the outline follows the laser on the floor")
	_near_point(ring.global_position, start_ring, "the cabinet does not move while the outline is held")
	_check(not ring.global_position.is_equal_approx(Vector3(-2.5, 0, -2.5)), "the cabinet is still at the old place")
	_color_near(h_left.OutlineColor, ACCENT, "the held outline stays the accent while allowed")
	# A push of the stick turns the place by 15 degrees.
	h_left.PointerStick(_pointer, Vector2(1, 0), 0.016)
	await _physics(2)
	_check(absf(h_left.PreviewYaw - deg_to_rad(15)) < 0.01, "stick right turns 15 degrees: %s" % rad_to_deg(h_left.PreviewYaw))
	h_left.PointerStick(_pointer, Vector2.ZERO, 0.016)
	await _physics(1)
	h_left.PointerStick(_pointer, Vector2(-1, 0), 0.016)
	await _physics(2)
	_check(absf(h_left.PreviewYaw) < 0.01, "stick left turns back: %s" % rad_to_deg(h_left.PreviewYaw))
	h_left.PointerStick(_pointer, Vector2.ZERO, 0.016)
	await _physics(1)
	h_left.PointerRelease(_pointer, h_left.PreviewPosition)
	await _wait(0.6)
	_check(not h_left.IsDragging, "release ends the grab")
	_near_point(_anchors.GetAnchorPosition("left"), Vector3(-2.5, 0, -2.5), "the place moved")
	_near_point(ring.global_position, Vector3(-2.5, 0, -2.5), "the cabinet followed on release")
	_check(_api.GetSpotOf("ring") == "left" and _api.GetCabinet("ring") == ring, "the same cabinet instance stays in its spot")
	_check(_anchors.GetSavedText("arcade").length() > 0 and _anchors.GetSavedText("arcade") != saved_before_move, "the moved place is saved")
	_check(_anchors.GetSavedText("arcade").contains("left=-2.5,-2.5,0"), "the moved place is saved as plain text: '%s'" % _anchors.GetSavedText("arcade"))
	_check(start_left.distance_to(Vector3(-2.5, 0, -2.5)) > 0.1, "the place really changed")

	# A claimed place cannot be dropped on another cabinet.
	var saved_before_refusal: String = _anchors.GetSavedText("arcade")
	offset = _laser_grab(h_left)
	await _physics(2)
	await _laser_to(offset, 0, -1.5)
	_check(not h_left.PreviewAllowed, "overlap is refused")
	_check(h_left.RefusalVisible and h_left.Refusal == "Too close to another cabinet", "refusal says why: '%s'" % h_left.Refusal)
	_color_near(h_left.OutlineColor, DANGER, "refused outline is the danger colour")
	_near_point(ring.global_position, Vector3(-2.5, 0, -2.5), "the cabinet stays while the outline is refused")
	h_left.PointerRelease(_pointer, h_left.PreviewPosition)
	await _wait(0.25)
	_check(not h_left.IsDragging and not h_left.RefusalVisible, "letting go refused ends the drag")
	_near_point(_anchors.GetAnchorPosition("left"), Vector3(-2.5, 0, -2.5), "the place returns when refused")
	_near_point(h_left.PreviewPosition, Vector3(-2.5, 0, -2.5), "the outline returns when refused")
	_near_point(ring.global_position, Vector3(-2.5, 0, -2.5), "the cabinet did not move when refused")
	_check(_anchors.GetSavedText("arcade") == saved_before_refusal, "a refused move is not saved")

	# A place cannot leave the floor.
	offset = _laser_grab(h_right)
	await _physics(2)
	await _laser_to(offset, 5.0, -1.52163)
	_check(not h_right.PreviewAllowed and h_right.Refusal == "Outside of the room", "outside the floor is refused: '%s'" % h_right.Refusal)
	_check(h_right.RefusalVisible, "the outside refusal shows a label")
	_color_near(h_right.OutlineColor, DANGER, "outside outline is the danger colour")
	h_right.PointerRelease(_pointer, h_right.PreviewPosition)
	await _wait(0.25)
	_near_point(_anchors.GetAnchorPosition("right"), Vector3(2.1, 0, -1.52163), "a refused place returns inside the floor")
	_check(_anchors.GetSavedText("arcade") == saved_before_refusal, "nothing saved for the refused outside move")

	# Mouse drag of an empty place, with Q and E turning it.
	var offset_mouse := _mouse_grab(h_right)
	await _physics(1)
	_check(h_right.IsDragging, "mouse grabs the bar")
	await _mouse_to(offset_mouse, 2.6, -2.6)
	_near_point(h_right.PreviewPosition, Vector3(2.6, 0, -2.6), "the outline follows the mouse on the floor")
	await _key(KEY_E)
	await _physics(1)
	_check(absf(h_right.PreviewYaw - deg_to_rad(15)) < 0.01, "E turns 15 degrees: %s" % rad_to_deg(h_right.PreviewYaw))
	await _key(KEY_Q)
	await _physics(1)
	_check(absf(h_right.PreviewYaw) < 0.01, "Q turns back: %s" % rad_to_deg(h_right.PreviewYaw))
	var last_pixel: Vector2 = _camera.unproject_position(Vector3(2.6 - offset_mouse.x, 0, -2.6 - offset_mouse.z))
	_mouse_release(last_pixel)
	await _wait(0.4)
	_check(not h_right.IsDragging, "mouse release ends the drag")
	_near_point(_anchors.GetAnchorPosition("right"), Vector3(2.6, 0, -2.6), "the mouse moved the empty place")
	_check(_anchors.GetAnchorYaw("right") == 0.0 or absf(_anchors.GetAnchorYaw("right")) < 0.01, "the empty place kept its turn")

	# 4. A hand-held bar turns by that hand's stick, and the stick does not move the player.
	var right_before_hand: Vector3 = _anchors.GetAnchorPosition("right")
	var origin_before_hand: Transform3D = _origin.global_transform
	var player_body: Node = _origin.get_node("PlayerBody")
	var bar_front: Vector3 = h_right.BarPosition + h_right.global_basis.z.normalized() * 0.01
	_place_left_hand(bar_front + h_right.global_basis.z.normalized() * 0.05)
	await _wait(0.2)
	_left_grip(1.0)
	await _physics(4)
	_check(h_right.IsDragging, "a hand squeeze at the bar takes hold of it")
	_left_stick(Vector2(1, 0))
	await _physics(4)
	_check(absf(h_right.PreviewYaw - deg_to_rad(15)) < 0.01, "the hand holder's stick turns the bar 15 degrees: %s" % rad_to_deg(h_right.PreviewYaw))
	_check(_origin.global_transform.origin.distance_to(origin_before_hand.origin) < 0.02 and _origin.global_basis.get_rotation_quaternion().angle_to(origin_before_hand.basis.get_rotation_quaternion()) < 0.01, "the held hand's stick does not turn the player")
	_left_stick(Vector2.ZERO)
	await _physics(2)
	_left_stick(Vector2(-1, 0))
	await _physics(4)
	_check(absf(h_right.PreviewYaw) < 0.01, "a second hand stick push turns the bar back: %s" % rad_to_deg(h_right.PreviewYaw))
	_left_stick(Vector2.ZERO)
	await _physics(2)
	player_body.SwapSticks = true
	origin_before_hand = _origin.global_transform
	_left_stick(Vector2(0, 1))
	await _physics(6)
	_check(_origin.global_transform.origin.distance_to(origin_before_hand.origin) < 0.02, "the held hand's stick does not walk the player")
	player_body.SwapSticks = false
	_left_stick(Vector2.ZERO)
	await _physics(2)
	_left_grip(0.0)
	await _wait(0.3)
	_check(not h_right.IsDragging, "releasing the hand lets the bar go")
	_near_point(_anchors.GetAnchorPosition("right"), right_before_hand, "the hand-held bar stayed in place")

	# Saved places come back after a room change and back, with the same cabinets.
	var saved_arcade: String = _anchors.GetSavedText("arcade")
	await _switch_room("Midnight grid")
	_check(_anchors.RoomId == "midnight", "changed to midnight")
	_check(_same_ids(_anchors.GetAnchorIds(), ["middle", "right", "left"]), "midnight own places")
	_check(_api.GetCabinet("ring") == ring and _api.GetCabinet("washer") == washer, "room change keeps both cabinet instances")
	_near_point(_anchors.GetAnchorPosition("middle"), Vector3(0, 0, -1.52163), "midnight middle place")
	_near_point(_anchors.GetAnchorPosition("right"), Vector3(2.4, 0, -1.52163), "midnight right place")
	_near_point(_anchors.GetAnchorPosition("left"), Vector3(-2.4, 0, -1.52163), "midnight left place")
	_check(_anchors.GetSavedText("midnight") == "", "midnight has nothing saved")
	await _switch_room("Arcade room")
	_check(_anchors.RoomId == "arcade", "back in the arcade")
	_check(_api.GetCabinet("ring") == ring and _api.GetCabinet("washer") == washer, "coming back keeps both instances")
	_near_point(_anchors.GetAnchorPosition("left"), Vector3(-2.5, 0, -2.5), "the moved claimed place comes back")
	_near_point(_anchors.GetAnchorPosition("right"), Vector3(2.6, 0, -2.6), "the moved empty place comes back")
	_near_point(ring.global_position, Vector3(-2.5, 0, -2.5), "the ring is at its moved place again")
	_check(_api.GetSpotOf("ring") == "left" and _api.GetSpotOf("washer") == "middle", "the cabinets keep their places")
	_check(_anchors.GetSavedText("arcade") == saved_arcade, "the saved text is unchanged")

	# Add a place 1.6 m in front of the head, facing it, snapped, and keep it across a room change.
	_open_tab("Cabinets")
	_unfold("Places")
	_stand(0, 0, Vector3(0, 0, -1))
	await _wait(0.1)
	_press("Add place")
	await _wait(0.6)
	_check(_same_ids(_anchors.GetAnchorIds(), ["middle", "right", "left", "anchor_1"]), "a new place is added as anchor_1")
	_near_point(_anchors.GetAnchorPosition("anchor_1"), Vector3(0, 0, -1.6), "the new place is 1.6 m in front")
	_check(absf(_anchors.GetAnchorYaw("anchor_1")) < 0.01, "the new place faces the head")
	_check(not _anchors.IsTaken("anchor_1"), "the new place is free")
	var added_spot: Node = _api.GetSpot("anchor_1")
	_check(added_spot != null and added_spot.get_parent() == _anchors, "the new place is a CabinetSpot below CabinetAnchors")
	_check(added_spot != null and added_spot.SpotId == "anchor_1" and added_spot.GetLabel() == "Place 1", "the new spot has its id and label")
	_check(_api.GetSpotIds().has("anchor_1"), "the API lists the added spot")
	var h_added: Node = _anchors.GetHandle("anchor_1")
	_check(h_added != null and h_added.BarVisible and h_added.RemoveVisible, "a free added place shows its bar and Remove")
	_check(_anchors.GetSavedText("arcade").length() > 0, "the added place is saved")
	_check(_anchors.GetSavedText("arcade").contains("anchor_1=0,-1.6,0,Place 1"), "the added place is saved as plain text with its label: '%s'" % _anchors.GetSavedText("arcade"))
	var saved_json = JSON.parse_string(FileAccess.get_file_as_string("user://settings.json"))
	_check(saved_json is Dictionary and saved_json.get("cabinets", {}).get("anchors", {}).get("arcade", "").length() > 0, "saved under cabinets.anchors.arcade")
	_check(not FileAccess.get_file_as_string("user://settings.json").to_lower().contains("move"), "move mode is not saved")
	await _switch_room("Plain floor")
	_check(_anchors.RoomId == "plain", "changed to plain while a place is added")
	await _switch_room("Arcade room")
	_check(_same_ids(_anchors.GetAnchorIds(), ["middle", "right", "left", "anchor_1"]), "the added place survived the room change")
	_near_point(_anchors.GetAnchorPosition("anchor_1"), Vector3(0, 0, -1.6), "the added place came back at its pose")
	_check(_api.GetSpot("anchor_1") != null and _api.GetCabinet("ring") == ring, "the added spot and the ring are back")
	_near_point(ring.global_position, Vector3(-2.5, 0, -2.5), "the ring kept its moved place")

	# Remove a free added place with the mouse.
	h_added = _anchors.GetHandle("anchor_1")
	_click_node(h_added.RemoveNode)
	await _wait(0.6)
	_check(_same_ids(_anchors.GetAnchorIds(), ["middle", "right", "left"]), "Remove takes the added place away")
	_check(_api.GetSpot("anchor_1") == null and _anchors.GetHandle("anchor_1") == null, "its spot and handle are gone")
	_anchors.ReloadPlaces()
	await _wait(0.5)
	_check(_same_ids(_anchors.GetAnchorIds(), ["middle", "right", "left"]), "the removed place is not saved")
	_check(_api.GetCabinet("ring") == ring, "reloading places keeps the cabinet instance")

	# Reset puts the room's own places back and removes added ones.
	_open_tab("Cabinets")
	_unfold("Places")
	_stand(0, 0, Vector3(0, 0, -1))
	await _wait(0.1)
	_press("Add place")
	await _wait(0.5)
	_check(_anchors.GetAnchorIds().has("anchor_1"), "a place is added before the reset")
	_press("Reset places")
	await _wait(0.6)
	_check(_same_ids(_anchors.GetAnchorIds(), ["middle", "right", "left"]), "reset leaves only the room's own places")
	_check(_api.GetSpot("anchor_1") == null, "the added spot is gone after reset")
	_near_point(_anchors.GetAnchorPosition("middle"), Vector3(0, 0, -1.52163), "middle is back at its first pose")
	_near_point(_anchors.GetAnchorPosition("right"), Vector3(2.1, 0, -1.52163), "right is back at its first pose")
	_near_point(_anchors.GetAnchorPosition("left"), Vector3(-2.1, 0, -1.52163), "left is back at its first pose")
	_near_point(ring.global_position, Vector3(-2.1, 0, -1.52163), "the ring moved back with its place")
	_check(_api.GetCabinet("ring") == ring and _api.GetCabinet("washer") == washer, "reset keeps both cabinet instances")
	_check(_anchors.GetSavedText("arcade") == "", "reset clears the saved places of the room")

	# Plain floor keeps its row without spots; Add place makes row places first.
	_toggle("Move cabinets")
	_check(not _anchors.MoveMode, "move mode off before the plain room")
	await _switch_room("Plain floor")
	_check(_anchors.RoomId == "plain" and _anchors.GetAnchorIds().is_empty(), "plain has no places")
	_check(_api.GetSpotIds().is_empty() and _api.GetSpotOf("ring") == "", "plain still has no spots")
	_near_point(_api.GetCabinet("washer").global_position, Vector3(-0.825, 0, -1.52163), "plain row: washer on the left")
	_near_point(_api.GetCabinet("ring").global_position, Vector3(1.275, 0, -1.52163), "plain row: ring on the right")
	_check(_api.GetCabinet("ring") == ring and _api.GetCabinet("washer") == washer, "plain keeps the cabinet instances")
	_check(_anchors.GetSavedText("plain") == "", "plain has nothing saved")
	_open_tab("Cabinets")
	_unfold("Places")
	_stand(0, 0, Vector3(0, 0, -1))
	await _wait(0.1)
	_press("Add place")
	await _wait(0.7)
	_check(_same_ids(_anchors.GetAnchorIds(), ["anchor_1", "anchor_2", "anchor_3"]), "Add place makes a place per row cabinet, then the new one")
	_check(_same_ids(_api.GetSpotIds(), ["anchor_1", "anchor_2", "anchor_3"]), "the row places are CabinetSpots")
	_check(_api.GetSpotOf("washer") == "anchor_1" and _api.GetSpotOf("ring") == "anchor_2", "row cabinets stand on their row places")
	_near_point(_anchors.GetAnchorPosition("anchor_1"), Vector3(-0.825, 0, -1.52163), "washer's row place where it stood")
	_near_point(_anchors.GetAnchorPosition("anchor_2"), Vector3(1.275, 0, -1.52163), "ring's row place where it stood")
	_near_point(_anchors.GetAnchorPosition("anchor_3"), Vector3(0, 0, -1.6), "the new place is in front of the head")
	_check(not _anchors.IsTaken("anchor_3"), "the new place stays free")
	_near_point(_api.GetCabinet("washer").global_position, Vector3(-0.825, 0, -1.52163), "washer did not move")
	_near_point(_api.GetCabinet("ring").global_position, Vector3(1.275, 0, -1.52163), "ring did not move")
	_check(_anchors.GetSavedText("plain").length() > 0, "plain row places are saved")
	_press("Reset places")
	await _wait(0.7)
	_check(_anchors.GetAnchorIds().is_empty() and _api.GetSpotIds().is_empty(), "reset returns plain to a row without spots")
	_near_point(_api.GetCabinet("washer").global_position, Vector3(-0.825, 0, -1.52163), "washer is back in the row")
	_near_point(_api.GetCabinet("ring").global_position, Vector3(1.275, 0, -1.52163), "ring is back in the row")
	_check(_api.GetCabinet("ring") == ring and _api.GetCabinet("washer") == washer, "reset in plain keeps the instances")
	_check(_anchors.GetSavedText("plain") == "", "plain has nothing saved after reset")

	await _switch_room("Arcade room")
	_check(_anchors.RoomId == "arcade" and _api.GetCabinet("ring") == ring, "back in the arcade with the ring")
	_check(_api.GetSpotOf("washer") == "middle", "washer is back at middle")
	var empty_id := "left"
	if _api.GetSpotOf("ring") == "left":
		empty_id = "right"
	_check(_api.GetSpotOf("ring") != empty_id, "there is one empty place")
	var empty_pos: Vector3 = _anchors.GetAnchorPosition(empty_id)
	var empty_title: String = _api.GetSpot(empty_id).GetLabel()
	_menu.Close()
	await _wait(0.2)

	# The prompt waits at an empty place, opens, and closes by Not now.
	_stand(0, 0, Vector3(0, 0, -1))
	await _wait(0.25)
	_check(not _prompt.IsOpen, "the prompt is closed far away")
	_stand(empty_pos.x, empty_pos.z + 0.75, Vector3(0, 0, -1))
	await _wait(0.3)
	_check(not _prompt.IsOpen, "the prompt waits before 0.6 s")
	await _wait(0.45)
	_check(_prompt.IsOpen, "the prompt opens after the dwell")
	_check(_prompt.PlaceId == empty_id and _prompt.Title == empty_title, "the prompt names the place: '%s'" % _prompt.Title)
	_near_point(_prompt.global_position, Vector3(empty_pos.x, 1.3, empty_pos.z), "the prompt stands 1.3 m high at the place")
	_check(_prompt.PanelSize.y > 0.2 and _prompt.PanelSize.y < 0.492, "the prompt height follows its content: %.3f m" % _prompt.PanelSize.y)
	_check(is_equal_approx(_prompt.PanelSize.x, 0.82) and _prompt.ViewSize.x == 900, "the prompt keeps its width and text scale")
	_check(_prompt.Viewport.find_children("*", "ScrollContainer", true, false).size() == 1, "the prompt has a scroll container for long content")
	var prompt_error: Label = _prompt.Viewport.find_child("Error", true, false)
	_check(prompt_error != null and not prompt_error.visible, "the prompt shows no error line when there is none")
	var to_head: Vector3 = _head.global_position - _prompt.global_position
	to_head.y = 0
	_check(_prompt.global_basis.z.normalized().dot(to_head.normalized()) > 0.99, "the prompt faces the head")
	var cards := _prompt_cards()
	_check(cards.size() == 2, "one card per available cabinet (%d)" % cards.size())
	var names := []
	for card: Button in cards:
		names.append(card.accessibility_name)
		_check(_has_note(card, "Moves here"), "a cabinet standing elsewhere says Moves here: %s" % card.accessibility_name)
	names.sort()
	_check(names == ["MaiDXR", "WACVR"], "the cards are the available cabinets: %s" % [names])
	_check(_prompt_press("Not now"), "Not now exists")
	await _wait(0.15)
	_check(not _prompt.IsOpen, "Not now closes the prompt")
	await _wait(0.8)
	_check(not _prompt.IsOpen, "it stays closed while the head stays near")
	_stand(empty_pos.x, empty_pos.z + 1.8, Vector3(0, 0, -1))
	await _wait(0.25)
	_stand(empty_pos.x, empty_pos.z + 0.75, Vector3(0, 0, -1))
	await _wait(0.3)
	_check(not _prompt.IsOpen, "after leaving it waits again")
	await _wait(0.45)
	_check(_prompt.IsOpen, "after leaving beyond 1.6 m it opens again")
	_stand(empty_pos.x, empty_pos.z + 1.8, Vector3(0, 0, -1))
	await _wait(0.25)
	_check(not _prompt.IsOpen, "walking beyond 1.6 m closes the prompt")
	_stand(empty_pos.x, empty_pos.z + 0.75, Vector3(0, 0, -1))
	await _wait(0.8)
	_check(_prompt.IsOpen, "it opens again after walking back")

	# Move mode, the settings panel, the lock and a running game keep it shut.
	_anchors.SetMoveMode(true)
	await _wait(0.15)
	_check(not _prompt.IsOpen, "move mode dismisses the prompt")
	await _wait(0.7)
	_check(not _prompt.IsOpen, "move mode keeps the prompt shut")
	_anchors.SetMoveMode(false)
	await _wait(0.8)
	_check(_prompt.IsOpen, "the prompt opens again after move mode")
	_menu.Open()
	await _wait(0.15)
	_check(not _prompt.IsOpen, "an open settings panel closes the prompt")
	await _wait(0.8)
	_check(not _prompt.IsOpen, "the settings panel keeps the prompt shut")
	_menu.Close()
	await _wait(0.8)
	_check(_prompt.IsOpen, "closing the settings panel lets it open again")
	_stand(empty_pos.x, empty_pos.z + 1.8, Vector3(0, 0, -1))
	await _wait(0.25)
	_menu.Open()
	await _wait(0.15)
	_press("Turn play lock on")
	_stand(empty_pos.x, empty_pos.z + 0.75, Vector3(0, 0, -1))
	await _wait(0.8)
	_check(not _prompt.IsOpen, "play lock keeps the prompt shut")
	_menu.Open()
	await _wait(0.15)
	_press("Turn play lock off")
	_menu.Close()
	await _wait(0.8)
	_check(_prompt.IsOpen, "unlocking lets it open again")
	_stand(empty_pos.x, empty_pos.z + 1.8, Vector3(0, 0, -1))
	await _wait(0.25)
	_menu.Open()
	await _wait(0.15)
	_open_tab("Cabinets")
	_unfold("Places")
	_toggle("Ask at empty places")
	_menu.Close()
	_stand(empty_pos.x, empty_pos.z + 0.75, Vector3(0, 0, -1))
	await _wait(0.8)
	_check(not _prompt.IsOpen, "Ask at empty places off keeps it shut")
	_menu.Open()
	await _wait(0.15)
	_toggle("Ask at empty places")
	_menu.Close()
	await _wait(0.8)
	_check(_prompt.IsOpen, "turning Ask at empty places on opens it again")
	_stand(empty_pos.x, empty_pos.z + 1.8, Vector3(0, 0, -1))
	await _wait(0.25)
	_states.ForcePhase("washer", "Playing")
	await _wait(0.1)
	_stand(empty_pos.x, empty_pos.z + 0.75, Vector3(0, 0, -1))
	await _wait(0.8)
	_check(not _prompt.IsOpen, "a game in Playing keeps the prompt shut")
	_states.ClearForcedPhase("washer")
	await _wait(0.8)
	_check(_prompt.IsOpen, "with no game playing it opens again")

	# A choice at the prompt goes through the board and the loader, keeping the cabinet instance.
	var old_ring_spot: String = _api.GetSpotOf("ring")
	var hold_old: Node = _anchors.GetHandle(old_ring_spot)
	var ring_card := _prompt_card("WACVR")
	_check(ring_card != null, "there is a WACVR card")
	if ring_card != null:
		await _prompt_click(ring_card)
	await _wait(0.9)
	_check(not _prompt.IsOpen, "a choice closes the prompt")
	_check(_api.GetSpotOf("ring") == empty_id, "the chosen cabinet now stands at the place")
	_check(_api.GetCabinet("ring") == ring, "choosing it kept the same cabinet instance")
	_near_point(ring.global_position, empty_pos, "the cabinet moved to the chosen place")
	_check(hold_old != null and hold_old.OutlineVisible and not hold_old.BarVisible, "the old place is empty and shows only its dim outline")
	await _wait(0.8)
	_check(not _prompt.IsOpen, "after a choice it does not reopen while the head stays")

	# Broken saved text falls back to the room's own places with one warning.
	_anchors.SetMoveMode(true)
	await _wait(0.1)
	var moved_handle: Node = _anchors.GetHandle(old_ring_spot)
	offset = _laser_grab(moved_handle)
	await _physics(2)
	await _laser_to(offset, -3.0 if old_ring_spot == "left" else 3.0, -3.0)
	moved_handle.PointerRelease(_pointer, moved_handle.PreviewPosition)
	await _wait(0.5)
	_anchors.SetMoveMode(false)
	_check(_anchors.GetSavedText("arcade").length() > 0, "a moved place is saved before corrupting it")
	var warnings_before: int = _anchors.SavedTextWarnings
	_anchors.SetSavedText("arcade", "AAAA")
	_anchors.ReloadPlaces()
	await _wait(0.5)
	_check(_anchors.SavedTextWarnings == warnings_before + 1, "broken text gives one warning")
	_check(_anchors.GetSavedText("arcade") == "AAAA", "broken text is left as it was")
	_check(_same_ids(_anchors.GetAnchorIds(), ["middle", "right", "left"]), "broken text leaves the room's own places")
	_near_point(_anchors.GetAnchorPosition("middle"), Vector3(0, 0, -1.52163), "own place middle after broken text")
	_near_point(_anchors.GetAnchorPosition("right"), Vector3(2.1, 0, -1.52163), "own place right after broken text")
	_near_point(_anchors.GetAnchorPosition("left"), Vector3(-2.1, 0, -1.52163), "own place left after broken text")
	_check(_api.GetCabinet("ring") == ring and _api.GetCabinet("washer") == washer, "broken text keeps both instances")
	_anchors.ReloadPlaces()
	await _wait(0.3)
	_check(_anchors.SavedTextWarnings == warnings_before + 1, "the same broken text warns once")
	_anchors.SetSavedText("arcade", "")
	_anchors.ReloadPlaces()
	await _wait(0.4)
	_check(_anchors.GetSavedText("arcade") == "", "clearing the broken text works")
	_check(_same_ids(_anchors.GetAnchorIds(), ["middle", "right", "left"]), "own places remain after clearing")
	_near_point(_anchors.GetAnchorPosition("right"), Vector3(2.1, 0, -1.52163), "right stays at its first pose")
	_near_point(_anchors.GetAnchorPosition("left"), Vector3(-2.1, 0, -1.52163), "left stays at its first pose")

	# "Update room" in the chooser goes through the board as well: empty a place, then fill it again.
	_menu.Open()
	await _wait(0.15)
	_open_tab("Cabinets")
	_press_spot("left")
	_check(_button("Empty spot") != null, "Empty spot exists")
	_press("Empty spot")
	_press("Update room")
	await _wait(0.8)
	_check(_api.GetCabinet("ring") == null and _api.GetSpotOf("ring") == "", "Update room emptied the left place")
	_check(_api.GetCabinet("washer") == washer and _api.GetSpotOf("washer") == "middle", "Update room kept the other cabinet")
	_check(not _anchors.IsTaken("left") and _same_ids(_anchors.GetAnchorIds(), ["middle", "right", "left"]), "the room's places stay")
	_press_spot("left")
	_choose_cabinet_card("WACVR")
	_press("Update room")
	await _wait(0.8)
	_check(_api.GetSpotOf("ring") == "left", "Update room put the cabinet back")
	_check(_api.GetCabinet("ring") != null and _api.GetCabinet("washer") == washer, "the cabinet is back and the other stays")
	_near_point(_api.GetCabinet("ring").global_position, Vector3(-2.1, 0, -1.52163), "the cabinet stands at the left place")
	_menu.Close()
	await _wait(0.15)

	# 3. Play lock hides bars and Remove, stops a held drag, and disables the page controls.
	_menu.Open()
	await _wait(0.15)
	_open_tab("Cabinets")
	_unfold("Places")
	_stand(0, 0, Vector3(0, 0, -1))
	await _wait(0.1)
	_press("Add place")
	await _wait(0.5)
	_check(_anchors.GetAnchorIds().has("anchor_1"), "play lock setup adds a free place")
	_toggle("Move cabinets")
	_menu.Close()
	await _wait(0.15)
	var h_lock: Node = _anchors.GetHandle("anchor_1")
	_check(h_lock != null and h_lock.BarVisible and h_lock.RemoveVisible, "move mode shows the added place's bar and Remove")
	var lock_before: Vector3 = _anchors.GetAnchorPosition("anchor_1")
	var lock_yaw_before: float = _anchors.GetAnchorYaw("anchor_1")
	var offset_lock := _laser_grab(h_lock)
	await _physics(2)
	await _laser_to(offset_lock, 1.5, -2.0)
	h_lock.PointerStick(_pointer, Vector2(1, 0), 0.016)
	await _physics(2)
	_check(h_lock.IsDragging and absf(h_lock.PreviewYaw - deg_to_rad(15)) < 0.01, "the bar is held and turned before play lock")
	_menu.Open()
	await _wait(0.15)
	_open_tab("Cabinets")
	_unfold("Places")
	_press("Turn play lock on")
	await _wait(0.35)
	_check(not h_lock.IsDragging, "play lock lets a held bar go")
	_check(not h_lock.BarVisible and not h_lock.RemoveVisible, "play lock hides the bar and Remove button")
	_near_point(_anchors.GetAnchorPosition("anchor_1"), lock_before, "play lock does not move a held place")
	_check(absf(_anchors.GetAnchorYaw("anchor_1") - lock_yaw_before) < 0.01, "play lock does not keep the turned pose")
	h_lock.PointerPress(_pointer, h_lock.BarPosition)
	h_lock.PointerStick(_pointer, Vector2(1, 0), 0.016)
	_check(not h_lock.IsDragging and absf(h_lock.PreviewYaw - lock_yaw_before) < 0.01, "no bar turn works while play locked")
	h_lock.RemoveNode.PointerPress(_pointer, h_lock.BarPosition)
	await _wait(0.2)
	_check(_anchors.GetAnchorIds().has("anchor_1"), "Remove does nothing while play locked")
	_menu.Open()
	await _wait(0.15)
	_open_tab("Cabinets")
	_unfold("Places")
	var locked_move := _switch("Move cabinets")
	var locked_add := _button("Add place")
	var locked_reset := _button("Reset places")
	_check(locked_move != null and locked_move.disabled, "Move cabinets is disabled while play locked")
	_check(locked_add != null and locked_add.disabled, "Add place is disabled while play locked")
	_check(locked_reset != null and locked_reset.disabled, "Reset places is disabled while play locked")
	_press("Turn play lock off")
	await _wait(0.25)
	_menu.Open()
	await _wait(0.15)
	_open_tab("Cabinets")
	_unfold("Places")
	_check(_switch("Move cabinets") != null and not _switch("Move cabinets").disabled, "Move cabinets is enabled again after unlocking")
	_check(_button("Add place") != null and not _button("Add place").disabled and _button("Reset places") != null and not _button("Reset places").disabled, "Add place and Reset places are enabled again after unlocking")
	_check(h_lock.BarVisible and h_lock.RemoveVisible, "unlocking shows the bar and Remove button again")
	_toggle("Move cabinets")
	_check(not _anchors.MoveMode, "move mode turns off after the lock test")

	# 7. Refused Add place and successful Reset places show the reason or nothing, never success text.
	_anchors.SetSavedText("arcade", "anchor_1=1.5,-2.0,0,Place 1;anchor_2=-1.5,-2.0,0,Place 2;anchor_3=1.5,1.0,0,Place 3;anchor_4=-1.5,1.0,0,Place 4;anchor_5=0,1.5,0,Place 5")
	_anchors.ReloadPlaces()
	await _wait(0.7)
	_check(_anchors.GetAnchorIds().size() == 8, "eight places are loaded before the refused Add place")
	_open_tab("Cabinets")
	_unfold("Places")
	_stand(0, 0, Vector3(0, 0, -1))
	await _wait(0.1)
	_press("Add place")
	await _wait(0.3)
	_check(_has_label("No more places in this room"), "a refused Add place shows its reason on the page")
	_check(not _has_label("Place added"), "a refused Add place shows no success text")
	_press("Reset places")
	await _wait(0.8)
	_check(_same_ids(_anchors.GetAnchorIds(), ["middle", "right", "left"]), "Reset places restores the room's own places")
	_check(not _has_label("Places reset") and not _has_label("No more places in this room"), "Reset places shows neither success text nor the old problem")
	_menu.Close()
	await _wait(0.2)

	# 1. A made-up room with two own spots 0.5 m apart and both cabinets.
	_load_close_room()
	_anchors.ReloadPlaces()
	await _wait(1.0)
	var close_ids: PackedStringArray = _anchors.GetAnchorIds()
	_check(close_ids.size() == 2 and close_ids.has("close_a") and close_ids.has("close_b"), "the made-up room has two close own places")
	_near_point(_anchors.GetAnchorPosition("close_a"), Vector3(-0.25, 0, -1.2), "the first close own place is at x -0.25")
	_near_point(_anchors.GetAnchorPosition("close_b"), Vector3(0.25, 0, -1.2), "the second close own place is at x 0.25")
	var ring_spot: String = _api.GetSpotOf("ring")
	var washer_spot: String = _api.GetSpotOf("washer")
	_check(ring_spot != "" and washer_spot != "" and ring_spot != washer_spot, "both cabinets stand on the two close own places")
	_check(_anchors.IsTaken("close_a") and _anchors.IsTaken("close_b"), "both close own places are claimed")
	_stand(0.0, -0.25, Vector3(0, 0, -1))
	await _wait(0.9)
	_check(not _prompt.IsOpen, "no prompt opens on a close own place that has a cabinet")
	_menu.Open()
	await _wait(0.15)
	_open_tab("Cabinets")
	_unfold("Places")
	_press_spot("close a")
	var ring_at_a: bool = _api.GetSpotOf("ring") == "close_a"
	_choose_cabinet_card("MaiDXR" if ring_at_a else "WACVR")
	_press("Update room")
	await _wait(0.8)
	_check(_api.GetSpotOf("washer" if ring_at_a else "ring") == "close_a", "Update room accepts a cabinet on a close own place")
	_check(_anchors.IsTaken("close_a") and _anchors.IsTaken("close_b"), "both close own places stay claimed after Update room")

	print("anchors: %s" % ("all checks passed" if _failed == 0 else "%d checks FAILED" % _failed))
	quit(_failed)


# ---- settings panel ------------------------------------------------------

func _control(name: String) -> Control:
	for node: Control in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and (node.accessibility_name == name or (node is Button and node.text == name)):
			return node
	return null


func _switch(name: String) -> BaseButton:
	for node: Control in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and node is BaseButton and node.accessibility_name == name:
			return node
	return null


func _button(text: String) -> Button:
	for node: Control in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and node is Button and node.text == text:
			return node
	return null


func _has_label(text: String) -> bool:
	for node: Label in _panel.find_children("*", "Label", true, false):
		if node.is_visible_in_tree() and node.text == text:
			return true
	return false


func _press(name: String) -> void:
	var button := _control(name) as BaseButton
	_check(button != null and not button.disabled, "button '%s'" % name)
	if button:
		button.pressed.emit()
	await _wait(0.2)


func _press_spot(spot: String) -> void:
	for node: Control in _panel.find_children("*", "Button", true, false):
		if node.is_visible_in_tree() and node is Button and node.text.to_lower().begins_with(spot + "\n"):
			node.pressed.emit()
			return
	_check(false, "spot button '%s'" % spot)


func _choose_cabinet_card(cabinet: String) -> void:
	for node: Control in _panel.find_children("*", "Button", true, false):
		if node.is_visible_in_tree() and node is Button and node.accessibility_name == cabinet and node.custom_minimum_size.y > 200:
			node.button_pressed = true
			return
	_check(false, "chooser card '%s'" % cabinet)


func _toggle(name: String) -> void:
	var toggle := _switch(name)
	_check(toggle != null and not toggle.disabled, "switch '%s'" % name)
	if toggle:
		toggle.button_pressed = not toggle.button_pressed
	await _wait(0.25)


func _unfold(title: String) -> void:
	var bar := _control(title) as BaseButton
	_check(bar != null and bar.toggle_mode, "fold '%s'" % title)
	if bar:
		bar.button_pressed = true
	await _wait(0.2)


func _open_tab(tab: String) -> void:
	var at: int = _panel.TabTitles.find(tab)
	_check(at >= 0, "tab '%s'" % tab)
	if at >= 0:
		_panel.SelectTab(at)
	await _wait(0.15)


func _switch_room(display: String) -> void:
	if not _menu.IsOpen:
		_menu.Open()
		await _wait(0.15)
	_open_tab("Room / Rooms")
	_press(display)
	await _wait(0.7)


func _load_close_room() -> void:
	var old: Node = _worlds.get_child(0)
	_worlds.remove_child(old)
	old.queue_free()
	var room := Node3D.new()
	var spot_script = load("res://Scripts/Api/CabinetSpot.cs")
	for data in [["close_a", "Close A", Vector3(-0.25, 0, -1.2)], ["close_b", "Close B", Vector3(0.25, 0, -1.2)]]:
		var spot: Marker3D = spot_script.new()
		spot.name = data[0]
		spot.SpotId = data[0]
		spot.Label = data[1]
		spot.position = data[2]
		room.add_child(spot)
	_worlds.add_child(room)


# ---- the room, the player and the prompt ---------------------------------

func _stand(x: float, z: float, direction: Vector3) -> void:
	_origin.global_position += Vector3(x - _head.global_position.x, 0, z - _head.global_position.z)
	_head.look_at(_head.global_position + direction, Vector3.UP)


func _prompt_cards() -> Array:
	var found := []
	for node: Node in _prompt.Viewport.find_children("*", "Button", true, false):
		if node.get_parent() is GridContainer and node.get_parent().name == "Cards":
			found.append(node)
	return found


func _prompt_card(cabinet: String) -> Button:
	for card: Button in _prompt_cards():
		if card.accessibility_name == cabinet:
			return card
	return null


func _has_note(card: Button, text: String) -> bool:
	for label: Label in card.find_children("*", "Label", true, false):
		if label.visible and label.text == text:
			return true
	return false


func _prompt_press(text: String) -> bool:
	for node: Node in _prompt.Viewport.find_children("*", "Button", true, false):
		if node is Button and node.text == text:
			node.pressed.emit()
			return true
	return false


func _prompt_click(card: Button) -> void:
	var resolution: Vector2 = _prompt.Viewport.get_visible_rect().size
	var centre: Vector2 = card.get_global_rect().get_center()
	var fraction: Vector2 = centre / resolution
	var size: Vector2 = _prompt.PanelSize
	var local := Vector3((fraction.x - 0.5) * size.x, (0.5 - fraction.y) * size.y, 0)
	var world: Vector3 = _prompt.Content.to_global(local)
	_prompt.PointerPress(_pointer, world)
	await _wait(0.12)
	_prompt.PointerRelease(_pointer, world)
	await _wait(0.2)


# ---- dragging with the laser and the mouse --------------------------------

func _laser_grab(handle: Node) -> Vector3:
	_pointer.global_position = handle.BarPosition + Vector3(0, 1.5, 0)
	_pointer.global_basis = Basis(Vector3.RIGHT, -PI / 2)
	var anchor: Vector3 = _anchors.GetAnchorPosition(handle.AnchorId)
	var floor_position := Vector2(_pointer.global_position.x, _pointer.global_position.z)
	handle.PointerPress(_pointer, handle.BarPosition)
	return Vector3(anchor.x - floor_position.x, 0, anchor.z - floor_position.y)


func _laser_to(offset: Vector3, x: float, z: float) -> void:
	_pointer.global_position = Vector3(x - offset.x, 1.5, z - offset.z)
	await _physics(2)


func _mouse_grab(handle: Node) -> Vector3:
	var pixel: Vector2 = _camera.unproject_position(handle.BarPosition)
	var press := InputEventMouseButton.new()
	press.button_index = MOUSE_BUTTON_LEFT
	press.pressed = true
	press.position = pixel
	press.global_position = pixel
	var body: Node = handle.get_node("Bar/PointerBody")
	body.input_event.emit(_camera, press, handle.BarPosition, Vector3.BACK, 0)
	var plane := Plane(Vector3.UP, 0)
	var hit: Vector3 = plane.intersects_ray(_camera.project_ray_origin(pixel), _camera.project_ray_normal(pixel))
	var anchor: Vector3 = _anchors.GetAnchorPosition(handle.AnchorId)
	return Vector3(anchor.x - hit.x, 0, anchor.z - hit.z)


func _mouse_to(offset: Vector3, x: float, z: float) -> void:
	var pixel: Vector2 = _camera.unproject_position(Vector3(x - offset.x, 0, z - offset.z))
	var motion := InputEventMouseMotion.new()
	motion.position = pixel
	motion.global_position = pixel
	root.push_input(motion, true)
	await _physics(2)


func _mouse_release(pixel: Vector2) -> void:
	var release := InputEventMouseButton.new()
	release.button_index = MOUSE_BUTTON_LEFT
	release.pressed = false
	release.position = pixel
	release.global_position = pixel
	root.push_input(release, true)


## Moves the left hand so that its tracking ball is at this point.
func _place_left_hand(point: Vector3) -> void:
	var ball: Vector3 = _left_hand.get_node("LHandBall").position
	var pose: Transform3D = _origin.global_transform.affine_inverse() * Transform3D(Basis.IDENTITY, point - ball)
	_tracker.set_pose("default", pose, Vector3.ZERO, Vector3.ZERO, XRPose.XR_TRACKING_CONFIDENCE_HIGH)


func _left_stick(value: Vector2) -> void:
	_tracker.set_input("primary", value)


func _left_grip(amount: float) -> void:
	_tracker.set_input("grip", amount)


func _key(code: Key) -> void:
	for down in [true, false]:
		var event := InputEventKey.new()
		event.keycode = code
		event.physical_keycode = code
		event.pressed = down
		Input.parse_input_event(event)
		await _physics(1)


func _click_node(node: Node3D) -> void:
	var press := InputEventMouseButton.new()
	press.button_index = MOUSE_BUTTON_LEFT
	press.pressed = true
	var body: Node = node.get_node("PointerBody")
	body.input_event.emit(_camera, press, node.global_position, Vector3.BACK, 0)


func _outline_aabb(handle: Node) -> AABB:
	var mesh: Mesh = handle.get_node("Outline").mesh
	return mesh.get_aabb()


# ---- small checks --------------------------------------------------------

func _near_point(point: Vector3, expected: Vector3, what: String, tolerance := 0.02) -> void:
	if point.distance_to(expected) > tolerance:
		_fail("%s: %s, expected %s" % [what, point, expected])


func _color_near(colour: Color, expected: Color, what: String) -> void:
	if not colour.is_equal_approx(expected):
		_fail("%s: %s, expected %s" % [what, colour, expected])


func _same_ids(got, expected: Array) -> bool:
	var values := []
	for value in got:
		values.append(str(value))
	return values == expected


func _physics(count: int) -> void:
	for i in count:
		await physics_frame


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _check(ok: bool, what: String) -> void:
	if not ok:
		_fail(what)


func _fail(what: String) -> void:
	_failed += 1
	print("FAIL  ", what)
