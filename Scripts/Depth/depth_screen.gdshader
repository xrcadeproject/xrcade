shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled;

uniform mat4 opening_from_world = mat4(1.0);
uniform sampler2D picture : source_color, filter_linear, repeat_disable, hint_default_black;
uniform sampler2D depth_texture : filter_nearest, repeat_disable, hint_default_black;
uniform vec2 uv_scale = vec2(1.0, 1.0);
uniform vec2 uv_offset = vec2(0.0, 0.0);
// xy: texture U/V change per opening metre along x, zw: along y.
uniform vec4 uv_per_metre = vec4(1.0, 0.0, 0.0, 1.0);
uniform vec3 emission_color : source_color = vec3(1.0);
uniform float emission_energy = 1.0;
// 0 adds the emission colour, 1 multiplies it, like the material it covers.
uniform int emission_operator = 0;
uniform float ideal_distance = 0.55;
uniform float opening_radius = 0.28;
uniform int mode : hint_range(0, 2) = 1;
uniform float strength : hint_range(0.0, 1.5) = 1.0;
uniform float convergence : hint_range(0.0, 0.3) = 0.0;
uniform float max_shift = 0.12;
uniform float max_w = 0.85;
uniform float rim_nearness = 1.0;
// The game's 3D view may fill only a part of its window: scale and offset from the picture's place to the depth's.
uniform vec4 depth_place = vec4(1.0, 1.0, 0.0, 0.0);

const int MIN_STEPS = 24;
const int MAX_STEPS = 72;
// A thin note is a few depth texels wide, a longer step jumps over parts of it.
const float STEP_TEXELS = 2.0;
// A tunnel of the game, measured: its walls meet at this share of the way to infinity.
const float TUNNEL_END = 0.82;
// How steep the wall is that keeps the game's backdrop inside the opening.
const float WALL = 4.0;
// A ray further behind a surface than it moves in this many steps passed a note's edge and did not meet it.
const float CROSSING_STEPS = 3.0;
const int REFINE_STEPS = 5;

vec2 picture_uv(vec2 q, vec2 p, vec2 base_uv) {
	vec2 delta = q - p;
	return clamp(base_uv + delta.x * uv_per_metre.xy + delta.y * uv_per_metre.zw, vec2(0.0), vec2(1.0));
}

float nearness_at(vec2 uv) {
	ivec2 size = textureSize(depth_texture, 0);
	if (size.x <= 0 || size.y <= 0)
		return 0.0;
	ivec2 texel = clamp(ivec2(floor(uv * vec2(size))), ivec2(0), size - ivec2(1));
	vec3 packed = texelFetch(depth_texture, texel, 0).rgb;
	return dot(packed, vec3(65536.0, 256.0, 1.0)) * (255.0 / 16777215.0);
}

float height_at(vec2 q, vec2 p, vec2 base_uv) {
	float inward = 1.0 - length(q) / max(opening_radius, 1e-6);
	float raw;
	if (mode == 2) {
		if (rim_nearness <= 0.0)
			return 0.0;
		raw = min(1.0 - nearness_at(picture_uv(q, p, base_uv) * depth_place.xy + depth_place.zw) / rim_nearness, WALL * inward);
	} else {
		raw = TUNNEL_END * inward;
	}
	return clamp(convergence + strength * raw, 0.0, max_w);
}

void fragment() {
	vec3 world = (INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz;
	vec3 local = (opening_from_world * vec4(world, 1.0)).xyz;
	vec2 p = local.xy;
	vec2 base_uv = UV * uv_scale + uv_offset;

	vec3 eye = (opening_from_world * (INV_VIEW_MATRIX * vec4(EYE_OFFSET, 1.0))).xyz;
	vec2 s = (p - eye.xy) * ideal_distance / max(eye.z, 1e-4) - p;
	float wanted = length(s) * max_w;
	float limit = max(max_shift, 0.0);
	if (wanted > 0.0 && wanted > limit)
		s *= limit / wanted;

	vec2 shift_uv = max_w * (s.x * uv_per_metre.xy + s.y * uv_per_metre.zw) * depth_place.xy;
	float shift_texels = mode == 2 ? length(shift_uv * vec2(textureSize(depth_texture, 0))) : 0.0;
	int steps = clamp(int(ceil(shift_texels / STEP_TEXELS)), MIN_STEPS, MAX_STEPS);

	float crossing = CROSSING_STEPS * max_w / float(steps);

	// Notes are thin: a ray that comes out far behind one goes on and meets what is behind it.
	float w = 0.0;
	float before = 0.0;
	float seen = 0.0;
	bool found = false;
	bool covered = false;
	for (int i = 0; i <= steps; i++) {
		w = max_w * float(i) / float(steps);
		float behind = w - height_at(p + w * s, p, base_uv);
		if (behind >= 0.0 && behind < crossing && !covered) {
			found = true;
			break;
		}
		covered = behind >= crossing;
		if (!covered)
			seen = w;
		before = w;
	}
	if (found) {
		for (int i = 0; i < REFINE_STEPS; i++) {
			float middle = 0.5 * (before + w);
			if (middle >= height_at(p + middle * s, p, base_uv))
				w = middle;
			else
				before = middle;
		}
	} else {
		// What the game did not draw because a note hides it: the last place that could be seen.
		w = seen;
	}

	vec2 hit = picture_uv(p + w * s, p, base_uv);
	vec2 place = length(p) > opening_radius ? base_uv : hit;
	vec3 emission = texture(picture, place).rgb;
	if (emission_operator == 1)
		emission *= emission_color;
	else
		emission += emission_color;
	ALBEDO = emission * emission_energy;
	ALPHA = 1.0;
}
