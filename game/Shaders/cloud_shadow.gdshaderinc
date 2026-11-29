// The shadow a cloud casts on the ground, the cars and the bushes (docs/cloud-shadows.md).
// The modern sky's own clouds are the source, so a shadow falls under the cloud that shows above it and both
// drift together. Nothing is drawn and no light is cast: the covering is a number, which is what lets it reach
// the whole extended terrain and the horizon's ring without a shadow cascade.
//
// With Volumetric clouds a point of the world follows the sun up to the layer the sky draws (fixed in the world,
// over the map's average ground) and takes the block of the cloud there, worked out from the same cover, at the same
// place and with the same wind, through cloud_layer.gdshaderinc, which the sky uses too: from the layer's own density
// along that way. The block is worked out once a texel into the cloud-shadow map (CloudShadowMap.cs) and looked up. With Flat clouds (and on the Compatibility renderer, which has only those) the point
// is slid up the sun onto the flat sky's dome, which follows the eye, and reads that sheet instead.
//
// The cloud takes the sun's direct light out of the surface; the sky's fill stays: a host scales ALBEDO, which
// the engine multiplies into the ambient as well, and gives the fill back through EMISSION, so a shaded surface
// goes to cool sky light rather than to black.
//
// Only the modern look calls it. C# holds the strength, and it is 0 in the 1997 look, which shadows
// nothing but its own props, and in anything that never asked for a sky (menus, the editor, a garage).
#ifndef I76_CLOUD_SHADOW
#define I76_CLOUD_SHADOW
#include "res://Shaders/compat.gdshaderinc"
#include "res://Shaders/cloud_layer.gdshaderinc"

global uniform float i76_cloud_shadow = 0.0;   // how much of the sun a thick cloud takes: 0 (the default) is off
global uniform vec3 i76_cloud_sun = vec3(0.0, 1.0, 0.0);   // Godot frame, toward the sun or moon, as i76_light_dir
global uniform vec3 i76_cloud_fill = vec3(0.0);   // what the sky gives a surface per unit albedo with the sun out
global uniform vec3 i76_cloud_anchor = vec3(0.0);   // Coords.ToGodot of the origin Rebase moved: the pattern's, not the dome's
global uniform vec2 i76_cloud_dome = vec2(6000.0, 5400.0);   // the sky's radius and drop, so the pattern is its pattern
global uniform float i76_cloud_time = 0.0;   // the sky's clock: the mission's seconds, stopped with it (MainClouds.UpdateClouds)
global uniform float i76_cloud_scroll = 0.02997;   // and its scroll per second, so the two drift together
global uniform vec3 i76_cloud_sky_ref = vec3(0.05, 0.12, 0.45);   // the open sky's colour and the clouds' (linear), the sky's own
global uniform vec3 i76_cloud_ref = vec3(0.8);                     // sky_ref and cloud_ref (SkyColours.Measure)
global uniform vec2 i76_cloud_span = vec2(0.03, 0.75);   // the sky's cover ramp over that cloudiness (I76_CLOUD_SPAN over it)
global uniform float i76_cloud_shine = 0.6;   // how much of a paint's mirror the thickest cloud takes
global uniform sampler2D i76_cloud_tex : source_color, filter_linear_mipmap, repeat_enable;
global uniform float i76_cloud_soft = 20.0;   // metres of ground a shade's edge spreads over (I76_CLOUD_SOFT)
// the volumetric layer's, off the sky's material (CloudShadow.SetLayer): on while the sky draws it
global uniform bool i76_cloud_volumetric = false;
global uniform vec4 i76_cloud_layer = vec4(1500.0, 450.0, 5000.0, 200.0);   // floor (game height), depth, cover_tile, shear
global uniform vec4 i76_cloud_drift = vec4(0.0, 0.0, -0.70710678, -0.70710678);   // wind x cloud_time (game x, z metres), the wind's way
global uniform vec4 i76_cloud_noise = vec4(200.0, 7200.0, 1.5, 0.7);   // warp, push_scale, stretch, slant_thin
global uniform vec4 i76_cloud_reach = vec4(13000.0, 60000.0, 6371000.0, 0.0);   // haze_distance, max_distance, planet_radius
global uniform vec3 i76_cloud_eye = vec3(0.0);   // the eye in game coordinates, as the sky's game_eye has it
global uniform sampler2D i76_cloud_cover_map : filter_linear_mipmap, repeat_enable;   // the sky's cover_map
global uniform sampler3D i76_cloud_push : filter_linear, repeat_enable;   // the sky's shape_noise_far
global uniform vec4 i76_cloud_map_box = vec4(0.0);   // the cloud-shadow map's centre (the cloud's frame), its width in metres, 1 when it is up
global uniform sampler2D i76_cloud_map : filter_linear, repeat_disable;   // i76_cloud_block a texel (CloudShadowMap.cs)

// how much cloud hangs over a dome coordinate: the sky's density() without its detail noise, which at
// the ground's scale would be a second, faster pattern the eye reads as dapples crawling over the road
float i76_cloud_cover(vec2 uv) {
	// one fetch at a coarse mip: the sheet's texels are metres of cloud, and a shadow's edge is soft.
	// i76_tex, because the sheet is made at run time and Compatibility would hand it over undecoded, which
	// would read as cloud where the sky shows open blue (docs/compatibility-renderer.md).
	// A texel's cloudiness is its place on the line from the sky's colour to the clouds', as the sky reads it
	// (sky_modern.gdshaderinc's density_col), so a sunset's clouds darker than their sky are cloud here too; the
	// cover is the sky's own smoothstep(0.03, 0.75) of that
	// (a mip as coarse as the softness: the dome's texture is 4 repeats across its 6000 radius at the crown)
	float lod = log2(max(i76_cloud_soft / (i76_cloud_dome.x * 0.25 / float(textureSize(i76_cloud_tex, 0).x)), 1.0));
	vec3 c = i76_tex(textureLod(i76_cloud_tex, uv, lod)).rgb;
	vec3 axis = i76_cloud_ref - i76_cloud_sky_ref;
	float den = smoothstep(-0.1, 1.15, dot(c - i76_cloud_sky_ref, axis) / max(dot(axis, axis), 1e-6));
	return smoothstep(i76_cloud_span.x, i76_cloud_span.y, den);
}

// the game frame mirrors Godot's Z
vec3 i76_cloud_sun_game() { return vec3(i76_cloud_sun.x, i76_cloud_sun.y, -i76_cloud_sun.z); }

// How much of the shade the volumetric layer casts down the sun's way through the point w (game x, z with the wind's
// drift taken off: the cloud's own frame) of the layer's middle, 0 in the open to 1 under the thickest cloud. It is
// the same for every point under that way whatever its height and whenever it is asked, since the cover moves
// with the wind as a whole: so it is worked out once a texel into the cloud-shadow map (cloud_shadow_map.gdshader,
// CloudShadowMap.cs) and the world's shaders look it up there.
float i76_cloud_block(vec2 w) {
	vec3 sg = i76_cloud_sun_game();
	float up = clamp(sg.y, 0.02, 1.0);
	float depth = i76_cloud_layer.y;
	vec2 wd = i76_cloud_drift.zw;
	// the coarse push, once at the middle: it changes over kilometres, the way crosses the layer in a few hundred metres
	vec3 q = i76_layer_q(w, 0.5, wd, i76_cloud_noise.z, depth);
	vec2 push = i76_layer_push(q.xz, i76_cloud_push, i76_cloud_noise.y, i76_cloud_noise.x);
	// soft: the cover a mip as coarse as the softness. The cloud's lumps and fibres, which the sky adds over the cover, are
	// smaller than that and are left out (at ground scale they would crawl under a car as dapples)
	float lod = log2(max(i76_cloud_soft / (i76_cloud_layer.z / float(textureSize(i76_cloud_cover_map, 0).x)), 1.0));
	// three looks along the sun's way through the layer, low, middle and high (sheared downwind as the sky's are): each
	// cloud's density is what lets through, straight up, 1 - 0.92 of the flat sky's cover there (the sky's
	// shape_density), so the way's optical depth is the mean of -log of that
	float od = 0.0;
	for (int j = 0; j < 3; j++) {
		float hf = (float(j) + 0.5) / 3.0;
		vec2 wj = w + sg.xz * ((hf - 0.5) * depth / up);
		float c = smoothstep(0.03, 0.75, textureLod(i76_cloud_cover_map, i76_layer_cover_uv(wj, hf, wd, i76_cloud_layer.w, push, i76_cloud_layer.z), lod).r);
		od -= log(1.0 - 0.92 * c);
	}
	// slanting, the way is thicker as the sky thickens a slanting view (slant_thin): not 1/sin, a cloud is no wall.
	// What the ground loses goes with that optical depth, not with the light the cloud turns aside: a veil sends
	// nearly all of its light on down, forward, and only a thick cloud sends much back up, so a wisp barely
	// registers and the thickest cloud straight up, 1 - 0.92 let through, is the whole of the strength
	float tau = od / 3.0 * pow(up, i76_cloud_noise.w - 1.0);
	return min(tau / 2.5257, 1.0);
}

// how much of the sun the volumetric layer lets through to a point of the world (Godot frame): the point's way up
// the sun meets the layer's middle, and the cloud's block there, from the map, is taken at the strength and faded
// with the distance as the sky fades its far clouds. 1 where the way misses the layer
float i76_cloud_layer_shade(vec3 world, float strength) {
	vec3 sg = i76_cloud_sun_game();
	vec3 p = (i76_cloud_anchor + world) * vec3(1.0, 1.0, -1.0) - i76_cloud_eye;   // from the eye, as the sky's march has it
	float planet = i76_cloud_reach.z;
	// the way's height over the layer's curved middle, h0 + gy t + k t^2: the sky's floor_height along p + sg t
	float h0 = i76_cloud_eye.y + p.y - i76_cloud_layer.x - 0.5 * i76_cloud_layer.y + dot(p.xz, p.xz) / (2.0 * planet);
	float gy = sg.y + dot(p.xz, sg.xz) / planet;
	float k = dot(sg.xz, sg.xz) / (2.0 * planet);
	if (h0 >= 0.0 || gy <= 0.0) {
		return 1.0;   // above the layer's middle, or a way that never climbs to it
	}
	// the crossing: the straight way's, and one Newton step for the floor's curve (a few metres even 60 km off)
	float t = -h0 / gy;
	t -= k * t * t / (gy + 2.0 * k * t);
	// far off the sky fades its clouds into the horizon's haze (its aerial()) and draws none past max_distance:
	// their shade goes with them, by where the cloud is
	vec3 mid = p + sg * t;
	float dist = length(mid);
	if (dist >= i76_cloud_reach.y) {
		return 1.0;
	}
	float x = dist / i76_cloud_reach.x;
	strength *= exp(-x * x);
	if (strength < 0.002) {
		return 1.0;
	}
	vec2 w = i76_cloud_eye.xz + mid.xz - i76_cloud_drift.xy;
	float block;
	if (i76_cloud_map_box.w > 0.0) {
		// past the map's edge the haze has long taken the shade (the map reaches over 30 km)
		vec2 uv = (w - i76_cloud_map_box.xy) / i76_cloud_map_box.z + 0.5;
		if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0)))) {
			return 1.0;
		}
		block = textureLod(i76_cloud_map, uv, 0.0).r;
	} else {
		block = i76_cloud_block(w);   // no map (I76_CLOUD_MAP=0): the same, read here
	}
	return 1.0 - strength * block;
}

// how much of the sun reaches a point of the world (Godot frame): 1 in the open and wherever no cloud the sky
// draws is up the sun from it, 1 - i76_cloud_shadow under the thickest cloud
float i76_cloud_shade(vec3 world) {
	if (i76_cloud_shadow <= 0.0) {
		return 1.0;
	}
	// as the sun goes low, its shadow lands a map away from the cloud that cast it and that far out the sky
	// has already faded its own clouds into the horizon: better no shade than a streak no cloud accounts for
	float strength = i76_cloud_shadow * smoothstep(0.08, 0.3, i76_cloud_sun.y);
	if (strength <= 0.0) {
		return 1.0;
	}
	if (i76_cloud_volumetric) {
		return i76_cloud_layer_shade(world, strength);
	}
	// the flat sky's dome, in the eye's frame (the eye taken to be at the origin)
	vec3 o = world + vec3(0.0, i76_cloud_dome.y, 0.0);   // from the sheet's centre, which is below the eye
	float c = dot(o, o) - i76_cloud_dome.x * i76_cloud_dome.x;
	// Outside that sphere there is no sheet at all: the sky's dome is 6000 of radius with its crown 600 over
	// the eye, so it stops being over the ground about 2600 out, and everything further than that shows the sky
	// behind it rather than cloud above it. Shading out there anyway - which the old projection onto the crown's
	// height did across the whole map, and over the 3D horizon's 1 to 3 km peaks, where the projection also ran
	// backwards - is what read as cloud rendered through the distant mountains.
	if (c >= 0.0) {
		return 1.0;   // the sun here comes from a part of the sky the sheet is not over
	}
	float b = dot(o, i76_cloud_sun);
	float k = -b + sqrt(b * b - c);   // the far crossing, the sheet above; c < 0 keeps the root real
	vec3 hit = world + i76_cloud_sun * k;
	// and only for the part of the sheet the sky shows: below a few degrees it fades its own clouds to the
	// horizon colour, so a shade down there would come from a cloud nobody can see. The rim of the dome is
	// where the crossing runs into the horizon, so this is also what ends the shade rather than a hard cut.
	strength *= smoothstep(0.0, 0.12, hit.y / max(length(hit), 1.0));
	if (strength <= 0.0) {
		return 1.0;
	}
	// the sky samples its sheet in the game frame, which mirrors Godot's Z, on the sky's clock (i76_cloud_time). The
	// anchor goes on at this end only, so the cloud pattern is the map's while the dome remains the eye's.
	vec2 q = (hit + i76_cloud_anchor).xz * vec2(1.0, -1.0);
	vec2 uv = (q / i76_cloud_dome.x + 0.5) * 4.0 + vec2(i76_cloud_time * i76_cloud_scroll);
	return 1.0 - strength * i76_cloud_cover(uv);
}

// what the sky gives back where the cloud took the sun: the host adds it to EMISSION, times the albedo,
// before scaling ALBEDO by the shade. Metals take their fill from reflections, not from this, and the
// engine gives no ambient to a metal at all, so they get none back.
vec3 i76_cloud_fill_back(float shade, float metallic) {
	return i76_cloud_fill * (1.0 - shade) * (1.0 - metallic);
}

// how much of a gloss surface's mirror a cloud leaves, for a host to put on SPECULAR and CLEARCOAT.
// Scaling ALBEDO takes the sun out of everything the albedo feeds, but a car's hull is mostly reflection,
// and the engine has no per-pixel hold on the sun's specular: it is one light, and its own multipliers are
// per light, not per shade. So a gloss hull stays mirror-bright on a desert the sheet has gone dark over,
// which is the one place the pasted-on look the whole feature exists to stop comes straight back. What is
// taken is a share of the shine and not all of it, because the same f0 that catches the sun catches the
// sky, and a cloud overhead is not the sun going out. Only the hosts that are painted want this: the
// terrain and the road are rough enough that they show the shade through the albedo alone.
float i76_cloud_polish(float shade) {
	// the square root is a bias towards the thin end of the sheet: a haze takes the sun's glint off a
	// car well before it takes the light out of the ground, because the glint is one direction and the
	// first wisp is already in it. Linear, a cloud that visibly greys the desert leaves a hull mirror-bright.
	return 1.0 - i76_cloud_shine * sqrt(1.0 - shade);
}
#endif
