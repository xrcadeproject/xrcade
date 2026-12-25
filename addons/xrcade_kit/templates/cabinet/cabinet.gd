extends Node3D
## Moves the buttons, sets the brightness of the sign and writes the game's phase to the log.

@onready var settings: CabinetSettings = $CabinetSettings


func _ready() -> void:
	for button: PressArea in [$Start, $Select]:
		button.pressed.connect(func(_hand: String) -> void: _move(button, -0.012))
		button.released.connect(func(_hand: String) -> void: _move(button, 0.0))
	settings.setting_changed.connect(func(_name: String, _value: Variant) -> void: _use_settings())
	_use_settings()
	$GameState.phase_changed.connect(_on_phase_changed)


func _use_settings() -> void:
	$SignLight.light_energy = 0.5 * settings.GetValue("light")


func _move(button: PressArea, height: float) -> void:
	create_tween().tween_property(button.get_node("Cap"), "position:y", height, 0.05)


func _on_phase_changed(_old: int, new: int) -> void:
	XRCade.Log(self, "The game is now: " + GameStates.GetPhaseName(new))
