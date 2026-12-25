shader_type spatial;
render_mode blend_add, cull_back, depth_draw_never, shadows_disabled;
// Clear plates over the upper screens. They add what they mirror and take nothing from the picture behind them.
#include "washer_canopy.gdshaderinc"

uniform float top_light : hint_range(0.0, 4.0) = 1.0;
uniform vec3 top_color_p1 = vec3(1.0);
uniform vec3 top_color_p2 = vec3(1.0);
// Mirrored head on by the front and the back of a plate, a little more than the true 8 percent.
uniform float room_share : hint_range(0.0, 1.0) = 0.12;
uniform float canopy_share : hint_range(0.0, 1.0) = 0.18;

// From the plates' mesh to the cap mesh: the face leans back 20 degrees.
const mat3 TO_CAP = mat3(vec3(1.0, 0.0, 0.0), vec3(0.0, 0.93969, -0.34202), vec3(0.0, 0.34202, 0.93969));
const vec3 PLATE_IN_CAP = vec3(0.0, -0.69852, 0.33686);

varying vec3 spot;

void vertex() {
	spot = TO_CAP * VERTEX + PLATE_IN_CAP;
}

void fragment() {
	ALBEDO = vec3(room_share);
	METALLIC = 1.0;
	ROUGHNESS = 0.04;

	vec3 ray = TO_CAP * normalize((vec4((INV_VIEW_MATRIX * vec4(reflect(-VIEW, NORMAL), 0.0)).xyz, 0.0) * MODEL_MATRIX).xyz);
	float towards = dot(ray, PANEL_IN);
	if (towards > 0.001) {
		vec3 hit = spot + ray * (-PANEL_FACE - dot(spot, PANEL_IN)) / towards;
		vec2 at = vec2(hit.x, dot(hit, PANEL_UP) - PANEL_LOW);
		float away = speaker_distance(at);
		float lit = smoothstep(0.0, 0.004, away) * smoothstep(0.0, 0.004, at.y)
				* (1.0 - smoothstep(0.325, 0.340, at.y)) * (1.0 - smoothstep(0.905, 0.925, abs(at.x)));
		vec3 lamps = mix(top_color_p1, top_color_p2, smoothstep(-0.18, 0.18, at.x));
		if (!OUTPUT_IS_SRGB) {
			lamps = pow(lamps, vec3(2.2));
		}
		float flat_angle = pow(1.0 - clamp(dot(NORMAL, VIEW), 0.0, 1.0), 5.0);
		EMISSION = lamps * canopy_level(away) * top_light * lit * mix(canopy_share, 1.0, flat_angle);
	}
}
