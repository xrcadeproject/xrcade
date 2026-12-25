extends SceneTree
## GameIoBoard from GDScript against the test program of the I/O board hook, which has its own board
## emulation. Build that first with native/io_hook/tests/run-tests.ps1, then run:
##   godot --path . --xr-mode off --headless --script tests/IoBoard.Api/api_test.gd

const APP := "res://native/io_hook/build/Release/io_test_app.exe"
const TEST := 1 << 9
const SERVICE := 1 << 6

var failures := 0
var pipe: FileAccess
var connected_seen: Array[bool] = []
var outputs_seen: Array[int] = []


func check(ok: bool, what: String) -> void:
	print("PASS  " if ok else "FAIL  ", what)
	if not ok:
		failures += 1


func ask(command: String) -> String:
	pipe.store_line(command)
	pipe.flush()
	return pipe.get_line().strip_edges()


func buttons(player := 1) -> int:
	return ask("read").split(" ")[player - 1].hex_to_int()


func until(condition: Callable) -> bool:
	for i in 300:
		if condition.call():
			return true
		await create_timer(0.02).timeout
	return false


func _initialize() -> void:
	var app := OS.execute_with_pipe(ProjectSettings.globalize_path(APP), [])
	pipe = app["stdio"]
	check(pipe.get_line().strip_edges() == "ready", "test program runs")
	ask("emulate")
	ask("open")

	var board := GameIoBoard.new()
	board.GameProgramOverride = "io_test_app.exe"
	board.connected_changed.connect(func(on): connected_seen.append(on))
	board.output_changed.connect(func(bits): outputs_seen.append(bits))
	board.Press(1, "Test")
	root.add_child(board)
	check(await until(func(): buttons(); return board.IsConnected), "connected")
	check(connected_seen == [true], "connected_changed")
	check(buttons() == TEST, "a button pressed before the game was found")
	board.SetButton(1, "service", true)
	check(buttons() == TEST | SERVICE, "Test and Service")
	board.SetButton(1, "Service", false)
	board.Release(1, "Test")
	check(buttons() == 0, "released")
	board.PressBit(2, 12)
	board.Press(2, "3")
	check(buttons(2) == 0x1008, "bits of player 2")
	board.ReleaseAll()
	board.ActiveLowPlayer1 = 1 << 3
	ask("theirs 8")
	board.PressBit(1, 3)
	check(buttons() == 0, "a button that is pressed at 0")
	board.ReleaseBit(1, 3)
	ask("theirs 0")

	var other := GameIoBoard.new()
	other.GameProgramOverride = "io_test_app.exe"
	root.add_child(other)
	board.Press(1, "Test")
	other.Press(1, "Test")
	board.Release(1, "Test")
	check(buttons() == TEST, "two nodes hold a button, one lets go")
	other.free()
	check(buttons() == 0, "the other one is removed")

	check(board.InsertCoin() and board.InsertCoin(1), "coins")
	check(ask("read").split(" ")[2] == "0280", "two coins arrived")
	board.SetAnalog(0, 1.0)
	board.SetSpinner(3, 65537)
	var values := ask("read").split(" ")
	check(values[4] == "ffff" and values[15] == "0001", "analog and spinner")
	board.ReleaseAnalog(0)
	board.ReleaseSpinner(3)
	check(ask("read").split(" ")[4] == "0007", "analog given back")
	ask("write 4 81 1")
	check(await until(func(): return board.GetOutput(0) and board.GetOutput(7) and board.GetOutput(8)), "outputs")
	check(outputs_seen == [0x181], "output_changed")
	check(board.GetOutputBytes("General")[0] == 0x81, "raw outputs")
	board.Press(1, "Nonsense")
	board.PressBit(3, 1)
	check(buttons() == 0, "wrong names are only a warning")
	board.Press(1, "Test")
	board.free()
	check(buttons() == 0, "node removed: released")

	pipe.store_line("q")
	pipe.flush()
	print("All checks passed" if failures == 0 else "%d checks FAILED" % failures)
	quit(failures)
