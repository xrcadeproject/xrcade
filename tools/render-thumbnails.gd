# Renders the pictures the menus show for each cabinet and world (Images/Thumbnails/*.png) from the
# real scenes. A cabinet of its own repository has its picture there: mods/<id>/thumbnail.png. Run it again after changing a cabinet or world model.
#
# Usage (from the project folder; needs a window, so not --headless):
#   Godot_v4.8-stable_mono_win64_console.exe --xr-mode off --path . --script tools/render-thumbnails.gd
# Then re-import (open the editor, or run --headless --import).
# Scripts are taken off the scenes first, so no serial port, game hook or setting is touched.
extends SceneTree

const OUT := "res://Images/Thumbnails/"
const CABINET_SIZE := Vector2i(600, 424)
const WORLD_SIZE := Vector2i(420, 270)
const SUPERSAMPLE := 2

const CABINETS := {
	"ring": "res://Scenes/Ring/ring_cab.tscn",
}
# Scene, eye and look-at point.
const WORLDS := {
	"arcade": ["res://Scenes/Worlds/arcade_room.tscn", Vector3(1.9, 1.7, 2.3), Vector3(-1.1, 1.15, -2.4)],
	"midnight": ["res://Scenes/Worlds/midnight_grid.tscn", Vector3(0, 1.6, 3.0), Vector3(0, 1.5, -6)],
	"plain": ["res://Scenes/Worlds/plain_floor.tscn", Vector3(3.6, 2.6, 4.4), Vector3(0, 0, 0)],
}


func _initialize() -> void:
	DirAccess.make_dir_recursive_absolute(ProjectSettings.globalize_path(OUT))
	run()


func run() -> void:
	await process_frame # nodes are in the tree from the first frame on
	# After -- only this cabinet: --scene=res://mods/<id>/<scene>.tscn --out=<file.png>
	var only := argument("scene")
	if only != "":
		await cabinet("", only)
		quit()
		return
	for id in CABINETS:
		await cabinet(id, CABINETS[id])
	for id in WORLDS:
		await world(id, WORLDS[id][0], WORLDS[id][1], WORLDS[id][2])
	print("Thumbnails written to ", ProjectSettings.globalize_path(OUT))
	quit()


func argument(name: String) -> String:
	for given in OS.get_cmdline_user_args():
		if given.begins_with("--%s=" % name):
			return given.get_slice("=", 1)
	return ""


func new_view(size: Vector2i, transparent: bool) -> SubViewport:
	var view := SubViewport.new()
	view.size = size * SUPERSAMPLE
	view.own_world_3d = true
	view.transparent_bg = transparent
	view.msaa_3d = Viewport.MSAA_4X
	view.render_target_update_mode = SubViewport.UPDATE_ALWAYS
	root.add_child(view)
	return view


func instance(path: String) -> Node3D:
	var node: Node3D = load(path).instantiate()
	strip_scripts(node)
	return node


func strip_scripts(node: Node) -> void:
	node.set_script(null)
	if node is Label3D and node.name == "Label":
		node.visible = false
	# Touch hitboxes; the cabinet's script hides them.
	if node is MeshInstance3D and str(node.name).begins_with("Touch_"):
		node.visible = false
	for child in node.get_children():
		strip_scripts(child)


func bounds(node: Node3D) -> AABB:
	var box := AABB()
	for mesh in node.find_children("*", "MeshInstance3D", true, false):
		if not mesh.is_visible_in_tree() or mesh.mesh == null:
			continue
		var part: AABB = mesh.global_transform * mesh.get_aabb()
		box = part if box.size == Vector3.ZERO else box.merge(part)
	return box


func light(parent: Node, degrees: Vector3, energy: float) -> void:
	var sun := DirectionalLight3D.new()
	sun.rotation_degrees = degrees
	sun.light_energy = energy
	parent.add_child(sun)


func cabinet(id: String, path: String) -> void:
	var view := new_view(CABINET_SIZE, true)
	var node := instance(path)
	view.add_child(node)
	var environment := Environment.new()
	environment.ambient_light_source = Environment.AMBIENT_SOURCE_COLOR
	environment.ambient_light_color = Color(0.85, 0.87, 0.92)
	environment.ambient_light_energy = 0.45
	var holder := WorldEnvironment.new()
	holder.environment = environment
	view.add_child(holder)
	light(view, Vector3(-35, 35, 0), 0.6)
	light(view, Vector3(-15, -60, 0), 0.25)

	# Three-quarter view from the player's side, framed on the model.
	var box := bounds(node)
	print(id, " ", box)
	var camera := Camera3D.new()
	camera.fov = 24
	view.add_child(camera)
	var direction := Vector3(0.42, 0.22, 1).normalized()
	camera.look_at_from_position(box.get_center() + direction * 10, box.get_center())
	camera.current = true
	fit(camera, box, float(CABINET_SIZE.x) / CABINET_SIZE.y)
	await save(view, argument("out") if id == "" else OUT + "cabinet_" + id + ".png")


# Moves the camera so the box just fills the picture.
func fit(camera: Camera3D, box: AABB, aspect: float) -> void:
	var tan_v := tan(deg_to_rad(camera.fov / 2)) * 0.99
	var back := -INF
	var to_camera := camera.global_transform.basis.inverse()
	for i in 8:
		var p: Vector3 = to_camera * (box.get_endpoint(i) - box.get_center())
		back = maxf(back, p.z + maxf(absf(p.y) / tan_v, absf(p.x) / (tan_v * aspect)))
	camera.global_position = box.get_center() + camera.global_basis.z * back


func world(id: String, path: String, eye: Vector3, target: Vector3) -> void:
	var view := new_view(WORLD_SIZE, false)
	view.add_child(instance(path))
	var camera := Camera3D.new()
	camera.fov = 58
	view.add_child(camera)
	camera.look_at_from_position(eye, target)
	camera.current = true
	await save(view, OUT + "world_" + id + ".png")


func save(view: SubViewport, path: String) -> void:
	for i in 12:
		await process_frame
	await RenderingServer.frame_post_draw
	var image := view.get_texture().get_image()
	image.convert(Image.FORMAT_RGBA8)
	image.resize(image.get_width() / SUPERSAMPLE, image.get_height() / SUPERSAMPLE, Image.INTERPOLATE_LANCZOS)
	if not view.transparent_bg:
		image.convert(Image.FORMAT_RGB8)
	var error := image.save_png(path)
	if error != OK:
		push_error("Cannot write %s: %s" % [path, error_string(error)])
	view.queue_free()
