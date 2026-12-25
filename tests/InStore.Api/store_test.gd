extends Node
## Two XRCades, each with its own game (relay_test_app under two names). run.sh starts it twice.
var failed := 0

func check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	failed += 0 if ok else 1

func until(condition: Callable, seconds := 20.0) -> bool:
	var end := Time.get_ticks_msec() + int(seconds * 1000)
	while not condition.call():
		if Time.get_ticks_msec() > end:
			return false
		await get_tree().process_frame
	return true

func _ready() -> void:
	Engine.max_fps = 90
	var room := get_node("/root/PlayRoom")
	var store := get_node_or_null("/root/InStoreConnect")
	check(store != null, "in-store connect is started")
	var app := OS.get_environment("RELAY_TEST_APP")
	var game := OS.execute_with_pipe(app, ["45878", "12", OS.get_environment("RELAY_TEST_NAME")], false)
	check(await until(func() -> bool: return room.IsShared), "the two XRCades find each other")
	check(await until(func() -> bool: return store.LinkedCount("ring") == 1), "the games are linked")
	await get_tree().create_timer(6).timeout
	var lines := ""
	var pipe: FileAccess = game.stdio
	while pipe.get_error() == OK:
		var part := pipe.get_buffer(4096)
		if part.is_empty():
			break
		lines += part.get_string_from_utf8()
	print("     ", lines.replace("\r", "").replace("\n", " | "))
	check(lines.contains("own 10.77."), "the game has an address of its own")
	check(lines.contains("after 200 lines"), "the games exchanged everything")
	check(not (lines.contains("failed") or lines.contains("differs") or lines.contains("wrong") or lines.contains("broken")), "nothing went wrong")
	await until(func() -> bool: return not OS.is_process_running(game.pid))
	check(await until(func() -> bool: return store.LinkedCount("ring") == 0), "a game that ends is unlinked")

	# An add-on takes the cabinet: a new game is left alone, a linked one is let go.
	var owner_ := Node.new()
	add_child(owner_)
	store.Claim("ring", owner_)
	game = OS.execute_with_pipe(app, ["45878", "2", OS.get_environment("RELAY_TEST_NAME")], false)
	lines = ""
	pipe = game.stdio
	while OS.is_process_running(game.pid):
		await get_tree().process_frame
	lines = pipe.get_buffer(4096).get_string_from_utf8()
	check(lines.contains("own ") and not lines.contains("own 10.77.") and store.LinkedCount("ring") == 0, "the game of a claimed cabinet is left alone")
	owner_.free()
	check(not store.IsClaimed("ring"), "a claim ends with the node that made it")
	await get_tree().create_timer(3).timeout
	game = OS.execute_with_pipe(app, ["45878", "12", OS.get_environment("RELAY_TEST_NAME")], false)
	check(await until(func() -> bool: return store.LinkedCount("ring") == 1), "then the next game is linked again")
	# The other XRCade has to see the link as well.
	await get_tree().create_timer(2).timeout
	store.Claim("ring", self)
	check(await until(func() -> bool: return store.LinkedCount("ring") == 0, 1.0) and OS.is_process_running(game.pid), "a claim ends the link of a game that runs")
	await until(func() -> bool: return not OS.is_process_running(game.pid))
	store.Release("ring", self)
	check(not store.IsClaimed("ring"), "a claim can be given back")
	print("PASS" if failed == 0 else "FAILED: %d" % failed)
	get_tree().quit(failed)
