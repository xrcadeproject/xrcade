// What the cabinet's glossy parts mirror: the screen, the lit touch panels and, past them, the room.
// Traced against the real shape of the ring, so each eye sees its own reflection. RingMirror fills the uniforms.

#include "ring_room.gdshaderinc"

uniform mat4 ring_from_world = mat4(1.0); // to the ring: metres, z along its axis towards the player
uniform sampler2D ring_cells : source_color, hint_default_black, filter_linear, repeat_enable; // x = clockwise from the top, y = 0 at the screen
uniform sampler2D ring_picture : source_color, hint_default_black, filter_linear, repeat_disable; // square around the round opening
uniform float cell_energy = 2.0;

global uniform float reflection_strength; // the "Reflections" setting of WACVR, see RingSettings

const float RING_INNER = 0.2965; // radius at the screen
const float RING_NEAR = 0.0036;  // height of that edge
const float RING_DEPTH = 0.2212;
const float RING_SLOPE = 0.5773;
const float SCREEN_Z = -0.0024;

// How much a polished surface mirrors: little when seen from the front, nearly all at a flat angle.
float mirror_share(float facing, float at_front) {
	return min((at_front + (1.0 - at_front) * pow(1.0 - clamp(facing, 0.0, 1.0), 5.0)) * reflection_strength, 1.0);
}

vec3 cell_light(vec2 around, float height) {
	return texture(ring_cells, vec2(atan(around.x, around.y) / TAU, clamp(height, 0.0625, 0.9375))).rgb * cell_energy;
}

// Cubic filtering in four fetches: the copy is tiny, and straight filtering would show its pixels.
vec3 picture_light(vec2 uv) {
	vec2 size = vec2(textureSize(ring_picture, 0));
	vec2 at = uv * size - 0.5;
	vec2 f = fract(at);
	at -= f;
	vec2 w0 = (1.0 - f) * (1.0 - f) * (1.0 - f) / 6.0;
	vec2 w1 = (4.0 - 6.0 * f * f + 3.0 * f * f * f) / 6.0;
	vec2 w3 = f * f * f / 6.0;
	vec2 g1 = w3 + (1.0 - w0 - w1 - w3);
	vec2 g0 = 1.0 - g1;
	vec2 a = (at - 0.5 + w1 / g0) / size;
	vec2 b = (at + 1.5 + w3 / g1) / size;
	return (textureLod(ring_picture, a, 0.0).rgb * g0.x + textureLod(ring_picture, vec2(b.x, a.y), 0.0).rgb * g1.x) * g0.y
			+ (textureLod(ring_picture, vec2(a.x, b.y), 0.0).rgb * g0.x + textureLod(ring_picture, b, 0.0).rgb * g1.x) * g1.y;
}

// Light arriving from direction in the ring's space. The room is only seen where the cabinet is not in the way.
vec3 mirrored(vec3 from, vec3 direction, vec3 room_light, float softness) {
	float to_screen = (SCREEN_Z - from.z) / min(direction.z, -0.0001);
	vec2 on_screen = from.xy + direction.xy * to_screen;
	// The further away, the wider the plastic has spread it.
	float edge = 0.004 + softness * min(to_screen, 0.6) * 1.6;
	float screen = direction.z < 0.0 ? 1.0 - smoothstep(RING_INNER - edge, RING_INNER + edge, length(on_screen)) : 0.0;
	vec3 picture = picture_light(on_screen * vec2(0.5, -0.5) / RING_INNER + 0.5);

	float radius = RING_INNER + RING_SLOPE * (from.z - RING_NEAR);
	float a = dot(direction.xy, direction.xy) - RING_SLOPE * RING_SLOPE * direction.z * direction.z;
	float b = dot(from.xy, direction.xy) - RING_SLOPE * radius * direction.z;
	float c = min(dot(from.xy, from.xy) - radius * radius, 0.0);
	float root = sqrt(max(b * b - a * c, 0.0));
	a = abs(a) < 0.0001 ? 0.0001 : a;
	float first = (-b + root) / a;
	float second = (-b - root) / a;
	float to_wall = min(first > 0.002 ? first : 1000.0, second > 0.002 ? second : 1000.0);
	vec3 on_wall = from + direction * to_wall;
	float height = (on_wall.z - RING_NEAR) / RING_DEPTH;
	float wall = to_wall < 10.0 ? smoothstep(-0.02, 0.01, height) * (1.0 - smoothstep(0.98 - softness * 0.2, 1.01 + softness * 0.2, height)) : 0.0;
	return mix(mix(room_light, cell_light(on_wall.xy, height), wall), picture, screen);
}
