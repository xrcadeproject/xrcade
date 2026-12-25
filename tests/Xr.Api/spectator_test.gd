extends SceneTree
## The spectator with a headset on: the main window shows the spectator's own view, the headset
## keeps its eyes, and F8, clicks and Escape reach the settings there.
## A stand-in for the headset is used, so this does not cover what an OpenXR runtime makes of it.
## Run from the project folder, with an empty settings folder as APPDATA. Needs a window, so not --headless:
##   godot --xr-mode off --path . --script res://tests/Xr.Api/spectator_test.gd -- --world=arcade --cabinets=ring
## With SHOT_OUT set to a folder it also writes the window and eye pictures there.

const MOST_DIFFERENCE := 8.0
const EYE_DIFFERENCE := 1.0
var _failed := 0
var _room := Room.new()
var _headset: XRInterfaceExtension
var _spectator: Node
var _menu: Node3D
var _panel: Control


## Stands for everything in the room that the mouse can press.
class Room extends Node:
	var clicks := 0

	func _unhandled_input(event: InputEvent) -> void:
		clicks += 1 if event is InputEventMouseButton else 0


func _initialize() -> void:
	_run.call_deferred()


func _check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	_failed += 0 if ok else 1


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _press(name: String) -> void:
	for node in _panel.find_children("*", "Control", true, false):
		if node is Button and node.is_visible_in_tree() and node.text == name:
			node.pressed.emit()
			await _wait(0.3)
			return
	_check(false, "button '%s'" % name)


func _open(tab: String) -> void:
	var at: int = _panel.TabTitles.find(tab)
	_check(at >= 0, "tab '%s'" % tab)
	_panel.SelectTab(at)
	await _wait(0.2)


func _eye() -> Image:
	await RenderingServer.frame_post_draw
	var image := RenderingServer.texture_2d_layer_get(_headset.tex, 0)
	image.convert(Image.FORMAT_RGB8)
	image.flip_y()
	return image


func _view() -> Image:
	await RenderingServer.frame_post_draw
	var image: Image = _spectator.View.get_texture().get_image()
	image.convert(Image.FORMAT_RGB8)
	return image


func _screen() -> Image:
	var image := DisplayServer.screen_get_image_rect(Rect2i(DisplayServer.window_get_position(), DisplayServer.window_get_size()))
	image.convert(Image.FORMAT_RGB8)
	return image


## Mean difference of two pictures, whichever way up the view's picture comes.
func _difference(a: Image, b: Image) -> float:
	if a.get_size() != b.get_size():
		a = a.duplicate()
		a.resize(b.get_width(), b.get_height())
	var same: float = a.compute_image_metrics(b, false).mean
	var flipped := a.duplicate()
	flipped.flip_y()
	return min(same, flipped.compute_image_metrics(b, false).mean)


func _brightness(image: Image) -> float:
	return image.compute_image_metrics(Image.create_empty(image.get_width(), image.get_height(), false, Image.FORMAT_RGB8), false).mean


func _save(name: String, image: Image) -> void:
	if OS.has_environment("SHOT_OUT"):
		image.save_png(OS.get_environment("SHOT_OUT").path_join(name + ".png"))


func _key(code: Key) -> void:
	for down in [true, false]:
		var event := InputEventKey.new()
		event.keycode = code
		event.physical_keycode = code
		event.pressed = down
		Input.parse_input_event(event)
	await _wait(0.3)


## Like the real mouse: in pixels of the window.
func _mouse(at: Vector2) -> void:
	var move := InputEventMouseMotion.new()
	move.position = at
	Input.parse_input_event(move)
	for down in [true, false]:
		var event := InputEventMouseButton.new()
		event.button_index = MOUSE_BUTTON_LEFT
		event.position = at
		event.pressed = down
		Input.parse_input_event(event)
		await _wait(0.1)
	await _wait(0.2)


func _desktop(name: String) -> Control:
	for node: Control in root.find_children("*", "Control", true, false):
		if node.accessibility_name == name and node.is_visible_in_tree():
			return node
	return null


func _run() -> void:
	create_timer(60).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(main)
	current_scene = main
	_menu = main.get_node("SceneRoot/SettingsPanel")
	_panel = _menu.get_node("Viewport/SettingsPanel")
	_spectator = main.get_node("XrcadeSettings/SpectatorCamera")
	# Nothing in the eye picture may change but the spectator.
	_menu.visible = false
	root.add_child(_room)
	root.always_on_top = true
	_headset = load("res://tests/Xr.Api/fake_headset.gd").new()
	XRServer.add_interface(_headset)
	_headset.make()
	_check(_headset.initialize(), "the headset starts")
	root.use_xr = true
	await _wait(1.5)
	var windows := DisplayServer.get_window_list()
	print("     windows at start: ", windows)

	var off_eye := await _eye()
	var eye_spread: float = _brightness(off_eye)
	_check(eye_spread > MOST_DIFFERENCE, "the headset has a picture (%.1f)" % eye_spread)
	_save("off eye", off_eye)

	await _open("Spectator")
	await _press("First person")
	await _wait(0.8)
	var view: SubViewport = _spectator.View
	_check(view != null, "the spectator has a view")
	if view == null:
		print("FAILED: %d" % _failed)
		quit(_failed)
		return
	_check(view.name == "SpectatorView", "the view is called SpectatorView")
	_check(view.size == root.size, "the view has the window's size")
	_check(view.render_target_update_mode == SubViewport.UPDATE_ALWAYS, "the view draws every frame")
	_check(view.gui_embed_subwindows, "subwindows draw into the view")
	_check(DisplayServer.get_window_list() == windows, "the spectator opens no window of its own")

	await _wait(0.5)
	var shown := await _view()
	var screen := _screen()
	var alike: float = _difference(shown, screen)
	_check(alike < MOST_DIFFERENCE, "the window shows the view (%.1f)" % alike)
	_check(_brightness(screen) > MOST_DIFFERENCE, "the window is not black (%.1f)" % _brightness(screen))
	_save("spectator window", screen)
	_save("spectator view", shown)

	var on_eye := await _eye()
	var eye_moved: float = on_eye.compute_image_metrics(off_eye, false).mean
	_check(eye_moved < EYE_DIFFERENCE, "eye 0 keeps its view (%.2f)" % eye_moved)
	_save("spectator eye", on_eye)

	root.size = Vector2i(900, 500)
	await _wait(0.6)
	_check(_spectator.View.size == root.size, "after a resize the view has the window's size")
	var scale: Vector2 = _spectator.View.get_final_transform().get_scale()
	_check(absf(scale.x - scale.y) < 0.01 and absf(scale.y - 500.0 / 720.0) < 0.01, "the settings are scaled with the window, not stretched: %s" % scale)
	var resized := await _view()
	var resized_screen := _screen()
	_check(_difference(resized, resized_screen) < MOST_DIFFERENCE, "the window shows the resized view")

	await _key(KEY_F8)
	_check(_menu.IsOnScreen, "F8 opens the settings once")
	await _key(KEY_ESCAPE)
	_check(not _menu.IsOnScreen, "Escape closes them")
	var cog := _desktop("Settings (F8)")
	_check(cog != null, "there is a settings button in the view")
	if cog != null:
		await _mouse(Vector2(root.size) / 2)
		_check(_room.clicks == 0 and not _menu.IsOnScreen, "a click on the picture presses nothing in the room")
		await _mouse(_spectator.View.get_final_transform() * cog.get_global_rect().get_center())
		_check(_menu.IsOnScreen, "a click on the cog opens the settings")
		_save("settings", await _view())
		await _key(KEY_ESCAPE)
		_check(not _menu.IsOnScreen, "Escape closes them again")

	var first := await _view()
	await _open("Spectator")
	await _press("Third person")
	await _wait(0.8)
	var third := await _view()
	_check(first.compute_image_metrics(third, false).mean > MOST_DIFFERENCE, "first and third person differ")
	_save("third person", third)

	await _open("Spectator")
	await _press("Off")
	await _wait(0.5)
	_check(_spectator.View == null, "off: no view is left")
	_check(DisplayServer.get_window_list() == windows, "off: no window is left either")
	print("PASS" if _failed == 0 else "FAILED: %d" % _failed)
	quit(_failed)
