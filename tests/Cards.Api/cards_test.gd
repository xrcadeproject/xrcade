extends SceneTree
## Cards from the menu to a game: typing on the on-screen keyboard, taking a card with a hand, holding it to the
## reader, and what the game sees. run.sh starts it together with a test game.

const OLD := "11112222333344445555"
var _failed := 0
var _panel: Node3D
var _view: SubViewport
var _rack: Node3D
var _hand: XRController3D
var _tracker := XRControllerTracker.new()
var _results: Array = []


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	if not FileAccess.file_exists("res://mods/ring/manifest.json"):
		print("SKIPPED: needs WACVR in mods/ring")
		quit()
		return
	# A script error would otherwise leave the program running.
	create_timer(50).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	_tracker.name = &"right_hand"
	XRServer.add_tracker(_tracker)
	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(main)
	current_scene = main
	_panel = main.get_node("SceneRoot/SettingsPanel")
	_view = _panel.get_node("Viewport")
	_rack = main.get_node("SceneRoot/CardRack")
	_hand = main.get_node("XROrigin3D/RightHand")
	await _wait(0.5)

	# ---- menu ----
	await _until(func() -> bool: return _button("Cards") != null, 60.0)
	_press("Cards")
	await _wait(0.2)
	_check(_cards().is_empty(), "no cards at first")
	_press("New card")
	await _wait(0.2)
	_check(_cards().size() == 1 and _button("Number").text.length() == 24, "a new card has a number, in groups")

	_press("Name")
	await _wait(0.1)
	_check(_field() != null and _field().text == "Card 1", "a text opens the keyboard with its value")
	_press("Clear")
	_press("Done")
	_check(_field() != null, "an empty name is refused")
	_press("Shift")
	for key in ["M", "i", "a"]:
		_press(key)
	_press("Space")
	_press("2")
	_check(_field().text == "Mia 2", "shift counts for one letter: '%s'" % _field().text)
	_press("Left")
	_press("Backspace")
	_check(_field().text == "Mia2", "backspace takes what is before the caret")
	_press("Done")
	await _wait(0.1)
	_check(_button("Name").text == "Mia2", "the name is taken over")

	_press("Number")
	await _wait(0.1)
	_press("Clear")
	for i in 19:
		_press(str((i + 1) % 10))
	_press("Done")
	_check(_field() != null, "19 digits are refused")
	_press("0")
	_press("7")
	_check(_field().text == "1234 5678 9012 3456 7890", "20 digits and no more: '%s'" % _field().text)
	_field().caret_column = 5
	_press("Backspace")
	_check(_field().text == "1235 6789 0123 4567 890", "backspace works across a gap: '%s'" % _field().text)
	_press("4")
	_check(_field().text == "1234 5678 9012 3456 7890", "and typing in the middle: '%s'" % _field().text)
	_type_key(KEY_ENTER)
	await _wait(0.1)
	_check(_field() == null and _button("Number").text == "1234 5678 9012 3456 7890", "Enter on the PC keyboard is Done")

	_press("Name")
	await _wait(0.1)
	_type_key(KEY_X, "x")
	_check(_field().text == "Mia2x", "the PC keyboard types into the same field")
	_type_key(KEY_ESCAPE)
	await _wait(0.1)
	_check(_field() == null and _button("Name").text == "Mia2", "Esc drops the change")

	# ---- hand ----
	var card: Node3D = _cards()[0]
	var on_rack := card.global_position
	_place_hand(on_rack + Vector3(0, 0, 0.4))
	_squeeze(1.0)
	await _wait(0.1)
	_place_hand(on_rack)
	await _wait(0.2)
	_check(not card.IsHeld, "a hand that is closed already takes nothing")
	_squeeze(0.0)
	await _wait(0.1)
	_squeeze(1.0)
	await _wait(0.1)
	_check(card.IsHeld, "a squeeze takes the card")

	# ---- readers ----
	_check(await _until(func() -> bool: return root.get_node("XRCade").GetCabinet("ring") != null and root.get_node("XRCade").GetCabinet("washer") != null, 60.0), "both cabinets are in the room")
	var ring: Node3D = main.find_child("RingCab", true, false).get_node("CardReader")
	var washer: Node3D = main.find_child("WasherCab", true, false).get_node("CardReader")
	for reader in [ring, washer]:
		reader.connect("CardRead", func(id: String, ok: bool, problem: String) -> void: _results.append([reader, id, ok, problem]))
	await _hold_to(card, washer)
	_check(await _until(func() -> bool: return _results.size() == 1), "MaiDXR answers")
	_check(_results[0][0] == washer and not _results[0][2] and _results[0][3] == "The game is not running", "without a game: %s" % _results[0][3])
	_check(_file() == OLD, "and nothing is written")

	_results.clear()
	await _hold_to(card, ring)
	_check(await _until(func() -> bool: return _seen().size() >= 1), "the game sees a card")
	await _wait(1.5)
	_check(_seen() == ["12345678901234567890"], "it is this one, for as long as it is held: %s" % [_seen()])
	_check(_file() == "12345678901234567890", "the number is in the card file")
	_check(_cards().size() == 2, "the number the game had before became a card")
	_squeeze(0.0)
	# Let go on the reader: the card stays lying on its field.
	await _wait(0.4)
	var out: Basis = ring.global_basis.orthonormalized()
	var field: Transform3D = ring.global_transform * Transform3D(Basis.IDENTITY, Vector3(0, 0, 0.001))
	var lying_basis: Basis = card.global_basis.orthonormalized()
	_check(card.IsPlaced and card.global_position.distance_to(field.origin) < 0.002
		and rad_to_deg(lying_basis.z.angle_to(out.z)) < 2.0 and rad_to_deg(lying_basis.y.angle_to(out.y)) < 2.0,
		"let go on the reader, it lies centred on the field")
	var lying_at: Transform3D = card.global_transform
	await _wait(1.0)
	_check(card.IsPlaced and card.global_position.distance_to(lying_at.origin) < 0.002,
		"and it stays there a second later")
	_check(await _until(func() -> bool: return _results.size() == 1) and _results[0][2], "the reader accepts it")
	_check(await _until(func() -> bool: return _seen().size() >= 2) and _seen()[1] == "gone",
		"the card is gone for the game while it lies there")
	_check(await _until(func() -> bool: return _seen().size() >= 3) and _seen()[2] == "12345678901234567890",
		"and the game sees it again after the first press ended")

	# One card per reader: a second card let go here goes back to the rack.
	var other: Node3D = _cards()[1]
	var other_rack: Vector3 = other.global_position
	_place_hand(other_rack)
	await _wait(0.1)
	_squeeze(1.0)
	await _wait(0.1)
	_check(other.IsHeld, "the second card is taken")
	await _hold_to(other, ring)
	_squeeze(0.0)
	await _wait(0.3)
	_check(not other.IsPlaced and card.IsPlaced, "a second card is refused on an occupied reader")
	_check(await _until(func() -> bool: return not other.IsHeld and other.global_position.distance_to(other_rack) < 0.01),
		"and it goes back to the rack")

	# Taken off again, the lying card is free; let go in free air it returns to the rack for good.
	_place_hand(card.global_position)
	await _wait(0.15)
	_squeeze(1.0)
	await _wait(0.1)
	_check(card.IsHeld and not card.IsPlaced, "a lying card can be taken again")
	_place_hand(on_rack + Vector3(0, 0, 0.4))
	await _wait(0.1)
	_squeeze(0.0)
	await _wait(0.8)
	var shift: Vector3 = card.global_position - on_rack
	_check(not card.IsHeld and absf(shift.y) < 0.01 and shift.length() < 0.1, "let go in free air, it is back on the rack")
	await _wait(1.5)
	var count := _seen().size()
	await _wait(3.0)
	_check(_seen().size() == count, "and no more key presses come")

	# The old number again, with a short tap.
	_results.clear()
	var old_card: Node3D = _cards()[1]
	var old_count := _seen().size()
	_place_hand(old_card.global_position)
	await _wait(0.1)
	_squeeze(1.0)
	await _wait(0.1)
	await _hold_to(old_card, ring)
	await _wait(0.1)
	_squeeze(0.0)
	_check(await _until(func() -> bool: return _seen().slice(old_count).has(OLD)), "a short tap is long enough: %s" % [_seen()])
	_check(_file() == OLD and _cards().size() == 2, "known numbers are not saved twice")

	# It lies there and is still being read: another one in its place gets its turn.
	_squeeze(1.0)
	await _wait(0.05)
	_check(old_card.IsHeld, "the card is taken while it is being read")
	_place_hand(on_rack + Vector3(0, 0, 0.4))
	await _wait(0.05)
	_squeeze(0.0)
	_place_hand(card.global_position)
	await _wait(0.05)
	_squeeze(1.0)
	await _wait(0.05)
	await _hold_to(card, ring)
	_squeeze(0.0)
	await _wait(0.1)
	_check(card.IsPlaced and not old_card.IsPlaced, "another card is put down in its place")
	_check(await _until(func() -> bool: return _seen().back() == "12345678901234567890"), "and the game sees that one")
	await _wait(6.0)
	# A console window that comes to the front meanwhile is a problem of its own, and the success after it is news.
	var told: Array = _results.filter(func(r: Array) -> bool: return r[1] == card.Id).map(func(r: Array) -> String: return r[3])
	var repeated := range(1, told.size()).any(func(i: int) -> bool: return told[i] == told[i - 1])
	_check(told.has("") and not repeated, "the same result is not told twice: %s" % [told])

	print("PASS  all card checks" if _failed == 0 else "FAIL  %d" % _failed)
	quit(0 if _failed == 0 else 1)


func _cards() -> Array:
	return _rack.get_children().filter(func(n: Node) -> bool: return n.has_method("Hold") and not n.is_queued_for_deletion())


func _file() -> String:
	return FileAccess.get_file_as_string(OS.get_environment("CARD_TEST_GAME") + "/device/card.txt")


func _seen() -> Array:
	return Array(FileAccess.get_file_as_string(OS.get_environment("CARD_TEST_GAME") + "/seen.log").split("\n", false))


## The keyboard's field, null while it is closed.
func _field() -> LineEdit:
	for edit in _view.find_children("*", "LineEdit", true, false):
		if edit.is_visible_in_tree() and not edit.is_queued_for_deletion():
			return edit
	return null


## A visible button by text or name; the last one, so that a dialog comes before the page.
func _button(text: String) -> Button:
	var found: Button = null
	for button in _view.find_children("*", "Button", true, false):
		if button.is_visible_in_tree() and (button.text == text or button.accessibility_name == text):
			found = button
	return found


## A real click through the panel's viewport, so what covers a button counts.
func _press(text: String) -> void:
	var button := _button(text)
	if button == null:
		_check(false, "there is a button '%s'" % text)
		return
	var at := button.get_global_rect().get_center()
	_panel.call("PointerPress", null, _to_world(at))
	_panel.call("PointerRelease", null, _to_world(at))


func _to_world(pixel: Vector2) -> Vector3:
	var size: Vector2 = _panel.PanelSize
	var face := Vector2((pixel.x / _panel.Resolution.x - 0.5) * size.x, (0.5 - pixel.y / _panel.Resolution.y) * size.y)
	return _panel.to_global(Vector3(face.x, face.y, 0))


func _type_key(key: Key, letter := "") -> void:
	var event := InputEventKey.new()
	event.keycode = key
	event.pressed = true
	if letter:
		event.unicode = letter.unicode_at(0)
	root.push_input(event)


## Moves the hand so that its ball is at this point.
func _place_hand(point: Vector3, turn := Basis.IDENTITY) -> void:
	var origin: Node3D = _hand.get_parent()
	var ball: Vector3 = _hand.get_node("RHandBall").position
	var pose := origin.global_transform.affine_inverse() * Transform3D(turn, point - turn * ball)
	_tracker.set_pose("default", pose, Vector3.ZERO, Vector3.ZERO, XRPose.XR_TRACKING_CONFIDENCE_HIGH)


func _squeeze(amount: float) -> void:
	_tracker.set_input("grip", amount)


## Holds the card flat to a reader, from the front.
func _hold_to(card: Node3D, reader: Node3D) -> void:
	var out: Basis = reader.global_basis.orthonormalized()
	# A card points where the hand points, with its front up.
	var turn := Basis(out.x, out.z, -out.y)
	var ahead: Vector3 = _hand.global_basis.inverse() * (card.global_position - _hand.get_node("RHandBall").global_position)
	_place_hand(reader.global_position + out.z * 0.3 - turn * ahead, turn)
	await _wait(0.15)
	_place_hand(reader.global_position + out.z * 0.02 - turn * ahead, turn)
	await _wait(0.15)


func _until(condition: Callable, seconds := 8.0) -> bool:
	var end := Time.get_ticks_msec() + int(seconds * 1000)
	while not condition.call():
		if Time.get_ticks_msec() > end:
			return false
		await process_frame
	return true


func _wait(seconds: float) -> void:
	await create_timer(seconds).timeout


func _check(ok: bool, what: String) -> void:
	print("ok    " if ok else "FAIL  ", what)
	_failed += 0 if ok else 1
