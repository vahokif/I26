// The smoke layer's composite rule (smoke_layer.gdshader, headlight_glare.gdshader; SmokeSum.cs has the same numbers and the
// tests hold them together): the layer adds the puffs' optical depths, so the opacity over the scene is 1 - exp(-depth), with no
// cap: many puffs build toward opaque. The depth of the smoke within a few metres of the eye (the distance target's g) is eased
// to at most I76_SMOKE_NEAR_CAP (half the view through it), so the driver's own smoke never blinds the view; thick smoke is drawn
// darker (i76_smoke_shade). i76_smoke_cap is 1 while the layer is in use and 0 when not; i76_smoke holds, per pixel, the
// depth-weighted smoke distance (r, at 1/64 of a metre), the near depth (g) and the depth (a).
#ifndef I76_SMOKE_CAP_INC
#define I76_SMOKE_CAP_INC
global uniform float i76_smoke_cap;
const float I76_SMOKE_NEAR_CAP = 0.7;
float i76_smoke_tau(float tau, float near) { near = clamp(near, 0.0, max(tau, 0.0)); return tau - near + I76_SMOKE_NEAR_CAP * (1.0 - exp(-near / I76_SMOKE_NEAR_CAP)); }
float i76_smoke_alpha(float tau, float near) { return i76_smoke_cap > 0.0 ? 1.0 - exp(-i76_smoke_tau(tau, near)) : 0.0; }
float i76_smoke_shade(float tau) { float k = 0.5 * max(tau - 1.0, 0.0); return 1.0 - 0.7 + 0.7 * (k < 1e-4 ? 1.0 : (1.0 - exp(-k)) / k); }
#endif
