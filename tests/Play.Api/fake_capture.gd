extends Node
## Stands in for ProcessCapture: a picture that moves, as if a game ran on this PC.
signal frame_received
signal frame_size_changed(size: Vector2i)
var target := ""
var target_fps_limit := 0
var material_property := &""
var apply_to_material: Material
var texture: Texture2D
var running := false
var pid := 0
var receiver: Node


func _init() -> void:
	texture = ImageTexture.create_from_image(picture())
	pid = int(OS.get_environment("SOUND_PID"))



func _ready() -> void:
	if apply_to_material and material_property:
		apply_to_material.set(material_property, texture)


static func picture() -> Image:
	var image := Image.create_empty(2160, 1920, false, Image.FORMAT_RGBA8)
	image.fill(Color(0.1, 0.1, 0.12))
	for side in 2:
		image.fill_rect(Rect2i(side * 1080, 0, 1080, 450), [Color.ORANGE, Color.SKY_BLUE][side])
		for y in range(840, 1920, 2):
			var half := int(sqrt(maxf(0, 540.0 ** 2 - (y - 1380.0) ** 2)))
			image.fill_rect(Rect2i(side * 1080 + 540 - half, y, half * 2, 2), [Color.CRIMSON, Color.SEA_GREEN][side])
		for i in 20:
			image.fill_rect(Rect2i(side * 1080 + 200 + i * 34, 1100 + i * 25, 60, 4), Color.WHITE)
	return image


func get_frame_size() -> Vector2i:
	return Vector2i(2160, 1920) if running else Vector2i.ZERO


func _process(_delta: float) -> void:
	if running:
		frame_received.emit()
