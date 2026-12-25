extends SceneTree
## Hands stop at a cabinet, or pass through it, as its own page says: one cabinet's switch leaves the other alone.
## However fast they move, they never get into it, and never stay behind.
## Run from the project folder, with an empty settings folder as APPDATA:
##   godot --headless --xr-mode off --path . --script res://tests/Xr.Api/hands_test.gd -- --world=plain --cabinets=washer,ring

const SOLID := 1 << 21
const DEEP := 0.1
const PLACES := {"washer": 1.3, "ring": 1.1}
var _failed := 0
var _ray := PhysicsRayQueryParameters3D.new()
var _hand: Node3D
var _ball: Node3D
var _rest: Vector3
var _head: Node3D


func _initialize() -> void:
	_run.call_deferred()


func _check(ok: bool, what: String) -> void:
	print("ok   " if ok else "FAIL ", what)
	_failed += 0 if ok else 1


## How far in front of the cabinet's surface the ball is, with the hand pushed behind it. Below 0: it went in.
func _push(cabinet: Node3D, height: float) -> float:
	var out := cabinet.global_basis.z.normalized()
	var from := Vector3(cabinet.global_position.x, height, cabinet.global_position.z) + out * 1.5
	await physics_frame
	var hit := cabinet.get_world_3d().direct_space_state.intersect_ray(PhysicsRayQueryParameters3D.create(from, from - out * 3.0, SOLID))
	if hit.is_empty():
		_check(false, "there is a surface")
		return 0.0
	for step in 21:
		_hand.global_position = hit.position + out * (0.3 - step * (0.3 + DEEP) / 20) - _hand.global_basis * _rest
		await physics_frame
	await physics_frame
	return (_ball.global_position - hit.position).dot(out)


func _run() -> void:
	create_timer(80).timeout.connect(func() -> void: print("FAIL  timed out"); quit(1))
	var main: Node = load("res://Scenes/Main/main.tscn").instantiate()
	root.add_child(main)
	current_scene = main
	await create_timer(1.5).timeout
	_hand = main.get_node("XROrigin3D/RightHand")
	_ball = _hand.get_node("RHandBall")
	_rest = _ball.position
	_head = main.get_node("XROrigin3D/XRCamera3D")
	var panel: Control = main.get_node("SceneRoot/SettingsPanel/Viewport/SettingsPanel")
	var cabinets := {"washer": main.find_child("WasherCab", true, false), "ring": main.find_child("RingCab", true, false)}
	var pages := {}
	for id: String in cabinets:
		pages[id] = cabinets[id].find_children("*", "CabinetSettings", true, false)[0]

	for id: String in cabinets:
		_check(await _push(cabinets[id], PLACES[id]) > 0.0, "%s: hands stop at first" % id)
	for off: String in cabinets:
		var other: String = "ring" if off == "washer" else "washer"
		await _switch(panel, pages[off].SettingsTitle)
		_check(await _push(cabinets[off], PLACES[off]) < -DEEP + 0.01, "%s off: hands pass through" % off)
		_check(await _push(cabinets[other], PLACES[other]) > 0.0, "and still stop at %s" % other)
		_check(cabinets[off].get_node("Solid").collision_layer == SOLID, "a card can still be laid on it")
		await _switch(panel, pages[off].SettingsTitle)
		_check(await _push(cabinets[off], PLACES[off]) > 0.0, "%s on again: hands stop" % off)
	for id: String in cabinets:
		await _punches(id, cabinets[id])
		await _swings(id, cabinets[id])
	await _holds(cabinets.washer)
	await _swipes(cabinets.washer)
	await _ring_touches(cabinets.ring)
	print("PASS" if _failed == 0 else "FAILED: %d" % _failed)
	quit(_failed)


func _put(at: Vector3) -> void:
	_hand.global_position = at - _hand.global_basis * _rest


func _stand(cabinet: Node3D) -> Vector3:
	var head := cabinet.global_position + cabinet.global_basis.z.normalized() * 0.75 + Vector3.UP * 1.45
	_head.global_position = head
	return head


## The first surface on the way from one point to another. Touch areas lie behind it.
func _surface(cabinet: Node3D, from: Vector3, to: Vector3) -> Vector3:
	await physics_frame
	var hit := cabinet.get_world_3d().direct_space_state.intersect_ray(PhysicsRayQueryParameters3D.create(from, from + (to - from) * 2, SOLID))
	return to if hit.is_empty() else hit.position


func _blocked(cabinet: Node3D, from: Vector3, to: Vector3) -> bool:
	_ray.collision_mask = SOLID
	_ray.from = from
	_ray.to = to
	var hit := cabinet.get_world_3d().direct_space_state.intersect_ray(_ray)
	return not hit.is_empty() and hit.position.distance_to(to) > 0.005


## Straight in, a metre deep, and back.
func _punches(id: String, cabinet: Node3D) -> void:
	var head := _stand(cabinet)
	var out := cabinet.global_basis.z.normalized()
	var side := cabinet.global_basis.x.normalized()
	var inside := 0
	var left_behind := 0
	for speed: float in [2.0, 6.0, 12.0]:
		for x: float in [-0.35, 0.0, 0.35]:
			for y: float in [0.8, 1.2, 1.5]:
				var from := cabinet.global_position + side * x + Vector3.UP * y + out * 0.55
				var steps := ceili(Engine.physics_ticks_per_second / speed)
				_put(from)
				await physics_frame
				await physics_frame
				var last := _ball.global_position
				var got_in := false
				for i in steps + 4:
					_put(from - out * minf(1.0, float(i) / steps))
					await physics_frame
					got_in = got_in or _blocked(cabinet, last, _ball.global_position) and _blocked(cabinet, head, _ball.global_position)
					last = _ball.global_position
				inside += 1 if got_in else 0
				_put(from)
				await physics_frame
				await physics_frame
				left_behind += 1 if _ball.global_position.distance_to(from) > 0.002 else 0
	_check(inside == 0, "%s: no punch gets in (%d of 27)" % [id, inside])
	_check(left_behind == 0, "%s: the ball is back at the hand at once (%d of 27 not)" % [id, left_behind])


## A button stays pressed while the hand is pushed far too deep, also on the slope of the rim.
func _holds(cabinet: Node3D) -> void:
	var panel: Node3D = cabinet.get_node("Touch Hitbox P1")
	var out := _front(panel, cabinet)
	_head.global_position = panel.get_node("C1").global_position + cabinet.global_basis.z.normalized() * 0.6 + Vector3.UP * 0.25
	var finger: Area3D = _ball.get_node("RArea3D")
	var held := 0
	for button: Area3D in cabinet.get_node("Button Hitbox P1").find_children("*", "Area3D", true, false):
		var shape: CollisionShape3D = button.find_children("*", "CollisionShape3D", true, false)[0]
		var middle: Vector3 = shape.global_transform * shape.shape.get_debug_mesh().get_aabb().get_center()
		for step in range(16, -5, -1):
			_put(middle + out * step * 0.02)
			await physics_frame
		for i in 20:
			await physics_frame
		held += 1 if button.overlaps_area(finger) else 0
	_check(held == 8, "a button stays pressed under a hand that is too deep (%d of 8)" % held)


## Across the screen, pushed in at an angle: the ball goes with the hand, and does not wander off by itself.
func _swipes(cabinet: Node3D) -> void:
	var panel: Node3D = cabinet.get_node("Touch Hitbox P1")
	var out := _front(panel, cabinet)
	var side := panel.global_basis.x.normalized()
	var middle: Vector3 = panel.get_node("C1").global_position
	var glass := await _surface(cabinet, middle + out * 0.6, middle)
	var lag := 0.0
	for tilt: float in [0.0, 0.6]:
		var from: Vector3 = glass - side * 0.15 - (out - side * tilt) * 0.08
		for step in range(12, -1, -1):
			_put(from + (out - side * tilt) * step * 0.02)
			await physics_frame
		for step in 25:
			var at := from + side * 0.3 * step / 24.0
			_put(at)
			await physics_frame
			await physics_frame
			# At first it is where the hand came in, up to 5 cm beside it.
			if step > 16:
				lag = maxf(lag, absf((_ball.global_position - at).dot(side)))
	_check(lag < 0.02, "a swipe over the screen takes the ball along (%.3f m behind)" % lag)


## The cells of the ring react under a hand that is too deep, and one after the other when it goes round.
func _ring_touches(cabinet: Node3D) -> void:
	var cells: Node = cabinet.find_children("*", "Node", true, false).filter(func(n: Node) -> bool: return "_centroids" in n)[0]
	var middles: Array[Vector3] = []
	var center := Vector3.ZERO
	for i in cells._meshes.size():
		middles.append(cells._hitboxes.global_transform * cells._rest[i] * cells._centroids[i])
		center += middles[i] / cells._meshes.size()
	var axis: Vector3 = cells._axis(PackedVector3Array(middles), center)
	axis *= signf(axis.dot(cabinet.global_basis.z))
	_stand(cabinet)
	var start := center + axis * 0.3
	var hits := 0
	for i in range(0, middles.size(), 10):
		var goal: Vector3 = await _surface(cabinet, start, middles[i]) + (middles[i] - start).normalized() * 0.15
		for step in 21:
			_put(start.lerp(goal, step / 20.0))
			await physics_frame
		await physics_frame
		await physics_frame
		hits += 1 if cells._inside[cells._meshes[i].name.right(3).to_int()] > 0 else 0
		_put(start)
		await physics_frame
		await physics_frame
	_check(hits >= 20, "ring: the aimed cell reacts under a hand that is too deep (%d of 24)" % hits)

	var radial: Vector3 = await _surface(cabinet, start, middles[0]) - center
	var along := axis * radial.dot(axis)
	radial -= along
	radial += radial.normalized() * 0.08
	for step in 21:
		_put(start.lerp(center + along + radial, step / 20.0))
		await physics_frame
	var worst := 0.0
	var held := 0
	var touching := 0
	for step in 181:
		var turned := radial.rotated(axis, TAU * step / 180.0)
		_put(center + along + turned)
		await physics_frame
		await physics_frame
		# The ring is not quite round: where the hand is in the air there is nothing to touch.
		if _ball.global_position.distance_to(center + along + turned) > 0.005:
			held += 1
			touching += 1 if Array(cells._inside).any(func(n: int) -> bool: return n > 0) else 0
		var ball := _ball.global_position - center
		ball -= axis * ball.dot(axis)
		worst = maxf(worst, rad_to_deg(ball.angle_to(turned)))
	_check(worst < 8.0 and held > 120 and touching > held * 0.95, "ring: a swipe all the way round stays under the hand (%.1f degrees off, %d of %d touching)" % [worst, touching, held])


func _front(panel: Node3D, cabinet: Node3D) -> Vector3:
	var out := panel.global_basis.y.normalized()
	return out * signf(out.dot(cabinet.global_basis.z))


## Wild swings, seen in every picture. There are more pictures than physics steps, as with a headset.
func _swings(id: String, cabinet: Node3D) -> void:
	var head := _stand(cabinet)
	var random := RandomNumberGenerator.new()
	random.seed = 7
	var rate := Engine.physics_ticks_per_second
	Engine.physics_ticks_per_second = 72
	Engine.max_fps = 90
	var at := head
	var goal := head
	var speed := 1.0
	var inside := 0
	var seen := 0
	_put(at)
	await physics_frame
	await physics_frame
	var last := _ball.global_position
	var end := Time.get_ticks_msec() + 8000
	var before := Time.get_ticks_usec()
	while Time.get_ticks_msec() < end:
		await process_frame
		var shown := _ball.global_position
		var now := Time.get_ticks_usec()
		if at.distance_to(goal) < 0.01:
			goal = cabinet.to_global(Vector3(random.randf_range(-0.7, 0.7), random.randf_range(0.6, 1.8), random.randf_range(-0.6, 0.7)))
			speed = random.randf_range(1.0, 12.0)
		at = at.move_toward(goal, speed * minf((now - before) / 1e6, 0.05))
		before = now
		_put(at)
		await physics_frame
		seen += 1
		inside += 1 if _blocked(cabinet, last, shown) and _blocked(cabinet, head, shown) else 0
		last = shown
	Engine.physics_ticks_per_second = rate
	Engine.max_fps = 0
	_check(seen > 200 and inside == 0, "%s: no swing gets in (%d of %d pictures)" % [id, inside, seen])


## Through the menu, as a player does.
func _switch(panel: Control, page: String) -> void:
	panel.SelectTab(panel.TabTitles.find(page + " / Touch and buttons"))
	await create_timer(0.2).timeout
	for button: BaseButton in panel.find_children("*", "BaseButton", true, false):
		if button.is_visible_in_tree() and button.accessibility_name == "Hands stop at the cabinet":
			button.button_pressed = not button.button_pressed
			await create_timer(0.2).timeout
			return
	_check(false, "%s has the switch" % page)
