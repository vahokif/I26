// A HUD overlay (the target box, the 2D panels, the chase crosshair, the handset) drawn through the
// HUD's display curve (hud_tone.gdshaderinc): its colours as the 3D dash's art shows.
shader_type canvas_item;

#include "res://Shaders/hud_tone.gdshaderinc"

void fragment() {
	COLOR.rgb = hud_tone(COLOR.rgb);
}
