extends "stream_test.gd"
## The compressed video for the internet: codes a moving picture and decodes it again in this process.
##   Godot --path . --xr-mode off --audio-driver Dummy res://tests/Stream.Api/video_test.tscn


func _ready() -> void:
	DisplayServer.window_set_vsync_mode(DisplayServer.VSYNC_DISABLED)
	Engine.max_fps = 60
	var size := Vector2i(1080, 960)
	var image := picture()
	image = image.get_region(Rect2i(0, 400, size.x, size.y))
	var texture := ImageTexture.create_from_image(image)
	var out := VideoSender.new()
	var back := VideoReceiver.new()
	check(out.open(size, 60, 8.0) == "", "the encoder opens")
	check(back.open() == "", "the decoder opens")
	var sent := 0
	var late := VideoReceiver.new()
	var coded := 0
	for i in 300:
		# A bar moves over the picture so that every frame differs.
		image.fill_rect(Rect2i(0, 900, size.x, 24), Color.BLACK)
		image.fill_rect(Rect2i(i * 3, 900, 60, 24), Color.WHITE)
		texture.update(image)
		out.push(texture)
		if i == 150:
			check(late.open() == "", "a second decoder opens later")
			out.request_key()
		for data in out.read():
			coded += 1
			sent += data.size()
			back.push(data)
			late.push(data)
		back.update()
		late.update()
		await get_tree().process_frame
	var a := out.get_stats()
	var b := back.get_stats()
	print("     ", a, "\n     ", b)
	check(a.problem == "" and b.problem == "", "no problem reported " + a.problem + b.problem)
	check(b.frames > 270, "nearly every picture is shown")
	check(late.get_stats().frames > 120, "somebody who comes later gets a picture too")
	check(back.get_frame_size() == size, "the size arrives")
	check(sent * 8.0 / 5 < 12e6, "it stays near 8 Mbit/s: %.1f" % (sent * 8e-6 / 5))
	var got := RenderingServer.texture_2d_get(back.get_texture().get_rid())
	if got and got.get_size() == size:
		got.save_png(OS.get_environment("SHOT_OUT").path_join("video.png"))
		var quality := psnr(image, got, Rect2i(0, 0, size.x, 880))
		print("     %.1f dB" % quality)
		check(quality > 26, "the picture is recognisable")
	for one in [out, back, late]:
		one.close()
	print("PASS" if failed == 0 else "FAILED: %d" % failed)
	get_tree().quit(failed)
