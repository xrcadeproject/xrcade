extends SceneTree
## Uses the game state API the way a GDScript room does. Run from the project folder:
##   godot --headless --xr-mode off --path . --script res://tests/GameState.Api/api_test.gd -- --game-phase=washer:Result

var _failed := 0
var _events: Array = []


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	# A script error would otherwise leave the program running.
	create_timer(10).timeout.connect(func(): print("FAIL  timed out"); quit(1))
	var states := root.get_node("GameStates")
	states.phase_changed.connect(func(id, old, new): _events.append([id, old, new]))

	_check(states.GetCabinetIds().is_empty(), "no cabinet at first")
	_check(states.GetPhase("ring") == GamePhase.NotRunning, "unknown cabinet reads NotRunning")

	var source := _new_source("ring")
	root.add_child(source)
	_check("ring" in states.GetCabinetIds(), "source is listed")
	_check(states.GetSource("RING") == source, "ids ignore case")

	source.Report(GamePhase.Playing, {"stage": 2})
	_check(_events == [["ring", GamePhase.NotRunning, GamePhase.Playing]], "phase_changed forwarded once")
	_check(states.GetDetail("ring").get("stage") == 2, "detail readable")
	source.Report(GamePhase.Playing, {"stage": 3})
	_check(_events.size() == 1, "same phase does not emit again")
	await create_timer(0.3).timeout
	_check(states.GetPhaseSeconds("ring") > 0.2, "phase seconds count")

	_check(states.ForcePhase("ring", "result"), "force by name")
	_check(states.GetPhase("ring") == GamePhase.Result, "forced phase shows")
	source.Report(GamePhase.Attract)
	_check(states.GetPhase("ring") == GamePhase.Result, "reports wait while forced")
	states.ClearForcedPhase("ring")
	_check(states.GetPhase("ring") == GamePhase.Attract, "last report returns")
	_check(not states.ForcePhase("ring", "Dancing"), "bad name is refused")
	_check(not states.ForcePhase("ring", "42"), "number outside the enum is refused")
	_check(states.GetPhaseName(GamePhase.SongSelect) == "SongSelect", "phase names match")

	var washer := _new_source("washer")
	root.add_child(washer)
	_check(states.GetPhase("washer") == GamePhase.Result, "--game-phase applies")

	source.queue_free()
	await process_frame
	_check(not ("ring" in states.GetCabinetIds()), "removed source is dropped")

	print("game state API: %s" % ("all checks passed" if _failed == 0 else "%d checks FAILED" % _failed))
	quit(_failed)


func _new_source(id: String) -> Node:
	var node: Node = load("res://Scripts/GameState/GameStateSource.cs").new()
	node.CabinetId = id
	return node


func _check(ok: bool, what: String) -> void:
	print("  %s  %s" % ["ok  " if ok else "FAIL", what])
	if not ok:
		_failed += 1
