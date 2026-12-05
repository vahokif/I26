using Godot;

namespace I76.Game.Sim;

/// <summary>The Devolver's cylinder (the port's restored cut weapon): a fluted drum on the 30mm cannon's model it is made from.</summary>
public partial class CarNode
{
    /// <summary>A drum on each of the model's Devolvers (after its weapons and turrets are added).</summary>
    public void AddDrums(I76.Formats.Assembly.AssembledModel m)
    {
        for (int i = 0; i < m.Gizmos.Count; i++)
        {
            var (_, g, hp) = m.Gizmos[i];
            if (!I76.Formats.Bwd2.RestoredWeapons.IsDevolver(g)) continue;
            AddDrum(i, Coords.ToGodot(I76.Sim.Weapons.Armory.MuzzleOn(g, hp, g.StyleOn(hp)).T));
        }
    }

    /// <summary>
    /// Puts the revolver's drum on weapon <paramref name="weapon"/>'s gun (its turret's gun node when it has one, so it turns
    /// with it): round the barrel's axis (the gun's longer level side), a third of the way from its breech to the muzzle at
    /// <paramref name="muzzle"/> (car space). The drum takes the gun's own material and the texel of the gun nearest to it, so
    /// it is lit and coloured as the gun is in either look.
    /// </summary>
    public void AddDrum(int weapon, Vector3 muzzle)
    {
        MeshInstance3D? gun = null;
        Vector3 origin = Vector3.Zero;
        foreach (var (b, w) in _turrets)
            if (w == weapon && b.GetChildCount() > 0 && b.GetChild(0) is MeshInstance3D tm) { gun = tm; origin = b.Position; }
        if (gun is null) foreach (var (w, n) in _weapons) if (w == weapon) gun = n;
        if (gun?.Mesh is not ArrayMesh mesh || mesh.GetSurfaceCount() == 0) return;
        var box = mesh.GetAabb();
        var tip = muzzle - origin;
        // the barrel runs along the longer of the box's level sides; the breech is the end away from the muzzle
        int axis = box.Size.X > box.Size.Z ? 0 : 2;
        float lo = box.Position[axis], hi = box.End[axis];
        bool tipHigh = Mathf.Abs(tip[axis] - hi) < Mathf.Abs(tip[axis] - lo);
        float breech = tipHigh ? lo : hi, front = tipHigh ? hi : lo;
        float length = Mathf.Abs(front - breech);
        var centre = box.GetCenter();
        centre[axis] = breech + (front - breech) * 0.33f;
        int other = axis == 0 ? 2 : 0;
        float radius = Mathf.Clamp(0.42f * Mathf.Max(box.Size.Y, box.Size[other]), 0.09f, 0.24f);
        float half = Mathf.Clamp(length * 0.16f, 0.1f, 0.24f);
        // the texel of the gun nearest the drum: its colour there
        var arrays = mesh.SurfaceGetArrays(0);
        var verts = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var uvs = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        Vector2 uv = Vector2.Zero;
        float best = float.MaxValue;
        for (int i = 0; i < verts.Length && i < uvs.Length; i++)
        {
            float d = verts[i].DistanceSquaredTo(centre);
            if (d < best) { best = d; uv = uvs[i]; }
        }
        var drum = Drum(radius, half, uv, mesh.SurfaceGetMaterial(0));
        var basis = axis == 0 ? new Basis(Vector3.Back, Mathf.Pi / 2) : new Basis(Vector3.Right, Mathf.Pi / 2);
        gun.AddChild(new MeshInstance3D { Mesh = drum, Transform = new Transform3D(basis, centre), Name = "Drum" });
    }

    /// <summary>A fluted cylinder along y: 18 sides, every third set in (the six flutes), capped at both ends.</summary>
    private static ArrayMesh Drum(float r, float half, Vector2 uv, Material? material)
    {
        const int Sides = 18;
        var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        Vector3 Rim(int k, float y)
        {
            float a = Mathf.Tau * k / Sides, rr = k % 3 == 0 ? r * 0.84f : r;
            return new Vector3(Mathf.Cos(a) * rr, y, Mathf.Sin(a) * rr);
        }
        void Tri(Vector3 a, Vector3 b, Vector3 c)
        {
            // the normal outward, the corners clockwise seen from outside (Godot's front face)
            var n = (b - a).Cross(c - a).Normalized();
            foreach (var p in new[] { a, c, b }) { st.SetNormal(n); st.SetUV(uv); st.AddVertex(p); }
        }
        for (int k = 0; k < Sides; k++)
        {
            Vector3 a0 = Rim(k, -half), a1 = Rim(k + 1, -half), b0 = Rim(k, half), b1 = Rim(k + 1, half);
            Tri(a0, b0, b1); Tri(a0, b1, a1);
            Tri(new Vector3(0, half, 0), b1, b0);
            Tri(new Vector3(0, -half, 0), a0, a1);
        }
        var m = st.Commit();
        if (material is not null) m.SurfaceSetMaterial(0, material);
        return m;
    }
}
