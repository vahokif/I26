using I76.Formats.Assembly;

namespace I76.Game.Sim;

/// <summary>
/// The pure geometry of a car's look as its damage or death has it, apart from the materials and meshes made from it: the car
/// assembled at its parts' conditions and the face pairings of its body and lamps (MeshBuilder.Pair). Nothing here touches Godot
/// or a cache another thread writes, so a hit's new look is made on a worker thread (DamageView.RebuildLater) and only its meshes
/// on the main thread.
/// </summary>
public static class LookGeometry
{
    /// <summary>A vehicle lamp part: TLGT (the tail lamp), BLGT (the same lamp lit, 8 mm proud of it), HLGT (the headlamps' lit faces).</summary>
    public static bool IsLamp(string node, string? code = null) =>
        node.Length >= 8 && (code is null ? node[4..8].ToUpperInvariant() is "TLGT" or "BLGT" or "HLGT" : node[4..8].Equals(code, StringComparison.OrdinalIgnoreCase));

    /// <summary>A helicopter's rotor part: a flat disc textured with the animated blade flipbook (BLADE101..).</summary>
    public static bool IsRotor(ModelPart p) =>
        p.Mesh.Faces.Length > 0 && p.Mesh.Faces.All(f => f.Texture.StartsWith("BLADE", StringComparison.OrdinalIgnoreCase));

    /// <summary>The body mesh's parts: all but the turrets, the lamps, the weapons' gizmos and the sleigh's reindeer, which are nodes of their own.</summary>
    public static Func<ModelPart, bool> BodyParts(AssembledModel m)
    {
        var turrets = m.Turrets.Select(t => t.Node).ToHashSet();
        return p => !turrets.Contains(p.NodeName) && !IsLamp(p.NodeName) && !m.GizmoOf.ContainsKey(p) && !IsRotor(p) && !(m.Runners && I76.Formats.Festive.Christmas.TeamPart(p.NodeName) is not null);
    }

    /// <summary>The lamps' half of the geometry (CarNode.BuildLamps): the lamp faces the body no longer holds, each lamp's face pairings.</summary>
    public sealed record LampPairings(HashSet<(ModelPart Part, I76.Formats.Geo.GeoFace Face)> Floating,
        Assets.MeshBuilder.Pairings Tail, Assets.MeshBuilder.Pairings Brake, Assets.MeshBuilder.Pairings Head);

    public static LampPairings PairLamps(AssembledModel m, AssembledModel? intact) =>
        new(intact is null ? [] : LampSupport.Floating(m, intact, p => IsLamp(p.NodeName), p => !IsLamp(p.NodeName)),
            Assets.MeshBuilder.Pair(m, p => IsLamp(p.NodeName, "TLGT")), Assets.MeshBuilder.Pair(m, p => IsLamp(p.NodeName, "BLGT")),
            Assets.MeshBuilder.Pair(m, p => IsLamp(p.NodeName, "HLGT")));

    /// <summary>A car's look's geometry: the car assembled, its intact self (the lamps' supports) and, with pairings, the body's and lamps' face pairings.</summary>
    public sealed record Look(AssembledModel Model, AssembledModel? Intact, Assets.MeshBuilder.Pairings? Body, LampPairings? Lamps, bool Wrecked, bool Modern);

    /// <param name="conditions">each body part's condition (CarNode.Conditions), not changed while this runs (a copy on a worker thread)</param>
    /// <param name="intact">the kind of car assembled intact (each kind once)</param>
    public static Look? Prepare(I76.Formats.Vfs.AssetVfs vfs, string def, IReadOnlyDictionary<string, char> conditions, bool wrecked, bool modern,
        Func<string, AssembledModel?> intact, bool pairs = true)
    {
        var asm = new ModelAssembler(vfs) { PartCondition = part => conditions.GetValueOrDefault(part, '1'), SkipParts = [], Wrecked = wrecked, WreckShape = modern };
        if (asm.Assemble(def) is not { } m) return null;
        var whole = intact(def);
        return new Look(m, whole, pairs ? Assets.MeshBuilder.Pair(m, BodyParts(m)) : null, pairs ? PairLamps(m, whole) : null, wrecked, modern);
    }
}
