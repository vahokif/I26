// The modern look's tyre dust (TyreDust.cs): one emitter a car, its particles in world space. Each new particle starts at one
// of the four tyres' contact points (picked by their strengths, wheel_k.w), spread along the path the car drove this frame,
// with part of the car's velocity and a kick up and out; it then slows to the wind, rises slowly and grows.
// CUSTOM: x seed, y age (s), z opacity (the tyre's strength), w life (s); the draw pass (tyre_dust.gdshader) reads them.
shader_type particles;
render_mode disable_force;

uniform vec4 wheel_0;   // front left, front right, rear left, rear right: xyz the contact point (world), w the tyre's weight (its strength, less at the front)
uniform vec4 wheel_1;
uniform vec4 wheel_2;
uniform vec4 wheel_3;
uniform vec3 car_vel;   // the car's velocity (world, m/s)
uniform vec3 car_right = vec3(1.0, 0.0, 0.0);   // the car's right (world)
uniform vec3 wind;      // m/s
uniform vec3 dust_colour : source_color = vec3(0.62, 0.52, 0.40);
uniform float front_share = 0.35;   // the front tyres' weights are their strengths times this (TyreDust.FrontShare)
uniform float life = 1.6;   // the longest a particle lives (the emitter's lifetime)

uint hash(uint x) {
	x ^= x >> 16u; x *= 0x7feb352du;
	x ^= x >> 15u; x *= 0x846ca68bu;
	x ^= x >> 16u;
	return x;
}

float rnd(inout uint s) {
	s = hash(s);
	return float(s & 0xffffffu) / 16777216.0;
}

void start() {
	uint s = hash(NUMBER * 747796405u + RANDOM_SEED);
	float total = wheel_0.w + wheel_1.w + wheel_2.w + wheel_3.w;
	if (total <= 0.001) {
		ACTIVE = false;
	} else {
		float pick = rnd(s) * total;
		// 0 front left, 1 front right, 2 rear left, 3 rear right
		vec4 w = wheel_3;
		float side = 1.0, strength;
		if (pick < wheel_0.w) { w = wheel_0; side = -1.0; }
		else if (pick < wheel_0.w + wheel_1.w) w = wheel_1;
		else if (pick < wheel_0.w + wheel_1.w + wheel_2.w) { w = wheel_2; side = -1.0; }
		strength = pick < wheel_0.w + wheel_1.w ? min(w.w / front_share, 1.0) : w.w;
		// along the frame's path (the emitter starts a frame's particles together), a little round the tyre
		vec3 p = w.xyz - car_vel * DELTA * rnd(s);
		p += vec3(rnd(s) - 0.5, 0.0, rnd(s) - 0.5) * 0.35 + vec3(0.0, 0.08 + 0.15 * rnd(s), 0.0);
		TRANSFORM = mat4(1.0);
		TRANSFORM[3].xyz = p;
		// part of the car's speed (the wheel throws it back, the wake drags it on), out to the tyre's side and up
		vec3 out_dir = car_right * side * (0.3 + 0.9 * rnd(s));
		VELOCITY = car_vel * (0.25 + 0.3 * rnd(s)) + out_dir + vec3((rnd(s) - 0.5) * 0.8, 0.7 + 1.3 * rnd(s), (rnd(s) - 0.5) * 0.8);
		float l = life * (0.55 + 0.45 * rnd(s));
		CUSTOM = vec4(rnd(s), 0.0, strength, l);
		COLOR = vec4(dust_colour * (0.9 + 0.2 * rnd(s)), 1.0);
	}
}

void process() {
	CUSTOM.y += DELTA;
	if (CUSTOM.y > CUSTOM.w) {
		ACTIVE = false;
	}
	// air drag toward the wind, and a slow rise
	float k = 1.0 - exp(-2.4 * DELTA);
	VELOCITY.xz = mix(VELOCITY.xz, wind.xz, k);
	VELOCITY.y = mix(VELOCITY.y, 0.3, 1.0 - exp(-1.8 * DELTA));
	float t = clamp(CUSTOM.y / max(CUSTOM.w, 0.01), 0.0, 1.0);
	float s0 = 0.6 + 0.3 * fract(CUSTOM.x * 13.7), s1 = 1.8 + 1.0 * fract(CUSTOM.x * 7.31);
	float size = mix(s0, s1, 1.0 - (1.0 - t) * (1.0 - t)) * (0.6 + 0.4 * CUSTOM.z);
	TRANSFORM[0] = vec4(size, 0.0, 0.0, 0.0);
	TRANSFORM[1] = vec4(0.0, size, 0.0, 0.0);
	TRANSFORM[2] = vec4(0.0, 0.0, size, 0.0);
}
