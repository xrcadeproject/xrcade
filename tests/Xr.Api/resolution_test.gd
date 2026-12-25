extends SceneTree
## Changing the resolution while a headset shows the picture: both eyes must keep the same view.
## A stand-in for the headset is used, so this does not cover what an OpenXR runtime makes of the pictures.
## Run from the project folder, with an empty settings folder as APPDATA. Needs a window, so not --headless:
##   godot --xr-mode off --path . --script res://tests/Xr.Api/resolution_test.gd -- --world=arcade --cabinets=ring
## With SHOT_OUT set to a folder it also writes the pictures of the left eye there.

const MOST_DIFFERENCE := 8.0
var _failed := 0
var _headset: XRInterfaceExtension
var _panel: Control


func _initialize() -> void:
	_run.call_deferred()


func _check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	_failed += 0 if ok else 1


func _eyes(name: String) -> Array[Image]:
	await create_timer(0.4).timeout
	await RenderingServer.frame_post_draw
	var eyes: Array[Image] = []
	for i in 2:
		var eye := RenderingServer.texture_2d_layer_get(_headset.tex, i)
		eye.convert(Image.FORMAT_RGB8)
		eye.flip_y()
		eyes.append(eye)
	if OS.has_environment("SHOT_OUT"):
		eyes[0].save_png(OS.get_environment("SHOT_OUT").path_join(name + ".png"))
	return eyes


func _resolution(percent: float) -> void:
	for slider in _panel.find_children("*", "HSlider", true, false):
		if slider.accessibility_name == "Resolution":
			slider.value = percent


func _run() -> void:
	create_timer(60).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(main)
	current_scene = main
	_panel = main.get_node("SceneRoot/SettingsPanel/Viewport/SettingsPanel")
	# Nothing in the picture may change but the resolution.
	main.get_node("SceneRoot/SettingsPanel").visible = false
	_headset = load("res://tests/Xr.Api/fake_headset.gd").new()
	XRServer.add_interface(_headset)
	_headset.make()
	_check(_headset.initialize(), "the headset starts")
	root.use_xr = true
	await create_timer(1.0).timeout

	var full := await _eyes("100")
	var spread: float = full[0].compute_image_metrics(Image.create_empty(full[0].get_width(), full[0].get_height(), false, Image.FORMAT_RGB8), false).mean
	_check(spread > MOST_DIFFERENCE, "there is a picture (%.1f)" % spread)
	for percent in [50, 75, 125, 150]:
		_resolution(percent)
		var eyes := await _eyes(str(percent))
		_check(is_equal_approx(root.scaling_3d_scale, percent / 100.0), "%d %% is used" % percent)
		for i in 2:
			var difference: float = eyes[i].compute_image_metrics(full[i], false).mean
			_check(difference < MOST_DIFFERENCE, "%d %%, eye %d keeps its view (%.1f)" % [percent, i, difference])
	_resolution(100)
	var again := await _eyes("again")
	_check(again[0].compute_image_metrics(full[0], false).mean < 1.0, "back at 100 %")
	print("PASS" if _failed == 0 else "FAILED: %d" % _failed)
	quit(_failed)
