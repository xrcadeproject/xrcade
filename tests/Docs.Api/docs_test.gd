extends SceneTree
## Checks the documents: links point to files and headings that exist, and every GDScript example compiles.
## Run from the project folder:
##   godot --headless --xr-mode off --path . --script res://tests/Docs.Api/docs_test.gd

var _failed := 0
var _links := 0
var _examples := 0
var _headings := {}


func _initialize() -> void:
	# Autoload names are known to the compiler only after the first frame.
	_run.call_deferred()


func _run() -> void:
	var files := ["res://README.md", "res://CLAUDE.md", "res://AGENTS.md"]
	for file: String in DirAccess.get_files_at("res://docs"):
		if file.ends_with(".md"):
			files.append("res://docs/" + file)
	# Godot does not see this folder, the players do.
	for file in ["README", "cloudflare", "self-hosting"]:
		files.append("res://server/rooms/%s.md" % file)
	for file: String in files:
		_check_links(file)
		_check_examples(file)
	print("docs: %d links, %d examples, %s" % [_links, _examples, "all checks passed" if _failed == 0 else "%d checks FAILED" % _failed])
	quit(_failed)


func _check_links(file: String) -> void:
	var link := RegEx.create_from_string("\\]\\(([^)\\s]+)\\)")
	for found: RegExMatch in link.search_all(_without_code(file)):
		var target := found.get_string(1)
		if target.contains("://"):
			continue
		_links += 1
		var parts := target.split("#")
		var path := file if parts[0] == "" else file.get_base_dir().path_join(parts[0]).simplify_path()
		if not FileAccess.file_exists(path) and not DirAccess.dir_exists_absolute(path):
			_fail(file, "link to a missing file: " + target)
		elif parts.size() > 1 and not _headings_of(path).has(parts[1]):
			_fail(file, "link to a missing heading: " + target)


func _headings_of(file: String) -> Dictionary:
	if not _headings.has(file):
		var ids := {}
		var unwanted := RegEx.create_from_string("[^\\p{L}\\p{N} _-]")
		for line: String in _without_code(file).split("\n"):
			if line.begins_with("#"):
				ids[unwanted.sub(line.lstrip("#").strip_edges().to_lower(), "", true).replace(" ", "-")] = true
		_headings[file] = ids
	return _headings[file]


func _without_code(file: String) -> String:
	return RegEx.create_from_string("(?ms)^```.*?^```").sub(FileAccess.get_file_as_string(file), "", true)


func _check_examples(file: String) -> void:
	for found: RegExMatch in RegEx.create_from_string("(?ms)^```gdscript\\r?\\n(.*?)^```").search_all(FileAccess.get_file_as_string(file)):
		_examples += 1
		var code := found.get_string(1)
		# The example package does not exist.
		code = RegEx.create_from_string("preload\\(\"res://mods/[^\"]*\"\\)").sub(code, "PackedScene.new()", true)
		if not code.contains("func "):
			code = "func _example() -> void:\n" + code.indent("\t")
		if not code.contains("extends "):
			code = "extends Node3D\n" + code
		var script := GDScript.new()
		script.source_code = code
		if script.reload() != OK:
			_fail(file, "example does not compile:\n" + code)


func _fail(file: String, what: String) -> void:
	_failed += 1
	print("FAIL  %s: %s" % [file, what])
