shader_type canvas_item;
render_mode unshaded, blend_disabled;
// Copies the packed nearness of the square around the play field.

uniform sampler2D depth_texture : filter_nearest, repeat_disable;
uniform vec4 area; // offset and size in the depth picture, 0 to 1

void fragment() {
	ivec2 size = textureSize(depth_texture, 0);
	ivec2 at = ivec2((area.xy + UV * area.zw) * vec2(size));
	COLOR = vec4(texelFetch(depth_texture, clamp(at, ivec2(0), size - 1), 0).rgb, 1.0);
}
