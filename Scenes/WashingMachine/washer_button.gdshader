shader_type spatial;
render_mode cull_back;
#include "washer_smoke.gdshaderinc"

// Ring button: smoky clear plastic, lit only by three LEDs that sit behind its outer edge and shine inward.
// Written by tools/build-washer-model.py:
// UV.x is the position across the button (-1..1), UV.y the distance from its outer edge in metres,
// UV2 the position in object x and z, measured from the axis of the ring.

// sRGB values as the game sends them.
uniform vec3 led_color = vec3(0.0);
uniform float led_energy = 1.5;
// Level of the tape around the ring, as in washer_cab.gdshader.
uniform float ring_light = 1.0;

const vec3 GLOW_COLOR = vec3(0.80, 0.85, 1.0);
const float HALF_ANGLE = 0.12654;
const float LENGTH = 0.0715;
// Metres: depth of the lit layer and of the plate below it, spacing of the LEDs, their distance behind the edge, their apparent size.
const float LIT_DEPTH = 0.012;
const float PLATE_DEPTH = 0.024;
const float SPACING = 0.0190;
const float BEHIND = 0.007;
const float LOBE = 0.0110;
const float REFRACTION = 1.0 / 1.49;
// The energy at which the button shows its colour as the game means it.
const float NOMINAL = 1.5;

varying vec3 outward;
varying vec3 across;
varying float wall;

void vertex() {
	vec2 radial = normalize(UV2);
	outward = normalize((MODELVIEW_MATRIX * vec4(radial.x, 0.0, radial.y, 0.0)).xyz);
	across = normalize((MODELVIEW_MATRIX * vec4(-radial.y, 0.0, radial.x, 0.0)).xyz);
	// 0 on the crown, which slopes by up to 37 degrees, 1 on the side walls.
	wall = smoothstep(0.78, 0.25, NORMAL.y);
}

float leds(vec2 at) {
	vec3 side = at.x - vec3(-SPACING, 0.0, SPACING);
	float behind = max(at.y, 0.0) + BEHIND;
	vec3 lobes = LOBE * LOBE / (side * side + behind * behind + LOBE * LOBE);
	return dot(lobes, vec3(1.0));
}

// Ribs of the switch plate far below the cap, x along the button's width, y from its outer edge.
float ribs(vec2 at) {
	vec4 lines = abs(vec4(at.y - 0.0090, at.y - 0.0285, at.y - 0.0625, abs(at.x) - 0.0320));
	vec4 near = smoothstep(vec4(0.0050), vec4(0.0), lines);
	return max(max(near.x, near.y), max(near.z, near.w)) * smoothstep(0.0, 0.004, at.y);
}

void fragment() {
	// VIEW is the ray of the eye being drawn; CAMERA_POSITION_WORLD would be the point between both eyes.
	vec2 bent = vec2(dot(VIEW, across), dot(VIEW, outward)) * REFRACTION;
	vec2 slide = bent / sqrt(1.0 - dot(bent, bent));
	float half_width = HALF_ANGLE * length(UV2);
	vec2 surface = vec2(UV.x * half_width, UV.y);
	vec2 deep = surface + vec2(-slide.x, slide.y) * LIT_DEPTH;
	float rib = ribs(surface + vec2(-slide.x, slide.y) * PLATE_DEPTH);

	// The hollow below is darkest in the middle, the moulded wall around it holds a little more smoke.
	float inside = min(half_width - abs(deep.x), min(deep.y, LENGTH - deep.y));
	float hollow = smoothstep(-0.002, 0.007, inside);
	float edge = smoke_edge(0.362 - UV.y);
	vec3 smoke = SMOKE_COLOR * smoke_shade(edge) * mix(1.10, 1.04, hollow) * (1.0 - 0.06 * rib);
	float tape = ring_light;

	// Linear light. The smoke scatters it through the whole cap, falling off from the LEDs towards the hinge.
	float haze = 0.20 + 0.75 * exp(-max(surface.y, 0.0) * 26.0);
	float direct = 0.80 * leds(deep) * exp(-max(deep.y, 0.0) * 38.0);
	// Moulded ledge over the LEDs: its inner end shows as a soft step.
	float ledge = 0.09 * smoothstep(0.0210, 0.0165, deep.y) * smoothstep(-0.001, 0.004, half_width - abs(deep.x));
	// Walls and rounded edges guide light and let it out again.
	float guided = mix(1.15, 0.85, hollow) * (1.0 - 0.15 * rib) + 0.60 * wall;
	float light = (haze + direct + ledge) * guided * led_energy / NOMINAL;

	// The game fades with the LEDs' duty, which the eye sees brighter than the same number on a display:
	// the hue follows sRGB, the strength a flatter curve, so a colour is still readable at a tenth.
	float duty = clamp(max(led_color.r, max(led_color.g, led_color.b)), 0.0, 1.0);
	float strongest = pow(duty, 1.3);
	vec3 color = pow(clamp(led_color / max(duty, 0.0001), 0.0, 1.0), vec3(2.2)) * strongest;
	// Smoke scatters a little of every colour, which keeps deep blue readable.
	color = mix(color, vec3(strongest), 0.035);
	// Rolls off below full output, so a bright button keeps its colour.
	float peak = max(light * strongest, 0.0001);
	float shown = peak / pow(1.0 + peak * peak * peak, 1.0 / 3.0);
	vec3 glow = color / max(strongest, 0.0001) * shown;

	if (OUTPUT_IS_SRGB) {
		glow = pow(glow, vec3(1.0 / 2.2));
		tape = pow(tape, 0.4545);
	} else {
		smoke = pow(smoke, vec3(2.2));
	}
	// One step of an 8 bit display hides the bands of the slow falloff.
	float noise = fract(52.9829189 * fract(dot(FRAGCOORD.xy, vec2(0.06711056, 0.00583715)))) - 0.5;
	// The eye adapts to the lit cap and sees less of the room on the smoke.
	ALBEDO = smoke * (1.0 - 0.75 * sqrt(shown));
	glow += smoke * GLOW_COLOR * smoke_glow(edge) * tape * (1.0 - shown);
	EMISSION = max(glow + noise * 0.004 * step(0.001, shown), 0.0);
	SPECULAR = 0.8;
	// Where the surface turns within a pixel, as on the narrow rounded edges, a sharp highlight would sparkle.
	vec3 bend = fwidth(NORMAL);
	float turning = min(dot(bend, bend), 0.20);
	ROUGHNESS = sqrt(0.0064 + turning);
	CLEARCOAT = 0.4 * (1.0 - 5.0 * turning);
	CLEARCOAT_ROUGHNESS = 0.05;
}
