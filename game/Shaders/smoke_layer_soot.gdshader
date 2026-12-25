// The rebuilt smoke's soot over the scene (SmokeModel's stage 3; SmokeLayer.cs, SmokeModel.cs): soot puts out blue light
// more than red (12 to 16 m2/g at 405 nm against 8.7 at 633), so thin black smoke browns what is behind it instead of greying it.
// The smoke layer's second target holds each pixel's sooty optical depth (b); this full-screen pass multiplies the scene by the
// extra extinction of green and blue, before smoke_layer.gdshader lays the smoke itself over it (which takes the red's, the least).
shader_type spatial;
render_mode unshaded, blend_mul, depth_test_disabled, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled;

uniform sampler2D layer_d : filter_linear, repeat_disable;
// a mirror's layer: its picture's size (as smoke_layer.gdshader)
uniform vec2 view_size = vec2(0.0);
// the extra extinction of red, green and blue per unit of sooty optical depth (SmokeLayer.SootExtra)
uniform vec3 soot_extra = vec3(0.0, 0.1, 0.28);
uniform bool probe_off = false;   // I76_SMOKE_PROBE's fixed-opacity frame: no soot

void vertex() {
	POSITION = vec4(VERTEX.xy * 2.0, 0.5, 1.0);
	if (view_size.x > 0.0 && any(greaterThan(abs(VIEWPORT_SIZE - view_size), vec2(0.5)))) POSITION = vec4(2.0, 2.0, 2.0, 1.0);
}

void fragment() {
	float soot = texture(layer_d, SCREEN_UV).b;
	if (soot < 0.002 || probe_off) discard;
	ALBEDO = exp(-min(soot * soot_extra, vec3(0.2877)));   // at most a quarter put out (SmokeRules.SootMost), so the composite's cap holds with it
}
