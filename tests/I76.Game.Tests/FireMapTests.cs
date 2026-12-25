using I76.Game.Sim;
using Xunit;
using V3 = System.Numerics.Vector3;

namespace I76.Game.Tests;

/// <summary>
/// The fire model "volume"'s map of a burning car, without the engine (FireMap): the body's top and underside over the ground,
/// the vents at the glasshouse and nowhere in the middle of the roof or the bonnet, a skirt beside the body, the fire on the
/// ground under the car's rim, at its wheels and in a fringe beside it and none far off; the same car and seed the same map;
/// the noise tiles; the hull mask carries the volume's two bits beside the zones.
/// </summary>
public class FireMapTests
{
    private const float Ground = -0.3f, FloorY = 0f, BeltY = 0.6f, RoofY = 1.0f;

    private static void Quad(List<V3> t, V3 a, V3 b, V3 c, V3 d) { t.AddRange([a, b, c, a, c, d]); }

    /// <summary>
    /// A saloon as triangles (ahead -z): a body 2 m wide and 4.6 m long from its floor to its belt line, and on it a glasshouse
    /// with sloping glass up to a roof 1 m by 0.9 m; four wheels.
    /// </summary>
    private static (V3[] Tris, V3[] Wheels) Saloon()
    {
        var t = new List<V3>();
        V3 a = new(-1f, FloorY, -2.3f), b = new(1f, BeltY, 2.3f);
        // the floor, the deck at the belt line, the four sides
        Quad(t, new(a.X, a.Y, a.Z), new(b.X, a.Y, a.Z), new(b.X, a.Y, b.Z), new(a.X, a.Y, b.Z));
        Quad(t, new(a.X, b.Y, a.Z), new(b.X, b.Y, a.Z), new(b.X, b.Y, b.Z), new(a.X, b.Y, b.Z));
        Quad(t, new(a.X, a.Y, a.Z), new(b.X, a.Y, a.Z), new(b.X, b.Y, a.Z), new(a.X, b.Y, a.Z));
        Quad(t, new(a.X, a.Y, b.Z), new(b.X, a.Y, b.Z), new(b.X, b.Y, b.Z), new(a.X, b.Y, b.Z));
        Quad(t, new(a.X, a.Y, a.Z), new(a.X, a.Y, b.Z), new(a.X, b.Y, b.Z), new(a.X, b.Y, a.Z));
        Quad(t, new(b.X, a.Y, a.Z), new(b.X, a.Y, b.Z), new(b.X, b.Y, b.Z), new(b.X, b.Y, a.Z));
        // the glasshouse: its foot on the deck, its roof, the glass between
        V3 f0 = new(-0.9f, BeltY, -0.6f), f1 = new(0.9f, BeltY, 1.3f), r0 = new(-0.5f, RoofY, 0f), r1 = new(0.5f, RoofY, 0.9f);
        Quad(t, new(r0.X, RoofY, r0.Z), new(r1.X, RoofY, r0.Z), new(r1.X, RoofY, r1.Z), new(r0.X, RoofY, r1.Z));
        Quad(t, new(f0.X, BeltY, f0.Z), new(f1.X, BeltY, f0.Z), new(r1.X, RoofY, r0.Z), new(r0.X, RoofY, r0.Z));
        Quad(t, new(f0.X, BeltY, f1.Z), new(f1.X, BeltY, f1.Z), new(r1.X, RoofY, r1.Z), new(r0.X, RoofY, r1.Z));
        Quad(t, new(f0.X, BeltY, f0.Z), new(f0.X, BeltY, f1.Z), new(r0.X, RoofY, r1.Z), new(r0.X, RoofY, r0.Z));
        Quad(t, new(f1.X, BeltY, f0.Z), new(f1.X, BeltY, f1.Z), new(r1.X, RoofY, r1.Z), new(r1.X, RoofY, r0.Z));
        V3[] wheels = [new(-0.9f, 0f, -1.5f), new(0.9f, 0f, -1.5f), new(-0.9f, 0f, 1.5f), new(0.9f, 0f, 1.5f)];
        return (t.ToArray(), wheels);
    }

    private static FireMap Map(int seed = 76) { var (tris, wheels) = Saloon(); return FireMap.Build(tris, Ground, seed); }

    [Fact]
    public void TheCrownIsTheRoofAndAMastDoesNotMoveIt()
    {
        // the saloon's roof (1 m by 0.9 m, its middle at z 0.45) and the top of the glass round it: over the cabin, on the centre line
        var m = Map();
        var (level, x, z) = m.Crown();
        Assert.InRange(level, m.Belt + 0.05f, FireMap.CrownShare * m.Height + 0.001f);
        Assert.InRange(x, -0.1f, 0.1f);
        Assert.InRange(z, 0.1f, 0.7f);
        // a thin mast on the bonnet, taller than the roof: the crown is still the roof, at the roof's height and not the mast's
        var (tris, wheels) = Saloon();
        var t = new List<V3>(tris);
        float mast = RoofY + 1.5f;
        Quad(t, new(-0.05f, mast, -2.0f), new(0.05f, mast, -2.0f), new(0.05f, mast, -1.9f), new(-0.05f, mast, -1.9f));
        var masted = FireMap.Build(t.ToArray(), Ground, 76);
        var (ml, mx, mz) = masted.Crown();
        Assert.True(ml <= RoofY - Ground + 0.01f, $"the crown's level {ml} is over the roof");
        Assert.InRange(mx, -0.15f, 0.15f);
        Assert.InRange(mz, 0f, 0.7f);
    }

    [Fact]
    public void TheBodysTopAndUndersideStandOverTheGround()
    {
        var m = Map();
        Assert.Equal(RoofY - Ground, m.Height, 2);
        Assert.Equal(BeltY - Ground, m.Belt, 1);
        Assert.Equal(2.3f, m.HalfLength, 2);
        var (rx, rz) = m.Cell(0f, 0.45f);
        Assert.True(m.Covered(rx, rz));
        Assert.Equal(RoofY - Ground, m.Top(rx, rz), 2);
        Assert.Equal(FloorY - Ground, m.Floor(rx, rz), 2);
        var (hx, hz) = m.Cell(0f, -1.6f);
        Assert.Equal(BeltY - Ground, m.Top(hx, hz), 2);
        // off the car: no body, no floor
        var (ox, oz) = m.Cell(m.MinX + 0.1f, m.MinZ + 0.1f);
        Assert.False(m.Covered(ox, oz));
        Assert.Equal(0f, m.Top(ox, oz));
        Assert.Equal(FireMap.NoFloor, m.Floor(ox, oz));
    }

    [Fact]
    public void FlameLeavesAtTheGlasshouseNotThroughTheRoofOrTheBonnet()
    {
        var m = Map();
        // on the sloping glass: a vent
        var (gx, gz) = m.Cell(0.7f, 0.45f);
        Assert.True(m.Vent(gx, gz) < 0.12f, $"side glass {m.Vent(gx, gz)}");
        var (wx, wz) = m.Cell(0f, -0.3f);
        Assert.True(m.Vent(wx, wz) < 0.12f, $"windscreen {m.Vent(wx, wz)}");
        // the roof's middle and the bonnet's middle: far from one, so the flame closes over them from their edges
        var (rx, rz) = m.Cell(0f, 0.45f);
        Assert.True(m.Vent(rx, rz) > 0.3f, $"roof {m.Vent(rx, rz)}");
        var (hx, hz) = m.Cell(0f, -1.6f);
        Assert.True(m.Vent(hx, hz) > 0.4f, $"bonnet {m.Vent(hx, hz)}");
        // the boot's rim vents (its seam)
        var (tx, tz) = m.Cell(0f, 2.27f);
        Assert.True(m.Vent(tx, tz) < 0.15f, $"tail {m.Vent(tx, tz)}");
    }

    [Fact]
    public void ASkirtFallsAwayBesideTheBody()
    {
        var m = Map();
        var (ax, az) = m.Cell(1.12f, 0f);
        var (bx, bz) = m.Cell(1.35f, 0f);
        Assert.False(m.Covered(ax, az));
        Assert.InRange(m.Top(ax, az), 0.3f, BeltY - Ground);
        Assert.True(m.Top(bx, bz) < m.Top(ax, az));
        var (fx, fz) = m.Cell(2.4f, 0f);
        Assert.Equal(0f, m.Top(fx, fz));
    }

    [Fact]
    public void TheSameCarAndSeedGiveTheSameMap()
    {
        Assert.Equal(Map(5).Data, Map(5).Data);
        Assert.NotEqual(Map(5).Data, Map(6).Data);
        // no triangles: a stand-in body, not a crash
        var empty = FireMap.Build([], 0f, 1);
        Assert.Equal(FireMap.W * FireMap.H * 4, empty.Data.Length);
    }

    [Fact]
    public void TheNoiseTilesAndFillsItsRange()
    {
        const int n = 16;
        var d = FireMap.Noise(n);
        Assert.Equal(n * n * n * 4, d.Length);
        Assert.Contains(d, b => b < 40);
        Assert.Contains(d, b => b > 215);
        // it tiles: across the wrap a texel differs from its neighbour no more than inside
        int inside = 0, wrap = 0;
        for (int y = 0; y < n; y++)
            for (int z = 0; z < n; z++)
            {
                wrap = Math.Max(wrap, Math.Abs(d[((z * n + y) * n + (n - 1)) * 4] - d[((z * n + y) * n) * 4]));
                for (int x = 0; x + 1 < n; x++) inside = Math.Max(inside, Math.Abs(d[((z * n + y) * n + x) * 4] - d[((z * n + y) * n + x + 1) * 4]));
            }
        Assert.True(wrap <= inside, $"wrap {wrap} inside {inside}");
    }

    [Fact]
    public void TheHullMaskCarriesTheVolumesBits()
    {
        var (level, packed) = FireSurface.Mask(FireZone.Cabin | FireZone.Under, 1f, 2.4f, open: true, bare: true);
        Assert.Equal(1f, level);
        int bits = (int)MathF.Floor(packed);
        Assert.Equal(10 + 16 + 32, bits);
        Assert.Equal(2.4f, (packed - bits) * 8f, 3);
    }

    [Fact]
    public void AWreckBurnsInStages()
    {
        // full for the burn, down through the fade, a smoulder after
        Assert.Equal(1f, FireRules.Stage(0f, 180f, 60f));
        Assert.Equal(1f, FireRules.Stage(180f, 180f, 60f));
        Assert.InRange(FireRules.Stage(210f, 180f, 60f), 0.4f, 0.65f);
        Assert.Equal(FireRules.Smoulder, FireRules.Stage(240f, 180f, 60f), 4);
        Assert.Equal(FireRules.Smoulder, FireRules.Stage(900f, 180f, 60f), 4);
        for (float a = 180f; a < 240f; a += 1f) Assert.True(FireRules.Stage(a + 1f, 180f, 60f) <= FireRules.Stage(a, 180f, 60f));
        Assert.Equal(180f, FireRules.StageAge("fade", 180f, 60f));
        Assert.Equal(240f, FireRules.StageAge(" Smoulder ", 180f, 60f));
        Assert.Null(FireRules.StageAge("later", 180f, 60f));
        // the burst: taller at the kill, gone in a few seconds, none at strength 0
        Assert.Equal(1.7f, FireRules.Burst(0f, 1f), 3);
        Assert.True(FireRules.Burst(4f, 1f) < 1.01f);
        Assert.Equal(1f, FireRules.Burst(0f, 0f));
        Assert.Equal(180f, SmokeDial.Find("fire_burn_s")!.Default);
    }

    [Fact]
    public void ALivingCarGetsOnlyAHintOfFire()
    {
        // a destroyed engine, a burst tyre, a dead weapon: a small flame; the same parts merely damaged: none
        Assert.True(FireRules.Hint(SmokeSources.Kind.Oil, 1f) > 0f);
        Assert.Equal(0f, FireRules.Hint(SmokeSources.Kind.Oil, 0.9f));
        Assert.True(FireRules.Hint(SmokeSources.Kind.Tyre, 0.3f) > 0f);
        Assert.True(FireRules.Hint(SmokeSources.Kind.Weapon, 1f) > 0f);
        Assert.Equal(0f, FireRules.Hint(SmokeSources.Kind.Weapon, 0.7f));
        // nothing else burns, and never more than a small flame
        foreach (var k in new[] { SmokeSources.Kind.Chassis, SmokeSources.Kind.Steam, SmokeSources.Kind.Brake, SmokeSources.Kind.Suspension })
            Assert.Equal(0f, FireRules.Hint(k, 1f));
        foreach (var k in Enum.GetValues<SmokeSources.Kind>()) Assert.True(FireRules.Hint(k, 1f) <= 1.3f);
    }
    [Fact]
    public void AHintPeeksOutOfAGap()
    {
        float half = FireRules.HintHalf(1f, 1f);
        // a tyre's: behind the tyre (its rear, +z), inside its outer face, below its hub, curling out and back round it
        V3 lo = new(0.72f, 0.0f, -1.7f), hi = new(0.94f, 0.6f, -1.1f);
        var t = FireRules.TyreHint(lo, hi, 1f, half);
        Assert.True(t.At.Z > hi.Z && t.At.Z < hi.Z + 0.05f);
        Assert.True(t.At.X < hi.X && t.At.X > lo.X);
        Assert.True(t.At.Y < 0.5f * (lo.Y + hi.Y));
        Assert.True(t.Curl.X > 0f && t.Curl.Z > 0f);
        Assert.True(t.Half.X <= 0.45f * (hi.X - lo.X) + 1e-4f);
        var l = FireRules.TyreHint(new V3(-hi.X, lo.Y, lo.Z), new V3(-lo.X, hi.Y, hi.Z), -1f, half);
        Assert.Equal(-t.At.X, l.At.X, 4);
        Assert.True(l.Curl.X < 0f);
        // a weapon's: at its rear lower edge, just inside, curling back
        V3 wlo = new(-0.6f, 1.25f, -0.4f), whi = new(-0.1f, 1.6f, 0.6f);
        var w = FireRules.WeaponHint(wlo, whi, half);
        Assert.InRange(w.At.Y, wlo.Y, wlo.Y + 0.05f);
        Assert.InRange(w.At.Z, whi.Z - 0.05f, whi.Z);
        Assert.Equal(-0.35f, w.At.X, 4);
        Assert.True(w.Curl.Z > 0f);
        // the engine's: just behind the hood's front edge and under its top there, curling forward over it
        var e = FireRules.EngineHint(0f, 0.85f, -2.35f, half);
        Assert.True(e.At.Z > -2.35f && e.At.Z < -2.25f);
        Assert.True(e.At.Y < 0.85f);
        Assert.True(e.Curl.Z < 0f);
    }

    [Fact]
    public void AHintIsALittleWisp()
    {
        // some three of round six's licks wide at size 1, the width lever and fire_hint scaling it; its height half its width
        Assert.InRange(2f * FireRules.HintHalf(1f, 1f), 0.2f, 0.3f);
        Assert.Equal(2f * FireRules.HintHalf(1f, 1f), FireRules.HintHalf(1f, 2f), 4);
        Assert.Equal(FireRules.HintHalf(1f, 1f), 2f * FireRules.HintHalf(0.5f, 1f), 4);
        Assert.Equal(0f, FireRules.HintHalf(0f, 1f));
        Assert.Equal(FireRules.HintHalf(1f, 1f), FireRules.HintHeight(1f), 4);
        // its foot is never wider than the part allows (a narrow tyre, a slim weapon)
        Assert.True(FireRules.TyreHint(new V3(0.8f, 0f, -0.3f), new V3(0.9f, 0.6f, 0.3f), 1f, 0.5f).Half.X <= 0.045f + 1e-4f);
        Assert.True(FireRules.WeaponHint(new V3(-0.05f, 1f, -0.3f), new V3(0.05f, 1.2f, 0.3f), 0.5f).Half.X <= 0.045f + 1e-4f);
        // its box reaches as far as it curls out
        var foot = new V3(0.02f, 0.01f, 0.13f);
        var (still, _) = FireRules.HintBox(foot, 0.135f, 0f);
        var (curled, _) = FireRules.HintBox(foot, 0.135f, 0f, new V3(0.8f, 0f, 0f));
        Assert.True(curled.X > still.X && curled.Z == still.Z);
        // the Compatibility renderer's tongues: a few, within a budget
        Assert.InRange(FireRules.HintFlames(foot), 4, 16);
    }

    /// <summary>
    /// A helicopter as triangles (ahead -z): a cabin 2.4 m wide, 4 m long and 2 m tall over its floor, a rotor mast 0.2 m wide up to
    /// 3.2 m on its roof, and a tail boom 0.4 m square running 6 m behind it.
    /// </summary>
    private static V3[] Heli()
    {
        var t = new List<V3>();
        void Box(V3 a, V3 b)
        {
            Quad(t, new(a.X, a.Y, a.Z), new(b.X, a.Y, a.Z), new(b.X, a.Y, b.Z), new(a.X, a.Y, b.Z));
            Quad(t, new(a.X, b.Y, a.Z), new(b.X, b.Y, a.Z), new(b.X, b.Y, b.Z), new(a.X, b.Y, b.Z));
            Quad(t, new(a.X, a.Y, a.Z), new(b.X, a.Y, a.Z), new(b.X, b.Y, a.Z), new(a.X, b.Y, a.Z));
            Quad(t, new(a.X, a.Y, b.Z), new(b.X, a.Y, b.Z), new(b.X, b.Y, b.Z), new(a.X, b.Y, b.Z));
            Quad(t, new(a.X, a.Y, a.Z), new(a.X, a.Y, b.Z), new(a.X, b.Y, b.Z), new(a.X, b.Y, a.Z));
            Quad(t, new(b.X, a.Y, a.Z), new(b.X, a.Y, b.Z), new(b.X, b.Y, b.Z), new(b.X, b.Y, a.Z));
        }
        Box(new(-1.2f, 0.5f, -2f), new(1.2f, 2.5f, 2f));
        Box(new(-0.1f, 2.5f, -0.1f), new(0.1f, 3.2f, 0.1f));
        Box(new(-0.2f, 1.6f, 2f), new(0.2f, 2.0f, 8f));
        return t.ToArray();
    }

    [Fact]
    public void AnAirframeBurnsInItsFuselage()
    {
        var tris = Heli();
        var whole = FireMap.Build(tris, 0f, 76);
        var air = FireMap.Build(tris, 0f, 76, airframe: true);
        // as a car, the boom and the mast make it 10 m long and 3.2 m tall: the fire stood over the whole airframe
        Assert.Equal(5f, whole.HalfLength, 1);
        Assert.Equal(3.2f, whole.Height, 2);
        // as an airframe it is the cabin's: 4 m long, its roof 2.5 m, its middle the cabin's
        Assert.InRange(air.HalfLength, 1.9f, 2.25f);
        Assert.InRange(air.MidZ, -0.2f, 0.2f);
        Assert.Equal(2.5f, air.Height, 1);
        Assert.InRange(air.HalfWidth, 1.1f, 1.3f);
        // the boom is no longer body: nothing covered there
        var (bx, bz) = air.Cell(0f, 5f);
        Assert.False(air.Covered(bx, bz));
        Assert.True(whole.Covered(bx, bz));
        // the mast is cut down to the roof
        var (mx, mz) = air.Cell(0f, 0f);
        Assert.True(air.Top(mx, mz) <= 2.5f + 0.06f);
        // and a car's map is the same either way it is asked for
        var (st, sw) = Saloon();
        var car = FireMap.Build(st, Ground, 76);
        var asAir = FireMap.Build(st, Ground, 76, airframe: true);
        Assert.Equal(car.Height, asAir.Height, 2);
        Assert.Equal(car.HalfLength, asAir.HalfLength, 1);
    }
    [Fact]
    public void AMovingFiresSmokeIsATrail()
    {
        // parked or crawling, the column's own rate; under way, enough parcels to lay one every TrailGap sizes of the way
        Assert.Equal(6f, DamageSmoke.TrailRate(6f, 0f, 0.45f), 4);
        float rate = DamageSmoke.TrailRate(6f, 20f, 0.45f);
        Assert.True(20f / rate <= SmokeRules.TrailGap * 0.45f + 1e-3f, $"gap {20f / rate}");
        // and each parcel born stretched to reach the next: the trail joins up
        float stretch = SmokeRules.Stretch(20f / rate, 0.45f);
        Assert.True(SmokeRules.Along(0.45f, stretch) >= SmokeRules.StretchShare * 20f / rate - 1e-3f);
        // within a budget at any speed
        Assert.True(DamageSmoke.TrailRate(6f, 200f, 0.45f) <= 40f);
        Assert.InRange(DamageSmoke.TrailSpeed, 0.5f, 5f);
    }
    [Fact]
    public void AHintIsTheVolumeFireInMiniature()
    {
        // a hand high at full size, far below a burning wreck's flames; fire_hint scales it
        Assert.InRange(FireRules.HintHeight(1f), 0.12f, 0.3f);
        Assert.True(FireRules.HintHeight(1.3f) < FireVolume.FlameLength / 4f);
        Assert.Equal(2f * FireRules.HintHeight(0.5f), FireRules.HintHeight(1f), 4);
        // its box holds the foot with a margin and the tallest tongues; the node stands its lift above the foot, the box's floor just under it
        var foot = new V3(0.02f, 0.01f, 0.55f);
        var (half, lift) = FireRules.HintBox(foot, 0.2f, 0f);
        Assert.True(half.X > foot.X && half.Z > foot.Z);
        Assert.True(2f * half.Y >= 2.2f * 0.2f);
        Assert.InRange(lift - half.Y, -0.03f, 0f);
        // under way the box reaches back as far as the tongues lean; the air near the body is slowed, so a fast car's lean is bounded
        var (moving, _) = FireRules.HintBox(foot, 0.2f, FireRules.Felt(30f));
        Assert.True(moving.X > half.X && moving.Z > half.Z);
        Assert.True(FireRules.Felt(30f) < 7f && FireRules.Felt(30f) > FireRules.Felt(10f));
        Assert.Equal(0f, FireRules.Felt(0f));
        // the shader's lean is the rules' lean
        var shader = File.ReadAllText(RepoPath(Path.Combine("game", "Shaders", "fire_hint.gdshader")));
        Assert.Contains($"const float LEAN = {FireRules.HintLean.ToString(System.Globalization.CultureInfo.InvariantCulture)};", shader);
    }

    private static string RepoPath(string rel)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "I76.sln"))) return Path.Combine(d.FullName, rel);
        throw new FileNotFoundException(rel);
    }
}
