// The fire model "volume" (FireVolume): a burning car's whole fire as one body of gas, marched through a box round the car. The
// fire is a field in the car's frame, not a set of flames: it fills the body's inside (seen through the opened windows and under
// the sills), leaves at the vents the car's own shape gives (car_map: the body's top seen from above, how far the nearest vent
// is, its underside; FireMap), climbs beside and over the panels, closes over the roof and the bonnet
// from their edges, and narrows as it rises. Noise climbing through it eats it from the top, so the base is one merged mass and
// only the top breaks into tongues; where it has cooled it is soot. The air's motion against the car (air) shears what is above
// the body, so wind leans it and a driving car trails it. The march stops at the scene's depth: the car's panels hide the fire
// behind and inside them.
// After the raymarched box fires of the Godot shader libraries (a tapered box of noise, front to back, Beer-Lambert); none of
// their code is here.
shader_type spatial;
#include "res://Shaders/compat.gdshaderinc"
render_mode unshaded, cull_front, depth_draw_never, depth_test_disabled, shadows_disabled, blend_premul_alpha, fog_disabled;

uniform sampler2D depth_tex : hint_depth_texture, filter_nearest;
uniform sampler3D noise3 : filter_linear, repeat_enable;
uniform sampler2D car_map : filter_linear_mipmap, repeat_disable;
// world to the fire's frame (y up, the ground at ground_y)
uniform mat4 fire_inv;
uniform mat4 fire_xf;
uniform vec3 box_min;
uniform vec3 box_max;
// the map's rectangle: min x, min z, 1 / size x, 1 / size z
uniform vec4 map_rect;
uniform float ground_y = 0.0;
// the body's outline: mid x, mid z, half width, half length
uniform vec4 body = vec4(0.0, 0.0, 1.0, 2.0);
uniform float body_top = 1.2;
// the belt line (the bonnet's height) over the ground
uniform float belt_y = 0.8;
// the zones' heat, 0..1: engine, cabin, rear, under (ahead is -z)
uniform vec4 zone_heat = vec4(1.0);
// the apparent wind in the fire's frame, m/s
uniform vec3 air = vec3(0.0);
// how far the felt air has carried the noise (its integral over time, m; FireVolume)
uniform vec3 flow = vec3(0.0);
// the flames' length over the body at full heat, m
uniform float flame_len = 1.9;
uniform float seed = 0.0;
uniform float max_steps = 64.0;
uniform float gain = 1.0;
uniform float soot_amount = 1.0;
// the ripples of flame over the outside of the hull: 0 none; over 1 at the moment the car goes up
uniform float ripple = 0.0;
// where the flame beside the body starts, a share of the body's height (the openings it leaves by: 0 the ground)
uniform float side_base = 0.5;
// how far beside the body's outline flame stands and how wide the flames' tops spread (1: as first made, wider than the car;
// less: the fire keeps within the car's outline and draws in as it rises)
uniform float side_reach = 0.3;
// the strip of the car's width the flames in the open air rise from: x its width as a share of the body's (1: all of it),
// y its middle off the car's centre line, in half widths (FireVolume: over the body's highest part)
uniform vec2 strip = vec2(1.0, 0.0);
// the same along the car: x the share of the body's length those flames rise from, y its middle off the car's middle, in half
// lengths
uniform vec2 strip_len = vec2(1.0, 0.0);
// the body's highest part (FireVolume, FireMap.Crown): the height over the ground the body reaches there. The flames in the open
// air rise from where the body is that high and from nowhere lower
uniform float crown_y = 0.0;
// the same for the fire inside the shell (seen through the opened windows): its width as a share of the body's
uniform float inside_width = 1.0;
// the fire's own momentum: gas that has left the car does not follow its jolts. How far the car has moved against its steady
// way since the gas now 0.45, 1.05, 2.1 and 3.6 m over the body left it (the fire's frame; FireVolume)
uniform vec3 lag[4];

vec3 lag_at(float h) {
	if (h <= 0.0) return vec3(0.0);
	if (h < 0.45) return lag[0] * (h / 0.45);
	if (h < 1.05) return mix(lag[0], lag[1], (h - 0.45) / 0.6);
	if (h < 2.1) return mix(lag[1], lag[2], (h - 1.05) / 1.05);
	return mix(lag[2], lag[3], min((h - 2.1) / 1.5, 1.0));
}
// the flames' length at the moment the car goes up (1: none)
uniform float burst = 1.0;
// an airframe's cabin (FireVolume: a helicopter, glazed nearly all round): its inside fire broken into patches rather than one
// lit wall behind the glass (0: a car's, whole)
uniform float inside_break = 0.0;
// the player's cab (cab_clip.gdshaderinc's box): the march skips it
global uniform mat4 i76_cab_inv;
global uniform vec3 i76_cab_half;
#include "res://Shaders/fire_common.gdshaderinc"

varying vec3 v_world;

void vertex() {
	v_world = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
}

// the fire at a place: x the flame's density, y its temperature, z soot
vec3 fire_at(vec3 p, float t) {
	// (the place as the box has it, for the fade at the box's sides)
	vec3 p_box = p;
	float y = p.y - ground_y;
	vec2 uv0 = (p.xz - map_rect.xy) * map_rect.zw;
	float top_soft = textureLod(car_map, uv0, 2.0).r;
	// what is over the body is where the car was when it left: read the fire from there
	vec3 behind = lag_at(y - top_soft);
	if (dot(behind, behind) > 1e-6) {
		p -= behind;
		y = p.y - ground_y;
		uv0 = (p.xz - map_rect.xy) * map_rect.zw;
		top_soft = textureLod(car_map, uv0, 2.0).r;
	}
	// what is above the body leans with the air; a fast air makes a short torch
	// (close to the body the air is slowed: a fast air sweeps the flames back, it does not lay them flat)
	float speed = length(air.xz);
	float torch = 1.0 / (1.0 + speed / 14.0);
	vec2 felt = air.xz * (7.0 / (7.0 + speed));
	float hs = max(y - top_soft, 0.0);
	vec2 lean = felt * hs / (2.4 + 1.3 * hs);
	vec3 q = vec3(p.x - lean.x, p.y, p.z - lean.y);
	// (nothing burns far from the body: the map blurred wide says so)
	vec2 uvq = (q.xz - map_rect.xy) * map_rect.zw;
	vec4 far = textureLod(car_map, uvq, 3.6);
	if (far.r < 0.02 * body_top) return vec3(-1.0);
	// the zones along the car; over a stretch that burns low there is nothing higher up (the flames' and the soot's greatest
	// reach there), and that is known before any noise is read
	float zn = (q.z - body.y) / body.w;
	float we = 1.0 - smoothstep(-0.5, -0.22, zn);
	float wr = smoothstep(0.42, 0.66, zn);
	float hz = we * zone_heat.x + (1.0 - we) * (1.0 - wr) * zone_heat.y + wr * zone_heat.z;
	float hz_near = max(hz, 0.6 * max(zone_heat.x * (1.0 - smoothstep(-0.5, 0.1, zn)), max(zone_heat.y * (1.0 - smoothstep(0.5, 0.9, abs(zn - 0.1))), zone_heat.z * smoothstep(0.1, 0.66, zn))));
	if (y > body_top + 0.4 + 1.6 * flame_len * torch * 1.6 * (0.08 + 0.92 * hz_near)) return vec3(-1.0);
	// a slow warp of the whole: the fire's sides waver, more the higher it has risen (none inside the body). The noise lies in
	// the car's frame and streams with the felt air.
	vec3 P0 = vec3(p.x - 0.5 * lean.x, y * 0.42, p.z - 0.5 * lean.y) + vec3(seed * 3.1, 0.0, seed * 1.7);
	vec4 wv = texture(noise3, P0 * 0.14 + vec3(0.0, -t * 0.17, 0.0) - flow * 0.14);
	q.xz += (wv.rg - 0.5) * (0.1 + 0.8 * mix(0.45, 1.0, side_reach) * smoothstep(0.0, 1.5, hs));
	vec2 uv = (q.xz - map_rect.xy) * map_rect.zw;
	if (uv != clamp(uv, 0.001, 0.999)) return vec3(0.0);
	vec4 m = textureLod(car_map, uv, 0.0);
	float top = m.r;
	// how much of the place the body covers: the floor's number blended (50 where there is no body), so the body's outline is a
	// smooth line through the map's cells and not their steps. Near the outline the floor itself is the lowest of the four cells
	// round the place (between a covered cell and an open one there is no floor in between).
	float under = m.b;
	float cov = clamp((50.0 - m.b) / 49.0, 0.0, 1.0);
	if (cov > 0.01 && cov < 0.99) {
		ivec2 msz = textureSize(car_map, 0);
		ivec2 c0 = clamp(ivec2(floor(uv * vec2(msz) - 0.5)), ivec2(0), msz - 2);
		under = min(min(texelFetch(car_map, c0, 0).b, texelFetch(car_map, c0 + ivec2(1, 0), 0).b), min(texelFetch(car_map, c0 + ivec2(0, 1), 0).b, texelFetch(car_map, c0 + ivec2(1, 1), 0).b));
		cov = under < 20.0 ? clamp((50.0 - m.b) / (50.0 - under), 0.0, 1.0) : 0.0;
	}
	bool covered = cov > 0.5;
	float cs = smoothstep(0.35, 0.65, cov);
	// (beside the body the flame leaves by the car's openings, half way up it: it does not stand on the ground)
	// (nor low over the body's very edge, where it hung in front of a bumper as a curtain: a cell within the outline first)
	top = max(top, side_base * body_top * (1.0 - smoothstep(0.6, 0.95, cov)));
	// (the plume draws in a little as it rises: the reach beside the body shrinks with height, below)
	float rise = max(y - 0.7 * body_top, 0.0);
	float edge = m.g;
	// the smoke's reach: wider than the body, and wider the higher (the body's top blurred wide)
	float wide = far.r / max(body_top, 0.3);
	if (hz < 0.01 || (!covered && edge > 0.6 && wide < 0.03)) return vec3(0.0);

	// the noise: a slow warp, big billows and small licks climbing at their own speeds, carried a little by the air; the
	// flames are drawn out upward
	vec3 P = P0;
	vec3 warp = (wv.rgb - 0.5) * 0.45;
	float n1 = texture(noise3, P * 0.36 + warp - vec3(0.0, t * 0.62, 0.0) - flow * 0.36).r;
	vec3 P2 = vec3(P.x, P.y * 1.5, P.z);   // (the small licks less drawn out than the billows)
	float n2 = texture(noise3, P2 * 1.05 + warp * 1.7 - vec3(0.0, t * 2.6, 0.0) - flow * 1.05).g;
	// (the ridges of the big noise: the flames' bright creases)
	float ridge = 1.0 - abs(2.0 * n1 - 1.0);
	float n = smoothstep(0.1, 0.9, 0.46 * n1 + 0.4 * n2 + 0.14 * ridge);
	// some stretches of the fire burn harder than others, slowly changing: flames of every size
	float vary = 0.4 + 1.2 * smoothstep(0.15, 0.85, wv.a);

	// the body's fire: all of its inside; beside and above it, only so far from a vent as it has risen
	// (over the body the vents' distance closes the flame over the panels below; beside it, flame stands only near a vent)
	// (never a thin sheet: where flame stands beside the body it is a hand's width at least, or it is not there)
	// the vents do not all burn at once: each stretch of the car's outline comes and goes on its own slow clock
	vec4 gn = texture(noise3, vec3(q.x * 0.21 + seed, t * 0.11, q.z * 0.21));
	float gate = smoothstep(0.42, 0.62, gn.a);
	float beside = smoothstep(0.35, 0.5, wv.b) * gate;
	float reach = side_reach * (0.28 + 0.25 * wv.b) / (1.0 + 0.25 * rise);
	float fringe = mix(beside * (1.0 - smoothstep(min(0.1, 0.4 * reach), reach, edge)), 1.0, cs);
	float above = y - top;
	// (inside the body, where the body is: not where the lean has carried the place it is read from)
	// (and well within the outline: the fire inside never shows outside the panels as a strip of flame down to the floor)
	bool inside = cov > 0.85 && above < 0.0 && y > under - 0.03 && uv0 == clamp(uv0, 0.001, 0.999) && textureLod(car_map, uv0, 2.0).b < 10.0;
	float len = max(flame_len * burst * torch * vary * (0.08 + 0.92 * hz), 0.05);
	float v = clamp(above / len, 0.0, 2.0);
	float shade = above > 0.0 ? smoothstep(-0.1, 0.2, above - 0.3 * min(max(m.g, 0.0), 0.5) + (n1 - 0.5) * 0.35) : (inside ? 1.0 : 0.0);
	// along the cabin the flame in the open air starts at the roof's edge: it leaves by the top of a window opening and wraps the
	// roof, and the openings stay clear to show the fire inside
	float wc = (1.0 - we) * (1.0 - wr);
	if (!inside) shade *= mix(1.0, smoothstep(body_top - 0.3, body_top - 0.02, y + (n2 - 0.5) * 0.12), wc * step(belt_y + 0.2, body_top));
	float s1 = hz > 0.01 ? fringe * shade * (1.12 - v) - n * (0.2 + 1.05 * v) - (1.0 - hz) * 0.25 : -1.0;
	// (the flames draw in as they rise: their tops keep within the body's outline, the more the less they reach beside it)
	s1 -= (1.0 - side_reach) * 0.9 * smoothstep(0.1, 0.9, v) * (1.0 - smoothstep(0.38, 0.62, wide));
	// (the strip the fire rises from: outside it no flame in the open air; its edge wavers with the slow noise)
	if (strip.x < 0.999) {
		float across = abs((q.x - body.x) / max(body.z, 0.1) - strip.y) + (wv.a - 0.5) * 0.12;
		s1 -= 1.4 * smoothstep(strip.x - 0.1, strip.x + 0.1, across);
	}
	if (strip_len.x < 0.999) {
		float along = abs((q.z - body.y) / max(body.w, 0.1) - strip_len.y) + (wv.a - 0.5) * 0.12;
		s1 -= 1.4 * smoothstep(strip_len.x - 0.1, strip_len.x + 0.1, along);
	}
	// (the crown: a flame standing on the bonnet, the boot or beside a sill started at whatever height that was)
	float crowned = smoothstep(crown_y - 0.18 * body_top, crown_y - 0.02 * body_top, textureLod(car_map, uv, 1.0).r);
	s1 -= 1.4 * (1.0 - crowned);
	if (inside) s1 = hz > 0.01 ? (0.55 + 0.45 * hz) * (1.0 - 0.5 * inside_break) - n * (0.35 + 0.9 * inside_break) : -1.0;
	if (inside && inside_width < 0.999) s1 -= 1.4 * smoothstep(inside_width - 0.1, inside_width + 0.1, abs((p.x - body.x) / max(body.z, 0.1) - strip.y) + (wv.a - 0.5) * 0.12);

	// (past its top the flame ends, no loose scraps)
	s1 -= 0.3 * smoothstep(0.7, 1.05, v);
	// ripples: now and then a thin flame runs over the outside of the hull (all round it for a moment as the car goes up)
	if (ripple > 0.0 && cs < 0.99 && m.r > 0.05) {
		float run = smoothstep(0.55 - 0.4 * min(ripple, 1.0), 0.75, texture(noise3, vec3(q.x * 0.35, t * 0.45 + seed, q.z * 0.35)).g);
		// (on the hull itself: within a hand's width of the outline, not down the skirt to the ground beside the car)
		float sr = min(ripple, 1.0) * run * (1.0 - cs) * (1.0 - smoothstep(0.04, 0.12, edge)) * (1.0 - abs(y - (m.r - 0.12)) / 0.24) - n * 0.55;
		if (sr > s1) { s1 = sr; v = 0.55; }
	}
	float s = s1;
	float vv = v;
	float dens = smoothstep(0.0, 0.15, s);
	// hot low in the flame and in its body, cooler at its skin and toward its top; its own noise makes the bright sheets and the
	// dark folds (the noise that cuts the flame's edge is the same all along the edge)
	vec4 tn = texture(noise3, P2 * 0.74 + warp * 1.4 + vec3(0.37, -t * 1.7, 0.61) - flow * 0.74);
	float sheet = smoothstep(0.25, 0.75, tn.b);
	float pocket = smoothstep(0.55, 0.8, tn.a) * smoothstep(0.1, 0.5, vv);
	float temp = clamp((0.6 + 0.4 * smoothstep(0.0, 0.4, s)) * mix(0.62, 0.27, clamp(vv, 0.0, 1.0)) * (0.48 + 0.85 * sheet) * (1.0 - 0.72 * pocket), 0.0, 1.0);
	// (the small noise's ridges: thin bright licks in the flame's face)
	float lick = 1.0 - abs(2.0 * n2 - 1.0);
	temp *= 0.78 + 0.2 * n2 + 0.42 * lick * lick * lick;
	if (inside) {
		// the fire seen inside the shell: brighter and darker patches moving through it, dark red through orange to yellow, sooty
		// pockets near black; it follows the burn: full in the burn, dimming through the fade, a low uneven ember glow in the smoulder
		float lev = clamp(hz / 0.85, 0.0, 1.0);
		float patch = smoothstep(0.3, 0.7, 0.55 * n1 + 0.45 * tn.b);
		float sooty = smoothstep(0.58, 0.82, tn.a + 0.15 * (wv.b - 0.5));
		temp = clamp(mix(0.2, 0.7, patch) * mix(0.22, 1.0, sqrt(lev)) * (1.0 - 0.75 * sooty) - 0.2 * inside_break, 0.0, 1.0);
	}
	// (a flame too cool to glow is not drawn)
	if (!inside) dens *= smoothstep(0.1, 0.2, temp);
	// the soot: black smoke rolling out of the flames' upper half and on up, in billows, spreading as it climbs
	float sv = max(above, 0.0) / len;
	float lump = 0.5 * wv.b + 0.32 * n1 + 0.18 * tn.a;
	// (rags of it among the flames' tops, more over them, thinning out above: the smoke proper carries on from there)
	float reach2 = wide + (wv.a - 0.5) * 0.3;
	float spread = smoothstep(0.4, 0.55, reach2);
	float soot = hz > 0.01 && !inside ? spread * smoothstep(0.5, 0.58, lump) * smoothstep(0.5, 1.05, sv + (n1 - 0.5) * 0.5) * (1.0 - smoothstep(1.2, 1.8, sv)) * smoothstep(0.2, 0.7, hz) : 0.0;
	soot *= smoothstep(0.85 * body_top, body_top + 0.7, y);
	// (the soot is the flames' own: over the strip they rise from and a little beside it, not over the whole car)
	if (strip.x < 0.999) soot *= 1.0 - smoothstep(strip.x + 0.05, strip.x + 0.3, abs((q.x - body.x) / max(body.z, 0.1) - strip.y) + (wv.a - 0.5) * 0.12);
	if (strip_len.x < 0.999) soot *= 1.0 - smoothstep(strip_len.x + 0.05, strip_len.x + 0.3, abs((q.z - body.y) / max(body.w, 0.1) - strip_len.y) + (wv.a - 0.5) * 0.12);
	soot *= smoothstep(crown_y - 0.5 * body_top, crown_y - 0.1 * body_top, textureLod(car_map, uv, 2.0).r);
	vec3 edge3 = min(p_box - box_min, box_max - p_box);
	soot *= smoothstep(0.0, 0.6, min(edge3.x, edge3.z)) * smoothstep(0.0, 1.5, edge3.y);
	// its shade, kept in the temperature's place when there is no flame: 0 black .. 1 its lightest
	if (dens < 0.02) temp = clamp(0.25 + 0.75 * tn.b, 0.0, 1.0);
	return vec3(dens, temp, soot * (1.0 - dens) * soot_amount);
}

void fragment() {
	vec3 cam = (fire_inv * vec4(CAMERA_POSITION_WORLD, 1.0)).xyz;
	vec3 rd_w = normalize(v_world - CAMERA_POSITION_WORLD);
	vec3 rd = normalize(mat3(fire_inv) * rd_w);
	// the ray through the box
	vec3 inv = 1.0 / (abs(rd) + 1e-6) * sign(rd + 1e-9);
	vec3 a = (box_min - cam) * inv;
	vec3 b = (box_max - cam) * inv;
	vec3 lo = min(a, b);
	vec3 hi = max(a, b);
	float t0 = max(max(lo.x, max(lo.y, lo.z)), 0.05);
	float t1 = min(hi.x, min(hi.y, hi.z));
	// as far as the scene
	float depth = texture(depth_tex, SCREEN_UV).r;
	vec4 vp = INV_PROJECTION_MATRIX * vec4(SCREEN_UV * 2.0 - 1.0, i76_ndc_depth(depth), 1.0);
	float scene = length(vp.xyz / vp.w);
	t1 = min(t1, scene);
	if (t1 <= t0) discard;
	float span = t1 - t0;
	float count = clamp(ceil(span / max(0.085, 0.012 * t0)), 6.0, max_steps);
	float ds = span / count;
	// (each fragment starts its march somewhere else in its first step, and elsewhere again the next frame: grain, not bands)
	vec2 grain = FRAGCOORD.xy + 37.0 * floor(mod(TIME * 60.0, 61.0));
	float jitter = fract(sin(dot(grain, vec2(12.9898, 78.233))) * 43758.5453);
	vec3 sum = vec3(0.0);
	float tr = 1.0;
	float t = TIME;
	bool cab = i76_cab_half.x > 0.0;
	mat4 to_cab = i76_cab_inv * fire_xf;
	// the march: a stride twice as long far from any fire, a step through empty air near it, half steps once in the fire
	// (its skin, where nearly all that is seen lies, is sampled twice as finely)
	bool was_empty = true;
	float d = t0 + jitter * ds;
	for (int i = 0; i < int(max_steps) * 2; i++) {
		if (d >= t1) break;
		vec3 p = cam + rd * d;
		if (cab) {
			vec3 c = abs((to_cab * vec4(p, 1.0)).xyz) - i76_cab_half;
			if (max(c.x, max(c.y, c.z)) < 0.0) { d += ds; continue; }
		}
		vec3 f = fire_at(p, t);
		if (f.x < 0.0) { was_empty = true; d += 2.0 * ds; continue; }
		if (f.x + f.z <= 0.001) { was_empty = true; d += ds; continue; }
		float step_len = 0.5 * ds;
		if (was_empty && i > 0) {
			// the fire's skin lies between the last step and this one: found by halving, so the skin is smooth, not stepped
			float lo_d = d - ds;
			float hi_d = d;
			for (int k = 0; k < 3; k++) {
				float mid = 0.5 * (lo_d + hi_d);
				vec3 g = fire_at(cam + rd * mid, t);
				if (g.x + g.z > 0.001) hi_d = mid; else lo_d = mid;   // (a far place reads -1: empty)
			}
			step_len = clamp(d - hi_d, 0.1 * ds, ds) + 0.25 * ds;
		}
		was_empty = false;
		// soft where it meets the scene
		float soft = clamp((scene - d) / 0.12, 0.0, 1.0);
		float flame = f.x * soft;
		float soot = f.z * soft;
		float ext = (flame * 11.0 + soot * 10.0) * step_len;
		float al = 1.0 - exp(-ext);
		vec3 glow = texture(fire_ramp, vec2(f.y, 0.5)).rgb * gain * smoothstep(0.04, 0.3, f.y);
		// the smoke: black to a dark grey by its own shade, a little of the fire's light in it where it is among the flames
		// (by night it is black against the sky: only daylight greys it)
		vec3 dark = mix(vec3(0.006, 0.005, 0.005), vec3(0.045, 0.042, 0.04), f.x > 0.02 ? 0.2 : f.y) * (0.04 + 0.96 * smoothstep(0.25, 1.0, fire_scene_light));
		dark = mix(dark, vec3(0.25, 0.05, 0.005), smoothstep(0.0, 0.5, f.x));
		float share = flame * 11.0 / max(flame * 11.0 + soot * 10.0, 1e-4);
		sum += tr * al * mix(dark, glow, share);
		tr *= 1.0 - al;
		if (tr < 0.02) break;
		d += 0.5 * ds;
	}
	float alpha = 1.0 - tr;
	if (alpha < 0.004) discard;
	ALBEDO = sum;
	ALPHA = alpha;
}
