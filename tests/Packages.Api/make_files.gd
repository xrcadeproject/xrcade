extends SceneTree
## Makes a package with a good manifest and files that have to be refused, and a room: --out=<folder>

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
	quit()


func _zip(path: String, files: Dictionary) -> void:
	var zip := ZIPPacker.new()
	zip.open(path)
	for file: String in files:
		zip.start_file(file)
		zip.write_file(files[file].to_utf8_buffer())
		zip.close_file()
	zip.close()
