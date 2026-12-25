shader_type spatial;
// The cabinet body: the original artwork with separate roughness / metal, baked light on UV2 and a fine
// tiling grain laid on by position, so that sheets with shared artwork keep an even surface.

#include "ring_room.gdshaderinc"

uniform sampler2D artwork : source_color, filter_linear_mipmap_anisotropic, repeat_disable;
uniform sampler2D glow : source_color, filter_linear_mipmap, repeat_disable;
uniform sampler2D artwork_normal : hint_normal, filter_linear_mipmap_anisotropic, repeat_disable;
uniform sampler2D orm : hint_default_white, filter_linear_mipmap, repeat_disable; // unused, roughness, metallic
uniform sampler2D baked_light : hint_default_white, filter_linear_mipmap, repeat_disable;
uniform sampler2D grain_normal : hint_normal, filter_linear_mipmap, repeat_enable;
uniform float grain_strength : hint_range(0.0, 2.0) = 0.7;
uniform float glow_energy = 1.0;
// Light of the lines on the control panel, set by RingPanelLight. Linear, like the dimmed LEDs behind them.
uniform vec3 panel_light = vec3(1.0);

const vec4 PANEL_AREA = vec4(0.150, 0.290, 0.3795, 0.680); // where the control panel is in the artwork
const float GRAIN_TILE = 0.12; // metres

varying vec3 grain_position;
varying vec3 grain_axis;

void vertex() {
	grain_position = VERTEX / GRAIN_TILE;
	grain_axis = abs(NORMAL);
}

vec2 grain() {
	vec3 dx = dFdx(grain_position);
	vec3 dy = dFdy(grain_position);
	// Explicit gradients: no seam where the axis changes.
	if (grain_axis.z >= max(grain_axis.x, grain_axis.y)) {
		return textureGrad(grain_normal, grain_position.xy, dx.xy, dy.xy).rg;
	}
	if (grain_axis.x >= grain_axis.y) {
		return textureGrad(grain_normal, grain_position.zy, dx.zy, dy.zy).rg;
	}
	return textureGrad(grain_normal, grain_position.xz, dx.xz, dy.xz).rg;
}

void fragment() {
	vec3 surface = texture(orm, UV).rgb;
	float light = texture(baked_light, UV2).r;
	vec2 bump = texture(artwork_normal, UV).rg * 2.0 - 1.0;
	bump += (grain() * 2.0 - 1.0) * grain_strength;
	ALBEDO = texture(artwork, UV).rgb;
	vec2 in_panel = step(PANEL_AREA.xy, UV) * step(UV, PANEL_AREA.zw);
	EMISSION = texture(glow, UV).rgb * glow_energy * mix(vec3(1.0), panel_light, in_panel.x * in_panel.y);
	NORMAL_MAP = vec3(bump * 0.5 + 0.5, 1.0);
	AO = light;
	AO_LIGHT_AFFECT = 0.35;
	ROUGHNESS = surface.g;
	METALLIC = surface.b;
	vec3 normal = normalize(NORMAL + TANGENT * bump.x + BINORMAL * bump.y);
	RADIANCE = room_radiance(normal, VIEW, surface.g, light, INV_VIEW_MATRIX);
}
