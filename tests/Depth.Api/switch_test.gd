extends SceneTree
## Checks the switch between the game's depth and the layers on one screen, and the phases of the ring
## cabinet. Run from the project folder, with a window:
##   godot --xr-mode off --path . --script res://tests/Depth.Api/switch_test.gd

const SIZE := 128
const DEPTH_SHADER := "res://Scripts/Depth/depth_screen.gdshader"
const LAYER_SHADER := "res://Scripts/Depth/layer_screen.gdshader"
const RING := "res://mods/ring/ring_cab.tscn"

var _failed := 0
var _viewport: SubViewport
var _screen: MeshInstance3D
var _material: StandardMaterial3D
var _picture: ImageTexture
var _depth_picture: ImageTexture
var _atlas: ImageTexture
var _depth: Node
var _layer: Node
var _states: Node


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	create_timer(60).timeout.connect(func(): print("FAIL  timed out"); quit(1))
	_states = root.get_node("GameStates")
	_build()
	await process_frame

	_depth.Mode = 0
	await _stable("", "off: neither overlay for 10 frames")
	_check(not _depth.IsShown() and not _layer.IsShown(), "off: both nodes are hidden")

	_depth.DepthTexture = _depth_picture
	_depth.Mode = 2
	await _stable(DEPTH_SHADER, "mode 2: only the depth overlay, for 10 frames")
	_check(_depth.IsShown() and not _layer.IsShown(), "mode 2: only the depth node shows")

	_depth.Mode = 0
	_layer.Atlas = _atlas
	await _stable(LAYER_SHADER, "mode 3: only the layer overlay, for 10 frames")
	_check(not _depth.IsShown() and _layer.IsShown(), "mode 3: only the layer node shows")

	_depth.DepthTexture = null
	_depth.Mode = 2
	await _stable(LAYER_SHADER, "a hidden depth screen leaves the layer overlay alone")
	_check(not _depth.IsShown(), "mode 2 without a picture is hidden")

	_depth.DepthTexture = _depth_picture
	_layer.Atlas = null
	await _stable(DEPTH_SHADER, "a hidden layer screen leaves the depth overlay alone")

	_depth.Mode = 0
	await _stable("", "off again: neither overlay, after the switch")

	var switch_node: Node = load("res://Scripts/Depth/GameDepth.cs").new()
	switch_node.Screen = _depth
	switch_node.LayerScreens = [_layer]
	_depth.DepthTexture = _depth_picture
	switch_node.Mode = 3
	_check(_depth.DepthTexture == null, "mode 3 drops the depth picture")
	_layer.Atlas = _atlas
	switch_node.Mode = 2
	_check(_layer.Atlas == null, "mode 2 drops the atlas")
	switch_node.Mode = 3
	_layer.Atlas = _atlas
	switch_node.Mode = 1
	_check(_layer.Atlas == null, "mode 1 drops the atlas")
	_depth.DepthTexture = _depth_picture
	switch_node.Mode = 3
	_check(_depth.DepthTexture == null, "mode 3 drops the depth picture after mode 1")
	switch_node.free()

	await _ring()

	print("depth switch: %s" % ("all checks passed" if _failed == 0 else "%d checks FAILED" % _failed))
	quit(_failed)


func _ring() -> void:
	var cabinet: Node3D = load(RING).instantiate()
	root.add_child(cabinet)
	await process_frame
	await process_frame
	var rows: Node = cabinet.get_node("Settings/Rows")
	var page: Node = rows.page
	var depth_node: Node = cabinet.get_node("GameDepth")
	var layers_node: Node = cabinet.get_node("Layers")
	var fit: Node = cabinet.get_node("CircleFit")
	_check(rows.layers == layers_node, "settings.gd is given the layers screen")
	_check(depth_node.LayerScreens.size() == 1 and depth_node.LayerScreens[0] == layers_node,
		"GameDepth lists the layers screen")
	_check(layers_node.Screen == cabinet.get_node("Model/Body/Screen"), "the layers screen is the cabinet's screen")
	_check(is_equal_approx(layers_node.OpeningRadius, 0.2965), "the layers screen has the opening's radius")
	_check(depth_node.Mode == 0, "3D effect is off by default")
	_check(is_equal_approx(layers_node.TotalDepth, 0.30), "depth 100 %: the layers go 0.30 m back")
	_check(fit.HasCircle, "the ring's play field is known, so the layer area has a circle")

	_check(page.SetValue("effect_3d_depth", 50), "Depth can be changed")
	_check(is_equal_approx(layers_node.TotalDepth, 0.15), "depth 50 %: the layers go 0.15 m back")
	page.SetValue("effect_3d_depth", 100)

	_check(page.SetValue("effect_3d", true), "3D effect can be turned on")
	_check(depth_node.Mode == 3, "outside a song: the layers")

	cabinet.get_node("GameCapture").emit_signal("frame_received")
	var screen: MeshInstance3D = cabinet.get_node("Model/Body/Screen")
	var display := screen.get_active_material(0) as StandardMaterial3D
	display.emission_texture = _picture

	_states.ForcePhase("ring", "Playing")
	_check(depth_node.Mode == 1, "Playing: the estimated tunnel at once")
	_states.ForcePhase("ring", "Menu")
	_check(depth_node.Mode == 3, "Menu: the layers at once")
	await process_frame
	var area: Rect2 = depth_node.LayerArea
	_check(absf(area.position.x - 0.009) < 0.002 and absf(area.position.y - 0.193837) < 0.002
		and absf(area.size.x - 0.982) < 0.002 and absf(area.size.y - 0.552375) < 0.002,
		"the layer area is the square around the play field: %s" % area)
	_states.ForcePhase("ring", "Unknown")
	_check(depth_node.Mode == 1, "Unknown: the estimated tunnel at once")
	for i in 20:
		_states.ForcePhase("ring", "Playing" if i % 2 == 0 else "Menu")
	await process_frame
	await process_frame
	_check(depth_node.Mode == 3, "after 20 switches, Menu: the layers")
	_check(depth_node.Screen.DepthTexture == null, "after 20 switches: no depth picture is left")
	_check(layers_node.Atlas == null, "after 20 switches: no atlas is left")
	_check(_overlay_of(screen) == "", "after 20 switches: no overlay is left")
	_states.ForcePhase("ring", "Playing")
	await _frames(3)
	_check(depth_node.Mode == 1, "Playing again: the estimated tunnel")
	_check(_overlay_of(screen) == DEPTH_SHADER, "Playing: only the tunnel overlay is on")
	_check(depth_node.Screen.DepthTexture == null, "Playing: no depth picture is fetched")
	_check(layers_node.Atlas == null, "Playing: the atlas is still gone")
	page.SetValue("effect_3d", false)
	await process_frame
	_check(depth_node.Mode == 0, "effect off: neither")
	_check(_overlay_of(screen) == "", "effect off: no overlay")
	_states.ClearForcedPhase("ring")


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

	var camera := Camera3D.new()
	camera.projection = Camera3D.PROJECTION_ORTHOGONAL
	camera.size = 1.0
	camera.position = Vector3(0, 0, 0.55)
	camera.current = true
	world.add_child(camera)

	var opening := Marker3D.new()
	opening.name = "Opening"
	world.add_child(opening)

	_picture = ImageTexture.create_from_image(_tiles(Color(0.3, 0.2, 0.5, 1.0)))
	_material = StandardMaterial3D.new()
	_material.albedo_color = Color.BLACK
	_material.emission_enabled = true
	_material.emission_texture = _picture
	_material.emission = Color.BLACK
	_material.specular_mode = BaseMaterial3D.SPECULAR_DISABLED
	_material.roughness = 1.0
	_material.texture_filter = BaseMaterial3D.TEXTURE_FILTER_NEAREST

	_screen = MeshInstance3D.new()
	_screen.name = "Screen"
	_screen.mesh = _screen_mesh()
	_screen.mesh.surface_set_material(0, _material)
	world.add_child(_screen)

	_depth_picture = ImageTexture.create_from_image(_depth_image())
	_atlas = ImageTexture.create_from_image(_tiles(Color(0.2, 0.4, 0.1, 1.0)))

	_depth = load("res://Scripts/Depth/DepthScreen.cs").new()
	_depth.name = "DepthScreen"
	_depth.Screen = _screen
	_depth.Material = _material
	_depth.Opening = opening
	_depth.OpeningRadius = 0.3
	_depth.Mode = 0
	world.add_child(_depth)

	_layer = load("res://Scripts/Depth/LayerScreen.cs").new()
	_layer.name = "LayerScreen"
	_layer.Screen = _screen
	_layer.Opening = opening
	_layer.OpeningRadius = 0.3
	_layer.TotalDepth = 0.30
	_layer.GameTexture = _picture
	_layer.LayerCount = 4
	_layer.LayerColumns = 2
	_layer.TileSize = Vector2i(32, 32)
	_layer.LayerDepths = PackedFloat32Array([1.0, 0.66, 0.33, 0.0])
	_layer.Area = Rect2(0, 0, 1, 1)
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


func _tiles(background: Color) -> Image:
	var image := Image.create_empty(64, 64, false, Image.FORMAT_RGBA8)
	image.fill(background)
	for y in 32:
		for x in 32:
			image.set_pixel(x, y, Color(1, 0, 0, 1))
			image.set_pixel(32 + x, 32 + y, Color(0, 1, 0, 0.5))
	return image


func _depth_image() -> Image:
	var image := Image.create_empty(32, 32, false, Image.FORMAT_RGBA8)
	for y in 32:
		for x in 32:
			var packed := int(round(0.8 * 65535.0))
			image.set_pixel(x, y, Color8(packed >> 8, packed & 0xFF, 0, 255))
	return image


func _overlay() -> String:
	return _overlay_of(_screen)


func _overlay_of(mesh: MeshInstance3D) -> String:
	var overlay := mesh.material_overlay
	if overlay == null:
		return ""
	var shader: Shader = (overlay as ShaderMaterial).shader
	return shader.resource_path if shader != null else ""


func _stable(expected: String, what: String) -> void:
	var ok := true
	for _frame in 10:
		await process_frame
		ok = ok and _overlay() == expected
	_check(ok, what)


func _frames(count: int) -> void:
	for _frame in count:
		await process_frame


func _check(ok: bool, what: String) -> void:
	print("  %s  %s" % ["ok  " if ok else "FAIL", what])
	if not ok:
		_failed += 1
