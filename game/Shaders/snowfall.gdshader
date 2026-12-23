// Falling snow (World/Snowfall.cs): every flake a quad placed here from its own numbers, at rest in the falling air and not in the camera's
// frame. The flakes fill a box that repeats through the world; each is drawn in the repeat round the eye, so a moving camera passes them
// and none is ever made or lost, and it is drawn out along its path past the eye over a shutter's time. Its light is the mission's, and at
// night the lamps' as well.
// INSTANCE_CUSTOM: its place in the box (xyz, 0..1) and a seed.
shader_type spatial;
#include "res://Shaders/cab_clip.gdshaderinc"
render_mode skip_vertex_transform, blend_mix, cull_disabled, depth_draw_never, shadows_disabled, specular_disabled, ambient_light_disabled;

uniform vec3 eye;              // the main camera (a mirror sees the same flakes)
uniform vec3 eye_near;         // its place in the world, modulo the near box
uniform vec3 eye_far;          // and the far one
uniform vec2 box = vec2(26.0, 72.0);
uniform vec3 blown;            // how far the air has come (metres)
uniform vec3 air = vec3(0.0);  // its speed
uniform vec3 eye_speed = vec3(0.0);
uniform float clock = 0.0;
uniform float shutter = 0.009;
uniform float size = 0.044;
uniform float pixel = 0.001;   // a pixel's height at one metre
uniform float scene_light = 1.0;
uniform float cover = 0.0;     // 1 under a roof: none within ten metres
varying float v_alpha;
varying float v_long;
varying float v_shade;

void vertex() {
	vec4 c = INSTANCE_CUSTOM;
	bool wide = c.w > 0.42;
	float b = wide ? box.y : box.x, pace = 0.75 + 0.5 * fract(c.w * 37.7);
	vec3 sway = vec3(sin(clock * (0.6 + pace) + c.w * 91.0), 0.0, cos(clock * (0.4 + pace) + c.w * 57.0)) * 0.3;
	vec3 rel = mod(c.xyz * b + blown * pace + sway - (wide ? eye_far : eye_near), b) - 0.5 * b;
	float away = length(rel) / (0.5 * b);
	vec3 at = (VIEW_MATRIX * vec4(eye + rel, 1.0)).xyz;
	vec3 path = (VIEW_MATRIX * vec4(air * pace - eye_speed, 0.0)).xyz * shutter;
	v_alpha = (1.0 - smoothstep(0.72, 1.0, away)) * smoothstep(0.5, 1.6, -at.z);
	v_alpha *= 1.0 - cover * (1.0 - smoothstep(8.0, 12.0, length(rel)));
	if (at.z > -0.3 || v_alpha <= 0.0) {
		VERTEX = vec3(0.0, 0.0, 1000.0);      // behind the eye
	} else {
		// its path over the shutter, as the eye sees it: from here to there, laid flat at its own depth
		vec3 to = at + path;
		to.z = min(to.z, -0.2);
		vec2 go = (to.xy / -to.z - at.xy / -at.z) * -at.z;
		float far = min(length(go), 1.6);
		vec2 along = far > 0.001 ? normalize(go) : vec2(0.0, 1.0);
		float s = size * (0.6 + 0.8 * fract(c.w * 13.3)) * (wide ? 1.3 : 1.0), least = -at.z * pixel * 2.2;
		v_alpha *= min(1.0, s / least);
		s = max(s, least);
		v_long = far / s;
		v_alpha /= sqrt(1.0 + 0.2 * v_long);
		vec2 across = vec2(-along.y, along.x);
		VERTEX = at + vec3(across * (VERTEX.x * s) + along * (VERTEX.y * (s + far)), 0.0);
	}
	NORMAL = vec3(0.0, 0.0, 1.0);
	v_alpha *= 0.94;
	// some catch the light and some are seen against it: on a white field under a pale sky it is the grey ones that show
	v_shade = mix(0.34, 1.0, smoothstep(0.25, 0.75, fract(c.w * 71.9)));
}

void fragment() {
	CAB_CLIP
	// a soft disc, drawn out to a soft-ended line
	vec2 d = UV * 2.0 - 1.0;
	d.y = max(abs(d.y) * (1.0 + v_long) - v_long, 0.0);
	float a = v_alpha * smoothstep(1.0, 0.45, length(d));
	if (a < 0.01) discard;
	ALBEDO = vec3(0.95, 0.97, 1.0);
	EMISSION = vec3(0.88, 0.93, 1.0) * scene_light * v_shade;
	ROUGHNESS = 1.0;
	ALPHA = a;
}

void light() {
	// a flake in a lamp's beam shines whichever way it lies; the sun and moon are in the mission's light already
	if (!LIGHT_IS_DIRECTIONAL) DIFFUSE_LIGHT += LIGHT_COLOR * ATTENUATION * 0.06;
}
