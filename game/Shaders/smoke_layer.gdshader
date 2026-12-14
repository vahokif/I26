// The modern look's smoke layer, composited (SmokeLayer.cs): every smoke puff is drawn into a layer of its own, at half size,
// its optical depth and its depth-weighted colour added (SmokeSum), and this full-screen pass lays the sum over the scene: the
// opacity 1 - exp(-depth), so overlapping puffs build toward opaque and a heavy column is all but black at its source, the colour
// the puffs' depth-weighted mix, darker where the smoke is thick; the smoke by the eye adds at most smoke_cap's near depth. The
// layer already holds the puffs' own depth test against the scene, so what a wall or a car hides stays hidden. Drawn first of the
// transparent things; the sprites that follow (flames, glares) go over it, and the glares dim themselves where smoke lies in front
// of them (headlight_glare.gdshader, from the same layer).
shader_type spatial;
render_mode unshaded, blend_premul_alpha, depth_test_disabled, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled;
#include "res://Shaders/smoke_cap.gdshaderinc"

uniform sampler2D layer : filter_linear, repeat_disable;
// the layer's second target: the depth-weighted distance (r), the near depth (g), the depth (a)
uniform sampler2D layer_d : filter_linear, repeat_disable;
// a mirror's layer (SmokeLayer's mirror views): its picture's size; another camera that shows this quad (one of another size) draws nothing
uniform vec2 view_size = vec2(0.0);
// how much of the thick smoke's darkening is laid on (1; the rebuilt smoke, SmokeModel, shades its own parcels and takes less)
uniform float shade_w = 1.0;
// the layer's third target: the tight young smoke's depth (r)
uniform sampler2D layer_y : filter_linear, repeat_disable;
// the rebuilt smoke's cap on the stacked opacity (SmokeRules.Capped): x for tight young smoke, y for old expanded smoke; 0: no cap (the legacy smoke)
uniform vec2 cap = vec2(0.0);
// soot's extra extinction per unit of sooty depth (smoke_layer_soot.gdshader lays it under this pass)
uniform vec3 soot_extra = vec3(0.0, 0.1, 0.28);
// I76_SMOKE_PROBE (captures): x 1: the smoke drawn black; y from 0: at that fixed opacity wherever there is smoke
uniform vec2 probe = vec2(0.0, -1.0);

const float SOOT_MOST = 0.2877;   // SmokeRules.SootMost: the soot pass keeps at least three quarters of the scene

void vertex() {
	POSITION = vec4(VERTEX.xy * 2.0, 0.5, 1.0);
	if (view_size.x > 0.0 && any(greaterThan(abs(VIEWPORT_SIZE - view_size), vec2(0.5)))) POSITION = vec4(2.0, 2.0, 2.0, 1.0);
}

void fragment() {
	vec4 s = texture(layer, SCREEN_UV);
	if (s.a < 0.002) discard;
	vec4 d = texture(layer_d, SCREEN_UV);
	float t = i76_smoke_tau(s.a, d.g);
	float a = 1.0 - exp(-t);
	if (cap.x < 0.0) {
		// Fire & Smoke at Original (a negative cap): the stacked opacity through a soft minimum with the cap (0.65), as before the row
		float a0 = 1.0 - exp(-s.a), r = a0 / -cap.x, r2 = r * r;
		a = a0 / pow(1.0 + r2 * r2 * r2, 1.0 / 6.0);
	} else if (cap.x > 0.0) {
		// no depth of smoke is drawn more opaque than the cap: 0.9 where it is all tight young smoke, less where it has expanded.
		// The soot pass under this one has already put out up to a quarter of the scene's blue: the cap is of the two together
		float c = mix(cap.y, cap.x, clamp(texture(layer_y, SCREEN_UV).r / s.a, 0.0, 1.0));
		c = 1.0 - (1.0 - c) / exp(-min(d.b * max(soot_extra.g, soot_extra.b), SOOT_MOST));
		a = c > 0.001 ? c * (1.0 - exp(-t / c)) : 0.0;
	}
	ALBEDO = s.rgb / s.a * mix(1.0, i76_smoke_shade(t), shade_w) * a;
	ALPHA = a;
	if (probe.x > 0.0) { ALBEDO = vec3(0.0); if (probe.y >= 0.0) ALPHA = probe.y; }
}
