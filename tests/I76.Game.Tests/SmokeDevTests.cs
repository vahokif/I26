using I76.Game.Shell;
using I76.Game.Sim;
using I76.Game.Ui;
using Xunit;
using V3 = System.Numerics.Vector3;

namespace I76.Game.Tests;

/// <summary>
/// The rebuilt smoke as the default (SmokeModel, SmokeRules, SmokeField, SmokeSources, SmokeDial), without the engine: stacked smoke
/// is never drawn more opaque than its cap (0.90 for tight young smoke, lower once it has expanded; the soot pass counted in); smoke
/// has no draw distance short of the view's far limit and a far parcel keeps its smoke when it is narrower than a pixel; a trail's
/// parcels overlap at any speed and frame rate; smoke lasts its life and gun smoke a quarter of it; a damaged car smokes from the
/// part that is damaged, each part its own colour and place, and armour not at all; a healthy car gives no
/// smoke; the Developer panel's levers round-trip through the settings file.
/// </summary>
[Collection("SmokeTune")]
public class SmokeDevTests
{
    private static string RepoFile(string rel)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "I76.sln"))) return Path.Combine(d.FullName, rel);
        throw new FileNotFoundException(rel);
    }

    // ---- the opacity cap ----

    [Fact]
    public void StackedSmokeIsNeverOverNineTenthsAndLowerOnceExpanded()
    {
        Assert.Equal(0.9f, SmokeRules.CapYoung);
        Assert.Equal(0.6f, SmokeRules.CapOld);
        float sootB = 0.28f;
        foreach (float tau in new[] { 0.001f, 0.05f, 0.3f, 1f, 3f, 10f, 100f, 1e6f })
            foreach (float share in new[] { 0f, 0.25f, 0.5f, 1f })
                foreach (float soot in new[] { 0f, 0.3f, 1f, 50f })
                {
                    float o = SmokeRules.Composite(tau, tau * share, MathF.Min(soot, tau), sootB, SmokeRules.CapYoung, SmokeRules.CapOld);
                    float cap = SmokeRules.CapOld + (SmokeRules.CapYoung - SmokeRules.CapOld) * share;
                    Assert.True(o <= cap + 1e-5f, $"tau {tau} tight {share} soot {soot}: {o} over {cap}");
                    Assert.True(o <= 0.9f + 1e-5f);
                    Assert.True(o >= 0f);
                }
        // all of it old and expanded: never over the old cap, whatever the depth; all of it tight: up to 0.9 and no more
        Assert.InRange(SmokeRules.Capped(1e6f, 0f, 0.9f, 0.6f), 0.5999f, 0.6f);
        Assert.InRange(SmokeRules.Capped(1e6f, 1e6f, 0.9f, 0.6f), 0.8999f, 0.9f);
        // thin smoke is as it was (the slope at nothing is 1), and more smoke is never less opaque
        Assert.Equal(0.01f, SmokeRules.Capped(0.01f, 0f, 0.9f, 0.6f), 3);
        float last = 0f;
        for (float tau = 0f; tau < 20f; tau += 0.05f)
        {
            float o = SmokeRules.Capped(tau, tau * 0.3f, 0.9f, 0.6f);
            Assert.True(o >= last);
            last = o;
        }
        // what counts as tight: a small young parcel is, one that has expanded is not
        Assert.Equal(1f, SmokeRules.Tight(0.4f));
        Assert.Equal(0f, SmokeRules.Tight(SmokeRules.TightHi));
        Assert.Equal(0f, SmokeRules.Tight(12f));
        Assert.InRange(SmokeRules.Tight(3f), 0.05f, 0.95f);
    }

    [Fact]
    public void TheCompositeShadersCarryTheCap()
    {
        var layer = File.ReadAllText(RepoFile(Path.Combine("game", "Shaders", "smoke_layer.gdshader")));
        Assert.Contains("float c = mix(cap.y, cap.x, clamp(texture(layer_y, SCREEN_UV).r / s.a, 0.0, 1.0));", layer);
        Assert.Contains("c = 1.0 - (1.0 - c) / exp(-min(d.b * max(soot_extra.g, soot_extra.b), SOOT_MOST));", layer);
        Assert.Contains("a = c > 0.001 ? c * (1.0 - exp(-t / c)) : 0.0;", layer);
        Assert.Contains("const float SOOT_MOST = 0.2877;", layer);
        Assert.Equal(0.2877f, SmokeRules.SootMost);
        Assert.Equal(0.75f, MathF.Exp(-SmokeRules.SootMost), 3);
        var soot = File.ReadAllText(RepoFile(Path.Combine("game", "Shaders", "smoke_layer_soot.gdshader")));
        Assert.Contains("ALBEDO = exp(-min(soot * soot_extra, vec3(0.2877)));", soot);
        // every view composites through the one shader (the main view's quad and the mirrors' share it), and the model shader writes the tight share
        var cs = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "SmokeLayer.cs")));
        Assert.Contains("v.Mat = new ShaderMaterial { Shader = _mat!.Shader", cs);
        Assert.Contains("Composite(v.Mat!, v.SootMat);", cs);
        var model = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "SmokeLayerModel.cs")));
        Assert.Contains("o2 = vec4(tau * v_e.z, 0.0, 0.0, 0.0);", model);
        Assert.Contains("float tight = 1.0 - smoothstep(n.tight.x, n.tight.y, a.w);", model);
    }

    // ---- no draw distance ----

    [Fact]
    public void SmokeIsDrawnToTheViewsFarLimitAndAFarParcelKeepsItsSmoke()
    {
        // the whole map's far limit: smoke 5 km off is in the buffer; nothing nearer than the limit is left out
        var f = new SmokeField();
        f.Emit(SmokeRules.Wreck, new V3(0, 10, 5000), default, mass: 500f);
        f.Emit(SmokeRules.Wreck, new V3(0, 10, 19000), default, mass: 500f);
        f.Emit(SmokeRules.Wreck, new V3(0, 10, 25000), default, mass: 500f);
        f.Step(1f / 30f);
        var buf = new float[64 * SmokeField.Floats];
        Assert.Equal(2, f.Fill(buf, V3.Zero, V3.Zero, 20000f, 0.7f, 1.78f));
        // it thins only over the last twentieth of the limit; under the scene's distance fog, through the fog's second half
        Assert.Equal((19000f, 20000f), SmokeFar.Fade(20000f, null));
        Assert.Equal((380f, 560f), SmokeFar.Fade(600f, (200f, 560f)));
        Assert.Equal((19000f, 20000f), SmokeFar.Fade(20000f, (30000f, 40000f)));
        // a parcel narrower than a layer pixel is drawn 0.6 of a pixel wide, never narrower; a near one is its own size
        float tanHalf = 0.7f, height = 540f;
        float pixelAt3km = 3000f * 2f * tanHalf / height;
        Assert.Equal(0.6f * pixelAt3km, SmokeFar.Drawn(0.5f, 3000f, tanHalf, height), 4);
        Assert.Equal(0.5f, SmokeFar.Drawn(0.5f, 30f, tanHalf, height));
        // the widened parcel holds the same smoke: its depth through the centre falls by the area it gained (mass over area)
        float s = SmokeFar.Drawn(0.5f, 3000f, tanHalf, height);
        Assert.Equal(SmokeRules.PeakTau(2f, 0.5f, 0.5f) * 0.25f / (s * s), SmokeRules.PeakTau(2f, s, s), 4);
        var model = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "SmokeLayerModel.cs")));
        Assert.Contains("float least = n.nscreen.z * dist * 2.0 / (abs(u.proj[1][1]) * n.nscreen.w);", model);
        Assert.Contains("float sh = max(a.w, least), sv = max(b.x, least);", model);
        Assert.Contains("float mass = b.y * (1.0 - smoothstep(n.model.w, n.model.z, dist));", model);
        // and the far limit reaches the shader's uniforms (a line of code, not a comment's tail)
        Assert.Contains(model.Split('\n'), l => l.Contains("NUbo[2] = end; NUbo[3] = begin;") && !l[..l.IndexOf("NUbo[2]")].Contains("//"));
        // the field is filled to the camera's own far limit, and a burning scenery wreck smokes out to it
        var smoke = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "DamageSmoke.cs")));
        Assert.Contains("Field.Fill(_fieldBuf, org, Coords.ToGame(cam.GlobalPosition) + org, cam.Far, tanHalf, aspect);", smoke);
        Assert.True(DamageSmoke.SmokerReach(2300f) > 2300f);
        Assert.True(DamageSmoke.SmokerReach(600f) > 600f);
    }

    [Fact]
    public void AFireThatWasBurningComesIntoReachWithItsSmokeAlreadyUp()
    {
        using var _reach = new SmokeUnreached();   // the rules themselves, with no reach (smoke_reach 200: smoke kept as it spreads)
        // a parcel emitted as two minutes old and grown to it is where and as wide as one that lived those two minutes
        var a = new SmokeField();
        var b = new SmokeField();
        int slot = a.Emit(SmokeRules.Wreck, new V3(0, 1, 0), default, mass: 100f, age: 120f, grown: true);
        var grown = a.At(slot);
        Assert.Equal(120f, grown.Age, 2);
        Assert.True(grown.Y > 5f, $"risen {grown.Y}");
        Assert.True(grown.Sh > 3f, $"spread {grown.Sh}");
        int s2 = b.Emit(SmokeRules.Wreck, new V3(0, 1, 0), default, mass: 100f);
        for (int i = 0; i < 120; i++) b.Step(1f);
        Assert.Equal(b.At(s2).Sh, grown.Sh, 0);
    }

    // ---- trails ----

    [Fact]
    public void ATrailsParcelsOverlapAtAnySpeedFrameRateAndLoad()
    {
        foreach (float speed in new[] { 5f, 40f, 150f, 400f, 1200f })
            foreach (float fps in new[] { 8f, 20f, 30f, 60f, 144f, 240f })
                foreach (float load in new[] { 0f, 0.5f, 0.8f, 1f })
                    foreach (float scale in new[] { 0.4f, 0.6f, 1f })
                    {
                        float size = SmokeRules.TrailSize * scale, carry = 0f, at = 0f, lastAt = float.NaN, lastSize = 0f, laid = 0f;
                        int frames = (int)(fps * 3f);
                        for (int fr = 0; fr < frames; fr++)
                        {
                            float len = speed / fps, before = carry;
                            var (n, gap, widen) = SmokeRules.TrailLay(len, ref carry, size, load);
                            Assert.True(n <= SmokeRules.TrailMost + 1);
                            for (int i = 1; i <= n; i++)
                            {
                                // each parcel is born stretched along the flight: its size along it, with its stretch, is 0.6 of the gap
                                // to its neighbour or more (two neighbours' gaussians then sum level between their centres)
                                float pos = at + i * gap - before, across = size * widen, drawn = SmokeRules.Along(across, SmokeRules.Stretch(gap, across));
                                Assert.True(drawn >= SmokeRules.StretchShare * gap * 0.9999f);
                                if (!float.IsNaN(lastAt))
                                {
                                    float apart = pos - lastAt, mid = MathF.Exp(-apart * apart / (4f * drawn * drawn)) + MathF.Exp(-apart * apart / (4f * lastSize * lastSize));
                                    Assert.True(apart <= MathF.Min(drawn, lastSize) / SmokeRules.StretchShare * 1.002f + 5e-3f, $"speed {speed} fps {fps} load {load}: gap {apart} for sizes along {lastSize}, {drawn}");
                                    Assert.True(mid >= 0.97f, $"the trail dips to {mid} of a parcel's peak between two parcels");
                                }
                                lastAt = pos; lastSize = drawn; laid += gap;
                            }
                            at += len;
                        }
                        // and the trail's smoke is its length's: each parcel holds its spacing's
                        Assert.InRange(laid, at * 0.999f - 2f * SmokeRules.TrailGap * size * 20f - speed / fps, at * 1.001f + 1e-2f);
                        Assert.True(carry >= 0f);
                    }
        // the stretch: none for a source that hardly moved, the same smoke whatever it is, and it relaxes toward round
        Assert.Equal(0f, SmokeRules.Stretch(0.1f, 0.25f));
        // and it is laid behind its source by one and a half of its length along the motion: under a fifteenth of it is ahead of the source
        Assert.Equal(1.5f * 1.8f, SmokeRules.StretchBack(0.25f, SmokeRules.Stretch(3f, 0.25f)), 4);
        Assert.Equal(0f, SmokeRules.StretchBack(0.25f, 0f));
        Assert.True(0.5f - 0.5f * SmokeGauss.Erf(1.5f) < 1f / 15f);
        Assert.Equal(0.6f * 3f, SmokeRules.Along(0.25f, SmokeRules.Stretch(3f, 0.25f)), 4);
        var sf = new SmokeField();
        int round = sf.Emit(SmokeRules.Trail, default, default, even: true), stretched = sf.Emit(SmokeRules.Trail, new V3(50, 0, 0), default, even: true, stretch: new V3(0, 0, 0.7f));
        Assert.Equal(sf.At(round).Mass, sf.At(stretched).Mass);
        Assert.Equal(sf.At(round).Sh, sf.At(stretched).Sh);   // born as small across
        for (int i = 0; i < 150; i++) sf.Step(1f / 30f);
        Assert.True(sf.At(stretched).Lz < 0.02f, "relaxed after five seconds");
        Assert.True(sf.At(stretched).Sh > sf.At(round).Sh, "what the stretch gave up widened it");
        Assert.Equal(sf.At(round).Mass, sf.At(stretched).Mass);
        // fewer parcels than a trail of round ones: three sizes apart, not nine tenths of one
        Assert.Equal(3f, SmokeRules.TrailGap);
        // a trail's parcels are all of one size (no scatter between neighbours), and brilliant white
        var f = new SmokeField();
        int a = f.Emit(SmokeRules.Trail, default, default, even: true), b = f.Emit(SmokeRules.Trail, new V3(0.3f, 0, 0), default, even: true);
        Assert.Equal(f.At(a).Sh, f.At(b).Sh);
        Assert.Equal(SmokeRules.TrailSize, f.At(a).Sh);
        Assert.True(SmokeRules.Trail.Albedo >= 0.96f);
        Assert.Equal(V3.One, SmokeRules.Trail.Tint);
        var rocket = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "RocketSmoke.cs")));
        Assert.Contains("SmokeRules.TrailLay(len, ref e.Carry, size, DamageSmoke.Current?.Field.Load ?? 0f);", rocket);
    }

    // ---- life ----

    [Fact]
    public void SmokeLastsItsLifeAndGunSmokeAQuarterOfIt()
    {
        using var _reach = new SmokeUnreached();   // the rules themselves, with no reach (smoke_reach 200: smoke kept as it spreads)
        Assert.Equal(300f, SmokeRules.LifeSeconds);
        Assert.Equal(1f, SmokeRules.LifeShown(0f, 300f));
        Assert.Equal(1f, SmokeRules.LifeShown(0.7f * 300f, 300f));
        Assert.InRange(SmokeRules.LifeShown(0.85f * 300f, 300f), 0.4f, 0.6f);
        Assert.Equal(0f, SmokeRules.LifeShown(300f, 300f));
        var gun = SmokeRules.Gun(0.25f, 2f, 0.2f);
        Assert.Equal(0.25f, gun.Life);
        Assert.True(gun.Spread >= 3f);
        // a third of the smoke the first films' gun puffs held
        Assert.Equal(0.2f * 0.5f * 0.2f * MathF.PI * 0.44f * 0.44f, gun.Mass, 4);   // (the gun lever 0.2, of all smoke's 0.5)
        // a long burst from a parked car: a minute and a half later none of it is left, where a wreck's smoke of the same time still is
        var f = new SmokeField();
        for (int i = 0; i < 400; i++) f.Emit(gun, new V3(0.5f, 1f, 2.5f), new V3(0, 0, 1.5f), drag: 2.5f);
        f.Emit(SmokeRules.Wreck, new V3(0, 1, 60), default, mass: 300f);
        for (int i = 0; i < 100 * 10; i++) f.Step(0.1f);
        Assert.Equal(1, f.Live);
        Assert.Equal(SmokeRules.Wreck.Mass * 300f, (float)f.Mass, 1);
        // steam is gone in a couple of seconds and never becomes haze: it neither merges nor outlives its seconds
        var g = new SmokeField();
        var steam = SmokeSources.Steam(0.5f)!.Value.Look;
        for (int i = 0; i < 60; i++) { g.Emit(steam, new V3(0, 1, 0), default, mass: 0.1f); g.Step(1f / 30f); }
        Assert.Equal(0, g.Merged);
        for (int i = 0; i < 75; i++) g.Step(1f / 30f);
        Assert.Equal(0, g.Live);
    }

    [Fact]
    public void AgedWreckSootStaysDarkAndBrowns()
    {
        Assert.True(SmokeRules.Wreck.AlbedoAged <= 0.32f, "aged soot is not mid-grey");
        var t = SmokeRules.Wreck.TintAged;
        Assert.True(t.X > t.Y && t.Y > t.Z && t.Z < 0.75f, "aged soot browns");
        // the soot lever: over 1 darker, under 1 lighter, white smoke untouched
        Assert.Equal(0.3f * 1.125f, SmokeRules.Sooted(0.3f, 1f), 5);   // (the soot lever's default 0.75: a little lighter)
        Assert.Equal(0.96f, SmokeRules.Sooted(0.96f, 0f), 5);
    }

    // ---- component smoke ----

    private static SmokeSources.State Whole() => new()
    {
        Engine = 1f, Brake = 1f, Suspension = 1f, HasEngine = true, HasBrake = true, HasSuspension = true,
        Chassis = [50, 50, 50, 50], ChassisMax = [50, 50, 50, 50],
    };

    private static List<SmokeSources.Emitter> Of(SmokeSources.State s)
    {
        var list = new List<SmokeSources.Emitter>();
        SmokeSources.Of(s, list);
        return list;
    }

    [Fact]
    public void ArmourGivesNoSmokeAndTheChassisItsOwn()
    {
        // a whole car: no smoke at all; the sources do not read the armour, so a side's armour gone gives none either
        Assert.Empty(Of(Whole()));
        Assert.DoesNotContain("Armour", File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "SmokeSources.cs"))).Replace("armour", ""));
        // chassis damage smokes whatever the armour reads, from its own side, in its own colour, more the worse it is
        var c = Whole();
        c.Chassis = [50, 50, 25, 50];
        var ch = Assert.Single(Of(c));
        Assert.Equal((SmokeSources.Kind.Chassis, 2), (ch.Kind, ch.At));
        Assert.True(SmokeSources.Chassis(10, 50, 0)!.Value.Rate > ch.Rate);
        Assert.Null(SmokeSources.Chassis(50, 50, 0));
    }

    [Fact]
    public void EachDamagedPartSmokesItsOwnWayAndMoreTheWorseItIs()
    {
        // the engine: nothing whole; blue from a scratch, more as it worsens; black once it is nearly dead; steam from a fifth gone
        Assert.Null(SmokeSources.Oil(1f));
        var scratch = SmokeSources.Oil(0.9f)!.Value;
        var half = SmokeSources.Oil(0.5f)!.Value;
        var dying = SmokeSources.Oil(0.1f)!.Value;
        Assert.True(scratch.Rate < half.Rate && half.Rate < dying.Rate);
        Assert.True(scratch.Look.Tint.Z > scratch.Look.Tint.X + 0.4f, "blue oil smoke");
        Assert.Equal(scratch.Look.Tint, half.Look.Tint);
        Assert.True(half.Look.Albedo > 0.8f && dying.Look.Albedo < 0.3f, "thick black when nearly dead");
        Assert.Equal(V3.One, dying.Look.Tint);
        Assert.True(dying.Look.Rise > scratch.Look.Rise);
        Assert.Null(SmokeSources.Steam(0.9f));
        Assert.True(SmokeSources.Steam(0.5f)!.Value.Look.Albedo > 0.98f);
        Assert.True(SmokeSources.Steam(0.5f)!.Value.Rate > SmokeSources.Steam(0.02f)!.Value.Rate, "little left to boil as it dies");
        // brakes: only when damaged; hot or dragging
        Assert.Null(SmokeSources.Brake(1f, 1f, 20f));
        Assert.Null(SmokeSources.Brake(0.5f, 0f, 0f));
        Assert.True(SmokeSources.Brake(0.5f, 1f, 0f)!.Value.Rate > SmokeSources.Brake(0.5f, 0f, 20f)!.Value.Rate);
        Assert.True(SmokeSources.Brake(0.1f, 1f, 0f)!.Value.Rate > SmokeSources.Brake(0.8f, 1f, 0f)!.Value.Rate);
        Assert.Equal(1f, SmokeSources.BrakeHeat(0f, 8f, 25f, 1f));
        Assert.True(SmokeSources.BrakeHeat(1f, 0f, 20f, 4f) < 0.1f);
        Assert.Equal(0f, SmokeSources.BrakeHeat(0f, 1.5f, 30f, 5f));
        // a burst tyre: that wheel, dark, more as it is dragged
        Assert.Null(SmokeSources.Tyre(false, 20f, 4));
        Assert.Equal(4, SmokeSources.Tyre(true, 0f, 4)!.Value.At);
        Assert.True(SmokeSources.Tyre(true, 12f, 4)!.Value.Rate > SmokeSources.Tyre(true, 0f, 4)!.Value.Rate);
        Assert.True(SmokeSources.Tyre(true, 12f, 4)!.Value.Look.Albedo <= 0.5f);
        // suspension: dust only while the car moves on it
        Assert.Null(SmokeSources.Suspension(0.3f, 0f));
        Assert.Null(SmokeSources.Suspension(1f, 20f));
        Assert.NotNull(SmokeSources.Suspension(0.3f, 10f));
        // a weapon: sputtering curls at its own mount while damaged, steady dark ones once destroyed, none whole
        Assert.Null(SmokeSources.Weapon(1f, 2, 0.1f));
        int on = 0;
        for (int i = 0; i < 1000; i++) if (SmokeSources.Weapon(0.5f, 2, i * 0.01f) is not null) on++;
        Assert.InRange(on, 250, 450);
        Assert.Equal(2, Enumerable.Range(0, 100).Select(i => SmokeSources.Weapon(0.5f, 2, i * 0.01f)).First(e => e is not null)!.Value.At);
        for (int i = 0; i < 100; i++) Assert.True(SmokeSources.Weapon(0f, 1, i * 0.03f)!.Value.Look.Albedo < 0.5f);
        // every part's smoke is its own: no two kinds share a tint and a brightness, so they tell apart at a glance
        var looks = new (string Name, SmokeSource L)[]
        {
            ("oil", half.Look), ("black", dying.Look), ("steam", SmokeSources.Steam(0.5f)!.Value.Look), ("brake", SmokeSources.Brake(0.3f, 1f, 0f)!.Value.Look),
            ("tyre", SmokeSources.Tyre(true, 10f, 0)!.Value.Look), ("dust", SmokeSources.Suspension(0.3f, 10f)!.Value.Look), ("weapon", SmokeSources.Weapon(0.5f, 0, 0f)!.Value.Look),
            ("chassis", SmokeSources.Chassis(10, 50, 0)!.Value.Look),
        };
        static V3 Colour(SmokeSource l) { float r = MathF.Sqrt(1f - l.Albedo); return (1f - r) / (1f + r) * l.Tint; }
        for (int i = 0; i < looks.Length; i++)
            for (int j = i + 1; j < looks.Length; j++)
            {
                // the two dark ones are told by where they are: a dying engine's column climbs from the engine bay, a tyre's hugs the ground at its wheel
                if (looks[i].Name == "black" && looks[j].Name == "tyre") { Assert.True(looks[i].L.Rise > 8f * looks[j].L.Rise); continue; }
                // and a weapon's: thin curls at its mount that sputter and are gone in seconds, against the engine's lasting column or the tyre's ground smoke
                if (looks[j].Name == "weapon" && looks[i].Name is "black" or "tyre") { Assert.True(looks[j].L.Seconds is > 0f and < 7f && looks[j].L.Size < looks[i].L.Size); continue; }
                Assert.True((Colour(looks[i].L) - Colour(looks[j].L)).Length() > 0.1f, $"{looks[i].Name} and {looks[j].Name} look alike: {Colour(looks[i].L)} {Colour(looks[j].L)}");
            }
        // the brief ones (steam, wisps, dust) end with their own seconds and never join the haze; oil, tyre and chassis smoke linger a share of the life
        foreach (var (name, l) in looks)
            if (name is "steam" or "brake" or "dust" or "weapon" or "tyre") Assert.True(l.Seconds is > 0f and < SmokeField.BriefSeconds, name);
            else Assert.True(l.Seconds == 0f && l.Life is > 0f and <= 1f, name);
    }

    [Fact]
    public void TheSourcesReadTheDamageAndWriteNothing()
    {
        // a whole car's damage state read: no emitters; staged parts change only what the smoke reads
        var s = SmokeSources.Read(null, 10f, 0f);
        Assert.False(s.HasEngine);
        Assert.Empty(Of(s));
        var staged = SmokeSources.Staged(Whole(), "engine=0.5,tyre=5,speed=12,brake=0.3,heat=1,weapon=2@0.4,chassis=1@0.5,suspension=0.5");
        var kinds = Of(staged).Select(e => e.Kind).Distinct().Order().ToArray();
        Assert.Equal([SmokeSources.Kind.Oil, SmokeSources.Kind.Steam, SmokeSources.Kind.Brake, SmokeSources.Kind.Tyre, SmokeSources.Kind.Suspension, SmokeSources.Kind.Chassis], kinds.Where(k => k != SmokeSources.Kind.Weapon));
        Assert.Equal(new Dictionary<int, string> { [2] = "engine=0.5", [5] = "tyre=5,speed=12" }, SmokeSources.ParseParts("2:engine=0.5; 5:tyre=5,speed=12"));
        // the staged sides are arrays of their own: the car's are untouched
        var whole = Whole();
        var st = SmokeSources.Staged(whole, "chassis=0@0");
        Assert.Equal(50, whole.Chassis![0]);
        Assert.Equal(0, st.Chassis![0]);
        // the rules live in the game layer and nothing of the simulation is changed by this work
        var parts = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "DamageSmokeParts.cs")));
        Assert.DoesNotContain(".Hp =", parts);
        Assert.DoesNotContain("Armour", parts);
    }

    // ---- the Developer panel's levers ----

    [Fact]
    public void ALeverMovesTheRuleAtOnceAndTheDefaultsComeBack()
    {
        try
        {
            SmokeDial.Apply(new Dictionary<string, float> { ["smoke_minutes"] = 2f, ["smoke_mass"] = 1f, ["smoke_parts"] = 0f, ["smoke_layer_res"] = 2f, ["smoke_reach"] = 30f, ["smoke_soot"] = 1.5f });
            Assert.Equal(120f, SmokeRules.LifeSeconds);
            Assert.Equal(2.1f, SmokeRules.Wreck.Mass, 4);
            Assert.Equal(30f, SmokeRules.Reach);
            Assert.Equal(1.5f, SmokeRules.SootDark);
            Assert.False(SmokeSources.On && System.Environment.GetEnvironmentVariable("I76_SMOKE_SOURCES") is null);
            Assert.Equal(1f, LayerRes.Divisor((int)SmokeTune.Get("layer_res", 0f)));
            Assert.Equal(1.5f, LayerRes.Divisor(1));
            Assert.Equal(2f, LayerRes.Divisor(0));
        }
        finally { SmokeDial.Apply(new Dictionary<string, float>()); }
        Assert.Equal(300f, SmokeRules.LifeSeconds);
        Assert.Equal(1.05f, SmokeRules.Wreck.Mass, 4);
        Assert.Equal(14f, SmokeRules.Reach);
    }

    // ---- the second round ----

    [Fact]
    public void WheelSmokeStartsOutsideTheWheelAndTheDarkSmokesAreInOrder()
    {
        // tyres the blackest, weapons next, the dying engine after them; no green anywhere
        float tyre = SmokeSources.Tyre(true, 10f, 4)!.Value.Look.Albedo, weapon = SmokeSources.Weapon(0.5f, 0, 0f)!.Value.Look.Albedo,
            dead = SmokeSources.Weapon(0f, 0, 0f)!.Value.Look.Albedo, engine = SmokeSources.Oil(0.05f)!.Value.Look.Albedo;
        Assert.True(tyre < weapon && weapon < engine, $"tyre {tyre}, weapon {weapon}, engine {engine}");
        Assert.Equal(weapon, dead);
        Assert.True(tyre <= 0.12f);
        Assert.Equal(V3.One, SmokeSources.Weapon(0.5f, 0, 0f)!.Value.Look.Tint);
        Assert.Equal(V3.One, SmokeSources.Tyre(true, 10f, 4)!.Value.Look.Tint);
        // every other kind's colour is as it was
        Assert.Equal(new V3(0.18f, 0.42f, 1f), SmokeSources.OilBlue);
        Assert.Equal(new V3(1f, 0.85f, 0.25f), SmokeSources.BrakeYellow);
        Assert.Equal(new V3(1f, 0.4f, 0.12f), SmokeSources.Rust);
        // the dying engine is dense (10 m2/s, in parcels that start small) and its smoke lasts a short share of the smoke's life
        Assert.InRange(SmokeSources.Oil(0.02f)!.Value.Rate, 9f, 10f);
        Assert.True(SmokeSources.Oil(0.02f)!.Value.Look.Life <= 0.15f);
        // wheel smoke (tyre, brake) starts outside the wheel's outer face
        Assert.True(DamageSmoke.WheelOut >= 0.25f);
        // 0.3 m outside the wheel, and never nearer the body's side than 0.25 m (a wheel set well inside its arch)
        Assert.Equal(1.2f, DamageSmoke.WheelPlace(0.9f, 0.9f), 5);
        Assert.Equal(1.2f, DamageSmoke.WheelPlace(0.7f, 0.95f), 5);
        var place = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "DamageSmokeParts.cs")));
        Assert.Contains("return new Vector3(MathF.Sign(lx) * WheelPlace(MathF.Abs(lx), hx) + (r1 - 0.5f) * 0.1f, floor + up + 0.12f * r3, lz + (r2 - 0.5f) * 0.25f);", place);
        Assert.Contains("vel += Coords.ToGame(car.GlobalBasis * new Vector3(MathF.Sign(local.X), 0, 0)) * WheelPush;", place);
        // and a sprite's smoke shows by the share of it in front of the scene's surface: half when its centre is at the surface
        var model = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "SmokeLayerModel.cs")));
        Assert.Contains("tauS *= (0.5 + 0.5 * erf_((scene - dz) / max(er, 0.05))) * smoothstep(t0, t0 + 0.4 + 1.5 * er, dz);", model);
        Assert.Equal(0.5f, 0.5f + 0.5f * SmokeGauss.Erf(0f));
        Assert.True(0.5f + 0.5f * SmokeGauss.Erf(1.5f) > 0.98f);
        Assert.True(0.5f + 0.5f * SmokeGauss.Erf(-1.5f) < 0.02f);
    }

    [Fact]
    public void AHealthyCarGivesNoSmoke()
    {
        // no exhaust, no armour wisp: a car smokes only from what is damaged (and its tyres while they lay skid marks)
        var s = Whole();
        s.Speed = 20f; s.BrakeHeat = 1f;
        Assert.Empty(Of(s));
        foreach (var gone in new[] { "smoke_skid", "smoke_exhaust", "smoke_armour_wisp", "smoke_dust_bullet" }) Assert.Null(SmokeDial.Find(gone));
    }

    [Fact]
    public void TyresSmokeInTheGroundsColourExactlyWhileSkidMarksAreLaid()
    {
        // only while the car lays skid marks (SkidMarks.Laying: the marks' own condition), only the two rear tyres, by speed
        Assert.Null(SmokeSources.Skid(false, 30f, 4));
        Assert.Null(SmokeSources.Skid(true, 30f, 0));
        Assert.Null(SmokeSources.Skid(true, 30f, 1));
        var slide = SmokeSources.Skid(true, 30f, 5)!.Value;
        Assert.Equal((SmokeSources.Kind.Skid, 5), (slide.Kind, slide.At));
        Assert.True(SmokeSources.Skid(true, 5f, 5)!.Value.Rate < slide.Rate);
        // the amount dialled in play is the default: twice 0.18 m2/s a tyre; still a fraction of a burst tyre's, gone in seconds
        var lever = SmokeDial.Find("smoke_skid_amount")!;
        Assert.Equal(2f, lever.Default);
        Assert.True(lever.Steps[0] == 0f && lever.Steps.Count(v => v < 2f) >= 3 && lever.Steps.Count(v => v > 2f) >= 3);
        Assert.Equal(0.36f, slide.Rate, 4);
        Assert.True(slide.Rate < SmokeSources.Tyre(true, 30f, 5)!.Value.Rate / 7f);
        Assert.True(slide.Look.Seconds is > 0f and < 4f);
        // the lever scales it, and at 0 there is none
        try
        {
            SmokeDial.Apply(new Dictionary<string, float> { ["smoke_skid_amount"] = 4f });
            Assert.Equal(0.72f, SmokeSources.Skid(true, 30f, 5)!.Value.Rate, 4);
            SmokeDial.Apply(new Dictionary<string, float> { ["smoke_skid_amount"] = 0f });
            Assert.Null(SmokeSources.Skid(true, 30f, 5));
        }
        finally { SmokeDial.Apply(new Dictionary<string, float>()); }
        // the condition is the skid marks' own, read from the same place; nothing of the simulation is written
        var marks = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "SkidMarks.cs")));
        Assert.Contains("public static bool Laying(Vehicle v) => Marks(v) && (v.Flags & VehicleFlags.Sliding) != 0 && (v.Flags & VehicleFlags.Airborne) == 0;", marks);
        var parts = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "DamageSmokeParts.cs")));
        Assert.Contains("s.Sliding = SkidMarks.Laying(v);", parts);
        Assert.DoesNotContain("v.Flags =", parts);
        Assert.DoesNotContain("v.Flags |=", parts);
        // its colour is the ground's under the car: grey on a paved surface
        Assert.Contains("var (albedo, tint) = SmokeDust.Look(SmokeDust.DustColour(SmokeDust.GroundColour(GroundColour(), grip)));", parts);
        // through the car's emitters only for a car (not a helicopter or an emplacement: the caller's flag)
        var s2 = Whole();
        s2.Sliding = true; s2.Speed = 20f;
        Assert.Empty(Of(s2));
        var list = new List<SmokeSources.Emitter>();
        SmokeSources.Of(s2, list, skid: true);
        Assert.Equal([SmokeSources.Kind.Skid, SmokeSources.Kind.Skid], list.Select(e => e.Kind));
    }

    [Fact]
    public void GroundDustTakesTheGroundsColourAndARocketLeavesACloud()
    {
        // the ground's colour: the texture's mean; a paved surface's grey by its grip
        Assert.Equal(new V3(100 / 255f, 50 / 255f, 25 / 255f), SmokeDust.Mean([200, 100, 50, 255, 0, 0, 0, 255]));
        Assert.Equal(SmokeDust.Fallback, SmokeDust.Mean([]));
        var red = new V3(0.5f, 0.2f, 0.1f);
        Assert.Equal(red, SmokeDust.GroundColour(red, 1.5f));
        Assert.Equal(red, SmokeDust.GroundColour(red, 1.9f));   // (open ground in The Crater)
        Assert.Equal(SmokeDust.Paved, SmokeDust.GroundColour(red, 2.3f));
        // the dust is the ground's colour, a little lighter: the same hue, and the model's thick-smoke brightness for its albedo
        // times the day's light gives the colour back
        foreach (var ground in new[] { red, new V3(0.55f, 0.5f, 0.4f), new V3(0.8f, 0.8f, 0.82f), SmokeDust.Paved })
        {
            var b = SmokeDust.Rocket(ground, 3f, 1f);
            var dust = SmokeDust.DustColour(ground);
            float r = MathF.Sqrt(1f - b.Albedo), bright = (1f - r) / (1f + r) * 1.25f;
            var shown = b.Tint * bright;
            Assert.True((shown - dust).Length() < 0.02f, $"{ground}: dust {dust} shown {shown}");
            Assert.True(dust.X >= ground.X && dust.X <= ground.X * 1.2f + 1e-4f);
            Assert.Equal(b.Tint, SmokeDust.Look(dust).Tint);
        }
        // two grounds, two dusts
        Assert.True((SmokeDust.Rocket(red, 3f, 1f).Tint - SmokeDust.Rocket(SmokeDust.Paved, 3f, 1f).Tint).Length() > 0.5f);
        // a rocket's burst leaves a decent cloud that lingers; a bullet raises none
        var rocket = SmokeDust.Rocket(red, 3f, 1f);
        Assert.InRange(rocket.Mass * SmokeDust.RocketParcels, 20f, 25f);
        Assert.True(rocket.Seconds == 0f && rocket.Life * 300f >= 90f, "it lingers a minute and a half or more");
        Assert.Equal(2f * rocket.Mass, SmokeDust.Rocket(red, 3f, 2f).Mass, 5);
        Assert.True(SmokeDust.OnGround(10.5f, 9f));
        Assert.False(SmokeDust.OnGround(14f, 9f));
        var view = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "CombatView.cs")));
        Assert.Equal(1, view.Split("DamageSmoke.Dust(").Length - 1);
        Assert.Contains("&& SmokeDust.OnGround(dx.At.Y, Combat.World.Ground.Query(dx.At.X, dx.At.Y, dx.At.Z).Height))", view);
        Assert.Contains("DamageSmoke.Dust(dx.At, GroundGrip(dx.At), size);", view);
        // a bullet's own strike effect is an explosion event too: it is no blast, and raises no dust
        Assert.Contains("if (n.StartsWith(\"xfire\") || n.StartsWith(\"xflht\") || n.StartsWith(\"xbul\")) return null;", view);
        Assert.Contains("return Blast(e)?.Size;", view);
    }

    [Fact]
    public void GunSmokeIsBornAtTheMuzzleAndLeftBehind()
    {
        // at the muzzle, not 0.4 m ahead of it; hardly thrown forward; little of the car's speed kept
        Assert.True(GunSmoke.NearAhead <= 0.1f && GunSmoke.LegacyAhead == 0.4f);
        var car = new V3(0, 0, 30f);
        var legacy = GunSmoke.Start(car, V3.UnitZ);
        var near = GunSmoke.StartNear(car, V3.UnitZ);
        Assert.True(near.Z < legacy.Z / 3f, $"{near.Z} against {legacy.Z}");
        Assert.Equal(GunSmoke.NearPush, GunSmoke.StartNear(default, V3.UnitZ).Z);
        Assert.True(GunSmoke.NearPush <= GunSmoke.Push / 4f);
        var view = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "CombatView.cs")));
        Assert.Contains("s.Muzzle + s.Forward * (near ? GunSmoke.NearAhead : GunSmoke.LegacyAhead) - s.Shooter.Vel * age, vel, gp, age, stretch, speed)", view);
    }

    // ---- the third round ----

    [Fact]
    public void ABlastsDarkSmokeIsHandedToTheFieldAndLingersAsAWrecksDoes()
    {
        using var _reach = new SmokeUnreached();   // the rules themselves, with no reach (smoke_reach 200: smoke kept as it spreads)
        // a car's death (a blast of size 6, dark smoke): as dark as a wreck's soot and staying so, the smoke's whole life, rising
        // higher and a little faster than the wreck's own column
        var car = SmokeRules.BlastOf(6f, 0.85f);
        Assert.True(car.Albedo < 0.35f && car.AlbedoAged < 0.4f, "dark, and it stays dark (it used to pale to dust)");
        Assert.Equal(1f, car.Life);
        Assert.Equal(0f, car.Seconds);
        Assert.True(car.RiseSpeed > SmokeRules.Wreck.RiseSpeed && car.RiseSpeed <= SmokeRules.Wreck.RiseSpeed * 1.5f, "a little faster than the wreck's smoke");
        Assert.True(car.Rise >= 12f);
        Assert.True(car.TintAged.X > car.TintAged.Z, "browning as it ages");
        // a white blast's smoke (white phosphorus) stays white; a small blast rises less
        Assert.True(SmokeRules.BlastOf(7f, 0f).Albedo > 0.85f);
        Assert.True(SmokeRules.BlastOf(2.5f, 0.85f).Rise < car.Rise);
        // each sprite hands on about the depth it showed: its smoke over its own area is a depth of some 2 to 3 (it was 0.07): six of them are as black as the sprites were
        float size = 6f * 2.06f, mass = SmokeRules.Blast.Mass * size * size, sigma = SmokeRules.Blast.Size * size;
        Assert.InRange(SmokeRules.TopTau(mass, sigma), 1.5f, 4f);
        // in the field it is still there two minutes on, and has climbed
        var f = new SmokeField();
        int slot = f.Emit(car, new V3(0, 3, 0), default, mass: size * size, size: size, delay: 1.5f, fadeIn: 2f);
        for (int i = 0; i < 120 * 10; i++) f.Step(0.1f);
        Assert.Equal(1, f.Live);
        Assert.Equal(mass, (float)f.Mass, 2);
        Assert.True(f.At(slot).Y > 10f, $"risen to {f.At(slot).Y}");
        Assert.Equal(1f, SmokeField.Shown(f.At(slot)));
        var fx = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "ModernFx.cs")));
        Assert.Contains("if (DamageSmoke.Rebuilt)", fx);
        Assert.Contains("seen, 0.6f * lifeS, size);", fx);
        var smoke = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "DamageSmoke.cs")));
        Assert.Contains("f.Field.Emit(SmokeRules.BlastOf(blast > 0f ? blast : size / 2f, dark), at,", smoke);
    }

    [Fact]
    public void KeyedFacesAreInTheLayersDepthAndUnderTheComposite()
    {
        // a wheel's disc is a keyed face anti-aliased by alpha to coverage: the engine draws such faces in its alpha pass. They write
        // their depth ahead of the opaque pass (so the layer hides the smoke behind them) and are drawn before the composite (so the
        // smoke in front of them covers them); the soot pass sits between
        foreach (var file in new[] { "object_disabled.gdshader" })
        {
            var text = File.ReadAllText(RepoFile(Path.Combine("game", "Shaders", file)));
            Assert.Contains("alpha_to_coverage, depth_prepass_alpha;", text);
        }
        Assert.True(SmokeLayer.KeyedPriority < SmokeLayer.CompositePriority - 1);
        var lib = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Assets", "MaterialLibrary.cs")));
        Assert.Contains("if (modern == Both) mat.RenderPriority = I76.Game.Sim.SmokeLayer.KeyedPriority;", lib);
        var layer = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "SmokeLayer.cs")));
        Assert.Equal(2, layer.Split("RenderPriority = CompositePriority }").Length - 1);
        Assert.Contains("RenderPriority = CompositePriority - 1 };", layer);
        // the capture's probe: the smoke drawn black at its own opacity, or at a fixed one, to measure the opacity on the screen
        var comp = File.ReadAllText(RepoFile(Path.Combine("game", "Shaders", "smoke_layer.gdshader")));
        Assert.Contains("if (probe.x > 0.0) { ALBEDO = vec3(0.0); if (probe.y >= 0.0) ALPHA = probe.y; }", comp);
        Assert.Contains("uniform vec2 probe = vec2(0.0, -1.0);", comp);
    }

    [Fact]
    public void ATrailIsHalfAsWideAndSixTenthsAsDense()
    {
        // half the width through its life: its first size, its burst and its spread each halved
        Assert.Equal(0.125f, SmokeRules.TrailSize);
        Assert.Equal(0.25f / 2f, SmokeRules.Trail.Size);
        Assert.Equal(0.45f / 2f, SmokeRules.Trail.Burst);
        Assert.Equal(0.5f, SmokeRules.Trail.Spread);
        // the optical depth across a trail is its smoke a metre over its width: 0.3 of the smoke over half the width is 0.6
        float perMetreWas = 0.5f * 0.75f * 0.5f, perMetre = SmokeRules.Trail.Mass;
        Assert.Equal(0.3f, perMetre / perMetreWas, 4);
        Assert.Equal(0.6f, perMetre / perMetreWas / 0.5f, 4);
        // grown in the field for ten seconds beside the trail as it was: half as wide (within the merge's and the wander's play)
        static float Width(SmokeSource src, int steps = 100)
        {
            // (the mean of forty parcels far apart: each one's burst and climb scatter)
            var f = new SmokeField();
            var slots = Enumerable.Range(0, 40).Select(i => f.Emit(src, new V3(i * 500f, 0, 0), default, mass: 200f, even: true)).ToArray();   // (enough smoke each that none is dropped as too faint alone)
            for (int i = 0; i < steps; i++) f.Step(0.1f);
            return slots.Average(k => f.At(k).Sh);
        }
        var was = SmokeRules.Trail with { Size = 0.25f, Burst = 0.45f, Spread = 1f, Rise = 1.2f, RiseSpeed = 0.4f };
        float now = Width(SmokeRules.Trail), before = Width(was);
        Assert.True(now / before is > 0.45f and < 0.55f, $"{now} m against {before} m; at 1 s {Width(SmokeRules.Trail, 10)} {Width(was, 10)}, 3 s {Width(SmokeRules.Trail, 30)} {Width(was, 30)}, 30 s {Width(SmokeRules.Trail, 300)} {Width(was, 300)}");
        // and no wisp pattern on a narrow parcel (it showed as a regular hatch on trails)
        var model = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "SmokeLayerModel.cs")));
        Assert.Contains("float wisp = n.tune.x * (1.0 - detail) * smoothstep(1.0, 4.0, sh);", model);
    }

    [Fact]
    public void AStretchedParcelGrowsIntoItsStretchSoTheStreamStartsAtItsSource()
    {
        // left by a source moving on at 30 m/s: at an age its stretch is at most half of what the source has gone since, so its far
        // end (two sizes along) is never ahead of the source; then the whole stretch
        float stretch = SmokeRules.Stretch(30f / 7f, 0.25f);
        for (float age = 0f; age < 1f; age += 0.01f)
        {
            float shown = SmokeRules.StretchGrown(stretch, 30f, age);
            Assert.True(shown <= stretch + 1e-6f);
            Assert.True(2f * shown <= 30f * age + 1e-4f, $"age {age}: reach {2f * shown} against the source's {30f * age}");
        }
        Assert.Equal(0f, SmokeRules.StretchGrown(stretch, 30f, 0f));
        Assert.Equal(stretch, SmokeRules.StretchGrown(stretch, 30f, 1f));
        Assert.Equal(stretch, SmokeRules.StretchGrown(stretch, 0f, 0f));   // (a source that does not move on: the whole of it)
        // the field hands the layer the grown stretch, and the parcel is laid at the emitter itself (no lag behind it)
        var f = new SmokeField();
        f.Emit(SmokeRules.DamageGrey, default, default, stretch: new V3(0, 0, stretch), leaving: 30f);
        var buf = new float[4 * SmokeField.Floats];
        f.Step(0.02f);
        Assert.Equal(1, f.Fill(buf, V3.Zero, new V3(0, 0, -50), 20000f, 0.6f, 1.78f));
        Assert.InRange(MathF.Abs(buf[18]), 0.25f, 0.5f * 30f * 0.02f + 1e-3f);
        var parts = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "DamageSmokeParts.cs")));
        Assert.Contains("var at = Coords.ToGame(car.GlobalTransform * local) + Origin() + back * (1f - f);", parts);
        Assert.Contains("stretch: stretch, leaving: vs);", parts);
    }

    [Fact]
    public void ANightsSmokeIsNoBrighterThanTheLightThatReachesTheGround()
    {
        // by day the smoke's light is as it was
        Assert.Equal(1f, SmokeLight.NightScale(true, 0.6f, 0.3f));
        // by night: the scene's one light is the mission's intensity times the moon's share; the smoke's own level had a floor of a
        // quarter and no moon. The scale takes the smoke to the scene's level: never over the moon's share, none with no moon,
        // less for a darker mission, and no floor
        foreach (float intensity in new[] { 0.02f, 0.1f, 0.2f, 0.5f, 1f })
            foreach (float moon in new[] { 0f, 0.1f, 0.37f, 0.52f, 1.4f })
            {
                float scale = SmokeLight.NightScale(false, intensity, moon);
                var (sun, amb) = SmokeLight.Colours(false, intensity, -30f, new V3(0.01f, 0.012f, 0.02f));
                float smoke = SmokeLight.Luminance(sun + amb) * scale;
                float scene = moon * MathF.Min(intensity * 1.5f, 1f);   // the ground's light, on the scale the smoke's day level is 1
                Assert.True(smoke <= scene * 1.1f + 1e-6f, $"intensity {intensity} moon {moon}: smoke {smoke} over the scene's {scene}");
                Assert.True(scale <= moon + 1e-6f);
            }
        Assert.Equal(0f, SmokeLight.NightScale(false, 0.3f, 0f));
        Assert.True(SmokeLight.NightScale(false, 0.05f, 0.5f) < SmokeLight.NightScale(false, 0.3f, 0.5f));
        Assert.True(SmokeLight.NightScale(false, 0.05f, 0.5f) < 0.2f, "no floor: a dark night's smoke is dark");
        // both ways the layer lights smoke take it (the mission's one level, and Smoke Lighting's sun and sky), under the rebuilt
        // smoke; the lamps' and fires' light on smoke is added apart and is not scaled
        var layer = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "SmokeLayer.cs")));
        Assert.Contains("float nightScale = SmokeLight.Scale;", layer);
        Assert.Contains("Ubo[87] = SceneLight * nightScale;", layer);
        Assert.Contains("Ubo[o] = ss.X * nightScale;", layer);
        Assert.Contains("Ubo[o + 4] = sa.X * nightScale;", layer);
        var model = File.ReadAllText(RepoFile(Path.Combine("game", "Scripts", "Sim", "SmokeLayerModel.cs")));
        Assert.Contains("col += (1.0 - rr) / (1.0 + rr) * v_t.rgb * v_lit;", model);
    }

    [Fact]
    public void TheBlobsRoundTheEyeAreDrawnAsTwoAndHoldTheSameSmoke()
    {
        // twelve old blobs round the driver (six pale, six dark), each of which would be drawn over the whole screen
        var f = new SmokeField();
        var rng = new Random(4);
        double pale = 0, dark = 0;
        for (int i = 0; i < 12; i++)
        {
            var src = (i % 2 == 0 ? SmokeRules.Trail : SmokeRules.Wreck) with { Size = 6f, Burst = 0f, Hand = 0f, Detail = 0f, Rise = 0f };
            int slot = f.Emit(src, new V3((float)rng.NextDouble() * 12f - 6f, 2f, (float)rng.NextDouble() * 12f - 6f), default, mass: 40f, even: true, age: 20f);
            if (i % 2 == 0) pale += f.At(slot).Mass; else dark += f.At(slot).Mass;
        }
        // and one far off, which is drawn as it is
        f.Emit(SmokeRules.Wreck with { Size = 3f, Hand = 0f }, new V3(0, 5, 400), default, mass: 40f, even: true, age: 20f);
        var buf = new float[32 * SmokeField.Floats];
        int n = f.Fill(buf, V3.Zero, new V3(0, 1.2f, 0), 20000f, 0.6f, 1.78f);
        Assert.Equal(12, f.Gathered);
        Assert.Equal(13 - f.Gathered + 2, n);
        // the smoke handed over is all of it: the two blobs hold what the gathered ones held
        double sum = 0;
        for (int i = 0; i < n; i++) sum += buf[i * SmokeField.Floats + 5];
        Assert.Equal(f.Mass, sum, 1);
        Assert.True(SmokeRules.Enclose);
        Assert.InRange(f.Cover, 2f, 13f - f.Gathered + 2f);
    }
}
