shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled;

uniform mat4 opening_from_world = mat4(1.0);
uniform sampler2D atlas : filter_linear, repeat_disable, hint_default_transparent;
uniform vec2 uv_scale = vec2(1.0, 1.0);
uniform vec2 uv_offset = vec2(0.0, 0.0);
// xy: texture U/V change per opening metre along x, zw: along y.
uniform vec4 uv_per_metre = vec4(1.0, 0.0, 0.0, 1.0);
// Part of the window the atlas covers: offset and size in window UV.
uniform vec4 atlas_area = vec4(0.0, 0.0, 1.0, 1.0);
// Part of the window that belongs to this screen: the other half is another player's.
uniform vec4 region = vec4(0.0, 0.0, 1.0, 1.0);
uniform int layer_count : hint_range(0, 16) = 0;
uniform int layer_columns : hint_range(1, 16) = 1;
uniform vec2 tile_size = vec2(1.0, 1.0);
uniform float layer_depths[16];
uniform float total_depth = 0.15;
uniform float max_shift = 0.12;
uniform float ideal_distance = 0.55;
uniform vec3 emission_color : source_color = vec3(1.0);
uniform float emission_energy = 1.0;
// 0 adds the emission colour, 1 multiplies it, like the material it covers.
uniform int emission_operator = 0;

const int MAX_LAYERS = 16;

vec3 srgb_to_linear(vec3 c) {
	return mix(c / 12.92, pow((c + vec3(0.055)) / 1.055, vec3(2.4)), step(vec3(0.04045), c));
}

// One tile of the atlas, from and to are this screen's part of it. Outside of it layer 0 is mirrored and the others
// are empty. The half texel keeps the filter from reading the next tile.
vec4 tile_at(vec2 area_uv, vec2 from, vec2 to, int layer) {
	if (layer > 0 && (any(lessThan(area_uv, from)) || any(greaterThan(area_uv, to))))
		return vec4(0.0);
	area_uv = to - abs(to - from - abs(area_uv - from));
	vec2 texel = clamp(area_uv * tile_size, from * tile_size + 0.5, to * tile_size - 0.5);
	vec2 origin = vec2(float(layer % layer_columns), float(layer / layer_columns)) * tile_size;
	return textureLod(atlas, (origin + texel) / vec2(textureSize(atlas, 0)), 0.0);
}

void fragment() {
	vec3 world = (INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz;
	vec3 local = (opening_from_world * vec4(world, 1.0)).xyz;
	vec2 p = local.xy;
	vec2 base_uv = UV * uv_scale + uv_offset;

	vec3 eye = (opening_from_world * (INV_VIEW_MATRIX * vec4(EYE_OFFSET, 1.0))).xyz;
	vec2 s = (p - eye.xy) * ideal_distance / max(eye.z, 1e-4) - p;
	// The background moves the most.
	float wanted = length(s) * total_depth / max(total_depth + ideal_distance, 1e-6);
	float limit = max(max_shift, 0.0);
	if (wanted > limit)
		s *= limit / wanted;

	vec2 from = clamp((region.xy - atlas_area.xy) / max(atlas_area.zw, vec2(1e-6)), vec2(0.0), vec2(1.0));
	vec2 to = clamp((region.xy + region.zw - atlas_area.xy) / max(atlas_area.zw, vec2(1e-6)), vec2(0.0), vec2(1.0));

	// Back to front: layer 0 is the background, the last layer lies on the glass.
	vec3 colour = vec3(0.0);
	for (int k = 0; k < MAX_LAYERS; k++) {
		if (k >= layer_count)
			break;
		float t = total_depth * layer_depths[k];
		float w = t / max(t + ideal_distance, 1e-6);
		vec2 reached = w * s;
		vec2 window_uv = base_uv + reached.x * uv_per_metre.xy + reached.y * uv_per_metre.zw;
		vec2 area_uv = (window_uv - atlas_area.xy) / max(atlas_area.zw, vec2(1e-6));
		vec4 texel = tile_at(area_uv, from, to, k);
		colour = texel.rgb + colour * (1.0 - texel.a);
	}

	// Compatibility shades in display colours, the other renderers in linear light.
	vec3 emission = OUTPUT_IS_SRGB ? colour : srgb_to_linear(colour);
	if (emission_operator == 1)
		emission *= emission_color;
	else
		emission += emission_color;
	ALBEDO = emission * emission_energy;
	ALPHA = 1.0;
}
