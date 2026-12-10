using System.Numerics;
using I76.Formats.Assembly;
using I76.Formats.Mission;
using Xunit;
using Xunit.Abstractions;

namespace I76.Formats.Tests;

/// <summary>
/// Smooth Terrain keeps a ramp's jump (TerrainSurface.Lips and its jump repair; TerrainJumps reads the jumps): ramps built of terrain
/// as the community maps build them, on a level track of one tile, read on the original's grid and on the drawn ground the cars drive.
/// </summary>
public class TerrainJumpTests(ITestOutputHelper log)
{
    private const int T = TerrainTiles.Tile;
    /// <summary>The bound on a ramp's take-off angle (degrees) and height (metres) on the drawn ground.</summary>
    private const double Angle = 1, Height = 0.05;
    /// <summary>The track's level (metres) and how far along x it runs, samples.</summary>
    private const double Level = 20;

    /// <summary>A tile whose samples are <paramref name="h"/> (metres, at sample x, z) and the drawn ground on it, seeded along the track (z = 64).</summary>
    private static (GroundReach.Grid Original, GroundReach.Grid Drawn, bool[] Reach, TerrainSurface Surface) Make(Func<int, int, double> h)
    {
        var grid = new byte[MissionFile.ZmapGrid * MissionFile.ZmapGrid];
        Array.Fill(grid, MissionFile.ZmapEmpty);
        grid[0] = 0;
        var ter = new byte[T * T * 2];
        for (int z = 0; z < T; z++)
            for (int x = 0; x < T; x++)
            {
                int v = (int)Math.Round(h(x, z) / MissionWorld.HeightScale);
                ter[(z * T + x) * 2] = (byte)v; ter[(z * T + x) * 2 + 1] = (byte)(v >> 8);
            }
        var tiles = new TerrainTiles(ter, 1, grid);
        var seeds = Enumerable.Range(0, 12).Select(k => new Vector2(8 + 10 * k, 64)).ToList();
        var surf = new TerrainSurface(tiles, seeds, spawns: []);
        var rect = GroundReach.Bounds(tiles);
        var original = GroundReach.Original(tiles, rect);
        var drawn = GroundReach.Drawn(new DrawnGround(surf, tiles), rect);
        return (original, drawn, GroundReach.Reach(original, seeds).Mask, surf);
    }

    /// <summary>The lips along the track and their jumps on both grounds; every one a ramp's whose take-off is the original's within the bound.</summary>
    private List<TerrainJumps.Vertex> Check((GroundReach.Grid Original, GroundReach.Grid Drawn, bool[] Reach, TerrainSurface Surface) m, string what, int expect)
    {
        var all = TerrainJumps.Compare(m.Original, m.Drawn, m.Reach);
        var lips = all
            .Where(v => v.Step == (1, 0) && Math.Abs(m.Original.WorldZ(v.K / m.Original.W) - 320) < 20).ToList();
        foreach (var v in lips.Take(3))
            log.WriteLine($"{what}: lip at {m.Original.WorldX(v.K % m.Original.W):0.0} m: take-off {v.Original?.Angle:0.00}° -> {v.Drawn?.Angle:0.00}°, " +
                $"height {v.Original?.Height:0.000} -> {v.Drawn?.Height:0.000} m, lands {v.Original?.Land:0.0} -> {v.Drawn?.Land:0.0} m");
        Assert.True(lips.Count >= expect, $"{what}: {lips.Count} lip vertices along the track");
        Assert.All(lips, v => Assert.True(v.Ramp && v.Within(Angle, Height),
            $"{what}: at {m.Original.WorldX(v.K % m.Original.W):0.0},{m.Original.WorldZ(v.K / m.Original.W):0.0} take-off {v.Original?.Angle:0.00}° -> {v.Drawn?.Angle:0.00}°, height {v.Original?.Height:0.000} -> {v.Drawn?.Height:0.000}"));
        return lips;
    }

    /// <summary>
    /// A 20° ramp 8 samples long across a 20-sample-wide track, ending in a sharp lip with the ground 5 m under it a sample on: the
    /// smooth surfaces rounded its top and pulled the ramp's last cell down (a car took off flatter and lower).
    /// </summary>
    [Fact]
    public void AWideRampKeepsItsTakeOff()
    {
        double rise = Math.Tan(20 * Math.PI / 180) * TerrainSurface.Spacing;
        var m = Make((x, z) =>
        {
            if (z < 54 || z > 74) return Level;
            if (x >= 40 && x <= 48) return Level + rise * (x - 40);
            return x == 49 ? Level + rise * 8 - 5 : x > 49 ? Level + rise * 8 - 5 - Math.Min(3, x - 49) * 1.5 : Level;
        });
        var lips = Check(m, "wide 20° ramp", 1);
        var at = lips.First(v => v.K % m.Original.W == 48 * GroundReach.PerSample);
        Assert.InRange(at.Original!.Value.Angle, 19.5, 21.5);
    }

    /// <summary>
    /// One-sample ramps: a kicker (one row of samples across the track raised 20° over a cell, falling back a cell on) and a lone raised
    /// sample (one sample wide both ways, a car's width of take-off): the median and the B-spline took both all but level.
    /// </summary>
    [Fact]
    public void OneSampleRampsKeepTheirTakeOff()
    {
        double rise = Math.Tan(20 * Math.PI / 180) * TerrainSurface.Spacing;
        var kicker = Make((x, z) => z >= 54 && z <= 74 && x == 50 ? Level + rise : Level);
        Check(kicker, "kicker", 1);
        var bump = Make((x, z) => z == 64 && x == 50 ? Level + rise : Level);
        Check(bump, "lone sample", 1);
    }

    /// <summary>A gentle crest (10° up, 10° down: a kink under TerrainSurface.LipKink) is no lip held: it stays the smooth surface.</summary>
    [Fact]
    public void AGentleCrestStaysSmooth()
    {
        double rise = Math.Tan(10 * Math.PI / 180) * TerrainSurface.Spacing;
        var m = Make((x, z) => Level + rise * Math.Max(0, 10 - Math.Abs(x - 50)));
        Assert.True(m.Surface.Hold(50, 64) < 1e-9, "the crest held");
        Assert.True(Math.Abs(m.Surface.Point(50, 64, out _).Y - m.Surface.Bilinear(50, 64)) > 0.05, "the crest drawn on the samples");
    }

    /// <summary>
    /// A kicker at a slant: a ramp rising 16° along the grid's diagonal, three samples across, its crest along the other diagonal and 8 m
    /// over the ground beyond. Its lip lies on slanted ground (the drop's face runs at 45°), which straightening rounded, as Drag Jump's
    /// diagonal kickers; a short rim with a level crest is a kicker's (TerrainSurface.Lips), held.
    /// </summary>
    [Fact]
    public void ADiagonalKickerKeepsItsTakeOff()
    {
        var m = Make((x, z) =>
        {
            int u = x - 50 + z - 64, v = x - 50 - (z - 64);
            return u >= -8 && u <= 0 && Math.Abs(v) <= 3 ? Level + 8 + u : Level;
        });
        Assert.True(m.Surface.Slanted(50, 64), "the crest's ground slanted");
        var at = m.Surface.LipSamples().Where(l => Math.Abs(l.X - 50) <= 1 && Math.Abs(l.Z - 64) <= 1).ToList();
        Assert.Contains(at, l => l.Kicker && l.Held);
        var lips = TerrainJumps.Compare(m.Original, m.Drawn, m.Reach)
            .Where(v => v.Step == (1, 1) && v.Ramp && Math.Abs(m.Original.WorldX(v.K % m.Original.W) - 250) < 8 && Math.Abs(m.Original.WorldZ(v.K / m.Original.W) - 320) < 8).ToList();
        foreach (var v in lips.Take(3))
            log.WriteLine($"diagonal kicker: lip at {m.Original.WorldX(v.K % m.Original.W):0.0},{m.Original.WorldZ(v.K / m.Original.W):0.0}: take-off {v.Original?.Angle:0.00}° -> {v.Drawn?.Angle:0.00}°, " +
                $"height {v.Original?.Height:0.000} -> {v.Drawn?.Height:0.000} m");
        Assert.NotEmpty(lips);
        Assert.All(lips, v => Assert.True(v.Within(Angle, Height),
            $"at {m.Original.WorldX(v.K % m.Original.W):0.0},{m.Original.WorldZ(v.K / m.Original.W):0.0} take-off {v.Original?.Angle:0.00}° -> {v.Drawn?.Angle:0.00}°, height {v.Original?.Height:0.000} -> {v.Drawn?.Height:0.000}"));
    }

    /// <summary>
    /// A slanted cliff's rim is no kicker: a 20 m cliff across the tile stepping a sample across every two along (27° off the grid), the
    /// plateau rising 7° to it. Its rim's teeth are lips on slanted ground, but its band runs on and its teeth chain, so none is held and
    /// straightening puts the rim on its line (held, they were M13's sawtooth cliffs by the road).
    /// </summary>
    [Fact]
    public void ASlantedCliffRimIsNoKicker()
    {
        var m = Make((x, z) =>
        {
            double d = 64 + 0.5 * (x - 64) - z;
            return d > 0 ? Level + 20 - 0.6 * d : Level;
        });
        var slanted = m.Surface.LipSamples().Where(l => l.Slanted && l.X > 20 && l.X < 108).ToList();
        log.WriteLine($"{slanted.Count} lip samples on the slanted rim; bands {string.Join(" ", slanted.Select(l => l.Band).Distinct().Order())}");
        Assert.True(slanted.Count >= 10, $"{slanted.Count} lip samples on the rim");
        Assert.All(slanted, l => Assert.False(l.Kicker || l.Held, $"the rim's lip at {l.X},{l.Z} held (band {l.Band}, rim {l.Rim})"));
    }

    /// <summary>
    /// The community pack's ramp maps (Big Ramp's kickers, Drag Jump's and P15 Stunt's ramps over gaps and drops): every sharp ramp's lip
    /// with a plane run-up, on ground whose steep bands run along the grid or by a lip held on slanted ground (TerrainSurface.Along: Drag
    /// Jump's diagonal kickers), takes off on the drawn ground as on the original's, within the bound (the smooth surfaces had taken Big
    /// Ramp's 30° kickers down to level and the cars rolled over them).
    /// </summary>
    [CustomMapsFact]
    public void TheRampMapsKeepTheirJumps()
    {
        using var s = new ScratchInstall(NitroFactAttribute.Dir!, CustomMapsFactAttribute.Dir!);
        var vfs = new I76.Formats.Vfs.AssetVfs(s.Install);
        foreach (var name in new[] { "bigramp.rac", "dragjump.rac", "p15Stunt.rac" })
        {
            var w = new MissionWorld(vfs, new ModelAssembler(vfs), s.Install.FindMission(name) ?? throw new FileNotFoundException(name));
            var rect = GroundReach.Bounds(w.Terrain);
            var original = GroundReach.Original(w.Terrain, rect);
            var surf = (TerrainSurface)TerrainSurface.ForWorld(w);
            var drawn = GroundReach.Drawn(new DrawnGround(surf, w.Terrain) { MaxPages = 2048 }, rect);
            var reach = GroundReach.Reach(original, TerrainSurface.Seeds(w).ToList(), TerrainSurface.Links(w)).Mask;
            var held = TerrainJumps.Compare(original, drawn, reach)
                .Where(v => v.Ramp && v.Plane && v.Original is { } o && o.Kink >= TerrainSurface.LipKink
                    && surf.Along(original.X0 + (double)(v.K % original.W) / GroundReach.PerSample, original.Z0 + (double)(v.K / original.W) / GroundReach.PerSample)).ToList();
            var off = held.Where(v => !v.Within(Angle, Height)).ToList();
            log.WriteLine($"{name}: {held.Count} sharp ramp lip vertices, {off.Count} off");
            Assert.True(held.Count >= 20, $"{name}: {held.Count} lip vertices");
            if (name == "dragjump.rac")
            {
                // its diagonal kickers (the two beside the first spawn's view, and three by the trenches), measured: kickers' lips held
                var kickers = surf.LipSamples().Where(l => l.Kicker && l.Held).ToList();
                foreach (var (kx, kz) in new[] { (1515, 50215), (1570, 50495), (1685, 49565), (1675, 50855) })
                    Assert.True(kickers.Any(l => Math.Abs(l.X * TerrainSurface.Spacing - kx) <= 10 && Math.Abs(l.Z * TerrainSurface.Spacing - kz) <= 10), $"Drag Jump's kicker at {kx},{kz}");
            }
            Assert.True(off.Count == 0, $"{name}: " + string.Join("; ", off.Take(3).Select(v =>
                $"{original.WorldX(v.K % original.W):0.0},{original.WorldZ(v.K / original.W):0.0} take-off {v.Original?.Angle:0.0}° -> {v.Drawn?.Angle:0.0}°, height {v.Original?.Height:0.00} -> {v.Drawn?.Height:0.00}")));
        }
    }

    /// <summary>
    /// The survey on a ground against itself finds the ramp's lip and no change; a copy with the top rounded takes off earlier and lower
    /// and lands shorter (at speed a car leaves where the rounding starts, at the ramp's angle), and a flatter ramp takes off flatter.
    /// </summary>
    [Fact]
    public void TheSurveyReadsALipAndItsLoss()
    {
        const int w = 81, h = 9;
        static GroundReach.Grid Ramp(double slope, Action<float[]>? edit = null)
        {
            var y = new float[w * h];
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                    y[j * w + i] = (float)(i <= 40 ? Math.Max(0, i - 24) * GroundReach.Step * slope : 16 * GroundReach.Step * slope - 3);
            edit?.Invoke(y);
            return new GroundReach.Grid(0, 0, w, h, y);
        }
        var g = Ramp(0.4);
        var reach = Enumerable.Repeat(true, w * h).ToArray();
        var same = TerrainJumps.Survey(g, g, reach);
        var lip = Assert.Single(same, l => l.Ramp);
        Assert.Equal(40 * GroundReach.Step, lip.X, 3);
        Assert.InRange(lip.Original.Angle, 21.5, 22.3);
        Assert.Equal(0, lip.AngleChange, 9);
        Assert.True(lip.Original.Land > 10, $"lands {lip.Original.Land:0.0} m on");
        // the top rounded over the last 2.5 m
        var round = Assert.Single(TerrainJumps.Survey(g, Ramp(0.4, y => { for (int j = 0; j < h; j++) { y[j * w + 39] -= 0.3f; y[j * w + 40] -= 1.0f; } }), reach), l => l.Ramp);
        Assert.True(round.HeightChange < -0.25, $"height {round.HeightChange:0.00} m");
        Assert.True(round.LandChange < -2, $"lands {round.LandChange:0.0} m");
        // a flatter ramp
        var flat = Assert.Single(TerrainJumps.Survey(g, Ramp(0.25), reach), l => l.Ramp);
        Assert.True(flat.AngleChange < -5, $"take-off {flat.AngleChange:0.0}°");
    }
}
