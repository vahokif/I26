// The modern look's tyre dust (TyreDust.cs), the draw pass of its particles (tyre_dust_process.gdshader): a soft lumpy
// puff facing the camera, lit as the damage smoke is (unshaded, a fake sphere normal half-lambert from the sun over the
// sky's light, dimmed by the mission's light: the engine's per-pixel lighting cost more than the rest), soft against the ground and
// the cars, fading in, thinning as it ages and grows, and thinned near the eye so a car's own dust never blinds the
// camera behind it; in the cockpit view cut away inside the cab, as the plants and the smoke are.
// INSTANCE_CUSTOM: x seed, y age (s), z opacity, w life (s).
shader_type spatial;
#include "res://Shaders/cab_clip.gdshaderinc"
#include "res://Shaders/compat.gdshaderinc"
render_mode unshaded, blend_mix, cull_disabled, depth_draw_never, shadows_disabled;

uniform sampler2D depth_tex : hint_depth_texture, filter_nearest;
uniform sampler2D noise_tex : repeat_enable, filter_linear;
uniform float soft_distance = 0.8;
uniform float peak = 0.9;          // the most opaque a puff is
uniform vec2 near_fade = vec2(1.2, 3.5);   // metres from the eye: none nearer than x, whole from y
uniform vec3 sun_world = vec3(0.3, 0.8, 0.5);   // toward the sun
uniform vec3 sun_colour = vec3(1.0);
uniform float scene_light = 1.0;   // 1 by day, lower at night
varying vec4 v_c;
varying vec3 v_sun;

void vertex() {
	v_c = INSTANCE_CUSTOM;
	float sc = length(MODEL_MATRIX[0].xyz);
	MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0] * sc, INV_VIEW_MATRIX[1] * sc, INV_VIEW_MATRIX[2] * sc, MODEL_MATRIX[3]);
	v_sun = normalize((VIEW_MATRIX * vec4(sun_world, 0.0)).xyz);
}

void fragment() {
	CAB_CLIP
	float t = clamp(v_c.y / max(v_c.w, 0.01), 0.0, 1.0), seed = v_c.x;
	vec2 d = UV * 2.0 - 1.0;
	float rad = length(d);
	float ang = seed * 6.2832 + t * 0.8;
	vec2 r = mat2(vec2(cos(ang), sin(ang)), vec2(-sin(ang), cos(ang))) * d;
	float n = texture(noise_tex, (r * 1.8 + seed * 23.0) * 0.125).r;
	float n2 = texture(noise_tex, (r * 4.2 - seed * 11.0 + vec2(0.0, t)) * 0.125).g;
	float shape = 1.0 - rad - (n - 0.5) * 0.7 - (n2 - 0.5) * (0.3 + 0.4 * t);
	float a = smoothstep(0.0, 0.75, shape);
	a *= 1.0 - smoothstep(0.75, 0.98, rad);
	// in fast, out slowly: thinner as it spreads
	a *= smoothstep(0.0, 0.06, t) * pow(1.0 - t, 1.6);
	a *= peak * (0.45 + 0.55 * v_c.z) * (0.7 + 0.6 * n);
	if (a < 0.01) discard;
	a *= smoothstep(near_fade.x, near_fade.y, -VERTEX.z);
	if (i76_cab_half.x > 0.0) a *= smoothstep(2.0, 6.0, -VERTEX.z);
	float depth = texture(depth_tex, SCREEN_UV).r;
	vec4 vp = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, i76_ndc_depth(depth), 1.0);
	a *= clamp((-vp.z / vp.w + VERTEX.z) / soft_distance, 0.0, 1.0);
	if (a < 0.002) discard;
	// a lumpy sphere's normal toward the eye: the top catches the sun, the underside has the sky's light
	vec3 nrm = normalize(vec3(d.x, -d.y, sqrt(max(1.0 - rad * rad, 0.05))) + vec3((n - 0.5) * 0.6));
	float hl = dot(nrm, v_sun) * 0.5 + 0.5;
	vec3 lit = vec3(0.5) + 0.75 * hl * hl * sun_colour;
	ALBEDO = COLOR.rgb * (0.85 + 0.3 * n) * lit * scene_light;
	ALPHA = a;
}
