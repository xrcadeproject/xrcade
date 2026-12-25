shader_type canvas_item;
render_mode unshaded;
// Camera lens over the desktop picture (GraphicsSettings).

uniform sampler2D picture : hint_screen_texture, filter_linear, repeat_disable;
uniform float vignette : hint_range(0.0, 1.0) = 0.0;
uniform float grain : hint_range(0.0, 1.0) = 0.0;
uniform float fringe : hint_range(0.0, 1.0) = 0.0;

float noise(vec2 at) {
	return fract(52.9829189 * fract(dot(at, vec2(0.06711056, 0.00583715))));
}

void fragment() {
	vec2 out_from_middle = SCREEN_UV - 0.5;
	float far = dot(out_from_middle, out_from_middle);
	vec2 shift = out_from_middle * far * fringe * 0.03;
	vec3 color = vec3(
		texture(picture, SCREEN_UV - shift).r,
		texture(picture, SCREEN_UV).g,
		texture(picture, SCREEN_UV + shift).b);
	color *= 1.0 - vignette * smoothstep(0.08, 0.55, far);
	float speck = noise(FRAGCOORD.xy + 5.588238 * floor(fract(TIME) * 24.0)) - 0.5;
	COLOR = vec4(color + speck * grain * 0.16, 1.0);
}
