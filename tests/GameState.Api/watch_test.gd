extends SceneTree
## Uses FunctionWatch and GameLeds the way a GDScript cabinet does, with a fake feed: no program runs.
##   godot --headless --xr-mode off --path . --script res://tests/GameState.Api/watch_test.gd

const LAMP := '{ "name": "lamp", "module": "lamps.dll", "function": "SetLamps",
	"arguments": [ { "name": "id", "index": 1, "type": "u8" }, { "name": "data", "index": 2, "type": "bytes", "size": 4 } ] }'

var _failed := 0
var _calls: Array = []
var _other: Array = []
var _frames: Array = []


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	# A script error would otherwise leave the program running.
	create_timer(10).timeout.connect(func(): print("FAIL  timed out"); quit(1))

	# A cabinet the way the loader marks one, without a GameStateSource of its own.
	var cabinet := Node3D.new()
	cabinet.set_meta("xrcade_cabinet_id", "custom")
	var lamp := _node("FunctionWatch")
	lamp.WatchDefinition = LAMP
	var second := _node("FunctionWatch")
	second.WatchName = "lamp"
	var door := _node("FunctionWatch")
	door.WatchName = "door"
	var leds := _node("GameLeds")
	leds.LedDefinition = '{ "module": "led_driver.dll", "function": "SetLeds", "argument": 2, "offset": 4, "count": 480, "format": "rgbx" }'
	lamp.called.connect(func(arguments): _calls.append(arguments))
	second.called.connect(func(arguments): _other.append(arguments))
	leds.frame.connect(func(colors): _frames.append(colors))
	for node in [lamp, second, door, leds]:
		cabinet.add_child(node)
	root.add_child(cabinet)
	await process_frame

	var sources := cabinet.get_children().filter(func(c): return c.get_script().resource_path.ends_with("GameStateSource.cs"))
	_check(sources.size() == 1, "four nodes share one source that was made for them (%d)" % sources.size())
	var source: Node = sources[0]
	_check(source.CabinetId == "custom", "with the cabinet's id")
	_check(root.get_node("GameStates").GetSource("custom") == source, "rooms see it")

	_check(not lamp.IsActive and lamp.LostEvents == 0 and lamp.GetLast().is_empty(), "nothing yet")
	source.ReportCall("lamp", {"id": 3, "data": PackedByteArray([1, 2, 3, 4])})
	_check(_calls.size() == 1 and _other.size() == 1, "every node of the name hears a call")
	_check(_calls[0].id == 3 and _calls[0].data == PackedByteArray([1, 2, 3, 4]), "values arrive")
	_check(lamp.GetLast().id == 3 and door.GetLast().is_empty(), "GetLast is per watch")

	_check(not leds.IsActive and leds.Count == 0 and leds.GetColors().is_empty(), "no colours yet")
	leds.ShowColors(PackedColorArray([Color.RED, Color.BLUE]))
	_check(_frames.size() == 1 and leds.Count == 2 and leds.GetColors()[1] == Color.BLUE, "a frame arrives")

	cabinet.remove_child(second)
	source.ReportCall("lamp", {"id": 4})
	_check(_calls.size() == 2 and _other.size() == 1, "a node that left hears nothing")
	cabinet.add_child(second)
	await process_frame
	source.ReportCall("lamp", {"id": 5})
	_check(_other.size() == 2, "and listens again when it is back")

	# Outside a cabinet: the override program, one source for the siblings.
	var bench := Node.new()
	var first := _node("FunctionWatch")
	first.WatchName = "lamp"
	first.GameProgramOverride = "no_such_game.exe"
	var beside := _node("GameLeds")
	beside.GameProgramOverride = "no_such_game.exe"
	bench.add_child(first)
	bench.add_child(beside)
	root.add_child(bench)
	await process_frame
	_check(bench.get_child_count() == 3, "outside a cabinet the override makes one source")
	await create_timer(0.8).timeout
	_check(not first.IsActive, "a program that does not run is not active")

	var broken := _node("FunctionWatch")
	broken.WatchDefinition = '{ "name": "x" }'
	cabinet.add_child(broken)
	await process_frame
	_check(not broken.IsActive, "a broken definition only warns")
	var broken_leds := _node("GameLeds")
	broken_leds.LedDefinition = '{ "module": "led_driver.dll"'
	cabinet.add_child(broken_leds)
	await process_frame
	_check(not broken_leds.IsActive, "a broken LED definition only warns")

	var by_hand := _node("GameStateSource")
	var custom := Node3D.new()
	custom.set_meta("xrcade_cabinet_id", "by_hand")
	custom.add_child(by_hand)
	root.add_child(custom)
	_check(by_hand.CabinetId == "by_hand", "a source added without an id takes the cabinet's")

	custom.queue_free()
	cabinet.queue_free()
	bench.queue_free()
	await process_frame
	_check(not ("custom" in root.get_node("GameStates").GetCabinetIds()), "the source leaves with the cabinet")

	print("watch API: %s" % ("all checks passed" if _failed == 0 else "%d checks FAILED" % _failed))
	quit(_failed)


func _node(type: String) -> Node:
	return load("res://Scripts/GameState/%s.cs" % type).new()


func _check(ok: bool, what: String) -> void:
	print("  %s  %s" % ["ok  " if ok else "FAIL", what])
	if not ok:
		_failed += 1
