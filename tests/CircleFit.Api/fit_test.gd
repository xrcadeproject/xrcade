extends SceneTree
## Checks GameCircleFit: a known layout places the picture from the first frame, detection only corrects it,
## and a new picture size keeps the place in the same frame. Run from the project folder:
##   godot --headless --xr-mode off --audio-driver Dummy --path . --script res://tests/CircleFit.Api/fit_test.gd
## The checks that need the detected circle need a window: headless has no picture to read back.

const KNOWN_ASPECT := 1.77778
const WACVR := Vector3(0.5, 0.8356, 0.491)
## WACVR's known place on a screen 1 m wide with an opening of 0.491 m, the region whole.
const KNOWN_SCALE := Vector2(1, 0.5625)
const KNOWN_SHIFT := 0.188775

var _failed := 0
var _renders := false


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	create_timer(60.0).timeout.connect(_timed_out)
	_renders = DisplayServer.get_name() != "headless"
	await _known_layout()
	await _correction()
	await _other_aspect()
	print("circle fit: %s" % ("all checks passed" if _failed == 0 else "%d checks FAILED" % _failed))
	quit(_failed)


func _timed_out() -> void:
	print("FAIL  timed out")
	quit(1)


## The known layout is the first placement, a matching picture changes nothing, a size change keeps the place,
## and off keeps it too.
func _known_layout() -> void:
	var capture := FakeCapture.new()
	capture.setup(Vector2i(1080, 1920), WACVR, _renders)
	root.add_child(capture)
	var rig := _rig(capture, WACVR, KNOWN_ASPECT, 0.491)
	await process_frame

	_check(rig.fit.HasCircle, "the known layout is a circle from the first frame")
	_check(rig.fit.GetCircle().is_equal_approx(WACVR), "found is the known circle, got %s" % rig.fit.GetCircle())
	_check(_near(rig, KNOWN_SCALE, Vector2(0, KNOWN_SHIFT)), "the first placement is the known one, got %s" % _place(rig))

	if _renders:
		rig.fit.WatchClosely = true
		await _wait(1.5)
		var changes := [0]
		rig.fit.placement_changed.connect(func() -> void: changes[0] += 1)
		await _wait(3.0)
		_check(changes[0] == 0, "a matching picture causes no placement_changed, got %d" % changes[0])
		_check(rig.fit.GetCircle().is_equal_approx(WACVR), "a close detection leaves the known circle")
	else:
		print("SKIP  a matching picture: no picture readback without a window")

	capture.change(Vector2i(2160, 3840))
	_check(_near(rig, KNOWN_SCALE, Vector2(0, KNOWN_SHIFT)), "a size change keeps the scale and offset in the same frame, got %s" % _place(rig))
	await process_frame
	_check(_near(rig, KNOWN_SCALE, Vector2(0, KNOWN_SHIFT)), "the place stays after the size change")

	rig.fit.Enabled = false
	_check(_near(rig, KNOWN_SCALE, Vector2(0, KNOWN_SHIFT)), "off keeps the known place, got %s" % _place(rig))
	rig.fit.Enabled = true

	await _done(rig, capture)


## A picture whose circle is somewhere else starts at the known place and is corrected by the detector.
func _correction() -> void:
	if not _renders:
		print("SKIP  a picture with the circle elsewhere: no picture readback without a window")
		return
	var away := Vector3(0.5, 0.5, 0.35)
	var capture := FakeCapture.new()
	capture.setup(Vector2i(1080, 1920), away, true)
	root.add_child(capture)
	var rig := _rig(capture, WACVR, KNOWN_ASPECT, 0.491)
	await process_frame
	_check(_near(rig, KNOWN_SCALE, Vector2(0, KNOWN_SHIFT)), "another picture still starts at the known place")

	await _wait(3.5)
	var found: Vector3 = rig.fit.GetCircle()
	_check(found.distance_to(away) < 0.01, "a picture with the circle elsewhere is corrected, got %s" % found)
	_check(not _near(rig, KNOWN_SCALE, Vector2(0, KNOWN_SHIFT)), "the correction moves the picture")

	rig.fit.Enabled = false
	_check(_near(rig, KNOWN_SCALE, Vector2(0, KNOWN_SHIFT)), "off never keeps the detected circle, got %s" % _place(rig))

	await _done(rig, capture)


## Another shape of the region starts with the whole picture and only moves once a circle is detected.
func _other_aspect() -> void:
	var circle := Vector3(0.5, 0.5, 0.35)
	var capture := FakeCapture.new()
	capture.setup(Vector2i(2160, 1940), circle, _renders)
	root.add_child(capture)
	var rig := _rig(capture, WACVR, KNOWN_ASPECT, 0.491)
	await process_frame
	_check(not rig.fit.HasCircle, "another shape starts without a circle")
	_check(_near(rig, Vector2.ONE, Vector2.ZERO), "another shape starts with the whole picture, got %s" % _place(rig))

	if _renders:
		await _wait(3.5)
		_check(rig.fit.HasCircle, "the circle is found after some looks")
		_check(not _near(rig, Vector2.ONE, Vector2.ZERO), "the picture moves once the circle is found")
	else:
		print("SKIP  the detected circle on another shape: no picture readback without a window")

	rig.fit.Enabled = false
	_check(_near(rig, Vector2.ONE, Vector2.ZERO), "off is the whole picture when no layout is known, got %s" % _place(rig))

	await _done(rig, capture)


func _rig(capture: Node, known: Vector3, aspect: float, opening_radius: float) -> Dictionary:
	var screen := MeshInstance3D.new()
	screen.mesh = QuadMesh.new()
	root.add_child(screen)
	var opening := Node3D.new()
	root.add_child(opening)
	var fit: Node = load("res://Scripts/Cabinets/GameCircleFit.cs").new()
	fit.Capture = capture
	fit.Screen = screen
	fit.Material = StandardMaterial3D.new()
	fit.Opening = opening
	fit.OpeningRadius = opening_radius
	fit.KnownCircle = known
	fit.KnownAspect = aspect
	root.add_child(fit)
	return {"fit": fit, "screen": screen, "opening": opening, "material": fit.Material}


func _done(rig: Dictionary, capture: Node) -> void:
	rig.fit.queue_free()
	rig.screen.queue_free()
	rig.opening.queue_free()
	capture.queue_free()
	await process_frame


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _place(rig: Dictionary) -> Vector4:
	var material: StandardMaterial3D = rig.material
	return Vector4(material.uv1_scale.x, material.uv1_scale.y, material.uv1_offset.x, material.uv1_offset.y)


func _near(rig: Dictionary, scale: Vector2, offset: Vector2) -> bool:
	var material: StandardMaterial3D = rig.material
	return material.uv1_scale.is_equal_approx(Vector3(scale.x, scale.y, 1.0)) \
		and material.uv1_offset.is_equal_approx(Vector3(offset.x, offset.y, 0.0))


func _check(condition: bool, message: String) -> void:
	if condition:
		print("ok    ", message)
	else:
		_failed += 1
		print("FAIL  ", message)


## Stands in for ProcessCapture: a drawn picture with one bright circle on black.
class FakeCapture:
	extends Node

	signal frame_received
	signal frame_size_changed(size: Vector2i)

	var texture: Texture2D
	var size := Vector2i.ZERO
	var circle := Vector3.ZERO
	var running := false

	func setup(frame: Vector2i, play: Vector3, emit_frames: bool) -> void:
		size = frame
		circle = play
		running = emit_frames
		texture = ImageTexture.create_from_image(_picture())

	func change(frame: Vector2i) -> void:
		size = frame
		texture = ImageTexture.create_from_image(_picture())
		frame_size_changed.emit(frame)

	func get_frame_size() -> Vector2i:
		return size

	func _process(_delta: float) -> void:
		if running:
			frame_received.emit()

	func _picture() -> Image:
		var image := Image.create_empty(size.x, size.y, false, Image.FORMAT_RGBA8)
		image.fill(Color.BLACK)
		var radius := circle.z * size.x
		var centre := Vector2(circle.x * size.x, circle.y * size.x)
		for y in range(maxi(0, int(centre.y - radius)), mini(size.y, int(centre.y + radius) + 1)):
			var half := sqrt(maxf(0.0, radius * radius - (y + 0.5 - centre.y) * (y + 0.5 - centre.y)))
			var left := maxi(0, int(centre.x - half))
			var right := mini(size.x, int(centre.x + half) + 1)
			if right > left:
				image.fill_rect(Rect2i(left, y, right - left, 1), Color(0.55, 0.25, 0.75))
		return image
