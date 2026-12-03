using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Tests;
using Xunit;
using Xunit.Abstractions;
namespace I76.Game.Tests;
/// <summary>
/// The modern look's ground beside the roads: the ribbon is held on the simulation's ground and the shaping beside it may not dig a
/// ditch along it (a point under the lowest sample of its cell with the road's edge and the ground further out both higher than it):
/// the softened wall foot and the relief did, up to 7 m deep beside M13's canyon roads.
/// </summary>
public class RoadEdgeTests(ITestOutputHelper log)
{
    [InstallFact]
    public void TheGroundBesideARoadDigsNoDitchAlongIt()
    {
        var vfs = TestInstall.Vfs;
        var limits = new Dictionary<string, double> { ["A01"] = 0.5, ["T02"] = 0.5, ["M13"] = 1.5 };
        foreach (var map in new[] { "A01", "T02", "M13" })
        {
            var w = new MissionWorld(vfs, new ModelAssembler(vfs), Path.Combine(TestInstall.Install.MissionDir!, map + ".MSN"));
            var roads = TerrainSurface.Roads(w);
            var surf = new TerrainSurface(w.Terrain, TerrainSurface.Seeds(w), w.Outside, w.Footprints(), TerrainSurface.Links(w), roads, TerrainSurface.Spawns(w));
            int profiles = 0, d25 = 0, d100 = 0; double deepest = 0; string at = "";
            foreach (var rs in roads)
            {
                var ab = rs.B - rs.A; float len = ab.Length();
                if (len < 0.5f) continue;
                var t = ab / len; var nrm = new Vector2(-t.Y, t.X);
                for (float s = 0.25f; s < len; s += 1.0f)
                    foreach (int side in new[] { -1, 1 })
                    {
                        var c = rs.A + t * s;
                        var e = c + nrm * side * rs.Half;
                        if (w.Terrain.Sample((int)e.X, (int)e.Y) is null) continue;
                        double edge = surf.Point(e.X, e.Y, out _).Y;
                        // drawn heights out to 3 samples; a ditch: a point under the simulation's with ground higher on both sides of it
                        var ys = new List<(double D, double Y, double Floor)>();
                        bool other = false;
                        for (double o = 0.125; o <= 3; o += 0.125)
                        {
                            var q = e + nrm * side * (float)o;
                            if (roads.Any(r2 => { var oab = r2.B - r2.A; float l2 = oab.LengthSquared(); float u = l2 > 0 ? Math.Clamp(Vector2.Dot(q - r2.A, oab) / l2, 0, 1) : 0; return Vector2.Distance(q, r2.A + oab * u) < r2.Half; })) { other = true; break; }
                            // the ground's own floor there: the lowest sample of the cell (a crisp cliff's foot stands under the samples' ramp up
                            // the wall, level with the floor, by design)
                            int qx = (int)Math.Floor(q.X), qz = (int)Math.Floor(q.Y);
                            double floor = Math.Min(Math.Min(surf.Sample(qx, qz), surf.Sample(qx + 1, qz)), Math.Min(surf.Sample(qx, qz + 1), surf.Sample(qx + 1, qz + 1)));
                            ys.Add((o, surf.Point(q.X, q.Y, out _).Y, floor));
                        }
                        if (other || ys.Count < 10) continue;
                        profiles++;
                        double depth = 0;
                        for (int k = 0; k < ys.Count; k++)
                        {
                            double outer = ys.Skip(k + 1).Select(q => q.Y).DefaultIfEmpty(double.MinValue).Max();
                            double dd = Math.Min(Math.Min(edge, outer), ys[k].Floor) - ys[k].Y;
                            depth = Math.Max(depth, dd);
                        }
                        if (depth > 0.25) d25++;
                        if (depth > 1) d100++;
                        if (depth > deepest) { deepest = depth; at = $"{e.X * 5:0},{e.Y * 5:0}"; }
                    }
            }
            log.WriteLine($"{map}: {profiles} profiles across road edges; a ditch deeper than 0.25 m in {d25 * 100.0 / profiles:0.0}%, than 1 m in {d100 * 100.0 / profiles:0.0}%; deepest {deepest:0.00} m at {at}");
            // before: A01 1.7%, M13 16.5% of the profiles with one deeper than 1 m (deepest 3.6 and 6.9 m)
            Assert.True(d100 * 100.0 / profiles <= limits[map], $"{map}: a ditch deeper than 1 m along {d100 * 100.0 / profiles:0.0}% of the road edges");
            Assert.True(deepest < 3, $"{map}: a ditch {deepest:0.00} m deep at {at}");
        }
    }
}
