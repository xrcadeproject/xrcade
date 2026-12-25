extends SceneTree
## Writes a package without the editor. Run it from the project folder:
##   godot --headless --xr-mode off --path . --script res://addons/xrcade_kit/export_package.gd -- --id=<id> --out=<file>
## With --release, --out is a folder. It gets <id>.xrcade and xrcade.json, the two files of a release on GitHub.


func _initialize() -> void:
	var id := ""
	var out := ""
	var release := false
	for argument in OS.get_cmdline_user_args():
		if argument.begins_with("--id="):
			id = argument.trim_prefix("--id=")
		elif argument.begins_with("--out="):
			out = argument.trim_prefix("--out=")
		elif argument == "--release":
			release = true
	if id == "" or out == "":
		printerr("Usage: --script res://addons/xrcade_kit/export_package.gd -- --id=<id> --out=<file>, or --release --out=<folder>")
		quit(2)
		return
	var kit := preload("res://addons/xrcade_kit/kit.gd").new()
	var errors := kit.export_release(id, out) if release else kit.export_package(id, out)
	for note in kit.notes():
		print("Note: ", note)
	for error in errors:
		printerr("Error: ", error)
	if errors.is_empty():
		print("Written: ", out)
	quit(0 if errors.is_empty() else 1)
