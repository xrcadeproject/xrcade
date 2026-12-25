@tool
extends RefCounted
## Makes mods/<id>/ from a template and writes packages. Used by the editor menu and by the
## command line scripts beside this file.

const TEMPLATES := "res://addons/xrcade_kit/templates/"
const TYPES: Array[String] = ["cabinet", "room"]
const TEXT_FILES: Array[String] = ["json", "tscn", "gd", "md"]
## What makes the folder a repository of its own. Named without a dot here, or git would obey them in XRCade.
const REPOSITORY := {
	"README.md": "README.md", "CONTRIBUTING.md": "CONTRIBUTING.md", "CHANGELOG.md": "CHANGELOG.md",
	"gitignore.txt": ".gitignore", "gitattributes.txt": ".gitattributes",
	"release.yml": ".github/workflows/release.yml",
}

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
	var files := {}
	for file in DirAccess.get_files_at(TEMPLATES + type):
		files[TEMPLATES + type + "/" + file] = file
	for file: String in REPOSITORY:
		files[TEMPLATES + "repository/" + file] = REPOSITORY[file]
	var words := {
		"__ID__": id, "__API__": str(_tool.ApiVersion), "__NAME__": package_name.strip_edges(), "__AUTHOR__": author.strip_edges(),
		"__TYPE__": type, "__PAGE__": "World" if type == "room" else "Cabinets",
	}
	for from: String in files:
		var file: String = files[from]
		error = _copy(from, target + file, words)
		if error != OK:
			return "%s cannot be written: %s" % [target + file, error_string(error)]
	return ""


func _copy(from: String, to: String, words: Dictionary) -> Error:
	DirAccess.make_dir_recursive_absolute(to.get_base_dir())
	if from.get_extension() not in TEXT_FILES:
		return DirAccess.copy_absolute(from, to)
	var text := FileAccess.get_file_as_string(from)
	for word: String in words:
		text = text.replace(word, words[word] if from.get_extension() == "md" else (words[word] as String).json_escape())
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
	return _run(file, func() -> Variant: return _tool.Build(id, file))


## Writes <id>.xrcade and xrcade.json, the two files of a release on GitHub, into a folder.
func export_release(id: String, folder: String) -> PackedStringArray:
	return _run(folder.path_join("xrcade.json"), func() -> Variant: return _tool.BuildRelease(id, folder))


# An exception in the C# part ends here as null, which must not look like success.
func _run(result: String, build: Callable) -> PackedStringArray:
	var errors: Variant = build.call()
	if errors is PackedStringArray:
		return errors
	return PackedStringArray(["%s was not written, see the messages above" % result])


## Files the last export left out.
func notes() -> PackedStringArray:
	return _tool.Notes
