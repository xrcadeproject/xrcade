shader_type spatial;
render_mode unshaded, cull_disabled, depth_draw_never, shadows_disabled;

uniform sampler2D picture : source_color, filter_linear, repeat_disable;
// Texture coordinates of the top left corner and the size of the part to show.
uniform vec4 crop = vec4(0.0, 0.0, 1.0, 1.0);
uniform vec2 size_m = vec2(0.5, 0.2);
uniform float padding_m = 0.014;
uniform float radius_m = 0.008;
uniform float line_m = 0.0015;
uniform vec4 panel : source_color = vec4(0.035, 0.035, 0.04, 0.92);
uniform vec4 line : source_color = vec4(0.32, 0.32, 0.35, 1.0);
// 0 hidden, 1 shown. The panel opens from its middle line.
uniform float shown : hint_range(0.0, 1.0) = 1.0;

float box(vec2 p, vec2 half_size, float r) {
	vec2 q = abs(p) - half_size + r;
	return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
}

void fragment() {
	vec2 p = (UV - 0.5) * size_m;
	vec2 half_size = 0.5 * size_m * vec2(1.0, mix(0.06, 1.0, shown));
	float edge = box(p, half_size, min(radius_m, half_size.y));
	float soft = max(fwidth(edge), 1e-5);
	float inside = 1.0 - smoothstep(-soft, 0.0, edge);
	float border = inside * smoothstep(-line_m - soft, -line_m, edge);

	vec2 at = (UV * size_m - padding_m) / (size_m - 2.0 * padding_m);
	vec3 game = texture(picture, crop.xy + clamp(at, 0.0, 1.0) * crop.zw).rgb;
	vec2 in_picture = step(vec2(0.0), at) * step(at, vec2(1.0));
	game *= in_picture.x * in_picture.y * smoothstep(0.55, 1.0, shown);

	float light = max(game.r, max(game.g, game.b));
	ALBEDO = mix(panel.rgb + game, line.rgb, border);
	ALPHA = inside * max(max(panel.a, light), border) * smoothstep(0.0, 0.35, shown);
}
