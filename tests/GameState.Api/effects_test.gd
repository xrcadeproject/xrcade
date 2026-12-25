extends SceneTree
## Checks PhaseEffects with two cabinets and a few materials, set up from GDScript. Run from the project folder:
##   godot --headless --xr-mode off --path . --script res://tests/GameState.Api/effects_test.gd

const DIR := "res://Scripts/GameState/"

var _failed := 0
var _states: Node


func _initialize() -> void:
	_run.call_deferred()


func _run() -> void:
	# A script error would otherwise leave the program running.
	create_timer(30).timeout.connect(func(): print("FAIL  timed out"); quit(1))
	_states = root.get_node("GameStates")
	var room := Node3D.new()
	root.add_child(room)
	var camera := Camera3D.new()
	room.add_child(camera)
	camera.current = true
	_cabinet(room, "left", Vector3(-1, 0, 0))
	_cabinet(room, "right", Vector3(1, 0, 0))

	var light := OmniLight3D.new()
	light.light_energy = 2.0
	room.add_child(light)
	var glow := StandardMaterial3D.new()
	glow.albedo_color = Color(0.2, 0.1, 0.3, 0.5)
	var emissive := StandardMaterial3D.new()
	emissive.emission_enabled = true
	emissive.emission_energy_multiplier = 1.5
	var animations := AnimationPlayer.new()
	var library := AnimationLibrary.new()
	var cheer := Animation.new()
	cheer.length = 0.5
	library.add_animation("cheer", cheer)
	animations.add_animation_library("", library)
	room.add_child(animations)
	var played: Array = []
	animations.animation_started.connect(func(animation): played.append(String(animation)))

	var effects: Node = load(DIR + "PhaseEffects.cs").new()
	effects.Lights = [light]
	effects.NeonMaterials = [glow, emissive]
	effects.Animations = animations
	effects.NormalFadeSeconds = 0.3
	effects.Looks = [
		_look({Phase = GamePhase.Playing, LightEnergy = 0.5, Neon = 2.0, FadeSeconds = 0.0}),
		_look({Phase = GamePhase.Result, LightEnergy = 1.5, FadeSeconds = 0.3, HoldSeconds = 1.0, Animation = "cheer"}),
	]
	camera.position = Vector3(-0.8, 1.6, 1)
	room.add_child(effects)
	await create_timer(0.3).timeout
	_check(effects.FollowedCabinet == "left", "follows the nearest cabinet")
	_check(is_equal_approx(light.light_energy, 2.0), "no look: as in the scene")

	_states.ForcePhase("right", "Playing")
	await create_timer(0.5).timeout
	_check(is_equal_approx(light.light_energy, 2.0), "the other cabinet does not matter")
	_states.ForcePhase("left", "Playing")
	await process_frame
	await process_frame
	_check(light.light_energy > 1.5, "a fade of 0 s does not jump")
	await create_timer(0.6).timeout
	_check(is_equal_approx(light.light_energy, 1.0), "playing dims the light")
	_check(glow.albedo_color.is_equal_approx(Color(0.4, 0.2, 0.6, 0.5)), "glow without emission: colour, alpha kept")
	_check(is_equal_approx(emissive.emission_energy_multiplier, 3.0), "glow with emission: emission")

	light.light_energy = 3.0
	await process_frame
	await process_frame
	_check(is_equal_approx(light.light_energy, 1.5), "a new room brightness is dimmed as well")

	_states.ForcePhase("left", "Result")
	await create_timer(0.6).timeout
	_check(is_equal_approx(light.light_energy, 4.5) and played == ["cheer"], "result: look and animation")
	await create_timer(1.0).timeout
	_check(is_equal_approx(light.light_energy, 3.0), "result look ends after its hold time")

	_states.ForcePhase("right", "Result")
	await create_timer(1.3).timeout
	camera.position = Vector3(0.05, 1.6, 1)
	await create_timer(0.4).timeout
	_check(effects.FollowedCabinet == "left", "stays with its cabinet half-way")
	camera.position = Vector3(0.8, 1.6, 1)
	await create_timer(0.6).timeout
	_check(effects.FollowedCabinet == "right", "follows the player")
	_check(played == ["cheer"] and is_equal_approx(light.light_energy, 3.0), "an old result is not celebrated again")

	effects.Follow = 1
	effects.CabinetId = "left"
	_states.ForcePhase("left", "Playing")
	await create_timer(0.8).timeout
	_check(is_equal_approx(light.light_energy, 1.5), "can be tied to one cabinet")

	effects.free()
	_check(is_equal_approx(light.light_energy, 3.0) and glow.albedo_color.is_equal_approx(Color(0.2, 0.1, 0.3, 0.5)), "removed: everything as before")

	print("phase effects: %s" % ("all checks passed" if _failed == 0 else "%d checks FAILED" % _failed))
	quit(_failed)


func _cabinet(room: Node3D, id: String, at: Vector3) -> void:
	var cabinet := Node3D.new()
	cabinet.position = at
	var source: Node = load(DIR + "GameStateSource.cs").new()
	source.CabinetId = id
	cabinet.add_child(source)
	room.add_child(cabinet)


func _look(values: Dictionary) -> Resource:
	var look: Resource = load(DIR + "PhaseLook.cs").new()
	for key in values:
		look.set(key, values[key])
	return look


func _check(ok: bool, what: String) -> void:
	print("  %s  %s" % ["ok  " if ok else "FAIL", what])
	if not ok:
		_failed += 1
