// A living car's hint of fire (DamageSmokeParts): the volume fire in miniature. One small body of gas marched through a box on
// the part (a tyre's face, a weapon's body, a stretch of sill, a band of hood): solid and wide at its base along the part, eaten
// from above by the volume's own climbing noise so its top breaks into ragged tongues of uneven height, narrowing as it rises,
// hot white-yellow in its core to dark red at its skin and top, a little soot at the tips, leant with the car's apparent wind.
// The march stops at the scene's depth, so the part stands in front of what is behind it. Forward+ only (the Compatibility
// renderer keeps the particle tongues).
shader_type spatial;
#include "res://Shaders/compat.gdshaderinc"
render_mode unshaded, cull_front, depth_draw_never, depth_test_disabled, shadows_disabled, blend_premul_alpha, fog_disabled;

uniform sampler2D depth_tex : hint_depth_texture, filter_nearest;
uniform sampler3D noise3 : filter_linear, repeat_enable;
// the flame's foot: half its length and depth along the part (x, z, the box's frame, m), its height at full strength (m)
uniform vec2 foot = vec2(0.3, 0.05);
uniform float flame_h = 0.22;
// the box (the mesh: its node stands at the foot's middle raised by lift): its half size, and that lift (m)
uniform vec3 box_half = vec3(0.4, 0.3, 0.1);
uniform float lift = 0.28;
// the apparent wind in the box's frame (m/s)
uniform vec3 air = vec3(0.0);
// how it curls out of its gap round the edge: metres sideways for each metre risen (FireRules.HintSpot)
uniform vec3 curl = vec3(0.0);
uniform float seed = 0.0;
uniform float gain = 2.0;
uniform float max_steps = 48.0;
// how far a tongue leans for each m/s of the air it feels, per metre of its height (FireRules.HintLean)
const float LEAN = 0.12;
instance uniform float level = 1.0;
#include "res://Shaders/fire_common.gdshaderinc"

varying vec3 v_world;

void vertex() {
	v_world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

// the flame at a place (the box's frame, the foot's middle at the origin, y up): x density, y temperature, z soot
vec3 hint_at(vec3 p, float t) {
	float h = max(flame_h * level, 0.02);
	float speed = length(air.xz);
	float torch = 1.0 / (1.0 + speed / 60.0);   // (a hint is swept back more than it is shortened)
	h *= torch;
	float y = p.y;
	if (y < -0.02 || y > 2.2 * h) return vec3(0.0);
	// leant with the felt air, more the higher (a fast air sweeps it back, it does not lay it flat)
	vec2 felt = air.xz * (7.0 / (7.0 + speed));
	vec2 lean = felt * y * LEAN;
	// (out of its gap: the higher, the further out round the edge; the root stays inside, hidden by the body)
	vec2 out_ = curl.xz * y * (1.0 + 0.6 * smoothstep(0.0, 1.0, y / max(h, 0.01)));
	vec3 q = vec3(p.x - lean.x - out_.x, y, p.z - lean.y - out_.y);
	// the noise, in metres, finer than the wreck's (these are a hand high), climbing; a slow warp
	vec3 P = vec3(q.x, y * 0.5, q.z) * 2.6 + vec3(seed * 3.1, 0.0, seed * 1.7);
	vec4 wv = texture(noise3, P * 0.35 + vec3(0.0, -t * 0.25, 0.0));
	vec3 warp = (wv.rgb - 0.5) * 0.5;
	float n1 = texture(noise3, P + warp - vec3(0.0, t * 1.3, 0.0)).r;
	float n2 = texture(noise3, vec3(P.x, P.y * 1.5, P.z) * 2.4 + warp * 1.6 - vec3(0.0, t * 4.2, 0.0)).g;
	float ridge = 1.0 - abs(2.0 * n1 - 1.0);
	float n = smoothstep(0.1, 0.9, 0.46 * n1 + 0.4 * n2 + 0.14 * ridge);
	// the top along the part: uneven, slowly changing (some stretches burn higher)
	float along = foot.x >= foot.y ? q.x : q.z;
	float reach = max(foot.x, foot.y);
	// (it comes and goes: at times hardly a lick shows past the edge, at times a tongue curls up over it)
	float vary = 0.15 + 1.35 * smoothstep(0.2, 0.85, texture(noise3, vec3(along * 1.9 + seed * 7.0, t * 0.35, seed)).a);
	float len = h * vary;
	float v = clamp(y / max(len, 0.01), 0.0, 2.0);
	// the foot: the part's stretch, the ends rounded off; narrower as it rises (wider at its base than its top)
	float narrow = 1.0 - 0.45 * clamp(v, 0.0, 1.0);
	vec2 ext = vec2(foot.x, foot.y) * narrow + vec2(0.015);
	vec2 d = abs(q.xz) / ext;
	float inside = 1.0 - smoothstep(0.7, 1.0, max(d.x, d.y) + (wv.b - 0.5) * 0.35);
	if (inside <= 0.0) return vec3(0.0);
	float s = inside * (1.12 - v) - n * (0.2 + 1.05 * v);
	// (its foot is ragged too: it comes out of the part, it does not stand on a shelf)
	float base = smoothstep(-0.015, 0.035, y + (wv.g - 0.5) * 0.06);
	float dens = smoothstep(0.0, 0.15, s) * base;
	// the colour: hot low in the body, cooler at its skin and its top; the noise's sheets and pockets
	vec4 tn = texture(noise3, P * 1.7 + warp * 1.4 + vec3(0.37, -t * 3.1, 0.61));
	float sheet = smoothstep(0.25, 0.75, tn.b);
	float pocket = smoothstep(0.55, 0.8, tn.a) * smoothstep(0.1, 0.5, v);
	float temp = clamp((0.6 + 0.4 * smoothstep(0.0, 0.4, s)) * mix(0.66, 0.27, clamp(v, 0.0, 1.0)) * (0.48 + 0.85 * sheet) * (1.0 - 0.72 * pocket), 0.0, 1.0);
	float lick = 1.0 - abs(2.0 * n2 - 1.0);
	temp *= 0.78 + 0.2 * n2 + 0.42 * lick * lick * lick;
	// a little soot at the tips
	float soot = (1.0 - dens) * smoothstep(0.75, 1.15, v) * (1.0 - smoothstep(1.4, 1.9, v)) * smoothstep(0.45, 0.65, 0.5 * wv.a + 0.5 * n1) * inside;
	return vec3(dens, temp, soot * 0.6);
}

void fragment() {
	mat4 inv = inverse(MODEL_MATRIX);
	vec3 cam = (inv * vec4(CAMERA_POSITION_WORLD, 1.0)).xyz;
	vec3 rd = normalize(mat3(inv) * normalize(v_world - CAMERA_POSITION_WORLD));
	// the box about the mesh's origin; the flame's frame has its foot lift below it
	vec3 ib = 1.0 / (abs(rd) + 1e-6) * sign(rd + 1e-9);
	vec3 a = (-box_half - cam) * ib;
	vec3 b = (box_half - cam) * ib;
	float t0 = max(max(min(a.x, b.x), max(min(a.y, b.y), min(a.z, b.z))), 0.02);
	float t1 = min(max(a.x, b.x), min(max(a.y, b.y), max(a.z, b.z)));
	float depth = texture(depth_tex, SCREEN_UV).r;
	vec4 vp = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, i76_ndc_depth(depth), 1.0);
	float scene = length(vp.xyz / vp.w);
	t1 = min(t1, scene);
	if (t1 <= t0) discard;
	float count = clamp(ceil((t1 - t0) / 0.01), 6.0, max_steps);
	float ds = (t1 - t0) / count;
	float jitter = fract(sin(dot(FRAGCOORD.xy + 37.0 * floor(mod(TIME * 60.0, 61.0)), vec2(12.9898, 78.233))) * 43758.5453);
	vec3 sum = vec3(0.0);
	float tr = 1.0;
	float d = t0 + jitter * ds;
	for (int i = 0; i < int(max_steps); i++) {
		if (d >= t1) break;
		vec3 f = hint_at(cam + rd * d + vec3(0.0, lift, 0.0), TIME);
		if (f.x + f.z > 0.001) {
			// soft where it meets the scene
			float soft = clamp((scene - d) / 0.03, 0.0, 1.0);
			float flame = f.x * soft, soot = f.z * soft;
			float al = 1.0 - exp(-(flame * 60.0 + soot * 30.0) * ds);
			vec3 glow = texture(fire_ramp, vec2(f.y, 0.5)).rgb * gain * smoothstep(0.04, 0.3, f.y);
			vec3 dark = mix(vec3(0.02, 0.016, 0.014), vec3(0.12, 0.03, 0.006), 0.5) * fire_scene_light;
			float share = flame * 60.0 / max(flame * 60.0 + soot * 30.0, 1e-4);
			sum += tr * al * mix(dark, glow, share);
			tr *= 1.0 - al;
			if (tr < 0.02) break;
		}
		d += ds;
	}
	float alpha = 1.0 - tr;
	if (alpha < 0.004) discard;
	ALBEDO = sum;
	ALPHA = alpha;
}
