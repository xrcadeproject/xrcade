extends Node
## Two XRCades in one room share the movable cabinet places. Start it twice at the same time, with a different
## APPDATA each, a local room service and the same --files folder:
##   node server/rooms/test/local.mjs 47690
##   godot --path . --xr-mode off --audio-driver Dummy res://tests/Play.Api/places_test.tscn -- --role=a --files=<folder> --cabinets=washer,ring@left --world=arcade
##   the same with --role=b
## The settings of both have "play": { "local": false, "name": "opener"/"guest", "room_server": "http://127.0.0.1:47690" }.

const MOVED_X := 1.75
const MOVED_Z := 1.25
const MOVED_YAW := 0.5
const RACE_X := 0.0
const RACE_Z := 1.0
const PROMPT_X := -1.5
const PROMPT_Z := 1.0
const GUEST_FREE_X := 0.0
const GUEST_FREE_Z := 2.4

var failed := 0
var is_a := "--role=a" in OS.get_cmdline_user_args()
var role := "opener" if is_a else "guest"
var other_role := "guest" if is_a else "opener"
var room: Node
var api: Node
var main: Node
var anchors: Node3D
var views: Node3D
var places: RefCounted
var friends: RefCounted
var origin: Node3D
var head: Node3D
var menu: Node3D
var panel: Control
var shared_code := ""
var guest_settings_before := ""


func check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	failed += 0 if ok else 1


func argument(what: String) -> String:
	for arg in OS.get_cmdline_user_args():
		if arg.begins_with("--%s=" % what):
			return arg.get_slice("=", 1)
	return ""


func pass_on(file: String, text: String) -> void:
	var folder := argument("files")
	var out := FileAccess.open(folder.path_join(file + ".new"), FileAccess.WRITE)
	out.store_string(text)
	out.close()
	DirAccess.rename_absolute(folder.path_join(file + ".new"), folder.path_join(file))


func receive(file: String, seconds := 20.0) -> String:
	var path := argument("files").path_join(file)
	if not await until(func() -> bool: return FileAccess.file_exists(path), seconds):
		check(false, file + " arrives")
		return ""
	return FileAccess.get_file_as_string(path)


func until(condition: Callable, seconds := 20.0) -> bool:
	var end := Time.get_ticks_msec() + int(seconds * 1000)
	while not condition.call():
		if Time.get_ticks_msec() > end:
			return false
		await get_tree().process_frame
	return true


func wait(seconds: float) -> void:
	await get_tree().create_timer(seconds).timeout


func _ready() -> void:
	get_tree().create_timer(90).timeout.connect(func() -> void: print("FAIL timed out"); get_tree().quit(1))
	DisplayServer.window_set_vsync_mode(DisplayServer.VSYNC_DISABLED)
	Engine.max_fps = 90
	var fake: GDScript = load("res://tests/Play.Api/fake_capture.gd")
	fake.take_over_path("res://addons/gpu_capture/process_capture.gd")
	main = load("res://Scenes/Main/main.tscn").instantiate()
	add_child(main)
	room = get_node("/root/PlayRoom")
	api = get_node("/root/XRCade")
	var loader: Node3D = main.get_node("SceneRoot/CabinetRoot")
	anchors = loader.Anchors
	views = main.get_node("SceneRoot/GameViews")
	origin = main.get_node("XROrigin3D")
	head = origin.get_node("XRCamera3D")
	menu = main.get_node("SceneRoot/SettingsPanel")
	panel = menu.get_node("Viewport/SettingsPanel")
	places = load("res://tests/Play.Api/PlacesTest.cs").new()
	friends = load("res://tests/Play.Api/FriendsTest.cs").new()
	await wait(1.5)
	for id in ["ring", "washer"]:
		var cab: Node = api.GetCabinet(id)
		check(cab != null, "%s stands here" % id)
		if cab != null:
			cab.get_node("GameCapture").running = true
	if not is_a:
		guest_settings_before = FileAccess.get_file_as_string("user://settings.json")
	await run()
	print("PASS" if failed == 0 else "FAILED: %d" % failed)
	get_tree().quit(failed)


func run() -> void:
	await meet()
	check(await until(func() -> bool: return anchors.GetAnchorIds().has("anchor_1") and views.Copies.size() == 2, 25.0),
		"the shared board and the other player's cabinets arrive")
	await wait(0.3)
	if is_a:
		await run_opener()
	else:
		await run_guest()


func meet() -> void:
	if is_a:
		room.OpenForFriends()
		check(await until(func() -> bool: return friends.Code != ""), "the room has a code")
		room.ShowToEveryone(true)
		shared_code = friends.Code
		pass_on("code", shared_code)
		check(await until(func() -> bool: return room.IsShared, 30.0), "the guest joins")
	else:
		shared_code = await receive("code", 30.0)
		check(shared_code != "", "the code arrives")
		room.JoinCode(shared_code)
		check(await until(func() -> bool: return room.IsShared, 30.0), "the two find each other")


func claims() -> Dictionary:
	return {
		"washer": places.ClaimAnchor(anchors, "washer"),
		"ring": places.ClaimAnchor(anchors, "ring"),
	}


func run_guest() -> void:
	var own_claims := claims()
	var washer_anchor: String = own_claims["washer"]
	var ring_anchor: String = own_claims["ring"]
	check(washer_anchor != "" and ring_anchor != "" and washer_anchor != ring_anchor, "both cabinets got a place: %s" % [own_claims])
	check(washer_anchor != "left" and washer_anchor != "middle" and ring_anchor != "left" and ring_anchor != "middle",
		"the taken wishes left their places")
	check(washer_anchor == "right" or ring_anchor == "right", "one guest cabinet took the free room place")
	check(washer_anchor == "anchor_1" or ring_anchor == "anchor_1", "one guest cabinet got a new place")
	check(api.GetSpotOf("washer") == washer_anchor and api.GetSpotOf("ring") == ring_anchor, "the guest's cabinets stand on their places")
	var added_anchor: String = "anchor_1"
	var added_cabinet: String = "washer" if washer_anchor == added_anchor else "ring"
	var added_other: String = "ring" if added_cabinet == "washer" else "washer"
	check(own_claims[added_other] == "right", "the other cabinet took the next free room place: %s" % own_claims[added_other])
	var reset_err := await call1("ResetPlaces", [anchors])
	check(reset_err == "Only the player who opened the room can do this", "a guest cannot reset places: '%s'" % reset_err)
	pass_on("claims_guest.txt", "washer=%s\nring=%s\n" % [washer_anchor, ring_anchor])
	await receive("joined_host_ok", 20.0)

	await check_same("joined")

	# Guest moves its added place: the opener sees it, the outline and cabinet follow.
	pass_on("move_info.txt", "%s %.3f %.3f %.3f" % [added_anchor, MOVED_X, MOVED_Z, MOVED_YAW])
	await receive("move_ready", 20.0)
	var move_before: Vector3 = anchors.GetAnchorPosition(added_anchor)
	var err := await call1("Move", [anchors, added_anchor, MOVED_X, MOVED_Z, MOVED_YAW])
	check(err == "", "the guest moves its place: '%s'" % err)
	check(anchors.GetAnchorPosition(added_anchor).distance_to(Vector3(MOVED_X, 0, MOVED_Z)) < 0.03, "the guest's place has the new pose")
	check(anchors.GetAnchorPosition(added_anchor).distance_to(move_before) > 0.1, "the place really moved")
	await receive("move_seen", 20.0)
	await check_same("moved")

	# Opener adds a race place and a free place for the prompt.
	var new_anchors := parse_claims(await receive("new_anchors.txt", 20.0))
	var race_id: String = new_anchors.get("race", "")
	var prompt_id: String = new_anchors.get("prompt", "")
	check(race_id != "" and prompt_id != "" and race_id != prompt_id,
		"the opener's new places arrive: %s" % [new_anchors])
	check(await until(func() -> bool: return anchors.GetAnchorIds().has(race_id) and anchors.GetAnchorIds().has(prompt_id), 15.0),
		"the guest sees both added places")
	check(anchors.GetSavedText("arcade") == "", "the guest saves none of its places")
	pass_on("new_anchors_seen", "1")

	# Both claim the race place: the opener wins, the guest gets "This place is taken".
	await receive("host_claim_done", 20.0)
	check(await until(func() -> bool: return places.IsForeignClaim(anchors, race_id) and places.ClaimCabinet(anchors, race_id) == "ring", 15.0),
		"the guest sees the opener's cabinet on the disputed place")
	var claim_before: String = places.ClaimAnchor(anchors, added_cabinet)
	var pose_before: Vector3 = anchors.GetAnchorPosition(claim_before)
	var claim_err := await call1("Take", [anchors, race_id, added_cabinet])
	check(claim_err == "This place is taken", "the second claim gets 'This place is taken': '%s'" % claim_err)
	check(places.ClaimAnchor(anchors, added_cabinet) == claim_before, "the refused cabinet stays on its place")
	check(anchors.GetAnchorPosition(claim_before).distance_to(pose_before) < 0.02, "the refused place does not move")

	# Rule 9: the bar is hidden for the other player's place, shown for the own one.
	anchors.SetMoveMode(true)
	await wait(0.15)
	var foreign_handle: Node = anchors.GetHandle(race_id)
	var own_handle: Node = anchors.GetHandle(claim_before)
	check(foreign_handle != null and not foreign_handle.BarVisible, "the bar is hidden on the opener's place")
	check(own_handle != null and own_handle.BarVisible, "the bar is shown on the own place")
	anchors.SetMoveMode(false)
	await wait(0.1)

	# Rule 9: the Cabinets page shows the opener's name on its place.
	await menu_open_cabinets()
	check(has_spot_player("opener"), "the Cabinets page shows the opener's name on the shared place")
	await menu_close()

	# Rule 9: no prompt at the place of another player, but one at a free place.
	await stand_near(prompt_id)
	await wait(0.9)
	check(anchors.Prompt.IsOpen and anchors.Prompt.PlaceId == prompt_id, "the prompt opens at a free place")
	_stand(0.0, 2.6)
	await wait(0.25)
	await stand_near(race_id)
	await wait(0.9)
	check(not anchors.Prompt.IsOpen, "no prompt opens at the opener's place")

	# A guest-added free place goes away when the guest leaves and is not saved by the opener.
	var leave_added: Array = await call2("AddAt", [anchors, GUEST_FREE_X, GUEST_FREE_Z, 0.0])
	var leave_id: String = leave_added[1]
	check(leave_added[0] == "" and leave_id != "", "the guest adds a free place before leaving: %s" % [leave_added])
	check(anchors.GetAnchorIds().has(leave_id), "the guest's free place is on the board")
	pass_on("guest_leave_place.txt", leave_id)
	await receive("guest_leave_place_seen", 20.0)

	# Guest leaves: the opener releases its claims and its added places go away.
	room.LeaveFriends()
	check(await until(func() -> bool: return not room.IsShared, 20.0), "the guest leaves")
	check(await until(func() -> bool: return (same_ids(anchors.GetAnchorIds(), ["middle", "right", "left"])
		and api.GetSpotOf("ring") == "left" and api.GetSpotOf("washer") == "middle"), 20.0),
		"the guest is back on its own layout")
	check(anchors.GetSavedText("arcade") == "", "the guest's own saved places stay empty")
	pass_on("guest_left", "1")
	await receive("host_released", 20.0)

	# Guest rejoins the same room.
	room.JoinCode(shared_code)
	check(await until(func() -> bool: return room.IsShared, 30.0), "the guest rejoins")
	check(await until(func() -> bool: return (anchors.GetAnchorIds().has(race_id) and anchors.GetAnchorIds().has(prompt_id)
		and places.IsForeignClaim(anchors, race_id) and places.ClaimAnchor(anchors, "washer") != ""
		and places.ClaimAnchor(anchors, "ring") != ""), 20.0),
		"the guest's cabinets get shared places again")
	var rejoined_claims := claims()
	check(rejoined_claims["washer"] != "" and rejoined_claims["ring"] != "" and rejoined_claims["washer"] != rejoined_claims["ring"],
		"both guest cabinets are claimed after rejoining: %s" % [rejoined_claims])
	pass_on("rejoined_claims.txt", "washer=%s\nring=%s\n" % [rejoined_claims["washer"], rejoined_claims["ring"]])
	await receive("rejoined_host", 20.0)
	check(await until(func() -> bool: return views.Copies.size() == 2, 20.0), "the other player's cabinets arrive again")
	await check_same("rejoined")
	await receive("rejoined_menu_ok", 20.0)

	# ApplyChooser as a guest swaps the guest's two cabinets.
	var old_washer: String = rejoined_claims["washer"]
	var old_ring: String = rejoined_claims["ring"]
	var wanted := {old_washer: "ring", old_ring: "washer"}
	var chooser_err := await call1("ApplyChooser", [anchors, wanted])
	check(chooser_err == "", "ApplyChooser as a guest: '%s'" % chooser_err)
	check(api.GetSpotOf("washer") == old_ring and api.GetSpotOf("ring") == old_washer, "the guest's cabinets swapped places")
	pass_on("chooser_done", "1")
	await receive("chooser_host_ok", 20.0)
	await check_same("chooser")

	# Add and Remove as guest become requests too.
	var added: Array = await call2("AddAt", [anchors, GUEST_FREE_X, GUEST_FREE_Z, 0.0])
	var guest_new_id: String = added[1]
	check(added[0] == "" and guest_new_id != "", "the guest adds a place: '%s' %s" % added)
	check(anchors.GetAnchorIds().has(guest_new_id), "the new place is on the board")
	pass_on("guest_added.txt", guest_new_id)
	await receive("guest_added_seen", 20.0)
	var remove_err := await call1("Remove", [anchors, guest_new_id])
	check(remove_err == "", "the guest removes its free place: '%s'" % remove_err)
	check(not anchors.GetAnchorIds().has(guest_new_id), "the removed place is gone")
	pass_on("guest_removed", "1")
	await receive("guest_removed_ok", 20.0)

	# Leave as a guest takes its cabinet out of the room; ApplyChooser can load and claim it again.
	var leave_ring_err := await call1("Leave", [anchors, "ring"])
	check(leave_ring_err == "", "the guest leaves its ring place: '%s'" % leave_ring_err)
	check(api.GetCabinet("ring") == null and api.GetSpotOf("ring") == "", "the guest's ring cabinet left the room")
	check(not anchors.IsTaken(old_washer), "the guest's ring place is free")
	pass_on("guest_left_ring", "1")
	await receive("left_ring_seen", 20.0)
	var back_err := await call1("ApplyChooser", [anchors, {old_washer: "ring", old_ring: "washer"}])
	check(back_err == "", "ApplyChooser loads the guest's ring again: '%s'" % back_err)
	check(api.GetCabinet("ring") != null and api.GetSpotOf("ring") == old_washer, "the guest's ring stands on its place again")
	pass_on("guest_ring_back", "1")
	await receive("ring_back_seen", 20.0)

	# Another room and back: the claims go and come again.
	var world: Node = main.get_node("SceneRoot/WorldRoot")
	places.ChangeWorld(world, "midnight")
	await receive("away_seen", 20.0)
	check(api.GetCabinet("washer") != null and api.GetCabinet("ring") != null, "the guest's cabinets stay in the other room")
	places.ChangeWorld(world, "arcade")
	check(await until(func() -> bool: return (places.IsForeignClaim(anchors, race_id)
		and places.ClaimAnchor(anchors, "washer") != "" and places.ClaimAnchor(anchors, "ring") != ""), 20.0),
		"the guest shares the places again after coming back")
	pass_on("back_again", "1")
	await receive("back_seen", 20.0)

	# A choice made as a guest is not saved, but survives the end of the sharing.
	var out_err := await call1("Leave", [anchors, "ring"])
	check(out_err == "" and api.GetCabinet("ring") == null, "the guest takes the ring out again: '%s'" % out_err)

	# Opener leaves: the guest goes back to its own saved layout, carrying a player at a cabinet.
	var washer: Node3D = api.GetCabinet("washer")
	_stand(washer.global_position.x, washer.global_position.z + 0.8)
	await wait(0.15)
	var origin_before: Vector3 = origin.global_position
	var washer_before: Vector3 = washer.global_position
	pass_on("guest_ready", "1")
	check(await until(func() -> bool: return not room.IsShared, 20.0), "the opener leaves")
	check(await until(func() -> bool: return (same_ids(anchors.GetAnchorIds(), ["middle", "right", "left"])
		and api.GetSpotOf("washer") == "middle"), 20.0),
		"the guest is back on its saved layout after the opener left")
	check(api.GetCabinet("ring") == null, "the cabinet the guest took out stays out")
	await wait(0.2)
	var washer_after: Vector3 = washer.global_position
	var moved: Vector3 = washer_after - washer_before
	var carried: Vector3 = origin.global_position - origin_before
	check(moved.length() > 0.5, "the cabinet moved back")
	check(carried.distance_to(moved) < 0.15, "the player standing at the cabinet was carried along: %s vs %s" % [carried, moved])

	var settings_after := FileAccess.get_file_as_string("user://settings.json")
	check(settings_after == guest_settings_before, "the guest's settings.json is unchanged")
	var parsed = JSON.parse_string(settings_after)
	var anchors_setting = parsed.get("cabinets", {}).get("anchors", {}).get("arcade", "") if parsed is Dictionary else null
	check(anchors_setting == null or anchors_setting == "", "no shared place was saved in the guest's settings")


func run_opener() -> void:
	var claim_text := await receive("claims_guest.txt", 20.0)
	var guest_claims := parse_claims(claim_text)
	var guest_washer: String = guest_claims.get("washer", "")
	var guest_ring: String = guest_claims.get("ring", "")
	check(guest_washer != "" and guest_ring != "" and guest_washer != guest_ring, "the guest's claims arrive: %s" % [guest_claims])
	check(places.IsForeignClaim(anchors, guest_washer) and places.IsForeignClaim(anchors, guest_ring), "both guest places count as taken")
	check(places.IsOwnClaim(anchors, "left") and places.IsOwnClaim(anchors, "middle"), "the opener keeps its own places")
	check(places.IsForeignClaim(anchors, "anchor_1"), "the guest's added place is on the opener's board")
	check(not anchors.GetSavedText("arcade").contains("anchor_1"), "a place added for the guest is not saved")
	pass_on("joined_host_ok", "1")
	await check_same("joined")

	# Guest moves its place: the opener's board and the copy of the guest's cabinet follow.
	var move_text := await receive("move_info.txt", 20.0)
	var move_parts := move_text.split(" ")
	check(move_parts.size() == 4, "the guest's move info arrives")
	var moved_anchor: String = move_parts[0]
	var mx := float(move_parts[1])
	var mz := float(move_parts[2])
	var myaw := float(move_parts[3])
	var moved_cabinet: String = "washer" if guest_washer == moved_anchor else "ring"
	var moved_copy := copy_of(moved_cabinet)
	check(moved_copy != null, "the guest's cabinet copy stands here")
	var copy_before: Vector3 = moved_copy.global_position if moved_copy != null else Vector3.ZERO
	pass_on("move_ready", "1")
	check(await until(func() -> bool: return (anchors.GetAnchorPosition(moved_anchor).distance_to(Vector3(mx, 0, mz)) < 0.03
		and absf(anchors.GetAnchorYaw(moved_anchor) - myaw) < 0.03), 20.0), "the opener sees the guest's place move")
	if moved_copy != null:
		check(await until(func() -> bool: return moved_copy.global_position.distance_to(copy_before) > 0.1, 10.0),
			"the opener's copy of the guest's cabinet moved")
	check(not anchors.GetSavedText("arcade").contains("anchor_1"), "the moved guest-added place is still not saved")
	pass_on("move_seen", "1")
	await check_same("moved")

	# Opener adds a race place and a free place for the prompt.
	var race_added: Array = await call2("AddAt", [anchors, RACE_X, RACE_Z, 0.0])
	var prompt_added: Array = await call2("AddAt", [anchors, PROMPT_X, PROMPT_Z, 0.0])
	var race_id: String = race_added[1]
	var prompt_id: String = prompt_added[1]
	check(race_added[0] == "" and prompt_added[0] == "" and race_id != "" and prompt_id != "" and race_id != prompt_id,
		"the opener adds two places: %s %s" % [race_added, prompt_added])
	var saved: String = anchors.GetSavedText("arcade")
	check(saved.contains(race_id) and saved.contains(prompt_id), "the opener saves its own added places: '%s'" % saved)
	check(not saved.contains("anchor_1"), "the opener does not save the guest's added place")
	pass_on("new_anchors.txt", "race=%s\nprompt=%s\n" % [race_id, prompt_id])
	await receive("new_anchors_seen", 20.0)

	# Both claim the same place: the opener takes it first.
	var claim_err := await call1("Take", [anchors, race_id, "ring"])
	check(claim_err == "", "the opener claims the race place: '%s'" % claim_err)
	check(places.ClaimAnchor(anchors, "ring") == race_id, "the opener's ring stands on the race place")
	pass_on("host_claim_done", "1")

	var leave_id := await receive("guest_leave_place.txt", 20.0)
	check(leave_id != "", "the guest's free place id arrives")
	check(await until(func() -> bool: return anchors.GetAnchorIds().has(leave_id), 15.0), "the guest's free place is on the board")
	check(not anchors.GetSavedText("arcade").contains(leave_id), "the guest's free place is not saved by the opener")
	pass_on("guest_leave_place_seen", "1")

	# Guest leaves: claims are released and the guest's added places go away.
	await receive("guest_left", 20.0)
	check(await until(func() -> bool: return not room.IsShared, 20.0), "the guest is gone")
	check(await until(func() -> bool: return (not anchors.GetAnchorIds().has("anchor_1") and not anchors.GetAnchorIds().has(leave_id)
		and not anchors.IsTaken(guest_washer) and not anchors.IsTaken(guest_ring)), 15.0),
		"the guest's claims and added places are gone")
	check(anchors.IsTaken("middle") and anchors.IsTaken(race_id), "the opener keeps its own claims")
	check(not anchors.IsTaken("left"), "the freed room place is empty")
	var saved_after_leave: String = anchors.GetSavedText("arcade")
	check(saved_after_leave.contains(race_id) and saved_after_leave.contains(prompt_id), "the opener keeps its own added places")
	check(not saved_after_leave.contains("anchor_1") and not saved_after_leave.contains(leave_id),
		"the opener's saved places keep no guest-added place")
	pass_on("host_released", "1")

	# Guest rejoins: both are in the same shared layout again.
	var rejoined_text := await receive("rejoined_claims.txt", 20.0)
	var rejoined := parse_claims(rejoined_text)
	var rejoined_washer: String = rejoined.get("washer", "")
	var rejoined_ring: String = rejoined.get("ring", "")
	check(rejoined_washer != "" and rejoined_ring != "" and rejoined_washer != rejoined_ring, "the rejoined claims arrive: %s" % [rejoined])
	check(places.IsForeignClaim(anchors, rejoined_washer) and places.IsForeignClaim(anchors, rejoined_ring),
		"the rejoined guest's places are on the opener's board")
	check(places.ClaimCabinet(anchors, rejoined_washer) == "washer" and places.ClaimCabinet(anchors, rejoined_ring) == "ring",
		"the opener maps the guest's cabinets to their places")
	pass_on("rejoined_host", "1")
	check(await until(func() -> bool: return views.Copies.size() == 2, 20.0), "the other player's cabinets arrive again")
	await check_same("rejoined")
	await menu_open_cabinets()
	check(has_spot_player("guest"), "the Cabinets page shows the guest's name on the shared place")
	await menu_close()
	pass_on("rejoined_menu_ok", "1")

	# ApplyChooser as guest swaps its cabinets; the opener sees the claims change.
	await receive("chooser_done", 20.0)
	check(await until(func() -> bool: return (places.ClaimCabinet(anchors, rejoined_washer) == "ring"
		and places.ClaimCabinet(anchors, rejoined_ring) == "washer"), 15.0),
		"the guest's swapped places arrive at the opener")
	pass_on("chooser_host_ok", "1")
	await check_same("chooser")

	# Add and Remove as guest: the added place shows up and goes away again.
	var guest_new_id := await receive("guest_added.txt", 20.0)
	check(guest_new_id != "", "the guest's added place arrives")
	check(await until(func() -> bool: return anchors.GetAnchorIds().has(guest_new_id), 15.0), "the guest's added place is on the board")
	check(not anchors.GetSavedText("arcade").contains(guest_new_id), "the guest's added place stays out of the opener's settings")
	pass_on("guest_added_seen", "1")
	await receive("guest_removed", 20.0)
	check(await until(func() -> bool: return not anchors.GetAnchorIds().has(guest_new_id), 15.0), "the guest's removed place is gone")
	pass_on("guest_removed_ok", "1")

	await receive("guest_left_ring", 20.0)
	check(await until(func() -> bool: return (not places.IsForeignClaim(anchors, rejoined_washer)
		and places.ClaimCabinet(anchors, rejoined_washer) == ""
		and places.ClaimCabinet(anchors, rejoined_ring) == "washer"), 15.0),
		"the guest's left ring place is freed on the opener's board")
	pass_on("left_ring_seen", "1")
	await receive("guest_ring_back", 20.0)
	check(await until(func() -> bool: return (places.IsForeignClaim(anchors, rejoined_washer)
		and places.ClaimCabinet(anchors, rejoined_washer) == "ring"), 15.0),
		"the guest's ring claim returns to the opener's board")
	pass_on("ring_back_seen", "1")

	check(await until(func() -> bool: return (not places.IsForeignClaim(anchors, rejoined_washer)
		and not places.IsForeignClaim(anchors, rejoined_ring)), 20.0), "a guest in another room holds no place here")
	pass_on("away_seen", "1")
	await receive("back_again", 30.0)
	check(await until(func() -> bool: return Array(anchors.GetAnchorIds()).any(func(id: String) -> bool: return places.IsForeignClaim(anchors, id)), 15.0),
		"the guest's places are back on the opener's board")
	pass_on("back_seen", "1")

	# Opener leaves: the guest goes back to its own layout.
	await receive("guest_ready", 20.0)
	await wait(0.1)
	room.LeaveFriends()
	check(await until(func() -> bool: return not room.IsShared, 20.0), "the opener closed the room")
	await wait(0.2)
	check(places.ClaimAnchor(anchors, "ring") == race_id, "the opener is alone on its own board (ring)")
	check(places.ClaimAnchor(anchors, "washer") == "middle", "the opener is alone on its own board (washer)")
	pass_on("opener_left", "1")


# ---- shared checkpoints --------------------------------------------------

func anchors_text() -> String:
	var lines := []
	for id in anchors.GetAnchorIds():
		var p: Vector3 = anchors.GetAnchorPosition(id)
		lines.append("%s %.3f %.3f %.3f" % [id, p.x, p.z, anchors.GetAnchorYaw(id)])
	lines.sort()
	return "\n".join(lines)


func own_text() -> String:
	var lines := []
	for id in ["ring", "washer"]:
		var cab: Node3D = api.GetCabinet(id)
		if cab == null:
			continue
		var p: Vector3 = cab.global_position
		var yaw := atan2(cab.global_basis.z.x, cab.global_basis.z.z)
		lines.append("%s %.3f %.3f %.3f %.3f" % [id, p.x, p.y, p.z, yaw])
	return "\n".join(lines)


func check_same(tag: String) -> void:
	pass_on("poses_%s_%s.txt" % [role, tag], anchors_text())
	var other_poses := await receive("poses_%s_%s.txt" % [other_role, tag], 20.0)
	check_poses(other_poses, "both show the same poses (%s)" % tag)
	pass_on("own_%s_%s.txt" % [role, tag], own_text())
	var other_own := await receive("own_%s_%s.txt" % [other_role, tag], 20.0)
	var expected := parse_poses(other_own)
	for id in ["ring", "washer"]:
		var copy := copy_of(id)
		check(copy != null, "the copy of the other player's %s stands here (%s)" % [id, tag])
		if copy == null or not expected.has(id):
			continue
		var line: Array = expected[id]
		var pos := Vector3(line[0], line[1], line[2])
		check(copy.global_position.distance_to(pos) < 0.06, "the copy of %s stands at the other player's pose (%s): %s vs %s" % [id, tag, copy.global_position, pos])
		var yaw := atan2(copy.global_basis.z.x, copy.global_basis.z.z)
		check(absf(angle_difference(yaw, line[3])) < 0.05, "the copy of %s faces the same way (%s)" % [id, tag])


func check_poses(text: String, what: String) -> void:
	var other := parse_poses(text)
	for id in anchors.GetAnchorIds():
		if not other.has(id):
			check(false, "%s: %s is missing" % [what, id])
			continue
		var line: Array = other[id]
		var p: Vector3 = anchors.GetAnchorPosition(id)
		check(absf(p.x - line[0]) < 0.03 and absf(p.z - line[2]) < 0.03, "%s: %s at the same place" % [what, id])
		check(absf(angle_difference(anchors.GetAnchorYaw(id), line[3])) < 0.03, "%s: %s faces the same way" % [what, id])
	check(other.size() == anchors.GetAnchorIds().size(), "%s: the same number of places" % what)


func parse_poses(text: String) -> Dictionary:
	var result := {}
	for raw in text.split("\n"):
		var line := raw.strip_edges()
		if line == "":
			continue
		var parts := line.split(" ")
		if parts.size() == 4:
			result[parts[0]] = [float(parts[1]), 0.0, float(parts[2]), float(parts[3])]
	return result


func parse_claims(text: String) -> Dictionary:
	var result := {}
	for raw in text.split("\n"):
		var line := raw.strip_edges()
		if line == "":
			continue
		var parts := line.split("=")
		if parts.size() == 2:
			result[parts[0]] = parts[1]
	return result


func copy_of(id: String) -> Node3D:
	for copy: Node3D in views.Copies:
		if copy.name.begins_with(id + "_"):
			return copy
	return null


func same_ids(got, expected: Array) -> bool:
	var values := []
	for value in got:
		values.append(str(value))
	return values == expected


func call1(method: String, args: Array) -> String:
	places.callv(method, args)
	if not await until(func() -> bool: return places.Ready, 16.0):
		check(false, "%s answers" % method)
	return places.Result


func call2(method: String, args: Array) -> Array:
	places.callv(method, args)
	if not await until(func() -> bool: return places.Ready, 16.0):
		check(false, "%s answers" % method)
	return [places.Result, places.NewId]


# ---- the player and the Cabinets page ------------------------------------

func _stand(x: float, z: float) -> void:
	origin.global_position += Vector3(x - head.global_position.x, 0, z - head.global_position.z)


func stand_near(id: String) -> void:
	var p: Vector3 = anchors.GetAnchorPosition(id)
	_stand(p.x, p.z + 0.75)


func menu_open_cabinets() -> void:
	menu.Open()
	await wait(0.25)
	var at: int = panel.TabTitles.find("Cabinets")
	check(at >= 0, "the Cabinets tab exists")
	if at >= 0:
		panel.SelectTab(at)
	await wait(0.3)


func menu_close() -> void:
	menu.Close()
	await wait(0.2)


func has_spot_player(player_name: String) -> bool:
	for node: Control in panel.find_children("*", "Button", true, false):
		if node.is_visible_in_tree() and node is Button and node.text.ends_with("\n" + player_name):
			return true
	return false
