// The light box on top, for its own surface and for what mirrors it.

// Lit face in the cap mesh: directions up along it and into the box, distance of its lower edge and of the face.
const vec3 PANEL_UP = vec3(0.0, 0.6442, 0.7649);
const vec3 PANEL_IN = vec3(0.0, 0.7649, -0.6442);
const float PANEL_LOW = -0.0171;
const float PANEL_FACE = 0.0401;

// Light in the box comes from LED tape along the outline of the black speaker panel.
float speaker_distance(vec2 at) {
	return max(length(max(vec2(abs(at.x) - 0.792, at.y - 0.086), 0.0)) - 0.060, 0.0);
}

float canopy_near(float away) {
	return exp(-away * away * 110.0);
}

float canopy_level(float away) {
	return 0.36 + 0.30 / (1.0 + away * away * 16.0) + 0.34 * canopy_near(away);
}
