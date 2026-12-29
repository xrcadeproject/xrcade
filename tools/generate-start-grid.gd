extends SceneTree
## Writes Images/Start/grid.svg, the vector floor of the desktop start screen.
## Run from the project folder:
##   godot --headless --path . --script res://tools/generate-start-grid.gd

const WIDTH := 1600.0
const HEIGHT := 900.0
const HORIZON := 0.525
const NEAR_DEPTH := 2.5
const BACKGROUND := "#1f1f1f"
const LINE := "#d8d3ca"

## World depths of the floor's cross lines, in metres from the camera.
const CROSS_DEPTHS := [
	2.5, 2.9, 3.4, 4.0, 4.8, 5.8, 7.1, 8.9, 11.3, 14.8, 20.0, 28.0, 42.0, 70.0, 120.0, 220.0,
]
const HALF_LINES := 10
const BOTTOM_SPACING := 164.0
const VERTICAL_SEGMENTS := 10


func _initialize() -> void:
	var target := ProjectSettings.globalize_path("res://Images/Start/grid.svg")
	DirAccess.make_dir_recursive_absolute(target.get_base_dir())
	var file := FileAccess.open(target, FileAccess.WRITE)
	if file == null:
		push_error("Cannot write %s: %s" % [target, error_string(FileAccess.get_open_error())])
		quit(1)
		return
	file.store_string(_svg())
	file.close()
	print("Wrote %s" % ProjectSettings.localize_path(target))
	quit(0)


func _svg() -> String:
	var out := PackedStringArray()
	out.append("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"%d\" height=\"%d\" viewBox=\"0 0 %d %d\" preserveAspectRatio=\"none\">" % [int(WIDTH), int(HEIGHT), int(WIDTH), int(HEIGHT)])
	out.append("  <rect width=\"%d\" height=\"%d\" fill=\"%s\"/>" % [int(WIDTH), int(HEIGHT), BACKGROUND])
	out.append("  <g fill=\"none\" stroke=\"%s\" stroke-linecap=\"butt\">" % LINE)

	var horizon := HEIGHT * HORIZON
	var floor_height := HEIGHT - horizon
	var focal_depth := floor_height * NEAR_DEPTH

	for depth: float in CROSS_DEPTHS:
		var y := horizon + focal_depth / depth
		var fraction := clampf((y - horizon) / floor_height, 0.0, 1.0)
		var opacity := 0.03 + 0.30 * pow(fraction, 1.25)
		out.append("    <line x1=\"0\" y1=\"%s\" x2=\"%d\" y2=\"%s\" stroke-width=\"1.2\" stroke-opacity=\"%s\"/>" % [
			_num(y), int(WIDTH), _num(y), _num(opacity),
		])

	for index in range(-HALF_LINES, HALF_LINES + 1):
		var bottom_x := WIDTH * 0.5 + index * BOTTOM_SPACING
		for segment in VERTICAL_SEGMENTS:
			var first := float(segment) / VERTICAL_SEGMENTS
			var second := float(segment + 1) / VERTICAL_SEGMENTS
			var first_y := horizon + floor_height * first
			var second_y := horizon + floor_height * second
			var first_x := lerpf(WIDTH * 0.5, bottom_x, first)
			var second_x := lerpf(WIDTH * 0.5, bottom_x, second)
			var fraction := (first + second) * 0.5
			var opacity := 0.025 + 0.30 * pow(fraction, 1.25)
			out.append("    <line x1=\"%s\" y1=\"%s\" x2=\"%s\" y2=\"%s\" stroke-width=\"1.2\" stroke-opacity=\"%s\"/>" % [
				_num(first_x), _num(first_y), _num(second_x), _num(second_y), _num(opacity),
			])

	out.append("  </g>")
	out.append("</svg>")
	return "\n".join(out) + "\n"


func _num(value: float) -> String:
	return String.num(value, 3)
