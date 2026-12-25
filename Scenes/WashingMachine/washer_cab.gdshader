shader_type spatial;
render_mode cull_back;
#include "washer_smoke.gdshaderinc"
#include "washer_canopy.gdshaderinc"

// One material for every fixed part of the cabinet, so each node costs one draw call.
// COLOR.rgb is the part's sRGB colour, COLOR.a its material id (see tools/build-washer-model.py).
// UV is in metres, UV2 addresses the baked map.

uniform sampler2D artwork : source_color, repeat_disable, filter_linear_mipmap_anisotropic, hint_default_white;
uniform sampler2DArray detail : repeat_enable, filter_linear_mipmap_anisotropic;
uniform sampler2D baked : repeat_disable, filter_linear_mipmap;
// Lights the game controls, 0 is off. x is player 1, y is player 2.
uniform vec2 body_light = vec2(1.0);
uniform vec2 ring_light = vec2(1.0);
uniform vec2 side_light = vec2(1.0);
// Light box: brightness setting, and the sRGB colour of each player's half as the game sends it.
uniform float top_light : hint_range(0.0, 4.0) = 1.0;
uniform vec3 top_color_p1 = vec3(1.0);
uniform vec3 top_color_p2 = vec3(1.0);
// Colour of each ring button's LEDs, sRGB times brightness. Clockwise from the first one right of the top.
// Only the players' own materials get values.
uniform vec3 button_light[8];
// Centre of the control ring in the body mesh. Far away for every other part.
uniform vec3 ring_centre = vec3(0.0, 1000.0, 0.0);

const int ART = 1;
const int SMOKE = 4;
const int MAT = 5;
const int GLOSS_BLACK = 8;
const int LED = 10;
const int CANOPY = 11;
const int LAMP = 14;
const int ART_FRAME = 15;
const vec3 GLOW_COLOR = vec3(0.80, 0.85, 1.0);
// The control ring's mesh is 3 percent smaller than it stands in the cabinet. Its plane leans back 20 degrees.
const float RING_SCALE = 1.03;
const vec3 RING_UP = vec3(0.0, 0.9397, -0.3420);

//                              shell  art   satin powder smoke mat   brush chrome blackgl grille led  canopy gloss rubber lamp  frame
const float ROUGHNESS_OF[16] = {0.27, 0.20, 0.44, 0.56, 0.32, 0.66, 0.36, 0.18, 0.09, 0.50, 0.40, 0.24, 0.17, 0.82, 0.22, 0.38};
const float METALLIC_OF[16] =  {0.0,  0.0,  0.0,  0.0,  0.0,  0.0,  0.65, 0.70, 0.0,  0.20, 0.0,  0.0,  0.0,  0.0,  0.0,  0.0};
const float LAYER_OF[16] =     {0.0,  0.0,  0.0,  0.0,  0.0,  2.0,  1.0,  1.0,  0.0,  3.0,  0.0,  0.0,  0.0,  0.0,  0.0,  0.0};
// Tiles per metre and strength of the fine normal map.
const float TILES_OF[16] =     {2.6,  2.6,  5.0,  9.0,  3.0,  7.0,  5.0,  5.0,  3.0,  23.0, 4.0,  2.6,  3.5,  9.0,  4.0,  6.0};
const float BUMP_OF[16] =      {0.06, 0.05, 0.30, 0.95, 0.03, 0.90, 0.55, 0.12, 0.02, 0.80, 0.0,  0.0,  0.03, 1.0,  0.03, 0.50};

varying flat int id;
varying flat int lamp;
varying vec3 spot;
varying flat float body_level;
varying flat float ring_level;

void vertex() {
	int code = int(COLOR.a * 255.0 + 0.5);
	id = code / 16;
	lamp = code % 16;
	spot = VERTEX;
	body_level = 0.5 * (body_light.x + body_light.y);
	ring_level = 0.5 * (ring_light.x + ring_light.y);
	if (OUTPUT_IS_SRGB) {
		// The levels are LED duty, so linear light, while this renderer takes EMISSION as sRGB.
		body_level = pow(body_level, 0.4545);
		ring_level = pow(ring_level, 0.4545);
	}
}

// Next to a lamp's own light the eye sees less of the room's white on the sheet, least in the colours the lamp lacks.
vec3 room_share(vec3 light, float near) {
	float peak = max(light.r, max(light.g, light.b));
	vec3 missing = 1.0 - light / max(peak, 0.0001);
	return (1.0 - mix(0.66, 0.90, near) * missing * smoothstep(0.0, 0.6, peak)) * (1.0 - 0.15 * min(peak * peak, 1.0));
}

// Folds the ring's plane (metres, right and up) into one eighth of the circle, where the button lies along y.
// Returns the place there and the button's light.
vec2 to_button(vec2 at, bool srgb, out vec3 light) {
	vec2 fold = abs(at);
	bool steep = fold.y > fold.x;
	int quarter = at.x > 0.0 ? (at.y > 0.0 ? 0 : 3) : (at.y > 0.0 ? 7 : 4);
	int button = steep ? quarter : quarter + (quarter == 0 || quarter == 4 ? 1 : -1);
	fold = steep ? fold : fold.yx;
	light = button_light[button];
	// Same flat response to dim values as in washer_button.gdshader, 1.5 is the usual brightness.
	light *= pow(max(max(light.r, max(light.g, light.b)), 0.0001) / 1.5, -0.41);
	if (!srgb) {
		light = pow(light, vec3(2.2));
	}
	// The button lies 22.5 degrees from the axis.
	return vec2(dot(fold, vec2(0.92388, -0.38268)), dot(fold, vec2(0.38268, 0.92388)));
}

// A button's three LEDs sit behind the edge of the shell and show there as one short bar.
// Returns the light, and in a how much it covers.
vec4 button_bar(vec2 at, bool srgb) {
	vec3 light;
	vec2 place = to_button(at, srgb, light);
	vec2 bar = abs(vec2(place.x, length(at) - 0.3670)) - vec2(0.0170, 0.0);
	float away = length(max(bar, 0.0) * vec2(0.62, 1.0));
	float core = exp(-away * away * 9000.0);
	float halo = exp(-away * away * 1700.0);
	float peak = max(light.r, max(light.g, light.b));
	// Above the usual level the bar grows no brighter than the shell can show.
	light /= max(0.70 + 0.30 * peak, 1.0);
	return vec4(mix(light, vec3(peak), 0.20 * core) * (0.20 * core + 0.30 * halo), halo * min(peak, 1.0));
}

// Light that leaves the button's walls and tints the frame and the covers next to it.
vec3 button_spill(vec2 at, bool srgb) {
	vec3 light;
	vec2 place = to_button(at, srgb, light);
	vec2 beside = vec2(abs(place.x) - 0.1290 * place.y, max(place.y - 0.3458, 0.2717 - place.y));
	float away = length(max(beside, 0.0));
	return light * 0.50 * exp(-away * 100.0) * (0.35 + 0.65 * smoothstep(0.270, 0.345, place.y));
}

// One step of an 8 bit display, so wide soft gradients do not show bands.
vec3 dithered(vec3 light, vec2 pixel, bool srgb) {
	float noise = fract(52.9829189 * fract(dot(pixel, vec2(0.06711056, 0.00583715)))) - 0.5;
	return max(light + noise * 0.0043 * (srgb ? vec3(1.0) : 2.0 * sqrt(light)), 0.0);
}

void fragment() {
	// The light box is even plastic: baked shade of the hollow behind it would show as stains.
	vec4 fine = vec4(0.5, 0.5, 0.5, 1.0);
	vec4 bake = vec4(0.0, 0.0, 0.0, 1.0);
	if (id != CANOPY) {
		// Clear plastic and lamps are polished: no grain to read.
		if (id != SMOKE && id != LED) {
			fine = texture(detail, vec3(UV * TILES_OF[id], LAYER_OF[id]));
		}
		bake = texture(baked, UV2);
	}
	vec3 color = id == SMOKE ? SMOKE_COLOR : COLOR.rgb;
	vec3 strips = bake.rgb;
	if (!OUTPUT_IS_SRGB) {
		color = pow(color, vec3(2.2));
		strips *= strips;
	}
	vec3 own = color;
	// Nearly all baked light comes from the tape around the ring.
	strips *= ring_level;
	if (id == ART || id == ART_FRAME) {
		// Fit of the original model's UVs to the flat front, in face metres.
		vec2 art_uv = vec2(0.292446 - 0.673840 * UV.x - 0.000278 * UV.y, 0.524002 - 0.000190 * UV.x - 0.650439 * UV.y);
		color = texture(artwork, art_uv).rgb;
	}
	// The artwork keeps its exact colours; moulded plastic only shows a hint of the grain.
	bool shell = id == 0 || id == ART || id == CANOPY || id == SMOKE || id == GLOSS_BLACK;
	color *= id == ART ? 1.0 : mix(1.0, fine.a, shell ? 0.25 : 1.0);

	// Dust and handling wear settle where little light gets in.
	float dirt = id == ART ? 0.0 : smoothstep(0.75, 0.15, bake.a);
	ALBEDO = color * mix(vec3(1.0), vec3(0.80, 0.77, 0.73), dirt * 0.6);
	bool front = id == 0 || id == ART && COLOR.r > 0.5;
	if (front) {
		// Milky plastic returns less light than white paint, which leaves room for its own glow.
		ALBEDO *= 0.73 * (1.0 - 0.15 * min(body_level * body_level, 1.0));
	}
	METALLIC = METALLIC_OF[id];
	SPECULAR = id == GLOSS_BLACK ? 0.9 : 0.5;
	ROUGHNESS = clamp(ROUGHNESS_OF[id] + (fine.b - 0.5) * (shell ? 0.35 : 0.8) + dirt * (id == GLOSS_BLACK ? 0.0 : 0.18), 0.04, 1.0);
	NORMAL_MAP = vec3(fine.rg, 1.0);
	NORMAL_MAP_DEPTH = BUMP_OF[id];
	AO = bake.a;
	AO_LIGHT_AFFECT = 0.65;

	EMISSION = ALBEDO * strips * 1.4;
	float facing = clamp(dot(NORMAL, VIEW), 0.0, 1.0);
	if (id == GLOSS_BLACK) {
		// Polished sheet: darker head on, with a sheen of the room's light at a flat angle.
		ALBEDO = ALBEDO * 0.8 + 0.35 * pow(1.0 - facing, 3.0);
	}
	if (front) {
		// The tape around the ring shines through as a soft line, the body's tapes fill the whole shell.
		float away = distance(spot, ring_centre) - 0.390;
		float line = 0.36 * exp(-away * away * 2000.0) + 0.16 * exp(-away * away * 160.0);
		float fill = 0.20 / (1.0 + away * away * 30.0) + 0.26;
		// Further out the baked map still holds the light of the four slots, which have no lamp.
		vec3 glow = EMISSION * 0.6 * (1.0 - smoothstep(0.005, 0.025, away)) + GLOW_COLOR * (line * ring_level + fill * body_level);
		if (away < 0.022) {
			vec3 from = spot - ring_centre;
			vec4 bar = button_bar(vec2(from.x, dot(from, RING_UP)), OUTPUT_IS_SRGB);
			// A lamp this close outshines the white around it, so the sheet takes on its colour.
			vec3 tint = mix(vec3(1.0), 0.12 + 0.88 * bar.rgb / max(max(bar.r, max(bar.g, bar.b)), 0.0001), min(1.3 * bar.a, 1.0));
			ALBEDO *= tint;
			glow = glow * tint * (1.0 - 0.55 * bar.a) + bar.rgb;
		}
		EMISSION = dithered(glow, FRAGCOORD.xy, OUTPUT_IS_SRGB);
	} else if (id == SMOKE) {
		// Opaque, but shaded as if the colour lay 2 cm below the clear surface.
		// VIEW belongs to the eye being drawn; CAMERA_POSITION_WORLD is one point for both.
		vec3 ray = normalize((vec4((INV_VIEW_MATRIX * vec4(VIEW, 0.0)).xyz, 0.0) * MODEL_MATRIX).xyz);
		float deep = length(spot.xz - ray.xz / max(ray.y, 0.35) * 0.02);
		float edge = smoke_edge(deep * RING_SCALE);
		// Seams and screw holes are too narrow for the room's light.
		float open = smoothstep(0.05, 0.45, bake.a);
		SPECULAR *= open;
		ALBEDO *= smoke_shade(edge) * mix(0.35, 1.0, open) + 0.08 * smoothstep(0.006, 0.0, abs(deep - 0.300));
		EMISSION = own * GLOW_COLOR * smoke_glow(edge) * ring_level;
		vec2 at = vec2(spot.x, -spot.z) * RING_SCALE;
		EMISSION += button_spill(at, OUTPUT_IS_SRGB);
		if (deep > 0.330) {
			EMISSION += button_bar(at, OUTPUT_IS_SRGB).rgb * 0.8;
		}
		// Reflection of a ceiling light in the rounded outer edge. It slides as the head moves.
		float across = length(spot.xz) - 0.343 + ray.z * 0.012;
		float around = spot.x * 0.5 - spot.z;
		EMISSION += vec3(0.20) * exp(-across * across * 90000.0) * smoothstep(0.05, 0.36, abs(around));
	} else if (id == LED) {
		// The tape lies inside the ring's opening, the four slots outside it are moulded into the shell and have no lamp.
		vec3 from = spot - ring_centre;
		if (length(from) < 0.377) {
			vec4 bar = button_bar(vec2(from.x, dot(from, RING_UP)), OUTPUT_IS_SRGB);
			EMISSION = own * 0.9 * ring_level * (1.0 - 0.85 * bar.a) + bar.rgb;
		} else {
			float away = length(from) - 0.390;
			ALBEDO = vec3(OUTPUT_IS_SRGB ? 0.60 : 0.32) * (1.0 - 0.15 * min(body_level * body_level, 1.0));
			EMISSION = GLOW_COLOR * (0.16 * exp(-away * away * 160.0) * ring_level + (0.20 / (1.0 + away * away * 30.0) + 0.26) * body_level) * 0.9;
		}
	} else if (id == CANOPY) {
		vec3 p1 = top_color_p1;
		vec3 p2 = top_color_p2;
		if (!OUTPUT_IS_SRGB) {
			p1 = pow(p1, vec3(2.2));
			p2 = pow(p2, vec3(2.2));
		}
		float half_of = smoothstep(-0.18, 0.18, spot.x);
		vec3 lamps = mix(p1, p2, half_of);
		float up = dot(spot, PANEL_UP) - PANEL_LOW;
		float depth = dot(spot, PANEL_IN) + PANEL_FACE;
		float away = speaker_distance(vec2(spot.x, up));
		float near = canopy_near(away);
		float level = canopy_level(away);
		// The sheet guides light to its rolled edge, where it leaves again.
		float rim = smoothstep(0.0015, 0.0060, depth);
		level = mix(level, mix(0.88, 0.38, smoothstep(0.03, 0.22, depth)), rim);
		ALBEDO *= mix(room_share(p1 * top_light, near), room_share(p2 * top_light, near), half_of);
		// Bright or seen at a flat angle, the milky filler scatters more white.
		float peak = max(lamps.r, max(lamps.g, lamps.b));
		float white = 0.05 + 0.08 * max(near, rim) + 0.10 * pow(1.0 - facing, 3.0);
		lamps = mix(lamps, vec3(peak), white);
		EMISSION = dithered(lamps * level * top_light, FRAGCOORD.xy, OUTPUT_IS_SRGB);
	} else if (id == LAMP) {
		float level = lamp == 4 ? side_light.x : lamp == 12 ? side_light.y : 0.35;
		EMISSION += own * (0.10 + 0.20 * facing) * level;
	}
}
