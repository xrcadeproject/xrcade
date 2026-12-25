shader_type spatial;
// All ring LED cells in one draw call. UV2.x = cell (0..239), UV.x = 0 at the outer edge, 1 at the inner edge.

uniform sampler2D led_colors : source_color, filter_nearest, repeat_disable; // 240 x 2 texels
uniform vec3 base_color : source_color = vec3(0.05);
uniform float brightness = 2.0;
uniform float blend : hint_range(0.0, 0.5) = 0.12; // softness between the two LEDs of a cell

const vec3 WHITE = vec3(1.0, 0.93, 0.86);

void fragment() {
	int cell = int(UV2.x + 0.5);
	vec3 outer_led = texelFetch(led_colors, ivec2(cell, 0), 0).rgb;
	vec3 inner_led = texelFetch(led_colors, ivec2(cell, 1), 0).rgb;
	ALBEDO = base_color;
	ROUGHNESS = 0.5;
	vec3 light = mix(outer_led, inner_led, smoothstep(0.5 - blend, 0.5 + blend, UV.x)) * brightness * WHITE;
	// The diffuser keeps its colour however bright the LEDs are.
	float peak = max(light.r, max(light.g, max(light.b, 0.0001)));
	EMISSION = light * (1.0 - exp(-peak * 1.7)) / peak;
}
