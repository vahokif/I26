// The modern look's drawn gunsight ring (CockpitReticle) in the light where it stands (Ui/RingLight.cs, docs/deviations.md): its colours
// darkened by the light the probe (ring_light_probe.gdshader) measures there, then through the HUD's display curve as every overlay. The
// level is RingLight.Level's arithmetic (keep the two together): by day the sun there plus the sky's fill as a share of the open light (1 in
// the sun: the palette's colours), never under the floor; by night the floor.
shader_type canvas_item;

#include "res://Shaders/hud_tone.gdshaderinc"

global uniform vec3 i76_cloud_fill;
global uniform bool i76_night;

uniform sampler2D probe : filter_nearest, repeat_disable;
uniform bool lit = false;
uniform float light_floor = 0.2;    // RingLight.Floor

const float PROBE_SCALE = 8.0;   // RingLight.ProbeScale
const vec3 LUMA = vec3(0.2126, 0.7152, 0.0722);

vec3 ring_linear(vec3 c) { return mix(c / 12.92, pow(max((c + 0.055) / 1.055, vec3(0.0)), vec3(2.4)), step(vec3(0.04045), c)); }
vec3 ring_srgb(vec3 c) { return mix(c * 12.92, 1.055 * pow(max(c, vec3(0.0)), vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), c)); }

float ring_level() {
	if (i76_night) return light_floor;
	vec3 p = texelFetch(probe, ivec2(0), 0).rgb * PROBE_SCALE;
	float sky = max(dot(i76_cloud_fill, LUMA), 0.0);
	float open = max(p.g, 0.0) + sky;
	if (open <= 1e-6) return light_floor;
	float share = (max(p.r, 0.0) + sky) / open;
	return clamp(share, light_floor, 1.0);
}

void fragment() {
	vec3 c = COLOR.rgb;
	if (lit) c = ring_srgb(ring_linear(c) * ring_level());
	COLOR.rgb = hud_tone(c);
}
