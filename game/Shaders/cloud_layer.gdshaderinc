// The volumetric cloud layer's placement, shared by the sky that draws it (sky_volumetric.gdshaderinc) and the shade it
// casts on the ground (cloud_shadow.gdshaderinc), so the two read the same cover at the same place: a shade cannot sit
// anywhere but under its cloud. Functions only; each caller passes its own uniforms.
#ifndef I76_CLOUD_LAYER
#define I76_CLOUD_LAYER

// the smallest t >= 0 where a ray's height over the layer's floor, h0 + gy t + k t^2, is x (or -1: never)
float i76_first_at(float h0, float gy, float k, float x) {
	float c = h0 - x;
	if (k < 1e-12) { float t = -c / gy; return (abs(gy) > 1e-6 && t >= 0.0) ? t : -1.0; }
	float disc = gy * gy - 4.0 * k * c;
	if (disc < 0.0) return -1.0;
	float sq = sqrt(disc);
	float q = -0.5 * (gy + (gy >= 0.0 ? sq : -sq));
	float r1 = q / k, r2 = abs(q) > 1e-12 ? c / q : r1;
	float lo = min(r1, r2), hi = max(r1, r2);
	return lo >= 0.0 ? lo : (hi >= 0.0 ? hi : -1.0);
}

// the noise's place for a point at w (game x, z with the wind's drift taken off) hf of the way up the layer: drawn out
// stretch times along the wind's way wd
vec3 i76_layer_q(vec2 w, float hf, vec2 wd, float stretch, float depth) {
	vec2 ws = w - wd * dot(w, wd) * (1.0 - 1.0 / stretch);
	return vec3(ws.x, hf * depth, ws.y);
}

// metres the coarse noise pushes the cover about at the noise's place qxz (the same all the way up the layer). Read with
// the place within a texel eased: linearly the noise creased the cover along its texel grid
vec2 i76_layer_push(vec2 qxz, sampler3D noise, float push_scale, float warp) {
	float nn = float(textureSize(noise, 0).x);
	vec2 tc = qxz / push_scale * nn + 0.5;
	vec2 fc = fract(tc);
	tc = (floor(tc) + fc * fc * (3.0 - 2.0 * fc) - 0.5) / nn;
	vec2 push = vec2(textureLod(noise, vec3(tc.x, 0.5 / nn, tc.y), 0.0).r, textureLod(noise, vec3(tc.y + 0.37, 9.5 / nn, tc.x + 0.61), 0.0).r) - 0.5;
	return push * (2.0 * warp);
}

// where the cover is read for a point at w, hf of the way up, pushed by push metres: in repeats of the cover, the layer
// sheared shear metres downwind from its floor to its roof
vec2 i76_layer_cover_uv(vec2 w, float hf, vec2 wd, float shear, vec2 push, float tile) {
	return (w + wd * (shear * hf) + push) / tile;
}
#endif
