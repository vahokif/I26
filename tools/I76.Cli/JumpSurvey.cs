using System.Globalization;
using I76.Formats.Assembly;
using I76.Formats.Mission;
using I76.Formats.Vfs;

namespace I76.Cli;

/// <summary>
/// i76 terrainjumps [MISSION...] [--miss16] [--except DIR] [--top N] [--csv FILE] [--off-csv FILE] [--kickers FILE [--kick-dump DIR] [--kick-only]]: Smooth Terrain's jumps against the original's
/// (<see cref="TerrainJumps"/>). Per mission, the lips on the ground a car reaches on the original's grid (a convex kink of
/// <see cref="TerrainJumps.KinkMin"/>° or more with a drop beyond), how many are ramps' (the ground rising to them), and the drawn
/// ground's largest changes to a lip's take-off angle (degrees) and height (metres), with where; then the totals over every mission. A
/// mission whose surface is another's (the same terrain, seeds, roads and objects) is read once. --top N lists each mission's N lips
/// changed most; --csv FILE writes every lip; --off-csv FILE every sharp ramp's lip vertex whose jump is off, held or not.
/// --kickers FILE writes every lip sample Smooth Terrain reads (TerrainSurface.LipSamples: on slanted ground, a straight run's, a
/// kicker's or a slanted rim's tooth), --kick-dump DIR the samples of each map with a slanted lip, --kick-only only those. --grid reads the drawn ground as the cars drive on it, the integer grid (GroundGrid).
/// </summary>
public static class JumpSurvey
{
    public static int Run(GameInstall install, List<string> argv)
    {
        var vfs = new AssetVfs(install);
        var asm = new ModelAssembler(vfs);
        string? Opt(string name)
        {
            int i = argv.IndexOf(name);
            if (i < 0) return null;
            var v = argv[i + 1];
            argv.RemoveRange(i, 2);
            return v;
        }
        string? except = Opt("--except"), csv = Opt("--csv"), profile = Opt("--profile"), kickers = Opt("--kickers"), kickDump = Opt("--kick-dump"), offCsv = Opt("--off-csv");
        bool kickOnly = argv.Remove("--kick-only");
        int top = int.Parse(Opt("--top") ?? "0", CultureInfo.InvariantCulture);
        var skip = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (except is not null)
            foreach (var d in new[] { "miss16", "addon" }.Select(m => Path.Combine(except, m)).Where(Directory.Exists))
                foreach (var f in Directory.EnumerateFiles(d)) skip.Add(Path.GetFileName(f));
        bool missOnly = argv.Remove("--miss16");
        bool onGrid = argv.Remove("--grid");   // the drawn ground as the cars drive on it: the integer grid (GroundGrid, 1 mm)
        var names = argv.Skip(1).Where(a => !a.StartsWith("--")).ToList();
        var files = names.Count > 0 ? names.Select(n => install.FindMission(n) ?? throw new FileNotFoundException(n)).ToList()
            : new[] { install.MissionDir, missOnly ? null : install.AddonDir }.Where(d => d is not null).Select(d => d!).Distinct()
                .SelectMany(d => Directory.EnumerateFiles(d).Where(GameInstall.IsMissionFile).Order()).Where(f => !skip.Contains(Path.GetFileName(f))).ToList();
        using var csvOut = csv is null ? null : new StreamWriter(csv);
        using var kickOut = kickers is null ? null : new StreamWriter(kickers);
        kickOut?.WriteLine("mission,terrain,x,z,ways,drop,slanted,straight,level,band,rim,kicker,held");
        if (kickDump is not null) Directory.CreateDirectory(kickDump);
        // --off-csv FILE: every sharp ramp's lip vertex with a plane run-up whose jump the drawn ground changes by more than the repair's
        // tolerance, held or not (along: TerrainSurface.Along; slanted: TerrainSurface.Slanted)
        using var offOut = offCsv is null ? null : new StreamWriter(offCsv);
        offOut?.WriteLine("mission,x,z,dx,dz,along,slanted,angle_orig,angle_drawn,height_change,land_orig,land_drawn,drop,kink");
        csvOut?.WriteLine("mission,x,z,dx,dz,vertices,ramp,angle_orig,angle_drawn,height_change,worst_height_change,land_orig,land_drawn,worst_land_change,drop,kink");
        var seen = new Dictionary<string, string>();
        long kept = 0, keptOff = 0, keptLost = 0;
        double keptA = 0, keptH = 0;
        string keptAt = "-", keptHAt = "-";
        var all = new List<(string Mission, TerrainJumps.Lip Lip)>();
        int maps = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string I(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
        foreach (var f in files)
        {
            string name = Path.GetFileName(f);
            MissionWorld w;
            try { w = new MissionWorld(vfs, asm, f); }
            catch (Exception ex) { Console.WriteLine($"{name}: {ex.Message}"); continue; }
            var rect = GroundReach.Bounds(w.Terrain);
            if (w.Terrain.Huge || (long)rect.W * rect.H > 4L << 20) { Console.WriteLine($"{name}: {rect.W}x{rect.H} samples, too big, skipped"); continue; }
            var mt = ModernTerrain.Of(w, smooth: true);
            if (mt.CacheKey() is { } key)
            {
                if (seen.TryGetValue(key, out var first)) { Console.WriteLine($"{name,-14} the surface of {first}"); continue; }
                seen[key] = name;
            }
            string ter = (w.Mission.TerrainName() ?? name).Trim('\0', ' ');
            var surf = mt.Surface();
            if (surf is TerrainSurface kts && kickOut is not null)
            {
                // --kickers FILE: every lip sample on driven ground with what the kicker test reads (TerrainSurface.LipSamples); --kick-dump DIR
                // writes the samples (float32, row-major, W x H, from sample X0, Z0) of each surface with a slanted lip, NAME.samp.f32 and NAME.txt
                var ls = kts.LipSamples();
                foreach (var l in ls)
                    kickOut.WriteLine(I($"{name},{ter},{l.X * TerrainSurface.Spacing:0},{l.Z * TerrainSurface.Spacing:0},{l.Ways},{l.Drop:0.00},{(l.Slanted ? 1 : 0)},{l.Straight},{l.Level},{l.Band},{l.Rim},{(l.Kicker ? 1 : 0)},{(l.Held ? 1 : 0)}"));
                kickOut.Flush();
                if (kickDump is not null && ls.Any(l => l.Slanted))
                {
                    var r = GroundReach.Bounds(w.Terrain);
                    int sw = r.W, sh = r.H;
                    var buf = new float[sw * sh];
                    for (int j = 0; j < sh; j++) for (int i = 0; i < sw; i++) buf[j * sw + i] = (float)kts.Sample(r.X0 + i, r.Z0 + j);
                    var stem = Path.Combine(kickDump, Path.GetFileNameWithoutExtension(name));
                    File.WriteAllBytes(stem + ".samp.f32", System.Runtime.InteropServices.MemoryMarshal.AsBytes(buf.AsSpan()).ToArray());
                    File.WriteAllText(stem + ".txt", I($"{sw} {sh} {r.X0} {r.Z0}"));
                }
                Console.WriteLine(I($"{name,-14} {ter,-14} lip samples {ls.Count}, slanted {ls.Count(l => l.Slanted)}, straight {ls.Count(l => l.Slanted && l.Straight != 0)}, kickers {ls.Count(l => l.Kicker)}"));
                if (kickOnly) continue;
            }
            var ground = new DrawnGround(surf, w.Terrain) { MaxPages = 2048 };
            var original = GroundReach.Original(w.Terrain, rect);
            var dr = onGrid ? GroundReach.Drawn(GroundGrid.Build(ground, w.Terrain), rect) : GroundReach.Drawn(ground, rect);
            var drawn = new GroundReach.Grid(dr.X0, dr.Z0, dr.W, dr.H, dr.Y.Select((v, k) => float.IsNaN(original.Y[k]) ? float.NaN : v).ToArray());
            var reach = GroundReach.Reach(original, TerrainSurface.Seeds(w).ToList(), TerrainSurface.Links(w));
            if (profile is not null)
            {
                // --profile x,z,dx,dz[,n]: both grounds' heights along a way through a vertex, n quads either way (and whether reached)
                var v = profile.Split(',').Select(a => double.Parse(a, CultureInfo.InvariantCulture)).ToArray();
                int pi = (int)Math.Round((v[0] / TerrainSurface.Spacing - original.X0) * GroundReach.PerSample), pj = (int)Math.Round((v[1] / TerrainSurface.Spacing - original.Z0) * GroundReach.PerSample);
                int pn = v.Length > 4 ? (int)v[4] : 10;
                for (int s = -pn; s <= pn; s++)
                {
                    int ii = pi + s * (int)v[2], jj = pj + s * (int)v[3];
                    if (ii < 0 || jj < 0 || ii >= original.W || jj >= original.H) continue;
                    int k = jj * original.W + ii;
                    Console.WriteLine(I($"  {s,3} {original.WorldX(ii),8:0.00},{original.WorldZ(jj),9:0.00}  orig {original.Y[k],8:0.00}  drawn {drawn.Y[k],8:0.00}  {(reach.Mask[k] ? "reached" : "")}"));
                }
                continue;
            }
            var vs = TerrainJumps.Compare(original, drawn, reach.Mask);
            var lips = TerrainJumps.Survey(original, vs);
            foreach (var v in vs)
                if (offOut is not null && v.Ramp && v.Plane && v.Original is { } o && o.Kink >= TerrainSurface.LipKink && v.Drawn is { } d
                    && !v.Within(TerrainSurface.JumpAngle, TerrainSurface.JumpHeight) && surf is TerrainSurface ots)
                {
                    double fx = original.X0 + (double)(v.K % original.W) / GroundReach.PerSample, fz = original.Z0 + (double)(v.K / original.W) / GroundReach.PerSample;
                    offOut.WriteLine(I($"{name},{original.WorldX(v.K % original.W):0.00},{original.WorldZ(v.K / original.W):0.00},{v.Step.Dx},{v.Step.Dz},{(ots.Along(fx, fz) ? 1 : 0)},{(ots.Slanted(fx, fz) ? 1 : 0)},{o.Angle:0.00},{d.Angle:0.00},{d.Height - o.Height:0.000},{o.Land:0.0},{d.Land:0.0},{o.Drop:0.00},{o.Kink:0.0}"));
                }
            // the vertices Smooth Terrain keeps (TerrainSurface.Lips and its jump repair): a sharp ramp's lip whose run-up is a plane face
            foreach (var v in vs)
                if (v.Ramp && v.Plane && v.Original is { } o && o.Kink >= TerrainSurface.LipKink && v.Drawn is { } d
                    && (surf is not TerrainSurface ts || ts.Along(original.X0 + (double)(v.K % original.W) / GroundReach.PerSample, original.Z0 + (double)(v.K / original.W) / GroundReach.PerSample)))
                {
                    kept++;
                    var k = v.K;
                    if (!v.Within(TerrainSurface.JumpAngle, TerrainSurface.JumpHeight)) keptOff++;
                    if (Math.Abs(d.Angle - o.Angle) > Math.Abs(keptA)) { keptA = d.Angle - o.Angle; keptAt = I($"{name} {original.WorldX(k % original.W):0},{original.WorldZ(k / original.W):0}"); }
                    if (Math.Abs(d.Height - o.Height) > Math.Abs(keptH)) { keptH = d.Height - o.Height; keptHAt = I($"{name} {original.WorldX(k % original.W):0},{original.WorldZ(k / original.W):0}"); }
                    if ((o.Land > 0) != (d.Land > 0)) keptLost++;
                }
            maps++;
            foreach (var l in lips) all.Add((name, l));
            int ramps = lips.Count(l => l.Ramp);
            var wa = lips.FirstOrDefault(l => l.Ramp);
            var wh = lips.Where(l => l.Ramp).OrderByDescending(l => Math.Abs(l.HeightChange)).FirstOrDefault();
            Console.WriteLine(I($"{name,-14} {ter,-14} lips {lips.Count,5} (ramps {ramps,4})  ramps' worst take-off ") +
                (wa is null ? "-" : I($"{wa.AngleChange,6:+0.0;-0.0}° ({wa.Original.Angle:0.0}->{wa.Drawn.Angle:0.0})@{wa.X:0},{wa.Z:0}")) + "  height " +
                (wh is null ? "-" : I($"{wh.HeightChange,6:+0.00;-0.00} m@{wh.HeightX:0},{wh.HeightZ:0}")));
            foreach (var l in lips.Take(top))
                Console.WriteLine(I($"    {l.X,7:0.0},{l.Z,7:0.0} way {l.Dx,2},{l.Dz,2} n {l.Count,3} {(l.Ramp ? "ramp" : "rim ")} take-off {l.Original.Angle,6:0.0} -> {l.Drawn.Angle,6:0.0}° at {l.Original.TakeOff,5:0.0} -> {l.Drawn.TakeOff,5:0.0} m  height {l.Drawn.Height - l.Original.Height,6:+0.00;-0.00} (worst {l.HeightChange:+0.00;-0.00})  lands {l.Original.Land,5:0.0} -> {l.Drawn.Land,5:0.0} m (worst {l.LandChange:+0.0;-0.0})  drop {l.Original.Drop,5:0.0} kink {l.Original.Kink,5:0.0}"));
            foreach (var l in lips)
                csvOut?.WriteLine(I($"{name},{l.X:0.00},{l.Z:0.00},{l.Dx},{l.Dz},{l.Count},{(l.Ramp ? 1 : 0)},{l.Original.Angle:0.00},{l.Drawn.Angle:0.00},{l.Drawn.Height - l.Original.Height:0.000},{l.HeightChange:0.000},{l.Original.Land:0.00},{l.Drawn.Land:0.00},{l.LandChange:0.00},{l.Original.Drop:0.00},{l.Original.Kink:0.0}"));
        }
        // totals: how many lips the drawn ground changes by how much
        void Tally(string what, Func<TerrainJumps.Lip, bool> which)
        {
            var ls = all.Where(a => which(a.Lip)).ToList();
            if (ls.Count == 0) { Console.WriteLine($"{what}: none"); return; }
            int A(double d) => ls.Count(a => Math.Abs(a.Lip.AngleChange) > d);
            int H(double d) => ls.Count(a => Math.Abs(a.Lip.HeightChange) > d);
            int L(double d) => ls.Count(a => Math.Abs(a.Lip.LandChange) > d);
            var wa = ls.MaxBy(a => Math.Abs(a.Lip.AngleChange));
            var wh = ls.MaxBy(a => Math.Abs(a.Lip.HeightChange));
            var wl = ls.MaxBy(a => Math.Abs(a.Lip.LandChange));
            Console.WriteLine(I($"{what}: {ls.Count} lips; take-off changed over 2° {A(2)}, 5° {A(5)}, 10° {A(10)}, worst {wa.Lip.AngleChange:+0.0;-0.0}° ({wa.Mission} {wa.Lip.X:0},{wa.Lip.Z:0}); ") +
                I($"height over 0.1 m {H(0.1)}, 0.25 m {H(0.25)}, 0.5 m {H(0.5)}, worst {wh.Lip.HeightChange:+0.00;-0.00} m ({wh.Mission} {wh.Lip.HeightX:0},{wh.Lip.HeightZ:0}); ") +
                I($"landing over 1 m {L(1)}, 5 m {L(5)}, worst {wl.Lip.LandChange:+0.0;-0.0} m ({wl.Mission} {wl.Lip.X:0},{wl.Lip.Z:0})"));
        }
        Console.WriteLine(I($"{maps} surfaces in {clock.Elapsed.TotalSeconds:0} s"));
        Tally("all", _ => true);
        Console.WriteLine(I($"sharp ramps' lip vertices (turning {TerrainSurface.LipKink}° or more, a plane run-up, on ground whose bands run along the grid or by a kicker's lip: held): {kept}; off by more than {TerrainSurface.JumpAngle}° or {TerrainSurface.JumpHeight} m {keptOff}, flying on one ground only {keptLost}; worst take-off {keptA:+0.00;-0.00}° ({keptAt}), height {keptH:+0.000;-0.000} m ({keptHAt})"));
        Tally("ramps", l => l.Ramp);
        Tally($"sharp ramps (turning {TerrainSurface.LipKink}° or more, a plane run-up)", l => l.Ramp && l.Plane && l.Original.Kink >= TerrainSurface.LipKink);
        Tally("other ramps (gentler, or a slanted wall's tooth)", l => l.Ramp && !(l.Plane && l.Original.Kink >= TerrainSurface.LipKink));
        Tally("rims", l => !l.Ramp);
        return 0;
    }
}
