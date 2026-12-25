shader_type canvas_item;
// Small, soft copy of the part of the screen that shows in the round opening.

uniform sampler2D picture : filter_linear, repeat_disable;
uniform vec4 placing; // texture scale xy and offset zw for a position in the opening, -1 to 1
uniform vec3 tint = vec3(1.0); // sRGB, like the picture

void fragment() {
	vec3 sum = vec3(0.0);
	for (int i = 0; i < 16; i++) {
		vec2 tap = (vec2(float(i % 4), float(i / 4)) - 1.5) * 0.25;
		vec2 at = (UV + tap * TEXTURE_PIXEL_SIZE) * 2.0 - 1.0;
		sum += texture(picture, at * placing.xy + placing.zw).rgb;
	}
	COLOR = vec4(sum / 16.0 * tint, 1.0);
}
