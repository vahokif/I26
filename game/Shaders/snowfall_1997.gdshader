// Falling snow for the 1997 look (World/Snowfall.cs): few flakes, each a small square of whole pixels, one flat colour, no blending and no
// streaks. Placed as snowfall.gdshader places its own: a repeating box in the world, drawn in the repeat round the eye.
shader_type spatial;
#include "res://Shaders/cab_clip.gdshaderinc"
#include "res://Shaders/compat.gdshaderinc"
render_mode skip_vertex_transform, unshaded, cull_disabled, shadows_disabled;

uniform vec3 eye;
uniform vec3 eye_near;
uniform vec2 box = vec2(26.0, 72.0);
uniform vec3 blown;
uniform float clock = 0.0;
uniform float pixel = 0.001;
uniform float scene_light = 1.0;
uniform float cover = 0.0;
varying flat float v_shade;

void vertex() {
	vec4 c = INSTANCE_CUSTOM;
	float b = box.x, pace = 0.75 + 0.5 * fract(c.w * 37.7);
	vec3 sway = vec3(sin(clock * (0.6 + pace) + c.w * 91.0), 0.0, cos(clock * (0.4 + pace) + c.w * 57.0)) * 0.3;
	vec3 rel = mod(c.xyz * b + blown * pace + sway - eye_near, b) - 0.5 * b;
	vec3 at = (VIEW_MATRIX * vec4(eye + rel, 1.0)).xyz;
	bool off = at.z > -0.8 || length(rel) > 0.5 * b || (cover > 0.5 && length(rel) < 10.0);
	// nearer ones a second pixel wide
	float s = -at.z * pixel * (-at.z < 8.0 ? 2.0 : 1.0);
	VERTEX = off ? vec3(0.0, 0.0, 1000.0) : at + vec3(VERTEX.xy * s, 0.0);
	NORMAL = vec3(0.0, 0.0, 1.0);
	// white ones, and grey ones for a white field
	v_shade = fract(c.w * 71.9) < 0.5 ? 0.42 : 0.92;
}

void fragment() {
	CAB_CLIP
	ALBEDO = i76_out(vec3(0.96, 0.98, 1.0) * v_shade * scene_light);
}
