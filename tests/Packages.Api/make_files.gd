extends SceneTree
## Makes a package with a good manifest and files that have to be refused, a room, and the releases for
## github_test.gd that the exporter would not write: --out=<folder with the exported packages>

const MANIFEST := {
	"format": 1, "type": "cabinet", "id": "hostile", "name": "Hostile", "author": "Test", "version": "1.0.0",
	"min_api": 1, "scene": "cabinet.tscn", "width": 1.0,
}

## A room with a setting in its manifest, without a settings node and without scripts.
const SECOND_ROOM := {
	"format": 1, "type": "room", "id": "second_room", "name": "Second room", "author": "Test", "version": "1.0.0",
	"min_api": 3, "scene": "room.tscn", "settings": [{"name": "strips", "label": "Other strips", "type": "bool", "default": true}],
}
const SECOND_SCENE := """[gd_scene format=3]
[sub_resource type="WorldBoundaryShape3D" id="floor"]
[node name="Room" type="Node3D"]
[node name="Floor" type="StaticBody3D" parent="."]
[node name="Shape" type="CollisionShape3D" parent="Floor"]
shape = SubResource("floor")
"""


func _initialize() -> void:
	var files := {
		"mods/hostile/manifest.json": JSON.stringify(MANIFEST), "mods/hostile/cabinet.tscn": "[gd_scene format=3]\n[node name=\"A\" type=\"Node3D\"]\n",
		"project.godot": "[application]", "mods/hostile/helper.dll": "x",
	}
	for argument in OS.get_cmdline_user_args():
		if argument.begins_with("--out="):
			var out := argument.trim_prefix("--out=")
			_zip(out.path_join("hostile.xrcade"), files)
			_zip(out.path_join("second_room.xrcade"), {
				"mods/second_room/manifest.json": JSON.stringify(SECOND_ROOM), "mods/second_room/room.tscn": SECOND_SCENE,
			})
			_releases(out)
	quit()


func _releases(out: String) -> void:
	var good := _unzip(out.path_join("sample_cabinet.xrcade"))
	_release(out, "maker/sample-cabinet", good, {})
	var broken := good.duplicate()
	broken["mods/sample_cabinet/cabinet.gd"] = "extends Node3D\nfunc _ready() -> void:\n\tvar number: int = \"text\"\n".to_utf8_buffer()
	_release(out, "maker/sample-cabinet", broken, {"version": "3.0.0"})
	var evil := good.duplicate()
	evil["mods/sample_cabinet/cabinet.gd"] = "extends Node3D\nfunc _ready() -> void:\n\tOS.execute(\"notepad\", [])\n".to_utf8_buffer()
	_release(out, "maker/evil", evil, {})
	_release(out, "maker/changed", good, {}, "0".repeat(64))
	_release(out, "maker/future", good, {"min_api": 99})
	var ring := {}
	for file: String in good:
		ring[file.replace("sample_cabinet", "ring")] = good[file] if file.ends_with(".png") or file.contains(".godot") else good[file].get_string_from_utf8().replace("sample_cabinet", "ring").to_utf8_buffer()
	_release(out, "someone/ring", ring, {"id": "ring"})
	_release(out, "maker/room", _unzip(out.path_join("second_room.xrcade")), {"id": "second_room"})
	var washer := {}
	for file: String in good:
		washer[file.replace("sample_cabinet", "washer")] = good[file] if file.ends_with(".png") or file.contains(".godot") else good[file].get_string_from_utf8().replace("sample_cabinet", "washer").to_utf8_buffer()
	for version: String in ["1.0.0", "1.1.0"]:
		_release(out, "xrcadeproject/maidxr-cabinet", washer, {"id": "washer", "name": "MaiDXR", "version": version})
	_release(out, "someone/washer", washer, {"id": "washer", "name": "MaiDXR"})
	var made := out.path_join("hub/xrcadeproject/maidxr-cabinet/v1.0.0/washer.xrcade")
	DirAccess.make_dir_recursive_absolute(out.path_join("cabinets"))
	DirAccess.copy_absolute(made, out.path_join("cabinets/washer.xrcade"))
	# The same content in another file, which is not the one that comes with XRCade.
	washer["mods/washer/more.json"] = "{}".to_utf8_buffer()
	_zip(out.path_join("washer.xrcade"), washer)
	_zip(out.path_join("hub/maker/other/v1.0.0/other.zip"), {"readme.txt": "x"})


func _release(out: String, repository: String, files: Dictionary, changes: Dictionary, sha := "") -> void:
	files = files.duplicate()
	var id: String = changes.get("id", "sample_cabinet")
	var name := "mods/%s/manifest.json" % id
	var manifest: Dictionary = JSON.parse_string(files[name].get_string_from_utf8())
	manifest.merge(changes, true)
	# JSON gives every number as a fraction.
	for field in ["format", "min_api"]:
		manifest[field] = int(manifest[field])
	files[name] = JSON.stringify(manifest).to_utf8_buffer()
	var folder := out.path_join("hub/%s/v%s" % [repository, manifest.version])
	_zip(folder.path_join(id + ".xrcade"), files)
	var about := {"file": id + ".xrcade", "sha256": sha if sha != "" else FileAccess.get_sha256(folder.path_join(id + ".xrcade")),
		"size": FileAccess.open(folder.path_join(id + ".xrcade"), FileAccess.READ).get_length()}
	for field in ["format", "type", "id", "name", "author", "version", "min_api"]:
		about[field] = manifest[field]
	FileAccess.open(folder.path_join("xrcade.json"), FileAccess.WRITE).store_string(JSON.stringify(about))


func _unzip(path: String) -> Dictionary:
	var files := {}
	var zip := ZIPReader.new()
	zip.open(path)
	for file in zip.get_files():
		if file.ends_with("/"):
			continue
		files[file] = zip.read_file(file)
	return files


func _zip(path: String, files: Dictionary) -> void:
	DirAccess.make_dir_recursive_absolute(path.get_base_dir())
	var zip := ZIPPacker.new()
	zip.open(path)
	for file: String in files:
		zip.start_file(file)
		zip.write_file(files[file] if files[file] is PackedByteArray else files[file].to_utf8_buffer())
		zip.close_file()
	zip.close()
