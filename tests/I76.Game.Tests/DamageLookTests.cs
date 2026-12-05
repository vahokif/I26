using I76.Formats.Assembly;
using I76.Formats.Tests;
using I76.Game.Sim;
using Xunit;

namespace I76.Game.Tests;

/// <summary>A hit's new look made off the main thread (DamageView.RebuildLater, LookGeometry).</summary>
public class DamageLookTests
{
    private static readonly string[] Parts = ["BDYF", "HLGT", "BDYM", "BDYB", "TLGT", "BLGT", "BDYT"];

    /// <summary>Every damage state of two cars a hit could leave, and their wrecks in both looks.</summary>
    private static IEnumerable<(string Def, Dictionary<string, char> Conditions, bool Wrecked, bool Modern)> States()
    {
        foreach (var def in new[] { "vppirna1.vcf", "vppt15.vcf" })
            for (int s = 0; s < 12; s++)
            {
                var c = new Dictionary<string, char>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < Parts.Length; i++) c[Parts[i]] = (char)('1' + (s * 7 + i * 3) % 4);
                yield return (def, c, s >= 10, s % 2 == 0);
            }
    }

    private static string Key(LookGeometry.Look? l) => l is null ? "null" : string.Join(";",
        string.Join(",", l.Model.Parts.Select(p => p.NodeName)),
        Faces(l.Model, l.Body!.Decals), Faces(l.Model, l.Body.Plates), Faces(l.Model, l.Lamps!.Tail.Decals), Faces(l.Model, l.Lamps.Brake.Plates), Faces(l.Model, l.Lamps.Head.Decals),
        string.Join(",", l.Lamps.Floating.Select(f => f.Part.NodeName + "/" + Array.IndexOf(f.Part.Mesh.Faces, f.Face)).Order()));

    private static string Faces(AssembledModel m, HashSet<(int, I76.Formats.Geo.GeoFace)> s) =>
        string.Join(",", s.Select(f => f.Item1 + "/" + Array.IndexOf(m.Parts[f.Item1].Mesh.Faces, f.Item2)).Order());

    /// <summary>
    /// The geometry of a car's new look is the same made on worker threads, many at once, as made one at a time on this one: it
    /// reads the install and builds its own objects, nothing another thread writes.
    /// </summary>
    [InstallFact]
    public void ALooksGeometryIsTheSameMadeOnWorkerThreads()
    {
        var vfs = TestInstall.Vfs;
        var intact = new System.Collections.Concurrent.ConcurrentDictionary<string, AssembledModel?>(StringComparer.OrdinalIgnoreCase);
        AssembledModel? Intact(string d) => intact.GetOrAdd(d, k => new ModelAssembler(vfs) { SkipParts = [] }.Assemble(k));
        var states = States().ToList();
        var alone = states.Select(s => Key(LookGeometry.Prepare(vfs, s.Def, s.Conditions, s.Wrecked, s.Modern, Intact))).ToList();
        var together = Task.WhenAll(states.Concat(states).Select(s => Task.Run(() => Key(LookGeometry.Prepare(vfs, s.Def, s.Conditions, s.Wrecked, s.Modern, Intact))))).Result;
        Assert.Equal(alone.Concat(alone), together);
        // and the damage states differ among themselves (the test sees what it compares)
        Assert.True(alone.Distinct().Count() > 4);
    }
}
