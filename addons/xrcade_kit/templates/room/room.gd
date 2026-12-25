extends Node3D
## The room's own setting: the player switches the light strips on the "World" page.
## The setting itself is in the inspector of the RoomSettings node.

@onready var settings: RoomSettings = $RoomSettings


func _ready() -> void:
	settings.setting_changed.connect(_on_setting_changed)
	_show_strips(settings.GetValue("strips"))


func _on_setting_changed(setting: String, value: Variant) -> void:
	if setting == "strips":
		_show_strips(value)


func _show_strips(shown: bool) -> void:
	for strip: MeshInstance3D in [$StripBack, $StripLeft, $StripRight]:
		strip.visible = shown
