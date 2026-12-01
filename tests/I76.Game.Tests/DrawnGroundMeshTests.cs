using I76.Formats.Assembly;
using I76.Formats.Tests;
using I76.Game.World;
using Xunit;
using Xunit.Abstractions;
using N = System.Numerics;

namespace I76.Game.Tests;

/// <summary>
/// Smooth Terrain Physics stands the cars on what the modern look draws: the simulation's ground (DrawnGround) against the finest
/// level's mesh as TerrainLodMesh builds it for the GPU (chunk-local vertices, z flipped, its index buffer), at random points of
/// chunks with moved free ground (A01's cliff at x 2300, z 50100; M13's spawn pit), height and face normal.
/// </summary>
public class DrawnGroundMeshTests(ITestOutputHelper log)
{
    [InstallTheory]
    [InlineData("a01", 2300, 50100)]
    [InlineData("m13", -1, -1)]
    public void TheSimulationsSmoothGroundIsTheDrawnMesh(string mission, double ax, double az)
    {
        var vfs = TestInstall.Vfs;
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), TestInstall.Install.Resolve("miss16", mission + ".msn")!);
        var surf = TerrainSurface.ForWorld(w);
        var g = new DrawnGround(surf, w.Terrain);
        if (ax < 0) { var s = TerrainSurface.Spawns(w)[0] * 5; (ax, az) = (s.X, s.Y); }
        int cx = (int)Math.Floor(ax / 160), cz = (int)Math.Floor(az / 160), x0 = cx * TerrainNode.Chunk, z0 = cz * TerrainNode.Chunk;
        var mesh = TerrainLodMesh.Build(surf, x0, z0, 0);
        // the mesh's triangles in the game frame (the chunk node stands at (5·x0, 0, −5·z0), Godot's z is the game's −z)
        N.Vector3 G(int k) => new(mesh.Vertices[k].X + x0 * 5f, mesh.Vertices[k].Y, -mesh.Vertices[k].Z + z0 * 5f);
        var tris = new List<(N.Vector3 A, N.Vector3 B, N.Vector3 C)>();
        for (int k = 0; k < mesh.Indices.Length; k += 3) tris.Add((G(mesh.Indices[k]), G(mesh.Indices[k + 1]), G(mesh.Indices[k + 2])));
        var rng = new Random(9);
        int n = 0;
        double worstH = 0, worstN = 0, moved = g.Get(cx, cz).Moved;
        for (int k = 0; k < 1500; k++)
        {
            // inside the chunk by more than its points moved, so no neighbour's triangle is over the point
            double m = moved + 0.01;
            double x = x0 * 5 + m + rng.NextDouble() * (160 - 2 * m), z = z0 * 5 + m + rng.NextDouble() * (160 - 2 * m);
            double best = double.NegativeInfinity;
            N.Vector3 bn = default;
            foreach (var (A, B, C) in tris)
            {
                double det = ((double)B.X - A.X) * ((double)C.Z - A.Z) - ((double)C.X - A.X) * ((double)B.Z - A.Z);
                if (det == 0) continue;
                double l1 = ((x - A.X) * ((double)C.Z - A.Z) - ((double)C.X - A.X) * (z - A.Z)) / det;
                double l2 = (((double)B.X - A.X) * (z - A.Z) - (x - A.X) * ((double)B.Z - A.Z)) / det;
                if (l1 < -1e-7 || l2 < -1e-7 || l1 + l2 > 1 + 1e-7) continue;
                double h = A.Y + l1 * ((double)B.Y - A.Y) + l2 * ((double)C.Y - A.Y);
                if (h <= best) continue;
                best = h;
                var nn = N.Vector3.Normalize(N.Vector3.Cross(B - A, C - A));
                bn = nn.Y < 0 ? -nn : nn;
            }
            Assert.False(double.IsNegativeInfinity(best), $"no drawn triangle over {x:0.00},{z:0.00}");
            Assert.True(g.TryQuery(x, z, out float q, out var qn));
            worstH = Math.Max(worstH, Math.Abs(q - best));
            worstN = Math.Max(worstN, 1 - N.Vector3.Dot(qn, bn));
            n++;
        }
        log.WriteLine($"{mission} chunk {cx},{cz} (moved {moved:0.00} m): {n} points, height within {worstH * 1000:0.000} mm, normal 1-cos {worstN:0.0e0}");
        // the GPU's vertices are chunk-local floats: a few float steps of a 50 km coordinate apart from the sim's game-frame ones
        Assert.True(worstH < 0.002, $"height {worstH} m off the drawn mesh");
        Assert.True(worstN < 1e-4, $"normal {worstN} off the drawn mesh's");
    }
    /// <summary>
    /// The terrain's meshes hand each level's points and folds to the surface's shared drawn ground as they are built (what the shadows and
    /// the skid marks are laid on), the same to the bit as the drawn ground makes them itself, whether from the surface or from a finer
    /// page; a mesh built from those pages is the mesh built from the surface; and a level's height is that level's drawn triangles.
    /// </summary>
    [InstallTheory]
    [InlineData("a01", 2300, 50100)]
    [InlineData("m13", -1, -1)]
    public void TheMeshesShareTheirPointsWithTheDrawnGround(string mission, double ax, double az)
    {
        var vfs = TestInstall.Vfs;
        var w = new MissionWorld(vfs, new ModelAssembler(vfs), TestInstall.Install.Resolve("miss16", mission + ".msn")!);
        var surf = TerrainSurface.ForWorld(w);
        if (ax < 0) { var s = TerrainSurface.Spawns(w)[0] * 5; (ax, az) = (s.X, s.Y); }
        int cx = (int)Math.Floor(ax / 160), cz = (int)Math.Floor(az / 160), x0 = cx * TerrainNode.Chunk, z0 = cz * TerrainNode.Chunk;
        var mine = new DrawnGround(surf, w.Terrain);    // not shared: made from the surface
        var derived = new DrawnGround(surf, w.Terrain);
        derived.Get(cx, cz, 0);
        var shared = DrawnGround.For(surf, w.Terrain);
        var meshes = new TerrainLodMesh[DrawnGround.Levels];
        for (int l = 0; l < DrawnGround.Levels; l++)
        {
            meshes[l] = TerrainLodMesh.Build(surf, x0, z0, l);
            var offered = shared.Peek(cx, cz, l);
            Assert.NotNull(offered);
            foreach (var other in new[] { mine.Build(cx, cz, l), derived.Get(cx, cz, l) })
            {
                Assert.Equal(other.V, offered!.V);
                Assert.Equal(other.Shade, offered.Shade);
                Assert.Equal(other.Main, offered.Main);
                Assert.Equal(other.BlockMoved, offered.BlockMoved);
            }
        }
        // built again, now from the shared finest page and its neighbours'
        for (int dz = -1; dz <= 1; dz++)
            for (int dx = -1; dx <= 1; dx++)
                if (shared.Covers(cx + dx, cz + dz)) shared.Get(cx + dx, cz + dz, 0);
        for (int l = 0; l < 3; l++)
        {
            var again = TerrainLodMesh.Build(surf, x0, z0, l);
            Assert.Equal(meshes[l].Vertices, again.Vertices);
            Assert.Equal(meshes[l].Normals, again.Normals);
            Assert.Equal(meshes[l].Custom0, again.Custom0);
            Assert.Equal(meshes[l].Custom1, again.Custom1);
        }
        // each level's height against its mesh's own triangles, inside the chunk by more than its points moved
        var rng = new Random(3);
        for (int l = 1; l < DrawnGround.Levels; l++)
        {
            var mesh = meshes[l];
            N.Vector3 G(int k) => new(mesh.Vertices[k].X + x0 * 5f, mesh.Vertices[k].Y, -mesh.Vertices[k].Z + z0 * 5f);
            // (past the furthest a point moves from the chunk's edge, so no neighbouring page is asked for)
            double moved = DrawnGround.Reach + 0.01, worst = 0;
            for (int t = 0; t < 400; t++)
            {
                double x = x0 * 5 + moved + rng.NextDouble() * (160 - 2 * moved), z = z0 * 5 + moved + rng.NextDouble() * (160 - 2 * moved);
                double best = double.NegativeInfinity;
                for (int k = 0; k < mesh.Indices.Length; k += 3)
                {
                    N.Vector3 A = G(mesh.Indices[k]), B = G(mesh.Indices[k + 1]), C = G(mesh.Indices[k + 2]);
                    double det = ((double)B.X - A.X) * ((double)C.Z - A.Z) - ((double)C.X - A.X) * ((double)B.Z - A.Z);
                    if (det == 0) continue;
                    double l1 = ((x - A.X) * ((double)C.Z - A.Z) - ((double)C.X - A.X) * (z - A.Z)) / det;
                    double l2 = (((double)B.X - A.X) * (z - A.Z) - (x - A.X) * ((double)B.Z - A.Z)) / det;
                    if (l1 < -1e-7 || l2 < -1e-7 || l1 + l2 > 1 + 1e-7) continue;
                    best = Math.Max(best, A.Y + l1 * ((double)B.Y - A.Y) + l2 * ((double)C.Y - A.Y));
                }
                Assert.True(shared.TryHeight(x, z, l, out float h), $"level {l}: no height at {x:0.0},{z:0.0}");
                worst = Math.Max(worst, Math.Abs(h - best));
            }
            log.WriteLine($"{mission} level {l}: height within {worst * 1000:0.000} mm of the mesh");
            Assert.True(worst < 0.002, $"level {l}: {worst} m off the mesh");
        }
    }
}
