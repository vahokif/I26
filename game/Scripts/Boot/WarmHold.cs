using Godot;

namespace I76.Game.Boot;

/// <summary>
/// The materials of the effects' rehearsal (Main.WarmSteps), held after its nodes are freed, until the next rehearsal. Godot frees a
/// particle process material's or a standard material's generated shader with the last material using it: the rehearsal's were the
/// only ones, so the first real blast made the shader again (6 ms for a burning plant's smoke) and its pipelines with it.
/// </summary>
public static class WarmHold
{
    private static HashSet<GodotObject> _held = [];

    /// <summary>Holds every material drawn by these nodes and the nodes under them, in place of the last rehearsal's.</summary>
    public static void Keep(params Node?[] roots)
    {
        var held = new HashSet<GodotObject>();
        foreach (var r in roots) Walk(r, held);
        _held = held;
    }

    private static void Walk(Node? root, HashSet<GodotObject> held)
    {
        void Hold(Material? m) { if (m is not null) held.Add(m); }
        void HoldMesh(Mesh? mesh) { if (mesh is not null) for (int i = 0; i < mesh.GetSurfaceCount(); i++) Hold(mesh.SurfaceGetMaterial(i)); }
        if (root is null || !GodotObject.IsInstanceValid(root)) return;
        switch (root)
        {
            case GpuParticles3D p:
                Hold(p.ProcessMaterial);
                for (int i = 0; i < p.DrawPasses; i++) HoldMesh(p.GetDrawPassMesh(i));
                break;
            case MeshInstance3D m:
                HoldMesh(m.Mesh);
                if (m.Mesh is { } mesh) for (int i = 0; i < mesh.GetSurfaceCount(); i++) Hold(m.GetSurfaceOverrideMaterial(i));
                break;
        }
        if (root is GeometryInstance3D g) { Hold(g.MaterialOverride); Hold(g.MaterialOverlay); }
        foreach (var c in root.GetChildren()) Walk(c, held);
    }
}
