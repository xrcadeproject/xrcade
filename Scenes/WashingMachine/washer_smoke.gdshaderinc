// The smoky clear plastic of the control ring. Its frame, covers and buttons share it, so that they look
// like one piece while no button is lit.

const vec3 SMOKE_COLOR = vec3(0.415, 0.40, 0.42); // sRGB

// 0 at the screen, 1 at the outer edge; radius in metres of the finished cabinet.
float smoke_edge(float radius) {
	return smoothstep(0.273, 0.364, radius);
}

// Share of the colour that shows: almost even, a little darker where the plastic runs in to the screen.
float smoke_shade(float edge) {
	return mix(0.90, 1.04, edge);
}

// The tape behind the outer edge shines into the plastic.
float smoke_glow(float edge) {
	return 0.10 + 1.8 * edge * edge * edge;
}
