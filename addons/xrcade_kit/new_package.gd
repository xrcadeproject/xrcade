extends SceneTree
## Makes mods/<id>/ from a template without the editor. Run it from the project folder:
##   godot --headless --xr-mode off --path . --script res://addons/xrcade_kit/new_package.gd -- --type=cabinet --id=<id> --name=<name> --author=<author>
## Run Godot with --import afterwards, so that it imports the pictures.


func _initialize() -> void:
	var values := {"type": "cabinet", "id": "", "name": "", "author": ""}
	for argument in OS.get_cmdline_user_args():
		for key: String in values:
			if argument.begins_with("--%s=" % key):
				values[key] = argument.trim_prefix("--%s=" % key)
	var kit := preload("res://addons/xrcade_kit/kit.gd").new()
	var error := kit.create(values.type, values.id, values.name, values.author)
	if error != "":
		printerr("Error: ", error)
	else:
		print("Made: mods/", values.id)
	quit(0 if error == "" else 1)
