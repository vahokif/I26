// Cut-out faces, drawn from both sides (object.gdshaderinc); modern look.
// The key is anti-aliased: alpha-to-coverage with an edge one texel wide, so a wheel's tyre and the
// like keep a smooth silhouette (a hard discard steps along the texels).
shader_type spatial;
// depth_prepass_alpha: alpha to coverage puts these faces in the alpha pass; their depth is written ahead of the opaque pass all
// the same, so the smoke layer (which reads the depth after the opaque pass) hides the smoke behind a wheel (SmokeLayer.KeyedPriority)
render_mode cull_disabled, alpha_to_coverage, depth_prepass_alpha;
#define KEY_COVERAGE
#include "res://Shaders/object.gdshaderinc"
