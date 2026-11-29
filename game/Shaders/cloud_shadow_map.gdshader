// The cloud-shadow map (CloudShadowMap.cs, docs/cloud-shadows.md): i76_cloud_block for each texel, over a square of the
// layer's middle in the cloud's own frame (game x, z with the wind's drift taken off). The cover moves with the wind as
// a whole, so a texel's value holds for as long as the sun stands where it is: the map is drawn again only when the eye
// has moved far enough across it, and the world's shaders look a point's shade up in it with one fetch.
shader_type canvas_item;
render_mode unshaded, blend_disabled;
#include "res://Shaders/cloud_shadow.gdshaderinc"

uniform vec2 centre;          // the map's middle, the cloud's frame (snapped to whole texels)
uniform float width = 72000.0;   // metres across

void fragment() {
	// (a texel's middle: UV is that already)
	COLOR = vec4(i76_cloud_block(centre + (UV - 0.5) * width), 0.0, 0.0, 1.0);
}
