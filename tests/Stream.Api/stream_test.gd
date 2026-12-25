extends Node
## Sends a moving test picture from this process to itself and compares what arrives.
##   Godot --path . --xr-mode off --audio-driver Dummy res://tests/Stream.Api/stream_test.tscn

const SIZE := Vector2i(1080, 1920)
const SECONDS := 4.0
var sender := StreamSender.new()
var receiver := StreamReceiver.new()
var failed := 0


func check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	failed += 0 if ok else 1


func picture() -> Image:
	var image := Image.create_empty(SIZE.x, SIZE.y, false, Image.FORMAT_RGBA8)
	for y in range(0, SIZE.y, 8):
		for x in range(0, SIZE.x, 8):
			var c := Color.from_hsv(float(x) / SIZE.x, 0.8, 0.3 + 0.7 * y / SIZE.y)
			image.fill_rect(Rect2i(x, y, 8, 8), c)
	for i in 40:
		image.fill_rect(Rect2i(20 + i * 26, 30 + i * 46, 60, 6), Color.WHITE)
		image.fill_rect(Rect2i(1000 - i * 24, 30 + i * 46, 3, 90), Color.RED)
	return image


func psnr(a: Image, b: Image, area: Rect2i) -> float:
	var sum := 0.0
	var n := 0
	for y in range(area.position.y + 4, area.end.y - 4, 7):
		for x in range(area.position.x + 4, area.end.x - 4, 5):
			var p := a.get_pixel(x, y)
			var q := b.get_pixel(x, y)
			sum += (p.r - q.r) ** 2 + (p.g - q.g) ** 2 + (p.b - q.b) ** 2
			n += 3
	return 99.0 if sum == 0 else -10.0 * log(sum / n) / log(10.0)


func run(seconds: float, texture: Texture2D) -> Dictionary:
	var before := receiver.get_stats()
	var until := Time.get_ticks_usec() + int(seconds * 1e6)
	var push_us := 0
	var update_us := 0
	var n := 0
	while Time.get_ticks_usec() < until:
		var t := Time.get_ticks_usec()
		sender.push(texture)
		var u := Time.get_ticks_usec()
		receiver.update()
		push_us += u - t
		update_us += Time.get_ticks_usec() - u
		n += 1
		await get_tree().process_frame
	var after := receiver.get_stats()
	var out := {fps = [], push_us = push_us / n, update_us = update_us / n, loop = n / seconds,
		mbit = (after.bytes - before.bytes) * 8e-6 / seconds, lost = after.lost - before.lost,
		decode_us = after.decode_us, encode_us = sender.get_stats().encode_us, age_us = after.age_us}
	for i in 3:
		out.fps.append(roundi((after.region_frames[i] - before.region_frames[i]) / seconds))
	return out


func _ready() -> void:
	DisplayServer.window_set_vsync_mode(DisplayServer.VSYNC_DISABLED)
	Engine.max_fps = 240
	var image := picture()
	var texture := ImageTexture.create_from_image(image)
	var wrong := sender.open(0)
	check(wrong == "", "the sender opens " + wrong)
	wrong = receiver.open("127.0.0.1", sender.get_port(), 4711)
	check(wrong == "", "the receiver opens " + wrong)
	# Play field sharp and fast, the rest smaller and slower.
	sender.set_region(0, Rect2(0, 840.0 / 1920, 1, 1080.0 / 1920), Vector2i(1080, 1080), 120, 180, true)
	sender.set_region(1, Rect2(0, 0, 1, 450.0 / 1920), Vector2i(720, 300), 30, 20, false)
	sender.set_region(2, Rect2(0, 450.0 / 1920, 1, 390.0 / 1920), Vector2i(540, 196), 10, 5, false)
	await run(0.5, texture)
	check(receiver.get_stats().frames == 0, "nothing is sent to a receiver without a valid token")
	sender.allow(4711)
	await run(1.0, texture)
	var r := await run(SECONDS, texture)
	print("     ", r)
	check(receiver.get_frame_size() == SIZE, "the picture has the sender's size")
	check(abs(r.fps[0] - 120) <= 6 and abs(r.fps[1] - 30) <= 3 and abs(r.fps[2] - 10) <= 2, "every region keeps its frame rate")
	check(r.mbit < 215, "the bandwidth limit holds")
	var got := RenderingServer.texture_2d_get(receiver.get_texture().get_rid())
	check(got != null and got.get_size() == SIZE, "the picture can be read back")
	if got:
		got.save_png(OS.get_environment("SHOT_OUT").path_join("stream.png"))
		var field := psnr(image, got, Rect2i(0, 840, 1080, 1080))
		var top := psnr(image, got, Rect2i(0, 0, 1080, 450))
		print("     play field %.1f dB, upper screen %.1f dB" % [field, top])
		check(field > 38, "the play field is sharp")
		check(top > 24, "the upper screen is recognisable")
	# A new size while it runs, as between menu and song.
	for i in 20:
		sender.set_region(1, Rect2(0, 0, 1, 450.0 / 1920), Vector2i(1080, 450) if i % 2 else Vector2i(720, 300), 60, 60, false)
		await run(0.1, texture)
	var other := ImageTexture.create_from_image(Image.create_empty(1280, 1088, false, Image.FORMAT_RGBA8))
	await run(0.5, other)
	check(receiver.get_frame_size() == Vector2i(1280, 1088), "a new picture size arrives")
	await run(0.5, texture)
	r = await run(1.0, texture)
	check(r.fps[1] >= 55, "it still runs after 20 changes of size")
	for side in [sender, receiver]:
		check(side.get_stats().problem == "", "no problem reported " + side.get_stats().problem)
	receiver.close()
	check(receiver.open("127.0.0.1", sender.get_port(), 4711) == "", "the receiver opens again")
	r = await run(1.5, texture)
	check(r.fps[0] > 100, "the picture comes back after a new connection: %.0f fps" % r.fps[0])
	receiver.close()
	sender.close()
	print("PASS" if failed == 0 else "FAILED: %d" % failed)
	get_tree().quit(failed)
