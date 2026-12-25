extends SceneTree
## Writes a package without the editor. Run it from the project folder:
##   godot --headless --xr-mode off --path . --script res://addons/xrcade_kit/export_package.gd -- --id=<id> --out=<file>


func _initialize() -> void:
	var id := ""
	var out := ""
	for argument in OS.get_cmdline_user_args():
		if argument.begins_with("--id="):
			id = argument.trim_prefix("--id=")
		elif argument.begins_with("--out="):
			out = argument.trim_prefix("--out=")
	if id == "" or out == "":
		printerr("Usage: --script res://addons/xrcade_kit/export_package.gd -- --id=<id> --out=<file>")
		quit(2)
		return
	var kit := preload("res://addons/xrcade_kit/kit.gd").new()
	var errors := kit.export_package(id, out)
	for note in kit.notes():
		print("Note: ", note)
	for error in errors:
		printerr("Error: ", error)
	if errors.is_empty():
		print("Written: ", out)
	quit(0 if errors.is_empty() else 1)
