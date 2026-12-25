extends SceneTree
## Turns the output of tools/build-washer-model.py into the mesh and collision resources of
## Scenes/WashingMachine/washer_cab.tscn:
##   godot --headless --xr-mode off --path . --script tools/import-washer-model.gd

const SOURCE := "res://Models/WasherCab/source/"
const TARGET := "res://Scenes/WashingMachine/Meshes/"
const FLOATS := 18
# Half size of the picture on the panel behind the openings, and how far the panel goes on around it.
const PICTURE := Vector2(0.2615, 0.4649)
const SPARE := 0.025

func _init() -> void:
	var index: Array = JSON.parse_string(FileAccess.get_file_as_string(SOURCE + "meshes.json"))
	var data := FileAccess.get_file_as_bytes(SOURCE + "meshes.bin")
	for entry in index:
		var offset := int(entry.offset)
		var count := int(entry.vertices)
		if entry.node == "Solid":
			save_solid(data.slice(offset, offset + count * 12).to_float32_array())
			continue
		if entry.node == "Top Glass":
			save_glass(data.slice(offset, offset + count * 12).to_float32_array())
			continue
		var values := data.slice(offset, offset + count * FLOATS * 4).to_float32_array()
		offset += count * FLOATS * 4
		save_mesh(entry.node, values, count, data.slice(offset, offset + int(entry.indices) * 4).to_int32_array())
	save_panel("display_p1.res", 0.0, 0.499992)
	save_panel("display_p2.res", 0.499992, 1.0)
	quit()

func save_panel(file: String, left: float, right: float) -> void:
	# The texture coordinates go on past the picture, so its place and scale stay the same.
	var points := PackedVector3Array()
	var uv := PackedVector2Array()
	for corner in [Vector2(-1, -1), Vector2(1, -1), Vector2(-1, 1), Vector2(1, 1)]:
		var at: Vector2 = corner * (PICTURE + Vector2(SPARE, SPARE))
		points.append(Vector3(at.x, at.y, 0))
		uv.append(Vector2(lerpf(left, right, 0.5 + 0.5 * at.x / PICTURE.x), 0.5 - 0.5 * at.y / PICTURE.y))
	var arrays := []
	arrays.resize(Mesh.ARRAY_MAX)
	arrays[Mesh.ARRAY_VERTEX] = points
	arrays[Mesh.ARRAY_NORMAL] = PackedVector3Array([Vector3.BACK, Vector3.BACK, Vector3.BACK, Vector3.BACK])
	arrays[Mesh.ARRAY_TANGENT] = PackedFloat32Array([1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1, 1, 0, 0, 1])
	arrays[Mesh.ARRAY_TEX_UV] = uv
	arrays[Mesh.ARRAY_INDEX] = PackedInt32Array([0, 3, 1, 0, 2, 3])
	var mesh := ArrayMesh.new()
	mesh.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, arrays)
	save(mesh, file)

func save_mesh(node: String, values: PackedFloat32Array, count: int, indices: PackedInt32Array) -> void:
	var points := PackedVector3Array()
	var normals := PackedVector3Array()
	var tangents := PackedFloat32Array()
	var uv := PackedVector2Array()
	var uv2 := PackedVector2Array()
	var colors := PackedColorArray()
	for i in count:
		var v := values.slice(i * FLOATS, (i + 1) * FLOATS)
		points.append(Vector3(v[0], v[1], v[2]))
		normals.append(Vector3(v[3], v[4], v[5]))
		tangents.append_array([v[6], v[7], v[8], -v[9]])
		uv.append(Vector2(v[10], v[11]))
		uv2.append(Vector2(v[12], 1.0 - v[13]))
		colors.append(Color(v[14], v[15], v[16], v[17]))
	var arrays := []
	arrays.resize(Mesh.ARRAY_MAX)
	arrays[Mesh.ARRAY_VERTEX] = points
	arrays[Mesh.ARRAY_NORMAL] = normals
	arrays[Mesh.ARRAY_TANGENT] = tangents
	arrays[Mesh.ARRAY_TEX_UV] = uv
	arrays[Mesh.ARRAY_TEX_UV2] = uv2
	arrays[Mesh.ARRAY_COLOR] = colors
	arrays[Mesh.ARRAY_INDEX] = indices
	var importer := ImporterMesh.new()
	importer.add_surface(Mesh.PRIMITIVE_TRIANGLES, arrays, [], {}, null, "", 0)
	importer.generate_lods(25.0, 60.0, [])
	var mesh := importer.get_mesh()
	mesh.resource_name = node
	mesh.shadow_mesh = null
	save(mesh, node.to_lower().replace(" ", "_") + ".res")
	print(node, ": ", indices.size() / 3, " triangles, ", importer.get_surface_lod_count(0), " LODs")

func save_solid(values: PackedFloat32Array) -> void:
	var faces := PackedVector3Array()
	for i in range(0, values.size(), 3):
		faces.append(Vector3(values[i], values[i + 1], values[i + 2]))
	var shape := ConcavePolygonShape3D.new()
	shape.backface_collision = true
	shape.set_faces(faces)
	save(shape, "solid_shape.res")
	print("Solid: ", faces.size() / 3, " triangles")

func save_glass(values: PackedFloat32Array) -> void:
	var points := PackedVector3Array()
	var normals := PackedVector3Array()
	for i in range(0, values.size(), 9):
		var corners: Array[Vector3] = []
		for k in range(i, i + 9, 3):
			corners.append(Vector3(values[k], values[k + 1], values[k + 2]))
		# Godot draws the side whose corners run clockwise.
		if (corners[1] - corners[0]).cross(corners[2] - corners[0]).z > 0.0:
			corners.reverse()
		points.append_array(corners)
		normals.append_array([Vector3.BACK, Vector3.BACK, Vector3.BACK])
	var arrays := []
	arrays.resize(Mesh.ARRAY_MAX)
	arrays[Mesh.ARRAY_VERTEX] = points
	arrays[Mesh.ARRAY_NORMAL] = normals
	var mesh := ArrayMesh.new()
	mesh.add_surface_from_arrays(Mesh.PRIMITIVE_TRIANGLES, arrays)
	save(mesh, "top_glass.res")
	print("Top Glass: ", points.size() / 3, " triangles")

func save(resource: Resource, file: String) -> void:
	var error := ResourceSaver.save(resource, TARGET + file, ResourceSaver.FLAG_COMPRESS)
	if error != OK:
		push_error("%s: %s" % [file, error_string(error)])
