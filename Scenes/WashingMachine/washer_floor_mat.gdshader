shader_type spatial;
// Printed floor mat with a rubber edge. The whole picture, laid on by position.

uniform sampler2D artwork : source_color, filter_linear_mipmap_anisotropic, repeat_disable;
uniform sampler2DArray detail : filter_linear_mipmap, repeat_enable; // as in washer_cab.gdshader: normal, roughness, shade
uniform sampler2D baked : filter_linear_mipmap, repeat_disable;

const vec2 HALF = vec2(0.9526, 0.3980); // metres
const float HEM = 0.004;

varying vec2 at;

void vertex() {
	at = VERTEX.xz;
}

void fragment() {
	vec4 fine = texture(detail, vec3(at * 9.0, 2.0));
	vec2 inside = HALF - HEM - abs(at);
	float cloth = step(0.0, min(inside.x, inside.y)) * step(0.5, (vec4(NORMAL, 0.0) * VIEW_MATRIX).y);
	vec3 picture = texture(artwork, at / (2.0 * HALF) + 0.5).rgb;
	float shade = texture(baked, UV2).a;
	ALBEDO = mix(vec3(0.012), picture * 0.80 * mix(1.0, fine.a, 0.6), cloth);
	NORMAL_MAP = vec3(fine.rg, 1.0);
	NORMAL_MAP_DEPTH = 0.5;
	ROUGHNESS = 0.78;
	SPECULAR = 0.3;
	AO = shade;
	AO_LIGHT_AFFECT = 0.65;
}
