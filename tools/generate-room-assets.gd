# Generates the assets of the built-in worlds: textures (Scenes/Worlds/textures/*.png: arcade
# carpet, wall and ceiling panels, floor grid, posters, attract screens) and the mesh of the
# decoration cabinets (Scenes/Worlds/models/upright_cabinet.tres). Everything is drawn here from code (no source images), so the
# output is original XRCade work under the project's licence.
#
# Usage (from the project folder):
#   Godot_v4.8-stable_mono_win64_console.exe --headless --path . --script tools/generate-room-assets.gd
# Then re-import (open the editor, or run --headless --import).
# The output is deterministic: the random generator is seeded.
extends SceneTree

const MODELS := "res://Scenes/Worlds/models/"
const OUT := "res://Scenes/Worlds/textures/"

const PINK := Color(1.0, 0.18, 0.66)
const CYAN := Color(0.1, 0.88, 1.0)
const YELLOW := Color(1.0, 0.84, 0.12)
const PURPLE := Color(0.58, 0.32, 1.0)
const GREEN := Color(0.3, 1.0, 0.45)
const ORANGE := Color(1.0, 0.5, 0.12)

var rng := RandomNumberGenerator.new()


func _initialize() -> void:
	DirAccess.make_dir_recursive_absolute(ProjectSettings.globalize_path(OUT))
	rng.seed = 1979
	carpet()
	wall()
	ceiling()
	grid()
	poster_sun()
	poster_rings()
	poster_invader()
	poster_stripes()
	screen_invaders()
	screen_racer()
	screen_rhythm()
	upright_cabinet()
	print("World assets written to ", ProjectSettings.globalize_path("res://Scenes/Worlds/"))
	quit()


# ---- helpers -----------------------------------------------------------------

func save(img: Image, name: String) -> void:
	var err := img.save_png(OUT + name + ".png")
	if err != OK:
		push_error("Cannot write %s: %s" % [name, error_string(err)])


func new_image(w: int, h: int, col: Color) -> Image:
	var img := Image.create_empty(w, h, false, Image.FORMAT_RGB8)
	img.fill(col)
	return img


## Seamless value noise in 0..1 (FastNoiseLite), as an Image.
func noise_image(w: int, h: int, frequency: float, seed: int) -> Image:
	var n := FastNoiseLite.new()
	n.seed = seed
	n.frequency = frequency
	n.noise_type = FastNoiseLite.TYPE_SIMPLEX_SMOOTH
	n.fractal_octaves = 3
	return n.get_seamless_image(w, h, false, false, 0.1, true)


## Blends col into the pixel with coverage a. wrap: coordinates wrap around (tiling textures).
func plot(img: Image, x: int, y: int, col: Color, a: float, wrap := true) -> void:
	if a <= 0.0:
		return
	var w := img.get_width()
	var h := img.get_height()
	if wrap:
		x = posmod(x, w)
		y = posmod(y, h)
	elif x < 0 or y < 0 or x >= w or y >= h:
		return
	img.set_pixel(x, y, img.get_pixel(x, y).lerp(col, clampf(a, 0.0, 1.0)))


## Draws a shape given by a signed-distance function (distance in pixels, < 0 inside),
## anti-aliased over one pixel, inside the box centre +- radius.
func draw_sdf(img: Image, centre: Vector2, radius: float, col: Color, sdf: Callable, wrap := true, alpha := 1.0) -> void:
	var r := int(ceil(radius)) + 2
	for y in range(int(centre.y) - r, int(centre.y) + r + 1):
		for x in range(int(centre.x) - r, int(centre.x) + r + 1):
			var d: float = sdf.call(Vector2(x + 0.5, y + 0.5) - centre)
			plot(img, x, y, col, (0.5 - d) * alpha, wrap)


func seg_dist(p: Vector2, a: Vector2, b: Vector2) -> float:
	var ab := b - a
	var t := clampf((p - a).dot(ab) / ab.length_squared(), 0.0, 1.0)
	return p.distance_to(a + ab * t)


func polyline_sdf(points: PackedVector2Array, width: float, closed: bool) -> Callable:
	return func(p: Vector2) -> float:
		var d := INF
		var n := points.size()
		for i in range(n - 1 if not closed else n):
			d = minf(d, seg_dist(p, points[i], points[(i + 1) % n]))
		return d - width * 0.5


func ring_sdf(r: float, width: float) -> Callable:
	return func(p: Vector2) -> float: return absf(p.length() - r) - width * 0.5


func disc_sdf(r: float) -> Callable:
	return func(p: Vector2) -> float: return p.length() - r


func rect_sdf(half: Vector2) -> Callable:
	return func(p: Vector2) -> float:
		var q := p.abs() - half
		return Vector2(maxf(q.x, 0.0), maxf(q.y, 0.0)).length() + minf(maxf(q.x, q.y), 0.0)


func fill_rect(img: Image, x0: int, y0: int, w: int, h: int, col: Color, a := 1.0) -> void:
	for y in range(y0, y0 + h):
		for x in range(x0, x0 + w):
			plot(img, x, y, col, a, false)


func vertical_gradient(img: Image, top: Color, bottom: Color, y0 := 0, y1 := -1) -> void:
	if y1 < 0:
		y1 = img.get_height()
	for y in range(y0, y1):
		var c := top.lerp(bottom, float(y - y0) / maxf(1.0, y1 - y0 - 1))
		for x in img.get_width():
			img.set_pixel(x, y, c)


## A random left-right symmetric pixel sprite (classic "space invader"), cells x cells.
func random_sprite(cells: int) -> Array:
	var rows := []
	var half := (cells + 1) / 2
	for y in cells:
		var row := []
		row.resize(cells)
		for x in half:
			var on := rng.randf() < 0.55
			row[x] = on
			row[cells - 1 - x] = on
		rows.append(row)
	return rows


func draw_sprite(img: Image, sprite: Array, x0: int, y0: int, px: int, col: Color) -> void:
	for y in sprite.size():
		for x in sprite[y].size():
			if sprite[y][x]:
				fill_rect(img, x0 + x * px, y0 + y * px, px, px, col)


# ---- tiling surfaces -----------------------------------------------------------

## Arcade carpet: dark blue-purple fibres with scattered neon rings, triangles, squiggles and dots.
## 512 px; the world tiles it every 1.6 m.
func carpet() -> void:
	var s := 512
	var img := new_image(s, s, Color.BLACK)
	var fibre := noise_image(s, s, 0.09, 7)
	var blotch := noise_image(s, s, 0.012, 8)
	var base := Color(0.055, 0.04, 0.12)
	for y in s:
		for x in s:
			var f := fibre.get_pixel(x, y).r
			var b := blotch.get_pixel(x, y).r
			img.set_pixel(x, y, base * (0.75 + 0.45 * f + 0.2 * b))

	var palette := [PINK, CYAN, YELLOW, PURPLE, GREEN]
	var placed: Array[Vector2] = []
	var tries := 0
	while placed.size() < 52 and tries < 4000:
		tries += 1
		var c := Vector2(rng.randf() * s, rng.randf() * s)
		var ok := true
		for q in placed:
			var d := (c - q).abs()
			d = Vector2(minf(d.x, s - d.x), minf(d.y, s - d.y))
			if d.length() < 58.0:
				ok = false
				break
		if not ok:
			continue
		placed.append(c)
		var col: Color = palette[placed.size() % palette.size()] * 0.92
		match placed.size() % 4:
			0:
				draw_sdf(img, c, 24, col, ring_sdf(rng.randf_range(12, 19), 4.0))
			1:
				var r := rng.randf_range(16, 23)
				var a0 := rng.randf() * TAU
				var tri := PackedVector2Array()
				for i in 3:
					tri.append(Vector2.from_angle(a0 + i * TAU / 3) * r)
				draw_sdf(img, c, r + 3, col, polyline_sdf(tri, 4.0, true))
			2:
				var ang := rng.randf() * PI
				var dir := Vector2.from_angle(ang)
				var nrm := dir.orthogonal()
				var pts := PackedVector2Array()
				for i in 25:
					var t := (i / 24.0 - 0.5) * 56.0
					pts.append(dir * t + nrm * sin(t * 0.22) * 7.0)
				draw_sdf(img, c, 36, col, polyline_sdf(pts, 4.0, false))
			3:
				var half := Vector2(rng.randf_range(6, 10), rng.randf_range(6, 10))
				draw_sdf(img, c, 14, col, rect_sdf(half))
	# Confetti dots in the gaps.
	for i in 140:
		var c := Vector2(rng.randf() * s, rng.randf() * s)
		var col: Color = palette[i % palette.size()] * 0.75
		draw_sdf(img, c, 4, col, disc_sdf(rng.randf_range(1.6, 2.6)))
	save(img, "carpet")


## Dark acoustic wall panels, 1 m wide: 512 px = 2 m x 3.2 m (one wall height).
## Lower 0.9 m is a darker fluted wainscot; ambient occlusion is baked in at floor and ceiling.
func wall() -> void:
	var w := 512
	var h := 512
	var img := new_image(w, h, Color.BLACK)
	var n := noise_image(w, h, 0.05, 21)
	var upper := Color(0.19, 0.155, 0.27)
	var lower := Color(0.095, 0.085, 0.14)
	var wainscot_y := int(h * (1.0 - 0.9 / 3.2))
	for y in h:
		var v := float(y) / (h - 1)
		# Baked AO: darker into the floor and ceiling corners.
		var ao := smoothstep(0.0, 0.08, v) * (0.55 + 0.45 * smoothstep(1.0, 0.9, v))
		for x in w:
			var col := upper if y < wainscot_y else lower
			col = col * (0.9 + 0.2 * n.get_pixel(x, y).r)
			if y >= wainscot_y and (x % 32) < 3:
				col = col * 0.6   # flutes
			var px := x % 256
			if px < 3 or px > 253:
				col = col * 0.45  # panel seams every metre
			elif px == 3:
				col = col * 1.4
			if absi(y - wainscot_y) < 4:
				col = Color(0.16, 0.14, 0.2) * (0.5 if y < wainscot_y else 0.8)  # rail
			img.set_pixel(x, y, col * ao)
	save(img, "wall")


## Ceiling tiles: 2 x 2 tiles of 0.6 m, speckled, with a grid between them.
func ceiling() -> void:
	var s := 256
	var img := new_image(s, s, Color.BLACK)
	var n := noise_image(s, s, 0.35, 31)
	for y in s:
		for x in s:
			var col := Color(0.2, 0.19, 0.23) * (0.75 + 0.4 * n.get_pixel(x, y).r)
			if x % 128 < 3 or y % 128 < 3:
				col = Color(0.08, 0.08, 0.09)
			img.set_pixel(x, y, col)
	save(img, "ceiling")


## Neon floor grid for the "Midnight grid" world: one 2 m cell with quarter lines.
func grid() -> void:
	var s := 256
	var img := new_image(s, s, Color(0.012, 0.016, 0.035))
	for y in s:
		for x in s:
			var dx := mini(x % 64, 64 - x % 64)
			var dy := mini(y % 64, 64 - y % 64)
			var major := minf(mini(x, s - x), mini(y, s - y))
			var c := img.get_pixel(x, y)
			c = c.lerp(Color(0.1, 0.25, 0.45), clampf(1.5 - minf(dx, dy), 0.0, 1.0) * 0.5)
			c = c.lerp(CYAN, clampf(2.5 - major, 0.0, 1.0))
			img.set_pixel(x, y, c)
	save(img, "grid")


# ---- posters (256 x 384) ---------------------------------------------------------

func poster_sun() -> void:
	var img := new_image(256, 384, Color.BLACK)
	vertical_gradient(img, Color(0.12, 0.02, 0.25), Color(0.85, 0.2, 0.45), 0, 240)
	vertical_gradient(img, Color(0.08, 0.0, 0.15), Color(0.02, 0.0, 0.06), 240, 384)
	var sun := Vector2(128, 200)
	for y in range(110, 240):
		for x in range(38, 218):
			var d := Vector2(x, y).distance_to(sun)
			if d < 88 and not (y > 175 and (y / 7) % 2 == 0):
				plot(img, x, y, YELLOW.lerp(PINK, (y - 112) / 128.0), clampf(88 - d, 0, 1), false)
	# Perspective grid on the ground.
	for i in range(-8, 9):
		var pts := PackedVector2Array([Vector2(128 + i * 6, 240), Vector2(128 + i * 60, 384)])
		draw_sdf(img, Vector2(128, 312), 220, Color(1, 0.3, 0.8), polyline_sdf(_offset(pts, Vector2(-128, -312)), 1.5, false), false)
	for k in 9:
		var y := 240 + int(pow(k / 8.0, 2.0) * 144)
		fill_rect(img, 0, y, 256, 2, Color(1, 0.3, 0.8), 0.9)
	_border(img, PINK)
	save(img, "poster_sun")


func poster_rings() -> void:
	var img := new_image(256, 384, Color(0.02, 0.04, 0.12))
	var cols := [CYAN, PINK, YELLOW, PURPLE]
	for i in 9:
		draw_sdf(img, Vector2(128, 170), 120, cols[i % 4], ring_sdf(14 + i * 12, 5.0), false)
	for i in 5:
		draw_sdf(img, Vector2(60 + i * 34, 330), 14, cols[(i + 1) % 4], disc_sdf(10), false)
	_border(img, CYAN)
	save(img, "poster_rings")


func poster_invader() -> void:
	var img := new_image(256, 384, Color(0.35, 0.02, 0.3))
	vertical_gradient(img, Color(0.45, 0.03, 0.35), Color(0.1, 0.0, 0.2))
	var sprite := [
		[0,1,0,0,0,0,0,0,0,1,0],
		[1,1,1,0,0,0,0,0,1,1,1],
		[1,1,1,1,1,1,1,1,1,1,1],
		[1,0,0,1,1,1,1,1,0,0,1],
		[1,0,1,1,1,0,1,1,0,1,1],
		[1,1,1,1,0,0,0,1,1,1,1],
		[0,1,1,1,1,1,1,1,1,1,0],
		[0,0,1,0,1,0,1,0,1,0,0],
	]
	draw_sprite(img, sprite, 29, 120, 18, YELLOW)
	for i in 6:
		draw_sprite(img, random_sprite(5), 18 + i * 38, 310, 5, [CYAN, GREEN, PINK][i % 3])
	_border(img, YELLOW)
	save(img, "poster_invader")


func poster_stripes() -> void:
	var img := new_image(256, 384, Color(0.03, 0.02, 0.05))
	var cols := [PINK, ORANGE, YELLOW, GREEN, CYAN, PURPLE]
	for i in cols.size():
		var pts := PackedVector2Array([Vector2(-60, 360 - i * 22), Vector2(320, 60 - i * 22)])
		draw_sdf(img, Vector2(128, 192), 260, cols[i], polyline_sdf(_offset(pts, Vector2(-128, -192)), 14.0, false), false)
	draw_sdf(img, Vector2(190, 90), 40, Color(1, 1, 1), ring_sdf(30, 6), false)
	_border(img, ORANGE)
	save(img, "poster_stripes")


func _offset(pts: PackedVector2Array, by: Vector2) -> PackedVector2Array:
	var out := PackedVector2Array()
	for p in pts:
		out.append(p + by)
	return out


func _border(img: Image, col: Color) -> void:
	var w := img.get_width()
	var h := img.get_height()
	fill_rect(img, 0, 0, w, 6, col)
	fill_rect(img, 0, h - 6, w, 6, col)
	fill_rect(img, 0, 0, 6, h, col)
	fill_rect(img, w - 6, 0, 6, h, col)


# ---- attract screens of the decoration cabinets (256 x 192) ----------------------------

func screen_invaders() -> void:
	var img := new_image(256, 192, Color(0.01, 0.01, 0.04))
	var cols := [PINK, CYAN, GREEN, YELLOW]
	for row in 4:
		var sprite := random_sprite(7)
		for col in 7:
			draw_sprite(img, sprite, 22 + col * 31, 26 + row * 24, 3, cols[row])
	draw_sprite(img, [[0,0,1,0,0],[0,1,1,1,0],[1,1,1,1,1]], 118, 168, 4, GREEN)
	fill_rect(img, 0, 184, 256, 2, GREEN, 0.8)
	for i in 30:
		plot(img, rng.randi() % 256, rng.randi() % 150, Color.WHITE, 0.8, false)
	save(img, "screen_invaders")


func screen_racer() -> void:
	var img := new_image(256, 192, Color.BLACK)
	vertical_gradient(img, Color(0.1, 0.05, 0.3), Color(1.0, 0.45, 0.3), 0, 90)
	vertical_gradient(img, Color(0.15, 0.3, 0.12), Color(0.05, 0.15, 0.05), 90, 192)
	draw_sdf(img, Vector2(128, 90), 34, YELLOW, disc_sdf(30), false)
	fill_rect(img, 0, 90, 256, 102, Color(0.1, 0.25, 0.1))
	for y in range(90, 192):
		var t := (y - 90) / 102.0
		var half := 6 + t * 120
		for x in range(int(128 - half), int(128 + half)):
			var col := Color(0.18, 0.18, 0.22)
			if absf(x - 128) > half - 4 - t * 8:
				col = Color(1, 1, 1) if int(pow(t, 0.4) * 30) % 2 == 0 else Color(1, 0.15, 0.2)
			elif absf(x - 128) < 1 + t * 3 and int(pow(t, 0.5) * 20) % 2 == 0:
				col = Color(0.95, 0.9, 0.5)
			img.set_pixel(clampi(x, 0, 255), y, col)
	fill_rect(img, 108, 150, 40, 18, PINK)
	fill_rect(img, 112, 144, 32, 8, Color(0.9, 0.3, 0.6))
	save(img, "screen_racer")


func screen_rhythm() -> void:
	var img := new_image(256, 192, Color(0.04, 0.0, 0.08))
	var cols := [PINK, CYAN, YELLOW, GREEN]
	for lane in 4:
		var x0 := 48 + lane * 42
		fill_rect(img, x0, 0, 38, 192, Color(0.1, 0.05, 0.18))
		for k in 3:
			var y := rng.randi_range(0, 140)
			fill_rect(img, x0 + 3, y, 32, 9, cols[lane])
	fill_rect(img, 44, 160, 172, 4, Color(1, 1, 1))
	for i in 12:
		fill_rect(img, 6, 180 - i * 14, 26, 10, cols[i % 4], 0.3 + 0.05 * i)
		fill_rect(img, 226, 180 - i * 14, 26, 10, cols[(i + 2) % 4], 0.3 + 0.05 * i)
	save(img, "screen_rhythm")


# ---- decoration cabinet -------------------------------------------------------------------

## Generic upright arcade cabinet, 0.76 x 1.88 x 0.88 m, standing on the origin and facing +Z.
## Surfaces, in order (each takes its own material): body, sides, trim, screen, marquee, controls.
## Vertex colours hold baked ambient occlusion (body, sides) and the button colours (controls).
func upright_cabinet() -> void:
	DirAccess.make_dir_recursive_absolute(ProjectSettings.globalize_path(MODELS))
	# Front/top/back outline between the side panels, as (z, y), and the slightly larger side panel.
	var inner := PackedVector2Array([
		Vector2(0.22, 0.0), Vector2(0.22, 0.1), Vector2(0.28, 0.1), Vector2(0.28, 0.76),
		Vector2(0.42, 0.82), Vector2(0.42, 0.92), Vector2(0.14, 1.02), Vector2(0.02, 1.54),
		Vector2(0.29, 1.62), Vector2(0.29, 1.85), Vector2(-0.4, 1.85), Vector2(-0.4, 0.0),
	])
	var side := PackedVector2Array([
		Vector2(0.31, 0.0), Vector2(0.31, 0.74), Vector2(0.46, 0.8), Vector2(0.46, 0.96),
		Vector2(0.2, 1.06), Vector2(0.16, 1.5), Vector2(0.33, 1.6), Vector2(0.33, 1.88),
		Vector2(-0.42, 1.88), Vector2(-0.42, 0.0),
	])
	const HALF := 0.355   # inner half width
	const SLAB := 0.025   # side panel thickness
	var mesh := ArrayMesh.new()

	var body := _tool()
	for i in inner.size() - 1:
		if i == 6 or i == 8:
			continue  # screen and marquee are their own surfaces
		_strip(body, inner[i], inner[i + 1], -HALF, HALF, true)
	_commit(mesh, body, "body")

	var sides := _tool()
	var tris := Geometry2D.triangulate_polygon(side)
	for sgn in [-1.0, 1.0]:
		for face in [[HALF + SLAB, sgn], [HALF, -sgn]]:
			for i in range(0, tris.size(), 3):
				var t := [side[tris[i]], side[tris[i + 1]], side[tris[i + 2]]]
				_triangle(sides, t.map(func(p: Vector2) -> Vector3: return Vector3(sgn * face[0], p.y, p.x)),
					Vector3(face[1], 0, 0), t.map(func(p: Vector2) -> Vector2: return Vector2((p.x + 0.42) / 0.88, 1.0 - p.y / 1.88)))
	_commit(mesh, sides, "sides")

	var trim := _tool()
	for sgn in [-1.0, 1.0]:
		for i in side.size() - 1:
			_strip(trim, side[i], side[i + 1], sgn * (HALF + SLAB * 0.5) - SLAB * 0.5, sgn * (HALF + SLAB * 0.5) + SLAB * 0.5, false)
	_commit(mesh, trim, "trim")

	var screen := _tool()
	_strip(screen, inner[6], inner[7], -HALF, HALF, false)
	_commit(mesh, screen, "screen")
	var marquee := _tool()
	_strip(marquee, inner[8], inner[9], -HALF, HALF, false)
	_commit(mesh, marquee, "marquee")

	# Joystick and buttons on the sloped control panel.
	var controls := _tool()
	var slope := (inner[5] - inner[6]).normalized()
	var up := Vector3(0, slope.x, -slope.y)
	var at := func(x: float, t: float) -> Vector3:
		var p := inner[6].lerp(inner[5], t)
		return Vector3(x, p.y, p.x)
	_cylinder(controls, at.call(-0.2, 0.55), up, 0.035, 0.006, Color(0.03, 0.03, 0.03))
	_cylinder(controls, at.call(-0.2, 0.55), up, 0.007, 0.07, Color(0.5, 0.5, 0.55))
	_cylinder(controls, at.call(-0.2, 0.55) + up * 0.06, up, 0.02, 0.03, Color(0.9, 0.05, 0.08))
	var cols := [PINK, YELLOW, CYAN, GREEN, ORANGE, PURPLE]
	for i in 6:
		_cylinder(controls, at.call(0.05 + (i % 3) * 0.075, 0.4 + 0.27 * (i / 3)), up, 0.022, 0.012, cols[i])
	_commit(mesh, controls, "controls")

	var err := ResourceSaver.save(mesh, MODELS + "upright_cabinet.tres")
	if err != OK:
		push_error("Cannot write the cabinet mesh: " + error_string(err))


func _tool() -> SurfaceTool:
	var st := SurfaceTool.new()
	st.begin(Mesh.PRIMITIVE_TRIANGLES)
	return st


func _commit(mesh: ArrayMesh, st: SurfaceTool, name: String) -> void:
	st.index()
	st.commit(mesh)
	mesh.surface_set_name(mesh.get_surface_count() - 1, name)


## Baked occlusion: darker near the floor.
func _ao(y: float) -> Color:
	var v := 0.35 + 0.65 * smoothstep(0.0, 0.7, y)
	return Color(v, v, v)


## Adds a triangle, wound so that it faces along normal (Godot: clockwise front faces).
func _triangle(st: SurfaceTool, p: Array, normal: Vector3, uv: Array, col := Color(-1, 0, 0)) -> void:
	var order := [0, 1, 2]
	if (p[1] - p[0]).cross(p[2] - p[0]).dot(normal) > 0.0:
		order = [0, 2, 1]
	for i in order:
		st.set_normal(normal)
		st.set_uv(uv[i])
		st.set_color(col if col.r >= 0.0 else _ao(p[i].y))
		st.add_vertex(p[i])


## Quad from x0 to x1 along the outline segment a-b (z, y); outlines run with the outside on their right.
func _strip(st: SurfaceTool, a: Vector2, b: Vector2, x0: float, x1: float, ao: bool) -> void:
	var d := (b - a).normalized()
	var normal := Vector3(0, -d.x, d.y)
	var p := [Vector3(x0, a.y, a.x), Vector3(x1, a.y, a.x), Vector3(x1, b.y, b.x), Vector3(x0, b.y, b.x)]
	var uv := [Vector2(0, 1), Vector2(1, 1), Vector2(1, 0), Vector2(0, 0)]
	var col := Color(-1, 0, 0) if ao else Color.WHITE
	_triangle(st, [p[0], p[1], p[2]], normal, [uv[0], uv[1], uv[2]], col)
	_triangle(st, [p[0], p[2], p[3]], normal, [uv[0], uv[2], uv[3]], col)


func _cylinder(st: SurfaceTool, base: Vector3, up: Vector3, r: float, h: float, col: Color) -> void:
	const N := 12
	var u := Vector3.RIGHT
	var w := up.cross(u)
	var uv := [Vector2.ZERO, Vector2.ZERO, Vector2.ZERO]
	for i in N:
		var d0 := u * cos(i * TAU / N) + w * sin(i * TAU / N)
		var d1 := u * cos((i + 1) * TAU / N) + w * sin((i + 1) * TAU / N)
		var a := base + d0 * r
		var b := base + d1 * r
		var n := (d0 + d1).normalized()
		_triangle(st, [a, b, b + up * h], n, uv, col)
		_triangle(st, [a, b + up * h, a + up * h], n, uv, col)
		_triangle(st, [base + up * h, a + up * h, b + up * h], up, uv, col)
