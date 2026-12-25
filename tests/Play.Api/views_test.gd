extends Node
## Two XRCades that each run their own game see each other's cabinet and screen. Start it twice at the same time,
## with a different APPDATA each, and the room service of server/rooms/test/local.mjs:
##   godot --path . --xr-mode off --audio-driver Dummy res://tests/Play.Api/views_test.tscn -- --role=a --files=<folder> --cabinets=washer,ring --world=arcade
##   the same with --role=b

var failed := 0
var is_a := "--role=a" in OS.get_cmdline_user_args()
var room: Node
var views: Node3D
var fake: GDScript


func check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	failed += 0 if ok else 1


func argument(what: String) -> String:
	for arg in OS.get_cmdline_user_args():
		if arg.begins_with("--%s=" % what):
			return arg.get_slice("=", 1)
	return ""


func until(condition: Callable, seconds := 20.0) -> bool:
	var end := Time.get_ticks_msec() + int(seconds * 1000)
	while not condition.call():
		if Time.get_ticks_msec() > end:
			return false
		await get_tree().process_frame
	return true


func wait(seconds: float) -> void:
	await get_tree().create_timer(seconds).timeout


func shot(file: String) -> void:
	await RenderingServer.frame_post_draw
	get_viewport().get_texture().get_image().save_png(OS.get_environment("SHOT_OUT").path_join(file))


func _ready() -> void:
	get_tree().create_timer(60).timeout.connect(func() -> void: print("FAIL timed out"); get_tree().quit(1))
	DisplayServer.window_set_vsync_mode(DisplayServer.VSYNC_DISABLED)
	Engine.max_fps = 90
	# The cabinets of the main scene get the stand-in instead of the capture.
	fake = load("res://tests/Play.Api/fake_capture.gd")
	fake.take_over_path("res://addons/gpu_capture/process_capture.gd")
	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	add_child(main)
	room = get_node("/root/PlayRoom")
	views = main.get_node("SceneRoot/GameViews")
	await wait(1.5)
	await run(main)
	print("PASS" if failed == 0 else "FAILED: %d" % failed)
	get_tree().quit(failed)


func run(main: Node) -> void:
	var api: Node = get_node("/root/XRCade")
	var friends: RefCounted = load("res://tests/Play.Api/FriendsTest.cs").new()
	if is_a:
		room.OpenForFriends()
		check(await until(func() -> bool: return friends.Code != ""), "the room has a code")
		check(not room.IsForEveryone, "strangers do not see it")
		room.ShowToEveryone(true)
	else:
		var end := Time.get_ticks_msec() + 20000
		while Time.get_ticks_msec() < end:
			friends.Look()
			await until(func() -> bool: return not friends.Looking)
			if friends.Found.size() > 0:
				break
			await wait(1)
		check(friends.Found.size() == 2 and friends.Found[1] == "a, 1, WACVR, MaiDXR", "the room is in the list: %s" % [friends.Found])
		room.JoinCode(friends.Found[0])
	check(await until(func() -> bool: return room.IsShared), "the two find each other")
	var washer: Node = api.GetCabinet("washer")
	var ring: Node = api.GetCabinet("ring")
	check(washer != null and ring != null, "both cabinets stand here")
	check(washer.get_node("GameCapture").get_script() == fake, "the stand-in is used")
	washer.get_node("GameCapture").running = true
	ring.get_node("GameCapture").running = true
	check(await until(func() -> bool: return views.Copies.size() == 2), "both cabinets of the other player arrive")
	check(await until(func() -> bool: return views.Copies.all(func(c: Node) -> bool: return c.Picture.Stats.get("frames", 0) > 10)), "with their pictures")
	var before: Array = views.Copies.map(func(c: Node) -> int: return c.Picture.Stats.frames)
	var sent: Dictionary = views.SentStats("ring")
	await wait(4)
	for i in 2:
		var copy: Node3D = views.Copies[i]
		var fps: float = (copy.Picture.Stats.frames - before[i]) / 4.0
		print("     %s: %.1f pictures per second, %s, at %s" % [copy.name, fps, copy.Picture.get_frame_size(), copy.global_position])
		check(fps > 13 and fps < 17, "15 pictures per second")
		check(maxi(copy.Picture.get_frame_size().x, copy.Picture.get_frame_size().y) == 480, "480 pixels")
		for own: Node3D in [washer, ring]:
			check(copy.global_position.distance_to(own.global_position) > 1.0, "not inside the own cabinets")
	print("     sent for WACVR: %.2f Mbit/s" % ((views.SentStats("ring").bytes - sent.bytes) * 8e-6 / 4))
	var eyes := Camera3D.new()
	add_child(eyes)
	for copy: Node3D in views.Copies:
		check(copy.visible and absf(copy.global_position.x) < 4.5 and absf(copy.global_position.z) < 5, "inside the room")
	var middle: Vector3 = (washer.global_position + ring.global_position + views.Copies[0].global_position + views.Copies[1].global_position) / 4
	eyes.look_at_from_position(middle + Vector3(0, 2.0, 5.0), middle + Vector3(0, 1.0, 0))
	eyes.current = true
	await wait(0.5)
	var who := argument("role")
	await shot("views_%s_all.png" % who)
	for copy: Node3D in views.Copies:
		eyes.look_at_from_position(copy.global_transform * Vector3(0.3, 1.7, 1.9), copy.global_transform * Vector3(0, 1.2, 0))
		await wait(0.3)
		await shot("views_%s_%s.png" % [who, "washer" if copy.name.begins_with("washer") else "ring"])
	await menu(main, who)
	await wait(1)
	ring.get_node("GameCapture").running = false
	check(await until(func() -> bool: return views.Copies.size() == 1), "a game that ends takes its cabinet away")
	await wait(1)
	if is_a:
		friends.SendOut()
	check(await until(func() -> bool: return not room.IsShared), "the player is sent out")


## The page as the player sees it.
func menu(main: Node, who: String) -> void:
	var panel: Control = main.get_node("SceneRoot/SettingsPanel").find_child("SettingsPanel", true, false)
	if panel == null:
		for node: Node in main.get_node("SceneRoot/SettingsPanel").find_children("*", "SubViewport", true, false):
			panel = node.get_child(0)
	for button: Button in panel.find_children("*", "Button", true, false):
		if button.text == "Together" or button.accessibility_name == "Together" or button.find_children("*", "Label", true, false).any(func(l: Label) -> bool: return l.text == "Together"):
			button.pressed.emit()
			break
	await wait(0.6)
	await RenderingServer.frame_post_draw
	panel.get_viewport().get_texture().get_image().save_png(OS.get_environment("SHOT_OUT").path_join("menu_%s.png" % who))
