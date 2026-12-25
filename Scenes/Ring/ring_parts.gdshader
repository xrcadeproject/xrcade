shader_type spatial;
// All added hardware and the ring shell: colour and baked AO per vertex, surface from one trim sheet.
// Vertex alpha 0 marks a light strip.

#include "ring_mirror.gdshaderinc"

uniform sampler2D surface_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_enable;
uniform sampler2D orm : hint_default_white, filter_linear_mipmap_anisotropic, repeat_enable; // cavity, roughness, metallic
uniform float strip_energy = 1.4;

void fragment() {
	vec3 surface = texture(orm, UV).rgb;
	vec2 bump = texture(surface_normal, UV).rg * 2.0 - 1.0;
	vec3 at = (ring_from_world * INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz;
	// The white shell of the ring is polished; everything else keeps the roughness of its strip.
	float around = length(at.xy);
	float rim = smoothstep(0.55, 0.75, min(COLOR.r, min(COLOR.g, COLOR.b))) * (1.0 - surface.b)
			* step(0.40, around) * step(around, 0.505) * step(0.10, at.z);
	float roughness = surface.g * mix(1.0, 0.45, rim);
	// Less even light from everywhere, more from what the polish mirrors.
	ALBEDO = COLOR.rgb * surface.r * mix(1.0, 0.78, rim);
	bump *= mix(1.0, 0.25, rim);
	NORMAL_MAP = vec3(bump * 0.5 + 0.5, 1.0);
	ROUGHNESS = roughness;
	METALLIC = surface.b;
	SPECULAR = mix(0.5, 1.0, rim);
	vec3 normal = normalize(NORMAL + TANGENT * bump.x + BINORMAL * bump.y);
	vec3 light = room_radiance(normal, VIEW, roughness, 1.0, INV_VIEW_MATRIX).rgb;
	EMISSION = COLOR.rgb * (1.0 - COLOR.a) * strip_energy;
	if (rim > 0.0) {
		// The picture of the room ends at white, its lamps are brighter than that.
		light *= 1.0 + 7.0 * max(light.r, max(light.g, light.b));
		mat3 to_ring = mat3(ring_from_world) * mat3(INV_VIEW_MATRIX);
		light = mirrored(at, to_ring * reflect(-VIEW, normal), light, roughness);
		// The lit panels colour the lip next to them, and faintly the one across.
		vec3 facing = to_ring * normal;
		vec3 inward = normalize(vec3(-at.xy, 0.12 - at.z));
		float lip = max(dot(facing, inward) + 0.35, 0.0);
		vec3 spill = cell_light(at.xy, 0.85) * exp(-max(around - 0.424, 0.0) * 28.0) * 0.22 + cell_light(-at.xy, 0.7) * 0.05;
		EMISSION += ALBEDO * spill * lip * rim;
	}
	RADIANCE = vec4(light * surface.r, 1.0);
}
