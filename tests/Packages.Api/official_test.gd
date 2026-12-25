extends "res://tests/Packages.Api/github_test.gd"
## XRCade without built-in cabinets, and the packages that come with it. A copy of the sample cabinet stands in for
## MaiDXR. Every step passes without a word while XRCade still has built-in cabinets.


func _steps() -> Dictionary:
	return {"none": _none, "bundled": _bundled, "official": _official, "removed": _removed}


func _none() -> void:
	await _open_menu()
	if _has_built_in():
		return
	_check(_find("No cabinets installed") != null, "the menu says that there is none")
	await _picture("none")
	await _enter_room()
	_check(root.get_node("XRCade").GetCabinetIds().is_empty(), "the room is empty")
	var panel: Control = current_scene.get_node("SceneRoot/SettingsPanel/Viewport").find_children("*", "PanelContainer", true, false)[0]
	for title: String in panel.TabTitles:
		if title.contains("Cabinets"):
			panel.SelectTab(Array(panel.TabTitles).find(title))
	await _wait(0.2)
	_check(_has_row(panel, "No cabinets installed") and _has_row(panel, "Check for updates"), "the settings panel too")

	await _open_menu()
	await _drop("washer.xrcade", "only comes from github.com/xrcadeproject/maidxr-cabinet")
	await _press("Close")
	await _ask("someone/washer")
	await _until(func() -> bool: return _find("only comes from github.com/xrcadeproject/maidxr-cabinet") != null)
	await _press("Close")
	await _ask("xrcadeproject/maidxr-cabinet")
	await _until(func() -> bool: return _find("Install MaiDXR?") != null)
	await _press("Install")
	await _until(func() -> bool: return _card("MaiDXR") != null)
	_check(_card("MaiDXR") != null and _card("MaiDXR").button_pressed, "the first one is chosen at once")


## New settings, and washer.xrcade 1.0.0 beside XRCade. Version 1.1.0 is on GitHub.
func _bundled() -> void:
	await _open_menu()
	if _has_built_in():
		return
	_check(_card("MaiDXR") != null and _card("MaiDXR").button_pressed, "it is installed and chosen without a question")
	await _until(func() -> bool: return _find("1.1.0 is used after the next start") != null)
	await _enter_room()
	_check(root.get_node("XRCade").GetCabinetIds() == PackedStringArray(["washer"]), "and stands in the room")


func _official() -> void:
	await _open_menu()
	if _has_built_in():
		return
	_check(FileAccess.get_file_as_string("res://mods/washer/manifest.json").contains("1.1.0"), "the newer one is used, not the one beside XRCade")
	await _details("MaiDXR")
	await _press("Remove")
	await _press("Remove")
	_check(_card("MaiDXR") == null and _find("No cabinets installed") != null, "it can be removed")
	await _enter_room()
	_check(root.get_node("XRCade").GetCabinetIds().is_empty(), "the room is empty then")


func _removed() -> void:
	await _open_menu()
	if not _has_built_in():
		_check(_card("MaiDXR") == null, "it does not come back by itself")


func _has_built_in() -> bool:
	return ResourceLoader.exists("res://Scenes/WashingMachine/washer_cab.tscn")
