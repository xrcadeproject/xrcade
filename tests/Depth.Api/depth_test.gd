extends SceneTree
## Checks DepthScreen with a synthetic picture. Run from the project folder, with a window:
##   godot --xr-mode off --audio-driver Dummy --path . --script res://tests/Depth.Api/depth_test.gd -- <folder>
## The folder receives the rendered pictures.

const SIZE := 512
const RADIUS := 0.3
const RIM_NEARNESS := 0.8
const EYE := 0.032
const IDEAL := 0.55

var _failed := 0
var _out_dir := ""
var _viewport: SubViewport
var _camera: Camera3D
var _screen: MeshInstance3D
var _material: StandardMaterial3D
var _opening: Marker3D
var _depth: Node


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	create_timer(45).timeout.connect(func(): print("FAIL  timed out"); quit(1))
	var args := OS.get_cmdline_user_args()
	if args.size() > 0:
		_out_dir = args[0]
	if _out_dir != "":
		DirAccess.make_dir_recursive_absolute(_out_dir)

	_build()
	var plain := await _shot("plain")
	_check(plain != null, "the plain screen renders")

	_depth.Mode = 0
	var mode0 := await _shot("mode0_plain")
	_check(_same(plain, mode0, 1, 0.05), "mode 0 equals the plain screen")
	_check(not _depth.IsShown(), "mode 0 is off")

	_depth.Mode = 1
	var mode1 := await _shot("mode1_ideal")
	_check(_depth.IsShown(), "mode 1 is on")
	_check(_same(mode0, mode1, 2, 0.2), "mode 1 from the ideal eye equals mode 0")

	_material.emission_operator = BaseMaterial3D.EMISSION_OP_MULTIPLY
	_material.emission = Color(0.72, 0.88, 0.64)
	_material.emission_energy_multiplier = 1.3
	_depth.Mode = 0
	var tint_plain := await _shot("tint_multiply_plain")
	_depth.Mode = 1
	var tint_overlay := await _shot("tint_multiply_overlay")
	_check(_same(tint_plain, tint_overlay, 2, 0.2), "multiply tint and emission energy match")

	_material.emission_operator = BaseMaterial3D.EMISSION_OP_ADD
	_material.emission = Color(0.08, 0.05, 0.03)
	_material.emission_energy_multiplier = 1.15
	_depth.Mode = 0
	var added_plain := await _shot("tint_add_plain")
	_depth.Mode = 1
	var added_overlay := await _shot("tint_add_overlay")
	_check(_same(added_plain, added_overlay, 2, 0.2), "additive tint and emission energy match")

	_material.uv1_scale = Vector3(0.8, -0.9, 1.0)
	_material.uv1_offset = Vector3(0.1, 0.95, 0.0)
	_depth.Mode = 0
	var uv_plain := await _shot("uv_plain")
	_depth.Mode = 1
	var uv_overlay := await _shot("uv_overlay")
	_check(_same(uv_plain, uv_overlay, 2, 0.2), "uv1_scale and uv1_offset are followed")
	var mapping: Vector4 = _screen.material_overlay.get_shader_parameter("uv_per_metre")
	_check(mapping.is_equal_approx(Vector4(0.8, 0.0, 0.0, 0.9)), "uv1_scale reaches the metres-to-UV mapping")

	_material.uv1_scale = Vector3.ONE
	_material.uv1_offset = Vector3.ZERO
	_material.emission_operator = BaseMaterial3D.EMISSION_OP_ADD
	_material.emission = Color.BLACK
	_material.emission_energy_multiplier = 1.0

	_opening.position = Vector3(0.01, 0, 0)
	var moved := await _shot("opening_moved")
	_opening.position = Vector3.ZERO
	var restored := await _shot("opening_restored")
	_check(not _same(mode1, moved, 0, 0.0, true), "the opening transform is followed")
	_check(_same(mode1, restored, 0, 0.0), "the opening transform is read every frame")

	_camera.position = Vector3(EYE, 0, IDEAL)
	var right := await _shot("mode1_right")
	_camera.position = Vector3(-EYE, 0, IDEAL)
	var left := await _shot("mode1_left")
	_camera.position = Vector3(EYE, 0, IDEAL)
	var again := await _shot("mode1_right_again")
	_check(_same(right, again, 0, 0.0), "the overlay does not flicker")

	var base_rim := _rim(mode0)
	var right_rim := _rim(right)
	var left_rim := _rim(left)
	_check(base_rim.x > 0 and right_rim.x > 0 and left_rim.x > 0, "the rim ring is found")
	var base_stripe := _stripe(mode0, base_rim.x)
	var right_shift := _stripe(right, right_rim.x) - right_rim.x
	var left_shift := _stripe(left, left_rim.x) - left_rim.x
	print("    eye shifts %+.1f / %+.1f px, rim radius %.2f -> %.2f / %.2f px"
		% [right_shift, left_shift, base_rim.y, right_rim.y, left_rim.y])
	_check(right_shift > 0 and left_shift < 0, "the centre moves right for the right eye, left for the left eye")
	_check(right_shift - left_shift > 12.0, "the centre has uncrossed disparity: %.1f px" % (right_shift - left_shift))
	_check(abs(base_stripe - base_rim.x) < 1.0, "the centre sits in the middle of the ideal picture")
	_check(abs(right_rim.y - base_rim.y) <= 1.0 and abs(left_rim.y - base_rim.y) <= 1.0,
		"the rim stays within 1 px")

	_camera.position = Vector3(0, 0, IDEAL)
	_depth.Mode = 2
	_depth.DepthTexture = _depth_picture()
	_depth.RimNearness = RIM_NEARNESS
	var mode2 := await _shot("mode2_depth")
	_check(_depth.IsShown(), "mode 2 with a depth picture is on")
	_check(_same(mode1, mode2, 3, 0.4), "mode 2 with the depth of a tunnel equals mode 1")

	_depth.DepthTexture = null
	var missing := await _shot("mode2_missing_depth")
	_check(not _depth.IsShown(), "mode 2 without a depth picture is off")
	_check(_same(mode0, missing, 1, 0.05), "missing depth equals mode 0")

	_depth.Mode = 1
	var idle := StandardMaterial3D.new()
	idle.shading_mode = BaseMaterial3D.SHADING_MODE_UNSHADED
	idle.albedo_color = Color(0.12, 0.2, 0.3)
	_screen.set_surface_override_material(0, idle)
	await _shot("idle_override")
	_check(not _depth.IsShown(), "an idle surface override turns the overlay off")
	_screen.set_surface_override_material(0, null)

	var empty: Node = load("res://Scripts/Depth/DepthScreen.cs").new()
	root.add_child(empty)
	await process_frame
	await process_frame
	_check(not empty.IsShown(), "a node without exports does not crash")
	empty.free()

	print("depth screen: %s" % ("all checks passed" if _failed == 0 else "%d checks FAILED" % _failed))
	quit(_failed)


func _build() -> void:
	_viewport = SubViewport.new()
	_viewport.size = Vector2i(SIZE, SIZE)
	_viewport.transparent_bg = false
	_viewport.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	root.add_child(_viewport)

	var world := Node3D.new()
	_viewport.add_child(world)

	var environment := Environment.new()
	environment.background_mode = Environment.BG_COLOR
	environment.background_color = Color.BLACK
	environment.ambient_light_source = Environment.AMBIENT_SOURCE_DISABLED
	environment.reflected_light_source = Environment.REFLECTION_SOURCE_DISABLED
	environment.tonemap_mode = Environment.TONE_MAPPER_LINEAR
	var world_environment := WorldEnvironment.new()
	world_environment.environment = environment
	world.add_child(world_environment)

	_camera = Camera3D.new()
	_camera.position = Vector3(0, 0, IDEAL)
	_camera.fov = 90.0
	_camera.near = 0.01
	_camera.far = 20.0
	_camera.current = true
	world.add_child(_camera)

	_opening = Marker3D.new()
	_opening.name = "Opening"
	world.add_child(_opening)

	var picture := ImageTexture.create_from_image(_picture_pixels())
	_material = StandardMaterial3D.new()
	_material.shading_mode = BaseMaterial3D.SHADING_MODE_PER_PIXEL
	_material.albedo_color = Color.BLACK
	_material.emission_enabled = true
	_material.emission_texture = picture
	_material.emission = Color.BLACK
	_material.emission_operator = BaseMaterial3D.EMISSION_OP_ADD
	_material.emission_energy_multiplier = 1.0
	_material.specular_mode = BaseMaterial3D.SPECULAR_DISABLED
	_material.roughness = 1.0
	_material.texture_repeat = false

	_screen = MeshInstance3D.new()
	_screen.name = "Screen"
	_screen.mesh = _screen_mesh()
	_screen.mesh.surface_set_material(0, _material)
	world.add_child(_screen)

	var capture := Node.new()
	capture.name = "Capture"
	world.add_child(capture)

	_depth = load("res://Scripts/Depth/DepthScreen.cs").new()
	_depth.name = "DepthScreen"
	_depth.Capture = capture
	_depth.Screen = _screen
	_depth.Material = _material
	_depth.Opening = _opening
	_depth.OpeningRadius = RADIUS
	_depth.MaxShift = 0.12
	_depth.MaxDepth = 0.85
	_depth.Strength = 1.0
	_depth.Convergence = 0.0
	_depth.Mode = 0
	world.add_child(_depth)


func _screen_mesh() -> ArrayMesh:
	var arrays := []
	arrays.resize(Mesh.ARRAY_MAX)
	arrays[Mesh.ARRAY_VERTEX] = PackedVector3Array([
		Vector3(-0.5, -0.5, 0), Vector3(0.5, -0.5, 0),
		Vector3(0.5, 0.5, 0), Vector3(-0.5, 0.5, 0),
	])
	arrays[Mesh.ARRAY_NORMAL] = PackedVector3Array([
		Vector3.BACK, Vector3.BACK, Vector3.BACK, Vector3.BACK,
	])
	arrays[Mesh.ARRAY_TEX_UV] = PackedVector2Array([
		Vector2(0, 1), Vector2(1, 1), Vector2(1, 0), Vector2(0, 0),
	])
	arrays[Mesh.ARRAY_INDEX] = PackedInt32Array([0, 2, 1, 0, 3, 2])
	var mesh := ArrayMesh.new()
	mesh.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, arrays)
	return mesh


func _picture_pixels() -> Image:
	var image := Image.create_empty(SIZE, SIZE, false, Image.FORMAT_RGBA8)
	for y in SIZE:
		for x in SIZE:
			var u := (x + 0.5) / SIZE
			var v := (y + 0.5) / SIZE
			var q := Vector2(u - 0.5, 0.5 - v)
			var r := q.length()
			var ring := 0.5 + 0.5 * sin(r * 90.0)
			var red := 0.1 + 0.32 * ring
			var green := 0.08 + 0.28 * (1.0 - ring)
			var blue := 0.03
			var rim := exp(-pow((r - 0.285) / 0.0018, 2.0))
			red *= 1.0 - rim
			green *= 1.0 - rim
			blue = max(blue, rim)
			var stripe := exp(-pow((u - 0.5) / 0.006, 2.0))
			red = max(red, stripe)
			green = max(green, stripe)
			blue = max(blue, stripe * 0.95)
			image.set_pixel(x, y, Color(red, green, blue, 1.0))
	return image


func _depth_picture() -> ImageTexture:
	var image := Image.create_empty(256, 256, false, Image.FORMAT_RGBA8)
	for y in 256:
		for x in 256:
			var q := Vector2((x + 0.5) / 256.0 - 0.5, 0.5 - (y + 0.5) / 256.0)
			var nearness := clampf(RIM_NEARNESS * (1.0 - 0.82 * (1.0 - q.length() / RADIUS)), 0.0, 1.0)
			var packed := int(round(nearness * 65535.0))
			image.set_pixel(x, y, Color8(packed >> 8, packed & 0xFF, 0, 255))
	return ImageTexture.create_from_image(image)


func _shot(label: String) -> Image:
	_viewport.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	await process_frame
	await process_frame
	await RenderingServer.frame_post_draw
	var image := _viewport.get_texture().get_image()
	if _out_dir != "":
		image.save_png(_out_dir.path_join(label + ".png"))
	return image


func _same(a: Image, b: Image, max_ok: int, mean_ok: float, quiet := false) -> bool:
	var left: Image = a.duplicate()
	var right: Image = b.duplicate()
	left.convert(Image.FORMAT_RGBA8)
	right.convert(Image.FORMAT_RGBA8)
	var first: PackedByteArray = left.get_data()
	var second: PackedByteArray = right.get_data()
	if first.size() != second.size():
		return false
	var worst := 0
	var total := 0
	var channels := 0
	for i in range(0, first.size(), 4):
		for c in 3:
			var difference := absi(int(first[i + c]) - int(second[i + c]))
			worst = maxi(worst, difference)
			total += difference
			channels += 1
	var mean := float(total) / channels
	if worst > max_ok or mean > mean_ok:
		if not quiet:
			print("    largest %d, mean %.3f" % [worst, mean])
		return false
	return true


## Horizontal position of the blue rim ring and its radius, from the screen's own middle.
func _rim(image: Image) -> Vector2:
	var middle := SIZE / 2
	var left := _blue_centre(image, middle - 200, middle - 50)
	var right := _blue_centre(image, middle + 50, middle + 200)
	if left < 0.0 or right < 0.0:
		return Vector2(-1, -1)
	return Vector2((left + right) * 0.5, (right - left) * 0.5)


func _blue_centre(image: Image, from: int, to: int) -> float:
	var total := 0.0
	var weight := 0.0
	for x in range(maxi(0, from), mini(SIZE, to)):
		var amount := maxf(0.0, image.get_pixel(x, SIZE / 2).b - 0.4)
		total += x * amount
		weight += amount
	return total / weight if weight > 0.0 else -1.0


## Weighted middle of the bright centre stripe, in pixels.
func _stripe(image: Image, middle: float) -> float:
	var from := int(clampf(middle - 90.0, 0.0, SIZE - 1))
	var to := int(clampf(middle + 90.0, 1.0, SIZE))
	var total := 0.0
	var weight := 0.0
	for x in range(from, to):
		var colour := image.get_pixel(x, SIZE / 2)
		var light := 0.2126 * colour.r + 0.7152 * colour.g + 0.0722 * colour.b
		var amount := pow(maxf(0.0, light - 0.75), 2.0)
		total += x * amount
		weight += amount
	return total / weight if weight > 0.0 else middle


func _check(ok: bool, what: String) -> void:
	print("  %s  %s" % ["ok  " if ok else "FAIL", what])
	if not ok:
		_failed += 1
