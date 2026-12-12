using Godot;
using I76.Sim.Damage;

namespace I76.Game.Sim;

/// <summary>
/// The damage smoke's component part (SmokeSources, under the rebuilt smoke): each car's emitters this frame, placed on the car
/// (the engine bay, the nose, a wheel, a weapon's mount, a side's sill) and laid into the field as
/// parcels of their own look. It reads the vehicle's damage and motion and writes nothing back.
/// </summary>
public partial class DamageSmoke
{
    private sealed class PartTrack
    {
        public float Speed, Heat;
        public bool Seen, Has;
        public System.Numerics.Vector3 Last, Told;
        public readonly Dictionary<int, double> Carry = [];
        public string Line = "";
        public int Index;
    }
    private readonly Dictionary<CarNode, PartTrack> _track = [];

    // a living car's hints of fire (FireRules.Hint): a little flame peeking out of a gap: the hood's front edge over a destroyed
    // engine, the wheel well behind a burst tyre and a dead weapon's seam with its mount
    // (HintPlace); drawing only.
    private readonly Dictionary<(CarNode Car, int Key), Node3D> _hints = [];
    private readonly HashSet<(CarNode, int)> _hintSeen = [];

    private void Hints(CarNode car, I76.Sim.Vehicles.Vehicle v)
    {
        if (!_modern || !car.Modern || car.Wrecked) return;
        foreach (var e in _emitters)
        {
            float h = FireRules.Hint(e.Kind, e.Amount);
            if (h <= 0f) continue;
            var key = (car, (int)e.Kind * 16 + (e.At + 1));
            _hintSeen.Add(key);
            var spot = HintPlace(car, v, e.Kind, e.At, FireRules.HintHalf(h, 1f));
            var (local, half) = (G(spot.At), G(spot.Half));
            if (I76.Game.Boot.RenderBackend.Compatibility) { HintTongues(car, key, e, h, local, half); continue; }
            if (!_hints.TryGetValue(key, out var node))
            {
                // the volume fire in miniature: one small body of flame marched in a box on the part (fire_hint.gdshader)
                CarFire.Shared.Init();
                var mat = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/fire_hint.gdshader") };
                mat.SetShaderParameter("noise3", FireVolume.Noise());
                mat.SetShaderParameter("fire_ramp", CarFire.Shared.Ramp);
                mat.SetShaderParameter("seed", (key.Item2 * 0.37f + (car.GetInstanceId() % 97) * 0.13f) % 1f);
                node = new MeshInstance3D { Name = "FireHint", Mesh = new BoxMesh(), MaterialOverride = mat, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
                car.AddChild(node);
                _hints[key] = node;
                if (Stats || KindLog) GD.Print($"fire hint: {car.Name} {e.Kind}@{e.At} size {h:0.00} at {local} across {half}");
            }
            var mi = (MeshInstance3D)node;
            var m = (ShaderMaterial)mi.MaterialOverride;
            // the apparent wind in the car's frame: the air the car drives through
            var air = car.GlobalBasis.Inverse() * -Coords.ToGodot(v.Vel);
            float flameH = FireRules.HintHeight(h);
            var (boxHalf, lift) = FireRules.HintBox(N(half), flameH, FireRules.Felt(new System.Numerics.Vector2(air.X, air.Z).Length()), spot.Curl);
            var bh = G(boxHalf);
            if (((BoxMesh)mi.Mesh).Size != bh * 2f) ((BoxMesh)mi.Mesh).Size = bh * 2f;
            mi.Position = local + new Vector3(0, lift, 0);
            m.SetShaderParameter("box_half", bh);
            m.SetShaderParameter("lift", lift);
            m.SetShaderParameter("foot", new Vector2(half.X, half.Z));
            m.SetShaderParameter("flame_h", flameH);
            m.SetShaderParameter("air", air);
            m.SetShaderParameter("curl", G(spot.Curl));
        }
    }

    /// <summary>The Compatibility renderer's hint (no depth to march against): round six's low line of small flame tongues.</summary>
    private void HintTongues(CarNode car, (CarNode, int) key, SmokeSources.Emitter e, float h, Vector3 local, Vector3 half)
    {
        if (!_hints.TryGetValue(key, out var node))
        {
            WreckFire.Shared.Init();
            var p0 = new GpuParticles3D
            {
                Name = "FireHint", ProcessMaterial = WreckFire.Shared.FlameProc, DrawPass1 = HintMesh(), Amount = FireRules.HintFlames(N(half)), Lifetime = 0.5,
                LocalCoords = false, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, VisibilityAabb = new Aabb(new Vector3(-6, -2, -6), new Vector3(12, 8, 12)),
            };
            var proc = (ParticleProcessMaterial)WreckFire.Shared.FlameProc.Duplicate();
            proc.Gravity = new Vector3(0, 1.2f, 0);
            proc.LifetimeRandomness = 0.5f;
            p0.ProcessMaterial = proc;
            car.AddChild(p0);
            p0.SetInstanceShaderParameter("level", HintLevel);
            _hints[key] = node = p0;
        }
        var p = (GpuParticles3D)node;
        p.Position = local;
        p.Scale = Vector3.One * (0.2f * h);
        var pm = (ParticleProcessMaterial)p.ProcessMaterial;
        // (the box is in the node's scaled frame)
        var box = half / (0.2f * h);
        if (!pm.EmissionBoxExtents.IsEqualApprox(box)) pm.EmissionBoxExtents = box;
        pm.ScaleMin = 0.16f * h;
        pm.ScaleMax = 0.36f * h;
        p.Emitting = true;
    }

    private static Mesh? _hintMesh;

    /// <summary>
    /// The wreck's flame tongue with a short soft edge: a hint burns a few centimetres off a tyre's face, a panel or a weapon, where
    /// the wreck's half-metre fade against what is behind would leave it all but invisible.
    /// </summary>
    private static Mesh HintMesh()
    {
        if (_hintMesh is not null) return _hintMesh;
        var q = (QuadMesh)WreckFire.Shared.FlameMesh.Duplicate();
        var m = (ShaderMaterial)q.Material.Duplicate();
        m.SetShaderParameter("soft_distance", HintSoft);
        m.SetShaderParameter("squat", FireRules.HintSquat);
        q.Material = m;
        return _hintMesh = q;
    }
    /// <summary>A hint's flames' strength in the flame shader (its "level"): below a wreck's full fire, so orange more than pale yellow.</summary>
    public const float HintLevel = 0.55f;
    /// <summary>A hint flame's soft edge against the surface behind it, metres (the wreck's is 0.5).</summary>
    public const float HintSoft = 0.06f;

    /// <summary>The hints whose part no longer burns (repaired, the car dead or gone) go out; once a frame, after every car's.</summary>
    private void SweepHints()
    {
        if (_hints.Count == 0) { _hintSeen.Clear(); return; }
        foreach (var key in _hints.Keys.ToList())
        {
            if (_hintSeen.Contains(key) && IsInstanceValid(key.Car)) continue;
            if (IsInstanceValid(_hints[key])) _hints[key].QueueFree();
            _hints.Remove(key);
        }
        _hintSeen.Clear();
    }
    private readonly List<SmokeSources.Emitter> _emitters = [];
    private static readonly Dictionary<int, string> Parts = SmokeSources.ParseParts(System.Environment.GetEnvironmentVariable("I76_SMOKE_PARTS"));
    private int _trackN, _partStatN;
    private readonly int[] _partPuffs = new int[10];

    /// <summary>A car's component smoke for the frame: its emitters from its damage (or staged by I76_SMOKE_PARTS), each laying its parcels.</summary>
    private void PartsOf(CarNode car, I76.Sim.Vehicles.Vehicle v, float dt, bool parts)
    {
        bool own = car == Voice3D.PlayerCar?.Invoke();
        if (!_track.TryGetValue(car, out var t)) _track[car] = t = new PartTrack { Index = own ? 0 : ++_trackN };   // I76_SMOKE_PARTS' number: kept when other cars die
        float speed = v.Speed;
        if (t.Seen && dt > 1e-4f)
        {
            float decel = (MathF.Abs(t.Speed) - MathF.Abs(speed)) / dt;
            t.Heat = SmokeSources.BrakeHeat(t.Heat, decel, MathF.Abs(t.Speed), dt);
        }
        t.Speed = speed;
        t.Seen = true;
        var s = SmokeSources.Read(v.Health, speed, t.Heat, (float)_clock);
        s.Sliding = SkidMarks.Laying(v);   // the skid smoke rises exactly while the skid marks are laid
        if (Parts.Count > 0 && Parts.TryGetValue(t.Index, out var spec)) s = SmokeSources.Staged(s, spec);
        SmokeSources.Of(s, _emitters, !v.IsHeli && !v.IsEmplacement);
        if (!parts) _emitters.RemoveAll(e => e.Kind is not SmokeSources.Kind.Skid);   // the component smoke off: the skid smoke alone
        var here = Coords.ToGame(car.GlobalPosition) + Origin();
        var was = t.Has ? t.Last : here;
        t.Last = here; t.Has = true;
        if (Stats || KindLog)
        {
            string line = string.Join(", ", _emitters.Where(x => x.Kind is not SmokeSources.Kind.Skid).Select(x => $"{x.Kind}{(x.At >= 0 ? "@" + x.At : "")} {x.Amount:0.00}"));
            // again when the car has been moved (a capture's staging), so the log has where it stands
            if (line != t.Line || System.Numerics.Vector3.Distance(here, t.Told) > 50f)
            {
                t.Line = line; t.Told = here;
                var box = car.BodyBounds;
                GD.Print($"smoke parts: car {t.Index} {car.Name} ({car.Definition}): {(line.Length > 0 ? line : "none")}; wheels FR {Place(car, v, SmokeSources.Kind.Tyre, 0, 0.5f, 0.5f, 0.5f)} RL {Place(car, v, SmokeSources.Kind.Tyre, 5, 0.5f, 0.5f, 0.5f)}, body {box.Position} {box.Size}, at {here}");
            }
        }
        var back = was - here;
        // a moving car's parcels are born stretched along its way by what it drives between two of them (SmokeRules.Stretch), so
        // each emitter's stream is a ribbon at any speed with no more parcels
        var vg = new System.Numerics.Vector3(v.Vel.X, v.Vel.Y, v.Vel.Z);
        float vs = vg.Length();
        Hints(car, v);
        foreach (var e in _emitters)
        {
            var look = e.Look;
            if (e.Kind == SmokeSources.Kind.Skid)
            {
                // the skid smoke is the ground's colour under the car, as the burst dust (grey on a paved surface)
                float grip = Ground is { } gr ? gr.Surface(gr.SurfaceId(here.X, here.Z)).Grip : 0f;
                var (albedo, tint) = SmokeDust.Look(SmokeDust.DustColour(SmokeDust.GroundColour(GroundColour(), grip)));
                look = look with { Albedo = albedo, AlbedoAged = albedo, Tint = tint, TintAged = tint };
            }
            var stretch = vs > 1f ? vg / vs * SmokeRules.Stretch(vs / e.Puffs, e.Look.Size) : default;
            int key = (int)e.Kind * 16 + (e.At + 1);
            double c = t.Carry.GetValueOrDefault(key) + dt * e.Puffs;
            int n = Math.Min((int)c, 8);
            t.Carry[key] = c - (int)c;
            for (int i = 0; i < n; i++)
            {
                float r1 = (float)_rng.NextDouble(), r2 = (float)_rng.NextDouble(), r3 = (float)_rng.NextDouble(), f = (i + 0.5f) / n;
                var local = Place(car, v, e.Kind, e.At, r1, r2, r3);
                // along the path driven since the last frame, so a moving car's smoke is a stream; a little of the car's velocity with it
                var at = Coords.ToGame(car.GlobalTransform * local) + Origin() + back * (1f - f);
                var vel = new System.Numerics.Vector3(v.Vel.X * 0.15f + (r1 - 0.5f) * 0.4f, 0f, v.Vel.Z * 0.15f + (r2 - 0.5f) * 0.4f);
                if (e.Kind == SmokeSources.Kind.Steam) vel.Y = 1.5f;
                // wheel smoke leaves the car's side outward
                if (e.Kind is SmokeSources.Kind.Tyre or SmokeSources.Kind.Brake or SmokeSources.Kind.Skid) vel += Coords.ToGame(car.GlobalBasis * new Vector3(MathF.Sign(local.X), 0, 0)) * WheelPush;
                Field.Emit(look, at, vel, mass: e.Rate / e.Puffs * (0.7f + 0.6f * r3), drag: 0.9f, stretch: stretch, leaving: vs);   // (it grows into its stretch as the car leaves it: the stream starts at the emitter)
                _partPuffs[(int)e.Kind]++;
            }
        }
        if (Stats && own && (_partStatN++ % 240) == 0) GD.Print($"smoke parts parcels so far: {string.Join(", ", Enum.GetValues<SmokeSources.Kind>().Select(k => $"{k} {_partPuffs[(int)k]}"))}");
    }

    /// <summary>
    /// Where a kind's smoke leaves the car, in the car node's frame (x right, y up, ahead is -z); r1..r3 its scatter (0..1).
    /// A wheel is the sim's own place for it, or the body's corner when the sim has none (a car whose wheels sit at its origin).
    /// </summary>
    /// <summary>How far outside a wheel's centre line its smoke starts, metres (the tyre's outer face is some 0.12 out), and how far clear of the body's side at the least.</summary>
    public const float WheelOut = 0.3f, BodyClear = 0.25f;
    /// <summary>The speed wheel smoke leaves the car's side with, outward (m/s): it shows beside the car before the air takes it.</summary>
    public const float WheelPush = 0.8f;

    /// <summary>Where a wheel's smoke starts, metres from the car's centre line: <see cref="WheelOut"/> outside the wheel (at <paramref name="wheel"/>), and no nearer than <see cref="BodyClear"/> outside the body's side (its half width <paramref name="half"/>).</summary>
    public static float WheelPlace(float wheel, float half) => MathF.Max(wheel + WheelOut, half + BodyClear);

    /// <summary>A wheel's centre in the car node's frame (x, z): the sim's place for it, or the body's corner when the sim has none.</summary>
    private static (float X, float Z) WheelCentre(CarNode car, I76.Sim.Vehicles.Vehicle v, int slot)
    {
        var box = car.BodyBounds;
        var c = box.GetCenter();
        var off = (v.WheelAt(slot) ?? v.RearRight).Offset;
        bool none = MathF.Abs(off.X) < 0.05f && MathF.Abs(off.Z) < 0.05f;
        return none ? (c.X + (slot % 2 == 0 ? 0.45f : -0.45f) * box.Size.X, c.Z + (slot < 2 ? -0.32f : slot < 4 ? 0f : 0.32f) * box.Size.Z) : (off.X, -off.Z);
    }

    /// <summary>
    /// Where a living car's hint of fire comes out (FireRules): the hood's front edge over the engine; the wheel well behind a burst
    /// tyre; a dead weapon's seam with its mount; under a side's sill. Each just inside its gap, so the body hides its root.
    /// </summary>
    private FireRules.HintSpot HintPlace(CarNode car, I76.Sim.Vehicles.Vehicle v, SmokeSources.Kind kind, int at, float half)
    {
        var box = car.BodyBounds;
        var small = new System.Numerics.Vector3(half, 0.01f, 0.025f);
        switch (kind)
        {
            case SmokeSources.Kind.Tyre:
            {
                var (x, z) = WheelCentre(car, v, at);
                // (the wheel as drawn; else a tyre's size about the sim's centre for it)
                var tb = car.WheelBounds(at) ?? new Aabb(new Vector3(x - 0.12f, box.Position.Y - 0.15f, z - 0.33f), new Vector3(0.24f, 0.66f, 0.66f));
                return FireRules.TyreHint(N(tb.Position), N(tb.End), MathF.Sign(tb.GetCenter().X - box.GetCenter().X), half);
            }
            case SmokeSources.Kind.Weapon:
                if (car.WeaponBounds(at) is { } wb) return FireRules.WeaponHint(N(wb.Position), N(wb.End), half);
                if (v.Health?.Slots[10 + at] is WeaponPart wp) { var m = wp.Weapon.RestMuzzle; return new(new System.Numerics.Vector3(m.X, m.Y, -m.Z), small, new(0f, 0f, 0.6f)); }
                return new(N(Place(car, v, kind, at, 0.5f, 0.5f, 0.5f)), small, default);
            case SmokeSources.Kind.Oil:
            {
                var (top, front) = NosePoint(car);
                return FireRules.EngineHint(EnginePoint(car).X, top, -front, half);
            }
            default:
                return new(N(Place(car, v, kind, at, 0.5f, 0.5f, 0.5f)), small, default);
        }
    }

    private readonly Dictionary<string, (float Top, float Front)> _nose = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The hood's front edge in the car's raw frame (ahead +z): the front body section's (BDYF) highest point over its last 12 cm, and
    /// its front; else the engine point's hood and nose.
    /// </summary>
    private (float Top, float Front) NosePoint(CarNode car)
    {
        if (_nose.TryGetValue(car.Definition, out var n)) return n;
        var eng = EnginePoint(car);
        n = (eng.Y, eng.Nose);
        if (Builder.Assembler?.Assemble(car.Definition) is { } m
            && m.Parts.FirstOrDefault(p => p.NodeName.EndsWith("BDYF", StringComparison.OrdinalIgnoreCase) && p.Mesh.Vertices.Length > 0) is { } part)
        {
            float zmax = float.MinValue, top = float.MinValue;
            foreach (var v0 in part.Mesh.Vertices) zmax = MathF.Max(zmax, part.ToModel.Apply(v0).Z);
            foreach (var v0 in part.Mesh.Vertices) { var v = part.ToModel.Apply(v0); if (v.Z >= zmax - 0.12f) top = MathF.Max(top, v.Y); }
            if (top > float.MinValue) n = (top, zmax);
        }
        return _nose[car.Definition] = n;
    }
    private static Vector3 G(System.Numerics.Vector3 p) => new(p.X, p.Y, p.Z);
    private static System.Numerics.Vector3 N(Vector3 p) => new(p.X, p.Y, p.Z);

    private Vector3 Place(CarNode car, I76.Sim.Vehicles.Vehicle v, SmokeSources.Kind kind, int at, float r1, float r2, float r3)
    {
        var eng = EnginePoint(car);
        var box = car.BodyBounds;
        var c = box.GetCenter();
        float hx = box.Size.X * 0.5f, hz = box.Size.Z * 0.5f, floor = box.Position.Y;
        Vector3 Wheel(int slot, float up)
        {
            var (lx, lz) = WheelCentre(car, v, slot);
            // from outside the wheel's outer face and clear of the body's side (WheelPlace: a cheat outward so the smoke shows
            // beside the car, in front of the wheel, not inside the arch or under the sill)
            return new Vector3(MathF.Sign(lx) * WheelPlace(MathF.Abs(lx), hx) + (r1 - 0.5f) * 0.1f, floor + up + 0.12f * r3, lz + (r2 - 0.5f) * 0.25f);
        }
        switch (kind)
        {
            case SmokeSources.Kind.Steam:   // the radiator: the nose, under the hood's leading edge
                return new Vector3(eng.X + (r1 - 0.5f) * 0.6f, eng.Y - 0.15f + 0.1f * r3, -(eng.Nose - 0.2f + (r2 - 0.5f) * 0.15f));
            case SmokeSources.Kind.Brake:   // a wheel's hub, the front pair twice as often (they do most of the braking)
                return Wheel(r1 < 0.67f ? (r2 < 0.5f ? 0 : 1) : (r2 < 0.5f ? 4 : 5), 0.3f);
            case SmokeSources.Kind.Tyre:    // the burst wheel, at the ground
                return Wheel(at, 0.08f);
            case SmokeSources.Kind.Skid:    // the tyre's contact patch
                return Wheel(at, 0.02f);
            case SmokeSources.Kind.Suspension:   // behind the rear wheels, at the ground
            {
                var p = Wheel(r1 < 0.5f ? 4 : 5, 0.05f);
                return new Vector3(p.X * 0.8f, p.Y, p.Z + 0.5f);
            }
            case SmokeSources.Kind.Weapon:
            {
                // the weapon's mount: its muzzle at rest, in the car's frame
                if (v.Health?.Slots[10 + at] is WeaponPart wp)
                {
                    var m = wp.Weapon.RestMuzzle;
                    return new Vector3(m.X + (r1 - 0.5f) * 0.1f, m.Y + 0.05f * r3, -m.Z + (r2 - 0.5f) * 0.1f + 0.25f);
                }
                return new Vector3(c.X + (at % 2 == 0 ? 0.3f : -0.3f) * hx, box.End.Y, c.Z + (at - 3) * 0.15f * hz);   // staged on a car without one
            }
            case SmokeSources.Kind.Chassis:  // the side's sill, low: front, left (x < 0), right, rear
            {
                float y = floor + 0.15f + 0.1f * r3;
                float along = (r1 - 0.5f) * 1.4f;
                return at switch
                {
                    0 => new Vector3(c.X + along * hx, y, c.Z - hz),
                    1 => new Vector3(c.X - hx, y, c.Z + along * hz),
                    2 => new Vector3(c.X + hx, y, c.Z + along * hz),
                    _ => new Vector3(c.X + along * hx, y, c.Z + hz),
                };
            }
            default:   // the engine's oil: the engine bay, just above the hood
                return new Vector3(eng.X + (r1 - 0.5f) * 0.5f, eng.Y + 0.05f + 0.2f * r3, -(eng.Z + (r2 - 0.5f) * 0.4f));
        }
    }
}
