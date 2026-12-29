extends SceneTree
## Checks LayerScreen with a made-up atlas of four layers. Run from the project folder, with a window:
##   godot --xr-mode off --audio-driver Dummy --path . --script res://tests/Depth.Api/layers_test.gd -- <folder>
## The folder receives the rendered pictures.

const SIZE := 512
const TILE := 512
const IDEAL := 0.55
const EYE := 0.032
const PIXELS_PER_METRE := 512.0
const DEPTHS := [1.0, 2.0 / 3.0, 1.0 / 3.0, 0.0]

var _failed := 0
var _out_dir := ""
var _viewport: SubViewport
var _camera: Camera3D
var _screen: MeshInstance3D
var _material: StandardMaterial3D
var _opening: Marker3D
var _layer: Node
var _atlas: ImageTexture
var _picture: ImageTexture


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	create_timer(90).timeout.connect(func(): print("FAIL  timed out"); quit(1))
	var args := OS.get_cmdline_user_args()
	if args.size() > 0:
		_out_dir = args[0]
	if _out_dir != "":
		DirAccess.make_dir_recursive_absolute(_out_dir)

	_build()
	var plain := await _shot("plain")
	_check(not _layer.IsShown(), "without an atlas the overlay is off")

	_layer.Atlas = _atlas
	await _settle()
	var straight := await _shot("straight")
	_check(_layer.IsShown(), "with an atlas the overlay is on")
	_check(_same(plain, straight, 2, 0.01), "the straight view shows the composited picture")

	var straight_red := _centre(straight, 96, 288, 160, 352, "red")
	var straight_yellow := _centre(straight, 288, 480, 160, 352, "yellow")
	var straight_green := _centre(straight, 208, 304, 32, 192, "green")
	_check(straight_red > 0.0 and straight_yellow > 0.0 and straight_green > 0.0, "all four layers are visible")
	_check(_blue(straight, SIZE - 1, SIZE / 2), "no tile bleeds into the one beside it")
	_check(_red(straight, 0, SIZE / 2), "the tile at the left edge is there")

	_camera.position = Vector3(EYE, 0, IDEAL)
	var right := await _shot("straight_right")
	var red_shift := _centre(right, 96, 288, 160, 352, "red") - straight_red
	var yellow_shift := _centre(right, 288, 480, 160, 352, "yellow") - straight_yellow
	var green_shift := _centre(right, 208, 304, 32, 192, "green") - straight_green
	var camera_shift := -EYE * PIXELS_PER_METRE
	var red_disp := red_shift - green_shift
	var yellow_disp := yellow_shift - green_shift
	var red_wanted := _shift_px(0.15, DEPTHS[1], Vector2(-0.125, 0.0))
	var yellow_wanted := _shift_px(0.15, DEPTHS[2], Vector2(0.25, 0.0))
	print("    parallax %.2f / %.2f px, wanted %.2f / %.2f; glass %.2f px, camera %.2f px"
		% [red_disp, yellow_disp, red_wanted, yellow_wanted, green_shift, camera_shift])
	_check(absf(red_disp - red_wanted) <= 1.5, "layer 1 moves as far as the formula says")
	_check(absf(yellow_disp - yellow_wanted) <= 1.5, "layer 2 moves as far as the formula says")
	_check(absf(green_shift - camera_shift) <= 1.5, "the layer on the glass stays with the screen")
	_check(_red(straight, 254, SIZE / 2) and _blue(right, 254, SIZE / 2),
		"the background shows in the gap behind a moved sprite")

	var facts: Dictionary = _layer.Layers
	_check(int(facts["count"]) == 4 and int(facts["columns"]) == 2 and facts["depths"].size() == 16,
		"Layers carries count, columns and depths")

	_layer.TotalDepth = 0.30
	var deeper := await _shot("total_depth_030")
	var deeper_shift := _centre(deeper, 96, 288, 160, 352, "red") - straight_red
	var deeper_disp := deeper_shift - green_shift
	_check(deeper_disp > red_disp + 0.5, "a total depth of 0.30 shifts more than 0.15")
	_check(absf(deeper_disp - _shift_px(0.30, DEPTHS[1], Vector2(-0.125, 0.0))) <= 1.5,
		"the deeper layer moves as far as the formula says")
	_layer.TotalDepth = 0.15

	_layer.MaxShift = 0.003
	var limited := await _shot("limited")
	var limited_disp := _centre(limited, 96, 288, 160, 352, "red") - straight_red - green_shift
	_check(limited_disp > 0.3 and limited_disp < red_disp, "the largest shift holds the layers back")
	_layer.MaxShift = 0.12

	_camera.position = Vector3(0, 0, IDEAL)
	_layer.Region = Rect2(0, 0, 0.5, 1)
	var half := await _shot("half")
	_check(_red(half, 200, SIZE / 2) and _blue(half, 384, SIZE / 2), "a screen shows only its player's part of the layers")
	_layer.Region = Rect2(0, 0, 1, 1)
	var replacement := _material.duplicate() as StandardMaterial3D
	_screen.mesh.surface_set_material(0, replacement)
	await _shot("material_replaced")
	_check(_layer.IsShown(), "a replaced material is followed")
	_screen.mesh.surface_set_material(0, _material)

	var idle := ImageTexture.create_from_image(_solid_pixels())
	_material.emission_texture = idle
	await _shot("idle")
	_check(not _layer.IsShown(), "an idle picture keeps the overlay off")
	_material.emission_texture = _picture

	var empty: Node = load("res://Scripts/Depth/LayerScreen.cs").new()
	root.add_child(empty)
	await process_frame
	await process_frame
	_check(not empty.IsShown(), "a node without exports does not crash")
	empty.free()

	var depth: Node = load("res://Scripts/Depth/GameDepth.cs").new()
	depth.LayerScreens = [_layer]
	depth.LayerArea = Rect2(0, 0, 1, 1)
	depth.LayerLimit = 7
	_check(depth.LayerScreens.size() == 1 and depth.LayerLimit == 7,
		"GameDepth takes the layer setup from GDScript")
	depth.Mode = 3
	root.add_child(depth)
	await process_frame
	await process_frame
	_check(not _layer.IsShown() and _layer.Atlas == null,
		"GameDepth without a picture clears the layers")
	_layer.Atlas = _atlas
	depth.Mode = 0
	_check(_layer.Atlas == null, "leaving mode 3 clears the layers")
	depth.free()

	print("layer screen: %s" % ("all checks passed" if _failed == 0 else "%d checks FAILED" % _failed))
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
	_camera.projection = Camera3D.PROJECTION_ORTHOGONAL
	_camera.size = 1.0
	_camera.position = Vector3(0, 0, IDEAL)
	_camera.near = 0.01
	_camera.far = 20.0
	_camera.current = true
	world.add_child(_camera)

	_opening = Marker3D.new()
	_opening.name = "Opening"
	world.add_child(_opening)

	_picture = ImageTexture.create_from_image(_picture_pixels())
	_material = StandardMaterial3D.new()
	_material.shading_mode = BaseMaterial3D.SHADING_MODE_PER_PIXEL
	_material.albedo_color = Color.BLACK
	_material.emission_enabled = true
	_material.emission_texture = _picture
	_material.emission = Color.BLACK
	_material.emission_operator = BaseMaterial3D.EMISSION_OP_ADD
	_material.emission_energy_multiplier = 1.0
	_material.specular_mode = BaseMaterial3D.SPECULAR_DISABLED
	_material.roughness = 1.0
	_material.texture_filter = BaseMaterial3D.TEXTURE_FILTER_NEAREST

	_screen = MeshInstance3D.new()
	_screen.name = "Screen"
	_screen.mesh = _screen_mesh()
	_screen.mesh.surface_set_material(0, _material)
	world.add_child(_screen)

	_atlas = ImageTexture.create_from_image(_atlas_pixels())

	var depths := PackedFloat32Array([DEPTHS[0], DEPTHS[1], DEPTHS[2], DEPTHS[3]])
	_layer = load("res://Scripts/Depth/LayerScreen.cs").new()
	_layer.name = "LayerScreen"
	_layer.Screen = _screen
	_layer.Opening = _opening
	_layer.OpeningRadius = 0.3
	_layer.TotalDepth = 0.15
	_layer.MaxShift = 0.12
	_layer.LayerCount = 4
	_layer.LayerColumns = 2
	_layer.TileSize = Vector2i(TILE, TILE)
	_layer.LayerDepths = depths
	_layer.Area = Rect2(0, 0, 1, 1)
	_layer.GameTexture = _picture
	world.add_child(_layer)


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


## Mixed colours, so a colour conversion too many shows as a difference from the flat picture.
func _tile_pixel(layer: int, x: int, y: int) -> Color:
	match layer:
		0:
			return Color8(40, 30, 188)
		1:
			if x == 0 or (x >= 128 and x < 256 and y >= 192 and y < 320):
				return Color(1, 0, 0, 1)
		2:
			if x >= 320 and x < 448 and y >= 192 and y < 320:
				return Color8(255, 178, 20)
		3:
			if x >= 240 and x < 272 and y >= 64 and y < 160:
				return Color(0, 1, 0, 1)
	return Color(0, 0, 0, 0)


func _atlas_pixels() -> Image:
	var image := Image.create_empty(TILE * 2, TILE * 2, false, Image.FORMAT_RGBA8)
	for y in TILE * 2:
		for x in TILE * 2:
			var layer := (y / TILE) * 2 + (x / TILE)
			image.set_pixel(x, y, _tile_pixel(layer, x % TILE, y % TILE))
	return image


func _picture_pixels() -> Image:
	var image := Image.create_empty(SIZE, SIZE, false, Image.FORMAT_RGBA8)
	for y in SIZE:
		for x in SIZE:
			var tx := int((x + 0.5) / SIZE * TILE)
			var ty := int((y + 0.5) / SIZE * TILE)
			var colour := _tile_pixel(0, tx, ty)
			for layer in range(1, 4):
				var above := _tile_pixel(layer, tx, ty)
				if above.a > 0.5:
					colour = above
			image.set_pixel(x, y, Color(colour.r, colour.g, colour.b, 1.0))
	return image


func _solid_pixels() -> Image:
	var image := Image.create_empty(SIZE, SIZE, false, Image.FORMAT_RGBA8)
	image.fill(Color(0.25, 0.3, 0.2, 1.0))
	return image


func _shift_px(total_depth: float, depth: float, at: Vector2) -> float:
	var eye := Vector3(EYE, 0, IDEAL)
	var s := (at - Vector2(eye.x, eye.y)) * IDEAL / maxf(eye.z, 1e-4) - at
	var limit: float = _layer.MaxShift
	var farthest := s.length() * total_depth / (total_depth + IDEAL)
	if farthest > limit:
		s *= limit / farthest
	var t := total_depth * depth
	var w := t / (t + IDEAL)
	return -w * s.x * PIXELS_PER_METRE


func _centre(image: Image, from_x: int, to_x: int, from_y: int, to_y: int, colour: String) -> float:
	var total := 0.0
	var weight := 0.0
	for y in range(from_y, to_y):
		for x in range(from_x, to_x):
			var hit := false
			match colour:
				"red":
					hit = _red(image, x, y)
				"yellow":
					hit = _yellow(image, x, y)
				"green":
					hit = _green(image, x, y)
			if hit:
				total += x
				weight += 1.0
	return total / weight if weight > 0.0 else -1.0


func _red(image: Image, x: int, y: int) -> bool:
	var c := image.get_pixel(x, y)
	return c.r > 0.5 and c.g < 0.2 and c.b < 0.2


func _yellow(image: Image, x: int, y: int) -> bool:
	var c := image.get_pixel(x, y)
	return c.r > 0.5 and c.g > 0.5 and c.b < 0.2


func _green(image: Image, x: int, y: int) -> bool:
	var c := image.get_pixel(x, y)
	return c.r < 0.2 and c.g > 0.5 and c.b < 0.2


func _blue(image: Image, x: int, y: int) -> bool:
	var c := image.get_pixel(x, y)
	return c.r < 0.2 and c.g < 0.2 and c.b > 0.5


func _shot(label: String) -> Image:
	_viewport.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	await process_frame
	await process_frame
	await RenderingServer.frame_post_draw
	var image := _viewport.get_texture().get_image()
	if _out_dir != "":
		image.save_png(_out_dir.path_join(label + ".png"))
	return image


## A new atlas starts the depth rise at 0 and takes 0.4 s; let it reach the set depths.
func _settle() -> void:
	for _frame in 30:
		await process_frame


func _same(a: Image, b: Image, max_ok: int, mean_ok: float) -> bool:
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
		print("    largest %d, mean %.3f" % [worst, mean])
		return false
	return true


func _check(ok: bool, what: String) -> void:
	print("  %s  %s" % ["ok  " if ok else "FAIL", what])
	if not ok:
		_failed += 1
