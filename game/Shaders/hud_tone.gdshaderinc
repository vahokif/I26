// The HUD's display curve (I76.Formats.Imaging.HudTone, Ui/HudToneMaterial.cs): a 2D overlay's sRGB colour as the screen shows the
// cockpit's painted art on the 3D dash, through the same tonemap and colour correction (the 3D card's gamma ramp, Monitor Brightness).
// 256 entries a channel; off (no table yet: the shell, a test) the colour as it is.
global uniform sampler2D i76_hud_tone : filter_linear, repeat_disable;
global uniform bool i76_hud_tone_on;

vec3 hud_tone(vec3 c) {
	if (!i76_hud_tone_on) return c;
	vec3 u = clamp(c, 0.0, 1.0) * (255.0 / 256.0) + 0.5 / 256.0;
	return vec3(texture(i76_hud_tone, vec2(u.r, 0.5)).r, texture(i76_hud_tone, vec2(u.g, 0.5)).g, texture(i76_hud_tone, vec2(u.b, 0.5)).b);
}
