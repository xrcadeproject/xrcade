// Reflections of the room from a small cubemap that RingReflections renders once per room.

uniform samplerCube room : filter_linear_mipmap, hint_default_black; // sRGB, converted below
uniform float room_strength = 1.0;

vec4 room_radiance(vec3 normal, vec3 view, float roughness, float occlusion, mat4 view_to_world) {
	vec3 direction = mat3(view_to_world) * reflect(-view, normal);
	vec3 color = textureLod(room, direction, sqrt(roughness) * 5.5).rgb;
	color = color * (color * (color * 0.305306011 + 0.682171111) + 0.012522878); // sRGB to linear
	return vec4(color * room_strength * occlusion, 1.0);
}
