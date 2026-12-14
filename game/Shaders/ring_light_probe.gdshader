// The gunsight ring's light probe (Ui/RingLight.cs): a scrap of white lying level on the car where the drawn ring stands, seen only by the
// probe's own 2x2 view, lit by the scene's sun as the hood is (the shadow map: a cliff's, a bridge's, the car's own roof; the cloud overhead,
// cloud_shadow.gdshaderinc). It writes the sun's light there in red (through the shadow and the cloud) and in green (the same sun unshadowed),
// a luminance per unit albedo divided by RingLight.ProbeScale; the ring's material (reticle_lit.gdshader) adds the sky's fill and reads its
// level from the two. No ambient, no fog, no specular: the sky's share is the cloud shadow's own estimate of it (i76_cloud_fill).
shader_type spatial;
render_mode cull_disabled, ambient_light_disabled, fog_disabled, specular_disabled, depth_draw_always;

#include "res://Shaders/cloud_shadow.gdshaderinc"

const float PROBE_SCALE = 8.0;   // RingLight.ProbeScale

varying vec3 v_world;

void vertex() {
	v_world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
	// only the probe's own view (2x2) draws it: in any other camera's it is put outside the clip volume (POSITION, once written anywhere,
	// is the vertex's place everywhere)
	POSITION = VIEWPORT_SIZE.x > 4.0 || VIEWPORT_SIZE.y > 4.0 ? vec4(2.0, 2.0, 2.0, 1.0) : PROJECTION_MATRIX * MODELVIEW_MATRIX * vec4(VERTEX, 1.0);
}

void fragment() {
	// a cloud takes the sun only (its fill comes back, as the object shaders give it back): on the shadowed channel
	ALBEDO = vec3(i76_cloud_shade(v_world), 1.0, 0.0) / PROBE_SCALE;
	ROUGHNESS = 1.0;
	SPECULAR = 0.0;
}

void light() {
	if (LIGHT_IS_DIRECTIONAL) {
		// Lambert as the engine's (LIGHT_COLOR carries the energy times pi), as a luminance; red through the shadow, green without it
		float sun = max(dot(NORMAL, LIGHT), 0.0) * dot(LIGHT_COLOR, vec3(0.2126, 0.7152, 0.0722)) / PI;
		DIFFUSE_LIGHT += vec3(sun * ATTENUATION, sun, 0.0);
	}
}
