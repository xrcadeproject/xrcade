@tool
extends RefCounted
## Makes mods/<id>/ from a template and writes packages. Used by the editor menu and by the
## command line scripts beside this file.

const TEMPLATES := "res://addons/xrcade_kit/templates/"
const TYPES: Array[String] = ["cabinet", "room"]
const TEXT_FILES: Array[String] = ["json", "tscn", "gd"]

var _tool: RefCounted = preload("res://Scripts/Packages/PackageTool.cs").new()


## Why the package tool cannot be used, "" when it can.
func problem() -> String:
	return "" if _tool.has_method("Build") else "Build the C# project first (Alt+B)"


func id_problem(id: String) -> String:
	return _tool.IdProblem(id)


## Returns what went wrong, "" when mods/<id>/ was made.
func create(type: String, id: String, package_name: String, author: String) -> String:
	if type not in TYPES:
		return "The type is cabinet or room"
	var wrong := id_problem(id)
	if wrong != "":
		return wrong
	if package_name.strip_edges() == "" or author.strip_edges() == "":
		return "Give a name and an author"
	var target := "res://mods/%s/" % id
	var error := DirAccess.make_dir_recursive_absolute(target)
	if error != OK:
		return "%s cannot be made: %s" % [target, error_string(error)]
	for file in DirAccess.get_files_at(TEMPLATES + type):
		error = _copy(TEMPLATES + type + "/" + file, target + file, {
			"__ID__": id, "__API__": str(_tool.ApiVersion),
			"__NAME__": package_name.strip_edges().json_escape(), "__AUTHOR__": author.strip_edges().json_escape(),
		})
		if error != OK:
			return "%s cannot be written: %s" % [target + file, error_string(error)]
	return ""


func _copy(from: String, to: String, words: Dictionary) -> Error:
	if from.get_extension() not in TEXT_FILES:
		return DirAccess.copy_absolute(from, to)
	var text := FileAccess.get_file_as_string(from)
	for word: String in words:
		text = text.replace(word, words[word])
	var file := FileAccess.open(to, FileAccess.WRITE)
	if file == null:
		return FileAccess.get_open_error()
	file.store_string(text)
	return OK


## Ids of the packages in this project.
func ids() -> PackedStringArray:
	var found := PackedStringArray()
	if DirAccess.dir_exists_absolute("res://mods"):
		for id in DirAccess.get_directories_at("res://mods"):
			if FileAccess.file_exists("res://mods/%s/manifest.json" % id):
				found.append(id)
	return found


## Returns what is wrong, empty when the file was written.
func export_package(id: String, file: String) -> PackedStringArray:
	return _tool.Build(id, file)


## Files the last export left out.
func notes() -> PackedStringArray:
	return _tool.Notes
