shader_type spatial;
render_mode blend_premul_alpha, cull_back, depth_draw_never, specular_disabled;
// Touch panels over the LED cells: smoked gloss plastic with a faint printed sensor pattern. The LEDs
// shine through the pattern, the reflections lie on top of both.

#include "ring_mirror.gdshaderinc"

uniform sampler2D pattern : source_color, filter_linear_mipmap_anisotropic, repeat_disable;
uniform float density : hint_range(0.0, 1.0) = 0.36;
uniform float gloss_roughness : hint_range(0.0, 1.0) = 0.16;

const float COLUMN = TAU / 60.0; // one cell
const float PANEL = 5.0;         // cells per panel

float random(float seed) {
	return fract(sin(seed * 12.9898) * 43758.5453) * 2.0 - 1.0;
}

void fragment() {
	vec4 print_layer = texture(pattern, UV);
	mat3 to_ring = mat3(ring_from_world) * mat3(INV_VIEW_MATRIX);
	vec3 at = (ring_from_world * INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz;
	// A panel is bent from narrow flat strips, one per column of cells, none perfectly in line with the
	// next: its reflection breaks from strip to strip. Not taken from the mesh, whose edges lie elsewhere.
	float turn = atan(at.x, at.y) / COLUMN;
	float strip = floor(turn);
	float middle = (strip + 0.5 + 0.10 * random(strip) + 0.12 * random(floor(strip / PANEL) + 90.0)) * COLUMN;
	vec2 outwards = vec2(sin(middle), cos(middle));
	at.xy = normalize(at.xy) * (RING_INNER + RING_SLOPE * (at.z - RING_NEAR));
	vec3 normal = normalize(vec3(-outwards, RING_SLOPE + 0.012 * random(strip + 40.0)));
	float along = fract(turn);
	float wide = fwidth(turn);
	wide = wide > 0.5 ? 0.0 : wide;
	float crease = 1.0 - smoothstep(0.010, 0.022 + wide, min(along, 1.0 - along));

	vec3 direction = reflect(-(to_ring * VIEW), normal);
	vec3 room_light = room_radiance(normalize(normal * to_ring), VIEW, gloss_roughness, 1.0, INV_VIEW_MATRIX).rgb;
	vec3 light = mirrored(at, direction, room_light, gloss_roughness * 0.6);
	float share = mirror_share(dot(normal, to_ring * VIEW), 0.045) * (1.0 - 0.5 * crease);
	light *= share;

	// What is mirrored does not come through, so a flat view shows the reflection instead of both added up.
	float printed = max(print_layer.a * density, crease * 0.30);
	ALPHA = 1.0 - (1.0 - printed) * (1.0 - share);
	ALBEDO = print_layer.rgb * printed;
	SPECULAR = 0.6;
	ROUGHNESS = gloss_roughness;
	RADIANCE = vec4(light, 1.0);
}
