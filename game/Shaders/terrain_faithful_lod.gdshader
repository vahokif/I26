// The engine's terrain light on the smoothed surface's levels of detail (Smooth Terrain on: TerrainLodMesh, as the modern look draws
// them, morph and all): terrain_faithful.gdshaderinc with LOD_MESH.
shader_type spatial;
render_mode cull_back;

#define LOD_MESH
#include "res://Shaders/terrain_faithful.gdshaderinc"
