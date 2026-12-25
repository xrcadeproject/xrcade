extends SceneTree
## Two players meet through a room service of their own, used through the menu. Start it twice at the same time, with an
## empty settings folder as APPDATA each, while the service runs:
##   HOST=127.0.0.1 PORT=47690 node server/rooms/src/node.js
##   godot --path . --xr-mode off --audio-driver Dummy --script res://tests/Play.Api/service_test.gd -- --role=host --service=http://127.0.0.1:47690 --files=<folder>
##   the same with --role=guest, which never changes its settings
## With SHOT_OUT set to a folder it also writes pictures of the menu there.

var _failed := 0
var _menu: Node3D
var _panel: Control
var _room: Node


func _initialize() -> void:
	_run.call_deferred()


func _argument(what: String) -> String:
	for arg in OS.get_cmdline_user_args():
		if arg.begins_with("--%s=" % what):
			return arg.trim_prefix("--%s=" % what)
	return ""


func _check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	_failed += 0 if ok else 1


func _until(condition: Callable, seconds := 20.0) -> bool:
	var end := Time.get_ticks_msec() + int(seconds * 1000)
	while not condition.call():
		if Time.get_ticks_msec() > end:
			return false
		await process_frame
	return true


func _find(test: Callable) -> Control:
	for node: Control in _panel.find_children("*", "Control", true, false):
		if node.is_visible_in_tree() and test.call(node):
			return node
	return null


func _press(name: String) -> void:
	var button := _find(func(n: Control) -> bool: return n is Button and (n.text == name or n.accessibility_name == name))
	_check(button != null and not button.disabled, "button '%s'" % name)
	if button:
		button.pressed.emit()
	await create_timer(0.2).timeout


func _shoot(name: String) -> void:
	var out := OS.get_environment("SHOT_OUT")
	if out.is_empty():
		return
	await create_timer(0.4).timeout
	await RenderingServer.frame_post_draw
	_menu.get_node("Viewport").get_texture().get_image().save_png(out.path_join(name + ".png"))


func _shows(text: String) -> bool:
	return _find(func(n: Control) -> bool: return n is Label and text in n.text) != null


func _open(tab: String) -> void:
	var at: int = _panel.TabTitles.find(tab)
	_check(at >= 0, "tab '%s'" % tab)
	_panel.SelectTab(at)
	await create_timer(0.2).timeout


func _type(address: String) -> void:
	await _press("Room service")
	var edit: LineEdit = _find(func(n: Control) -> bool: return n is LineEdit)
	edit.text = address
	edit.text_changed.emit(address)
	await create_timer(0.1).timeout


func _run() -> void:
	create_timer(60).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(main)
	current_scene = main
	_menu = main.get_node("SceneRoot/SettingsPanel")
	_panel = _menu.get_node("Viewport/SettingsPanel")
	_room = root.get_node("PlayRoom")
	await create_timer(1.5).timeout
	await _open("Play together / Friends")
	var file := _argument("files").path_join("copied")
	if _argument("role") == "host":
		await _host(file)
	else:
		await _guest(file)
	_check(await _until(func() -> bool: return _room.IsShared), "the two are in one room")
	await create_timer(2).timeout
	_check(_room.IsShared, "and stay there")
	print("PASS" if _failed == 0 else "FAILED: %d" % _failed)
	quit(_failed)


func _host(file: String) -> void:
	var service := _argument("service")
	await _open("Play together / Connection")
	await _type("http://rooms.example.com")
	_check(_shows("Use https://"), "an address on the internet without https is refused")
	var done: Button = _find(func(n: Control) -> bool: return n is Button and n.text == "Done")
	_check(done.disabled, "and cannot be saved")
	await _shoot("refused")
	await _press("Cancel")
	await _type("http://127.0.0.1:9")
	await _press("Done")
	_check(await _until(func() -> bool: return _shows("No room service answers at")), "a service that does not answer is noticed")
	await _type(service)
	await _press("Done")
	_check(await _until(func() -> bool: return _shows("The room service %s works" % service)), "the own service works")
	await _shoot("works")
	await _open("Play together / Friends")
	await _press("Open")
	_check(await _until(func() -> bool: return _shows("Room code ")), "the room has a code")
	await _shoot("code")
	var copied: String = _room.SharedCode
	_check(copied.ends_with(" " + service) and " password " in copied, "the copied code names password and service")
	var out := FileAccess.open(file + ".new", FileAccess.WRITE)
	out.store_string(copied)
	out.close()
	DirAccess.rename_absolute(file + ".new", file)


func _guest(file: String) -> void:
	_check(await _until(func() -> bool: return FileAccess.file_exists(file), 40), "a copied code arrives")
	load("res://tests/Play.Api/FriendsTest.cs").new().SetClipboard(FileAccess.get_file_as_string(file))
	await _press("Enter code\u2026")
	await _shoot("enter code")
	await _press("Paste")
	await create_timer(0.3).timeout
	_check(_shows("Join through " + _argument("service")) and not _room.IsWithFriends, "it asks before it uses another service")
	await _shoot("ask")
	await _press("Join")
