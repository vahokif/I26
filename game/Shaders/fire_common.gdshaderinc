// The fires' common colour (FireVolume, the hints): a flame's density and temperature to a premultiplied
// colour. Hot gas glows by the blackbody ramp (fire_ramp: FireRules.Blackbody, over 1 in the core), laid part over the scene and
// part added (translucent, not additive: additive washes the deep reds out); where the flame has cooled what is left is its soot,
// red-brown pockets going black, so a tongue ends in smoke and not in a clean tip.
uniform sampler2D fire_ramp : filter_linear, repeat_disable;
// the mission's light on the soot (1 by day, lower at night); the glow needs none
uniform float fire_scene_light = 1.0;

vec4 fire_shade(float dens, float temp) {
	dens = clamp(dens, 0.0, 1.0);
	temp = clamp(temp, 0.0, 1.0);
	vec3 glow = texture(fire_ramp, vec2(temp, 0.5)).rgb;
	float lit = dens * smoothstep(0.06, 0.3, temp);
	float soot = dens * (1.0 - smoothstep(0.1, 0.34, temp)) * 0.75;
	vec3 sooty = mix(vec3(0.02, 0.016, 0.014), vec3(0.16, 0.03, 0.005), smoothstep(0.04, 0.2, temp)) * fire_scene_light;
	return vec4(glow * lit + sooty * soot * (1.0 - lit), clamp(lit * 0.6 + soot, 0.0, 1.0));
}
