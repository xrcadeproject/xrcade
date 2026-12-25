shader_type spatial;
render_mode unshaded, blend_add, cull_back, depth_draw_never, shadows_disabled;
// Front glass of the round screen. Only adds what it mirrors: the lit panels around it and the room.

#include "ring_mirror.gdshaderinc"

void fragment() {
	vec3 at = (ring_from_world * INV_VIEW_MATRIX * vec4(VERTEX, 1.0)).xyz;
	if (dot(at.xy, at.xy) > RING_INNER * RING_INNER) {
		discard;
	}
	vec3 direction = mat3(ring_from_world) * mat3(INV_VIEW_MATRIX) * reflect(-VIEW, NORMAL);
	vec3 room_light = room_radiance(NORMAL, VIEW, 0.05, 1.0, INV_VIEW_MATRIX).rgb;
	float fresnel = mirror_share(dot(NORMAL, VIEW), 0.04);
	ALBEDO = mirrored(at, direction, room_light, 0.03) * fresnel;
}
