using Godot;

namespace I76.Game.Sim;

/// <summary>
/// The Spiked Hubs' look (the port's restored cut special, docs/hidden-content.md §6.8): a steel collar on each wheel's hub and a
/// fluted cone standing out from it along the axle, Ben-Hur's chariot, made here (the game has the plate and nothing else). Each is
/// a child of its wheel's node, so it turns with the wheel and steers with it; the flutes catch the light as it turns. Flat faces in
/// both looks; the material is a flat-coloured face's (MaterialLibrary.ForColour), which each look draws its own way.
/// </summary>
public static class SpikedHubs
{
    /// <summary>The spike for a wheel of rest height (radius) <paramref name="r"/>, pointing along +X from its base at the origin.</summary>
    public static ArrayMesh Mesh(float r, Material steel)
    {
        float collar = 0.21f * r, outer = 0.15f * r, inner = 0.085f * r, length = 0.62f * r, back = 0.03f * r, depth = 0.07f * r;
        const int Flutes = 6, Seg = 2 * Flutes;
        var st = new SurfaceTool();
        st.Begin(Godot.Mesh.PrimitiveType.Triangles);
        st.SetSmoothGroup(uint.MaxValue);   // flat faces
        void Tri(Vector3 a, Vector3 b, Vector3 c) { st.AddVertex(a); st.AddVertex(b); st.AddVertex(c); }
        Vector3 Ring(float x, float rad, int k) { float a = Mathf.Tau * k / Seg; return new Vector3(x, rad * Mathf.Cos(a), rad * Mathf.Sin(a)); }
        // the collar: a short drum on the hub and its outer face
        for (int k = 0; k < Seg; k++)
        {
            Vector3 a = Ring(-back, collar, k), b = Ring(-back, collar, k + 1), c = Ring(depth, collar, k + 1), d = Ring(depth, collar, k);
            Tri(a, c, b); Tri(a, d, c);
            Tri(new Vector3(depth, 0, 0), d, c);
        }
        // the spike: a star of six flutes narrowing to the point
        var tip = new Vector3(depth + length, 0, 0);
        for (int k = 0; k < Seg; k++)
        {
            Vector3 a = Ring(depth, k % 2 == 0 ? outer : inner, k), b = Ring(depth, (k + 1) % 2 == 0 ? outer : inner, k + 1);
            Tri(a, tip, b);
        }
        st.GenerateNormals();
        st.SetMaterial(steel);
        return st.Commit();
    }

    /// <summary>The spike's colour: bright steel.</summary>
    public static readonly (byte R, byte G, byte B) Steel = (168, 170, 176);
}
