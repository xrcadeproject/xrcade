extends "res://tests/Packages.Api/package_test.gd"
## Cabinets from GitHub, with github_server.mjs in its place. run.sh runs every step in a new XRCade:
##   --step=<name of a function below>   --files=<folder with the packages>

const ADDRESS := "https://github.com/maker/sample-cabinet"


func _steps() -> Dictionary:
	return {
		"add": _add, "found": _found, "updated": _updated, "broken": _broken, "back": _back, "automatic": _automatic,
		"automatic_used": _automatic_used, "scripts": _scripts, "offline": _offline,
	}


func _add() -> void:
	await _open_menu()
	await _ask("no such thing")
	_check(_find("Type owner/repository") != null, "an address that is none is not sent")
	await _press("Cancel")
	for wrong: Array in [["maker/nothing", "There is no repository"], ["maker/empty", "has no release yet"], ["maker/other", "is not made for XRCade"],
			["maker/old-name", "has moved to maker/sample-cabinet"], ["maker/changed", "is not the one the release names"],
			["maker/future", "needs a newer XRCade"], ["someone/ring", "'ring'"], ["maker/evil", "OS reaches outside of the package"]]:
		await _ask(wrong[0])
		await _until(func() -> bool: return _find(wrong[1]) != null)
		_check(_find(wrong[1]) != null, "%s: %s" % wrong)
		_check(_find("Install", "Button", true) == null, "%s cannot be installed" % wrong[0])
		await _press("Close")
	_check(_card("Sample cabinet") == null, "nothing of it is installed")

	await _ask(ADDRESS)
	await _until(func() -> bool: return _find("Install Sample cabinet?") != null)
	_check(_find("github.com/maker/sample-cabinet") != null and _find("by XRCade, version 1.0.0") != null, "says what it is and where it comes from")
	_check(_find("This cabinet can press keys on this PC") != null, "says what it can do")
	_check(_find("a check cannot find everything") != null, "does not promise too much")
	await _picture("install")
	await _press("Install")
	await _until(func() -> bool: return _card("Sample cabinet") != null)

	await _details("Sample cabinet")
	_check(_find("github.com/maker/sample-cabinet") != null and _find("Version 1.0.0") != null, "the source is shown")
	await _press("Check now")
	await _until(func() -> bool: return _find("This is the newest version") != null)
	await _picture("details")
	await _press("Close")

	await _drop("sample_cabinet.xrcade", "Replace Sample cabinet?")
	_check(_find("will get no more updates") != null, "a file in its place needs a clear yes")
	await _picture("replace")
	await _press("Cancel")
	_card("Sample cabinet").button_pressed = true
	if _card("MaiDXR") != null:
		_card("MaiDXR").button_pressed = false
	await _enter_room()
	_check(root.get_node("XRCade").GetCabinet("sample_cabinet") != null, "it stands in the room")


## Version 2.0.0 is out. The check after the start finds it.
func _found() -> void:
	await _open_menu()
	await _until(func() -> bool: return _find("Update to 2.0.0") != null)
	await _picture("update")
	await _details("Sample cabinet")
	await _press("Update to 2.0.0")
	await _until(func() -> bool: return _find("Restart XRCade") != null)
	await _press("Close")
	_check(_find("Restart to update") != null, "the card says that it waits")
	_check(FileAccess.get_file_as_string("res://mods/sample_cabinet/manifest.json").contains("1.0.0"), "the old one stays until then")


func _updated() -> void:
	_check(FileAccess.get_file_as_string("res://mods/sample_cabinet/manifest.json").contains("2.0.0"), "the update is in use")
	_check(not FileAccess.file_exists("user://packages/sample_cabinet.previous.zip"), "the old file is gone after it worked")
	await _open_menu()
	await _drop("sample_cabinet.xrcade", "which is newer")
	await _press("Close")
	# Version 3.0.0 is out, and its script does not load.
	await _details("Sample cabinet v2")
	await _press("Check now")
	await _until(func() -> bool: return _find("Update to 3.0.0", "Button", true) != null)
	await _press("Update to 3.0.0")
	await _until(func() -> bool: return _find("Restart XRCade") != null)


func _broken() -> void:
	await _open_menu()
	_check(_find("3.0.0 did not work, 2.0.0 is used again") != null, "says that it went back")
	_check(_card("Sample cabinet v2") != null and _card("Sample cabinet v2").button_pressed, "the old one is still chosen")
	await _enter_room()
	_check(root.get_node("XRCade").GetCabinet("sample_cabinet") != null, "and works")


func _back() -> void:
	_check(FileAccess.get_file_as_string("res://mods/sample_cabinet/manifest.json").contains("2.0.0"), "the old one is used at the next start too")
	_check(not FileAccess.file_exists("user://packages/sample_cabinet.previous.zip"), "under its own name")
	await _open_menu()
	await _details("Sample cabinet v2")
	for toggle: BaseButton in _menu.find_children("*", "BaseButton", true, false).filter(func(b: BaseButton) -> bool: return b.accessibility_name == "Update automatically"):
		_check(not toggle.button_pressed, "updates of others are not automatic")
		toggle.button_pressed = true
	await _wait(1.5)


## Version 4.0.0 is out.
func _automatic() -> void:
	await _open_menu()
	await _until(func() -> bool: return _find("4.0.0 is used after the next start") != null)
	await _picture("news")


func _automatic_used() -> void:
	_check(FileAccess.get_file_as_string("res://mods/sample_cabinet/manifest.json").contains("4.0.0"), "installed without a question")
	# Version 5.0.0 can do more than this one.
	await _open_menu()
	await _until(func() -> bool: return _find("Update to 5.0.0") != null)
	_check(not FileAccess.file_exists("user://packages/sample_cabinet.update.zip"), "one that can do more waits for a yes")


func _scripts() -> void:
	await _open_menu()
	await _details("Sample cabinet v2")
	await _press("Check now")
	await _until(func() -> bool: return _find("Update to 5.0.0", "Button", true) != null)
	await _press("Update to 5.0.0")
	await _until(func() -> bool: return _find("Update Sample cabinet v2?") != null)
	_check(_find("use the game's serial ports") != null, "asks, and says what is new")
	await _press("Cancel")


func _offline() -> void:
	await _open_menu()
	await _wait(2.0)
	_check(_card("Sample cabinet v2") != null, "starts without the internet")
	await _details("Sample cabinet v2")
	await _press("Check now")
	await _until(func() -> bool: return _find("GitHub cannot be reached") != null)
	await _press("Remove")
	await _press("Remove")
	_check(_card("Sample cabinet v2") == null, "removed")


func _ask(address: String) -> void:
	await _press("Add from GitHub\u2026")
	var field: LineEdit = _menu.find_children("*", "LineEdit", true, false).filter(func(f: Node) -> bool: return not f.is_queued_for_deletion()).back()
	field.text = address
	field.text_changed.emit(address)
	await _press("Continue")


## SHOT_OUT: a folder for pictures. It needs a window.
func _picture(name: String) -> void:
	var folder := OS.get_environment("SHOT_OUT")
	if folder == "" or DisplayServer.get_name() == "headless":
		return
	await _wait(0.6)
	await RenderingServer.frame_post_draw
	root.get_texture().get_image().save_png(folder.path_join("menu_%s.png" % name))
