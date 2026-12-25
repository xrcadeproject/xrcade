extends Node3D
## Two XRCades at one MaiDXR cabinet, whose repository has to be in mods/washer. Start it twice at the same time, with a different APPDATA each:
##   godot --path . --xr-mode off --audio-driver Dummy res://tests/Play.Api/play_test.tscn -- --role=host
##   the same with --role=guest
## With --internet=code or --internet=invitation on both sides they meet over the internet way instead, and pass the
## texts on in files of the folder --files=<folder>. The room service is "play.room_server" of the settings file; for a
## test without the real one: node server/rooms/test/local.mjs

const WAIT := 20.0
var failed := 0
var is_host := "--role=host" in OS.get_cmdline_user_args()
var internet := argument("internet") != ""
var friends: RefCounted
var room: Node
var cab: Node3D
var capture: Node
var state: Node
var link: Node
var players: Node3D
var hum := 0


func check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	failed += 0 if ok else 1


func argument(what: String) -> String:
	for arg in OS.get_cmdline_user_args():
		if arg.begins_with("--%s=" % what):
			return arg.get_slice("=", 1)
	return ""


func pass_on(file: String, text: String) -> void:
	var out := FileAccess.open(argument("files").path_join(file + ".new"), FileAccess.WRITE)
	out.store_string(text)
	out.close()
	DirAccess.rename_absolute(argument("files").path_join(file + ".new"), argument("files").path_join(file))


func receive(file: String) -> String:
	var path := argument("files").path_join(file)
	check(await until(func() -> bool: return FileAccess.file_exists(path)), file + " arrives")
	return FileAccess.get_file_as_string(path)


func until(condition: Callable, seconds := WAIT) -> bool:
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
	get_tree().create_timer(50).timeout.connect(func() -> void: print("FAIL timed out"); get_tree().quit(1))
	DisplayServer.window_set_vsync_mode(DisplayServer.VSYNC_DISABLED)
	Engine.max_fps = 120
	room = get_node("/root/PlayRoom")
	cab = load("res://mods/washer/washer_cab.tscn").instantiate()
	capture = cab.get_node("GameCapture")
	capture.set_script(load("res://tests/Play.Api/fake_capture.gd"))
	add_child(cab)
	state = cab.get_node("GameState")
	link = cab.get_node("Link")
	var eyes := Camera3D.new()
	add_child(eyes)
	# The guest stands on the right, at player 2.
	eyes.position = Vector3(-0.5 if is_host else 0.5, 1.6, 1.0)
	eyes.look_at(Vector3(eyes.position.x, 1.3, 0))
	eyes.current = true
	players = load("res://Scripts/Play/RemotePlayers.cs").new()
	add_child(players)
	if internet:
		await meet()
	check(await until(func() -> bool: return room.IsShared), "the two find each other")
	if is_host:
		await host()
	else:
		await guest()
	print("PASS" if failed == 0 else "FAILED: %d" % failed)
	get_tree().quit(failed)


func meet() -> void:
	friends = load("res://tests/Play.Api/FriendsTest.cs").new()
	await wait(1.0)
	if argument("internet") == "code":
		if is_host:
			room.OpenForFriends()
			check(await until(func() -> bool: return friends.Code != ""), "the room has a code")
			check(friends.Password.length() == 6, "and a password of six digits")
			pass_on("password", friends.Password)
			pass_on("code", friends.Code)
		else:
			var code := await receive("code")
			room.JoinCode(code)
			check(await until(func() -> bool: return friends.WantsPassword), "without the password it is asked for")
			friends.Join(code, await receive("password"))
	elif is_host:
		room.OpenForFriends()
		friends.Invite()
		check(await until(func() -> bool: return friends.Invitation != ""), "an invitation is made")
		pass_on("invitation", friends.Invitation)
		check(friends.TakeReply(await receive("reply")) == "", "the reply is taken")
	else:
		check(room.JoinInvitation(await receive("invitation")), "the invitation is taken")
		check(await until(func() -> bool: return friends.Reply != ""), "there is a reply")
		pass_on("reply", friends.Reply)


## A voice at 44.1 kHz, as a microphone would deliver it.
func speak(seconds: float) -> void:
	load("res://tests/Play.Api/FriendsTest.cs").new().LetHumThrough()
	var until_msec := Time.get_ticks_msec() + int(seconds * 1000)
	var said := Time.get_ticks_msec()
	while Time.get_ticks_msec() < until_msec:
		await get_tree().process_frame
		var frames := PackedVector2Array()
		for i in int((Time.get_ticks_msec() - said) * 44.1):
			hum += 1
			frames.append(Vector2.ONE * 0.2 * sin(hum * TAU * 220 / 44100.0))
		said = Time.get_ticks_msec()
		room.Voice.FeedFrames(frames, 44100.0)


func host() -> void:
	capture.running = true
	state.ForcePhase(3) # Menu
	var touch: Node = cab.get_node("TouchSerial P2")
	var arrow: Node = cab.get_node("Side Box Front/Select/Area3D")
	check(await until(func() -> bool: return touch.reported == 0b101), "the guest's touches arrive")
	check(await until(func() -> bool: return touch.reported == 0), "and end")
	check(await until(func() -> bool: return arrow.HeldByOther), "the guest's button is held")
	check(await until(func() -> bool: return not arrow.HeldByOther), "and released")
	await wait(1)
	state.ForcePhase(5) # Playing
	var before: Dictionary = link.PictureStats
	var drawn := Engine.get_process_frames()
	await speak(4)
	var after: Dictionary = link.PictureStats
	print("     %.0f fps here, sent %.0f Mbit/s, skipped %d, scale %.2f, encode %d us, lost %d" % [(Engine.get_process_frames() - drawn) / 4.0, (after.bytes - before.bytes) * 8e-6 / 4, after.skipped - before.skipped, link.BandwidthScale, after.encode_us, after.get("lost", 0)])
	check(after.problem == "", "no problem " + after.problem)
	capture.running = false
	check(await until(func() -> bool: return link.GuestCount == 0), "a game that ends is taken back")
	await wait(1)


func guest_internet(fps: float, stats: Dictionary) -> void:
	print("     %.0f pictures per second, decode %d us" % [fps, stats.decode_us])
	check(fps > 50, "the coded picture is smooth")
	check(not room.IsLocal, "nothing went over the local network")
	var other: Node = players.get_child(0)
	check(other.VoiceFrames > 60 and absf(other.VoiceLevel - 0.14) < 0.03, "the voice arrives")
	if link.Sound.Played > 0:
		print("     game sound: %.1f s, %d missing, loudest %.3f, %d gaps" % [link.Sound.Played / 48000.0, link.Sound.Missing, link.Sound.Loudest, link.Sound.Gaps])
	await shot("guest_internet.png")
	check(await until(func() -> bool: return state.Phase == 0), "back to no game when it ends")
	check(display_is_own(), "the screens belong to this PC again")


func display_is_own() -> bool:
	return cab.get_node("DisplayManager").capture == capture


func guest() -> void:
	var touch: Node = cab.get_node("TouchSerial P2")
	var arrow: Node = cab.get_node("Side Box Front/Select/Area3D")
	var display: Node = cab.get_node("DisplayManager")
	check(await until(func() -> bool: return link.PictureStats.get("frames", 0) > 60), "the picture arrives")
	check(state.Phase == 3, "the phase arrives")
	check(display.shows_two_players(), "both halves are shown")
	touch.change_touch(0, true)
	touch.change_touch(2, true)
	await wait(0.3)
	touch.change_touch(0, false)
	touch.change_touch(2, false)
	await wait(0.3)
	var hand := Area3D.new()
	hand.name = "Test"
	arrow.area_entered.emit(hand)
	await wait(0.3)
	arrow.area_exited.emit(hand)
	await shot("guest.png")
	check(await until(func() -> bool: return state.Phase == 5), "the song starts here too")
	await wait(1)
	var before: Dictionary = link.PictureStats
	var drawn := Engine.get_process_frames()
	await wait(2)
	var after: Dictionary = link.PictureStats
	if internet:
		await guest_internet((after.frames - before.frames) / 2.0, after)
		return
	var fps := []
	for i in 3:
		fps.append((after.region_frames[i] - before.region_frames[i]) / 2.0)
	print("     %.0f fps here, during the song: %s fps, %.1f ms old, lost %d, partial %d, dropped %d" % [(Engine.get_process_frames() - drawn) / 2.0, fps, after.age_us / 1000.0, after.lost, after.partial, after.dropped])
	var other: Node = players.get_child(0)
	check(other.VoiceFrames > 60 and absf(other.VoiceLevel - 0.14) < 0.03, "the voice arrives: %d pieces, level %.2f" % [other.VoiceFrames, other.VoiceLevel])
	check(other.EyesPosition.distance_to(Vector3(-0.5, 1.6, 1)) < 0.02, "the other player stands at player 1: %s" % other.EyesPosition)
	if link.Sound.Played > 0:
		print("     game sound: %.1f s, %.0f ms waiting, %d missing, loudest %.3f, %d gaps" % [link.Sound.Played / 48000.0, link.Sound.Waiting * 1000, link.Sound.Missing, link.Sound.Loudest, link.Sound.Gaps])
	else:
		print("     no game sound (set SOUND_PID on the host to a program that plays something)")
	get_viewport().get_camera_3d().look_at_from_position(Vector3(1.0, 1.7, 1.7), Vector3(-0.4, 1.35, 0.6))
	await wait(0.2)
	await shot("guest_players.png")
	check(fps[1] > 100 and fps[0] < 25 and fps[2] < 20, "the own field gets the frames during a song")
	check(await until(func() -> bool: return state.Phase == 0), "back to no game when it ends")
	check(display.capture == capture, "the screens belong to this PC again")
