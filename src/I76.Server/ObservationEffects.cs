using I76.Formats.Bwd2;
using System.Buffers;
using System.Buffers.Binary;
using System.Numerics;
using I76.Sim.Damage;
using I76.Sim.Weapons;
using I76.Sim.Vehicles;

namespace I76.Server;

public sealed record DrivingStats(double Meters, int TopMph, double LifeSeconds, long Hits, long Fired, int Kills);
/// <summary>A finished life (/last): its driving stats, and what ended it as far as the server saw.</summary>
public sealed class LifeRecord
{
    public DrivingStats? Stats { get; internal set; }
    /// <summary>The driver, bot or AI car credited with the kill; null for none.</summary>
    public string? Killer { get; internal set; }
    public bool Teammate { get; internal set; }
    public bool Self { get; internal set; }
    public DeathCause Cause { get; internal set; }
}
public sealed class DriverTally
{
    /// <summary>The last life that ended on this map (/last), complete once the car is down.</summary>
    internal LifeRecord? LastLife { get; private set; }
    private LifeRecord? _ending;
    /// <summary>What is ending the current life: the kill credit and the mode's cause arrive around the death tick.</summary>
    internal LifeRecord Ending => _ending ??= new();
    public int LastFlagPickup { get; internal set; }
    public int Kills { get; internal set; }
    public int Deaths { get; internal set; }
    internal long Hits, Fired;
    private long _priorHits, _priorFired;
    private int _priorKills, _lifePeak, _matchPeak, _generation;
    private double _lifeMeters, _matchMeters, _seconds, _longest;
    private Vector3 _start;
    private bool _startedAlive, _awaitingRespawn;
    /// <summary>
    /// What the game's wheel animation follows: the car's signed speed, taken only while it is on the ground.
    /// In the air the wheels keep the speed they left with; a handbrake slide still shows the car's own speed.
    /// </summary>
    internal float WheelSpeed { get; private set; }

    internal void BeginTick(Vehicle car, bool alive)
    {
        if (alive && _awaitingRespawn) Respawn();
        _startedAlive = alive;
        _start = car.Pos.ToVector3();
        _generation = car.NetGeneration;
    }
    internal void EndTick(Vehicle car, bool alive, double seconds)
    {
        if (!alive) WheelSpeed = 0;
        else if ((car.Flags & VehicleFlags.Airborne) == 0)
            WheelSpeed = car.Speed * (Vector3.Dot(car.Rot.Forward, car.Vel) < 0 ? -1 : 1);
        if (_startedAlive)
        {
            // Uprighting a car can also change its generation. Skip the jump but retain the life.
            var meters = car.NetGeneration == _generation ? Vector3.Distance(_start, car.Pos.ToVector3()) : 0;
            _lifeMeters += meters;
            _matchMeters += meters;
            _seconds += seconds;
            _longest = Math.Max(_longest, _seconds);
            _lifePeak = Math.Max(_lifePeak, (int)Math.Round(Math.Abs(car.Speed) * 2.2369363));
            _matchPeak = Math.Max(_matchPeak, _lifePeak);
            if (!alive)
            {
                // the record stays open: the mode tells a fall or a rollover after this tick
                var ended = Ending;
                ended.Stats = Life;
                LastLife = ended;
            }
        }
        else if (alive) Respawn();
        _awaitingRespawn = !alive;
    }
    private void Respawn()
    {
        _lifeMeters = _seconds = 0;
        _lifePeak = 0;
        _priorHits = Hits;
        _priorFired = Fired;
        _priorKills = Kills;
        _awaitingRespawn = false;
        _ending = null;
    }
    internal DrivingStats Life => new(_lifeMeters, _lifePeak, _seconds, Hits - _priorHits, Fired - _priorFired, Kills - _priorKills);
    internal DrivingStats Match => new(_matchMeters, _matchPeak, _longest, Hits, Fired, Kills);
}
public sealed record DriverLoadout(string? Model, int Engine, int Suspension, int Brakes, string?[] AxleModels,
    int[]? ArmourAllocation = null, int[]? ChassisAllocation = null, int? Unassigned = null, string[]? Specials = null, string? Variant = null);
// Build ratings: equipped weight, undamaged power, flat-road top speed and forward firepower.
public sealed record DriverPerformance(double WeightLb, double PeakHp,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] double? TopMph = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DriverFirepower? Forward = null)
{
    /// <summary>The surface table's default row (MissionSetup's, for a world without one).</summary>
    public static readonly I76.Sim.Terrain.Surface DefaultRoad = new(1.9f, 0.03f, 0, 0, 0);
    /// <summary>Asphalt road: the .ter nibble 0x4, surface id 2 (docs/map-format-writing.md).</summary>
    public const int AsphaltSurface = 2;

    public static DriverPerformance? FromVehicle(Vehicle v, I76.Sim.Terrain.Surface? road = null, Func<string, EffectDef?>? effects = null)
    {
        if (v.ObjectClass != 1 || v.Loadout == null) return null;
        double mass = v.P.Mass, power = (double)v.Engine.PeakForce * v.P.EngineScale;
        if (!double.IsFinite(mass) || !double.IsFinite(power) || mass <= 0 || power <= 0) return null;
        // The stock engine values are multiples of 746 (140, 185, 260 and 390 hp).
        return new(mass / 0.45359237, power / 746, TopSpeed(v, road ?? DefaultRoad), DriverFirepower.Of(v, effects));
    }

    /// <summary>
    /// The speed where full throttle stops gaining on flat ground: the drive step's force through the automatic
    /// gearbox (Engine.Update) against drag and rolling resistance, undamaged and without nitrous. Mph, or null.
    /// </summary>
    public static double? TopSpeed(Vehicle v, I76.Sim.Terrain.Surface road)
    {
        if (v.IsHeli) return null;
        float Nominal(Wheel w, bool grip) => v.Health?.Slots.OfType<WheelPart>().FirstOrDefault(p => ReferenceEquals(p.Wheel, w)) is { } p
            ? (grip ? p.GripNominal : p.RollingNominal) : (grip ? w.Grip : w.Rolling);
        const float load4 = 9.8f * .25f, dt = 102f / 2048;
        float traction = (Nominal(v.RearRight, true) + Nominal(v.RearLeft, true)) * road.Grip * load4;
        float rolling = road.Rolling * (Nominal(v.FrontRight, false) + Nominal(v.FrontLeft, false) + Nominal(v.RearRight, false) + Nominal(v.RearLeft, false)) * load4;
        var engine = new Engine { PeakForce = v.Engine.PeakForce, Curve = v.Engine.Curve };
        float speed = 0, scale = v.P.DriveScale * v.P.EngineScale;
        for (int tick = 0, still = 0; tick < 20000; tick++)
        {
            engine.Update(1, speed, VehicleFlags.EngineOn, false, 3, dt);
            float drive = engine.Force * scale;
            if (speed > 1) drive /= speed;
            drive = MathF.Min(drive, traction);
            float resist = speed >= 1 ? v.P.Drag * speed * speed * .1f + rolling : 0;
            float next = MathF.Max(0, speed + (drive - resist) * dt);
            still = MathF.Abs(next - speed) < 1e-5f ? still + 1 : 0;
            speed = next;
            if (still > 40) break;
        }
        double mph = speed * 2.2369363;
        return double.IsFinite(mph) && mph > 0 ? Math.Round(mph, 1) : null;
    }
}
/// <summary>
/// Forward firepower: each front-facing gun and turret at its best sustained rate (burst, interval and reload delay as
/// Combat.Timing runs them) times a hit's damage (the round's channels and the vehicle impact's blast). Droppers, the
/// driver's handguns and rear guns are left out. Before difficulty, the target's specials and ammo.
/// <para>VehicleDamage.ArmourStep: a packet with a ballistic or explosive channel wears armour with all its channels, one
/// point per point; a fire-only packet passes armour and burns components; only the impact channel wears chassis (no forward
/// weapon carries it). The garage weighs armour at 10 points a pound (TripInventory.Weight), so armour stripped is in lb/s;
/// fire that skips armour stays in points per second.</para>
/// </summary>
public sealed record DriverFirepower(double ArmorLb, double SlugLb, double FireDps, int Weapons, int Turrets)
{
    public const double ArmourPointsPerLb = 10;

    public static DriverFirepower? Of(Vehicle v, Func<string, EffectDef?>? effects)
    {
        if (v.Armory is not { } armory) return null;
        double armour = 0, slug = 0, fire = 0; int count = 0, turrets = 0;
        foreach (var w in armory.Weapons)
        {
            if (w.MountKind is not (1 or 4) || w.Def.Class == 6 || w.Def.Kind is 0xc or 0xe or 0x11 or 0xf or 0x10) continue;
            // a turret-mounted 4Get-U-Not never locks, so never fires for a player
            if (w.MountKind == 4 && w.Def.Kind == 0x14) continue;
            var (a, f) = Rate(w, effects);
            if (a <= 0 && f <= 0) continue;
            armour += a; fire += f; count++;
            if (w.Def.Class == 2) slug += a;
            if (w.MountKind == 4) turrets++;
        }
        return count == 0 ? null : new(Math.Round(armour / ArmourPointsPerLb, 1), Math.Round(slug / ArmourPointsPerLb, 1), Math.Round(fire, 1), count, turrets);
    }

    /// <summary>
    /// One weapon's damage per second with the trigger held (n shots a burst, then the longer of the interval and the
    /// delay), as armour points worn and fire points that skip armour.
    /// </summary>
    public static (double Armour, double Fire) Rate(Weapon w, Func<string, EffectDef?>? effects)
    {
        var def = w.Def;
        if (!(def.Rate > 0)) return (0, 0);
        double interval = 1f / def.Rate;
        int burst = Math.Max(1, (int)def.Burst);
        double cycle = (burst - 1) * interval + Math.Max(interval, def.Delay);
        if (!(cycle > 0)) return (0, 0);
        // Combat.RoundPacket splits the damage over the set channels by integer division
        uint mask = def.Ordnance?.Mask ?? 1;
        int bits = BitOperations.PopCount(mask & 0xf), each = bits > 0 ? w.Damage / bits : 0;
        double armour = (mask & 3) != 0 ? each * BitOperations.PopCount(mask & 7) : 0;
        double fire = (mask & 3) == 0 ? each * BitOperations.PopCount(mask & 4) : 0;
        // the blast on a struck car is explosive (Combat.Splash): armour
        var fx = def.Ordnance?.ImpactXdf.ElementAtOrDefault(1);
        if (!string.IsNullOrEmpty(fx) && !fx.Equals("null", StringComparison.OrdinalIgnoreCase) && effects?.Invoke(fx) is { } e)
            armour += (int)e.SplashDamage;
        return (burst * armour / cycle, burst * fire / cycle);
    }
}
public sealed record DriverVitals(int Mph, int? GunAccuracy, int?[] Zones, DriverLoadout? Loadout = null, int?[]? ComponentHealth = null, DriverAxle[]? Axles = null, ObservedWeapon[]? Weapons = null, int? CarId = null, int Generation = 0, string? PortraitKey = null, int[]? Armour = null, int[]? Chassis = null, int[]? ArmourMax = null, int[]? ChassisMax = null, DrivingStats? Match = null, DrivingStats? Life = null, ObservedSpecial?[]? Specials = null,
    // For a drawing of the car alone: the wheels' signed speed (see DriverTally.WheelSpeed) and, for a helicopter, whether its rotor turns.
    float? WheelMph = null, bool? RotorRunning = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int?[]? TireHitPoints = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int[]? ChassisHits = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DriverPerformance? Performance = null);
public sealed record DriverAxle(string Position, string? Model, int? Left, int? Right);
public sealed partial class MeleeHost
{
    /// <summary>The vehicle part of the observation is kept (<see cref="ServerOptions.VehicleTelemetry"/>).</summary>
    private bool Telemetry => Options.Observe && Options.VehicleTelemetry;
    /// <summary>The drivers' tallies are kept without the observation: a dedicated server's, for the chat's /stats and /last.</summary>
    private bool Tallying => !Options.ListenHost;

    /// <summary>
    /// <see cref="ServerOptions.Observe"/> from now on, in a game under way (the control channel's control-status): the hooks are
    /// set between two ticks, and what they count starts here; the damaged scenery is read whole from the world. Once only.
    /// </summary>
    internal void StartObserving()
    {
        if (Options.Observe) return;
        Options = Options with { Observe = true };
        ObserveFrom();
    }

    /// <summary>
    /// <see cref="ServerOptions.Observe"/>: the host listens to the simulation's observer hooks. They change nothing; without
    /// the option none is set and nothing below runs.
    /// </summary>
    private void ObserveFrom()
    {
        var damage = Setup.Damage;
        var combat = Setup.Combat;
        damage.Damaging += (v, p) =>
        {
            if (I76.Sim.Views.ScreenWobble.IsJoltHit(true, p.Mask, p.Ch[3], true))
                _cockpitImpacts.AddOrUpdate(v, new(v.NetGeneration, DateTime.UtcNow));
            ObserveDamaging(v, p);
        };
        damage.Recorded += (victim, attacker, kind, _) => ObserveContact(victim, attacker, kind.ToString());
        TallyFrom();
        Session.UprightResetApplied += ObserveUpright;
        if (Telemetry)
        {
            damage.ChassisStruck += ObserveChassisStrike;
            damage.IgnitionTimerSet += ObserveIgnition;
            combat.LaunchFlight = ObserveLaunchFlight;
            combat.FlightEnded = ObserveFlightEnd;
            combat.OilContact += ObserveOil;
            Session.SpecialActivated += ObserveSpecial;
            if (Mode is MeleeMode { Game.Ctf: { } ctf })
            {
                int pickups = 0;
                ctf.FlagPickedUp += player => { if (DriverOf(player.Car) is { } d) d.Tally.LastFlagPickup = ++pickups; };
                ctf.FlagScored += player => ObserveFlagScore(player.Car);
            }
        }
        ObserveScenery();
    }

    /// <summary>
    /// The drivers' own tallies (<see cref="DriverTally"/>: deaths, kills, shots and hits) are counted: under the observation,
    /// and on a dedicated server from the round's start, for its players' /stats and /last. Once only.
    /// </summary>
    private void TallyFrom()
    {
        if (_tallying) return;
        _tallying = true;
        Setup.Damage.Killed += victim => { if (DriverOf(victim) is { } d) d.Tally.Deaths++; };
        Setup.Damage.KilledBy += RecordDriverKill;
        Setup.Combat.BulletStat = CountBullet;
        Setup.Combat.MountStat = CountMount;
    }
    private bool _tallying;

    private void BeginTallies()
    {
        foreach (var s in _seats) s.Tally.BeginTick(s.Actor.Car, !s.Actor.Destroyed);
        foreach (var b in Bots) b.Tally.BeginTick(b.Player.Car, !b.Player.Destroyed);
    }

    private void EndTallies()
    {
        foreach (var s in _seats) s.Tally.EndTick(s.Actor.Car, !s.Actor.Destroyed, Session.TickSeconds);
        foreach (var b in Bots) b.Tally.EndTick(b.Player.Car, !b.Player.Destroyed, Session.TickSeconds);
    }

    /// <summary>The tick's combat and damage events as the observation keeps them (before <see cref="Collect"/> sends and clears them).</summary>
    private void ObserveEvents()
    {
        foreach (var e in Setup.Combat.Events)
            switch (e)
            {
                case ShotFired s when WeaponIndex(s.Shooter, s.Weapon) is not null:
                    var flash = s.Weapon.Def.MuzzleFlash;
                    var nozzle = s.Weapon.MuzzlePos;
                    var aim = s.Weapon.MuzzleRot.Forward;
                    ObserveEffect("shot", string.IsNullOrEmpty(flash) ? "null" : flash, s.Muzzle, .4f, .12f, s.Shooter.NetId, s.Weapon.Def.Name,
                        muzzle: flash.EndsWith(".xdf", StringComparison.OrdinalIgnoreCase) ? [nozzle.X, nozzle.Y, nozzle.Z, aim.X, aim.Y, aim.Z, s.Weapon.Def.Kind, s.Shooter.NetGeneration] : null,
                        sound: s.Weapon.Def.FireSound,
                        mountFire: s.Weapon.Hardpoint.Id < 5 ? new(s.Weapon.Hardpoint.Id, s.Shooter.NetGeneration, Tick, s.Weapon.Def.Kind is 1 or 9 or 10 or 11 or 0x11) : null);
                    break;
                case Impact i:
                    int? victim = i.Victim is Vehicle vehicle ? vehicle.NetId : null;
                    if (i.Kind is 1 or 6 or 0x12 && i.Hit != default)
                    {
                        var direction = i.N.LengthSquared() > .5f ? Vector3.Reflect(i.Dir, i.N) * .6f + i.N * .4f : i.Dir * (-.5f) + Vector3.UnitY;
                        bool metal = i.Victim is Vehicle || i.Victim is I76.Sim.Collision.StaticObject { Vehicle: not null };
                        ObserveEffect("impact", i.Effect, i.Hit, i.Kind == 6 ? 1.2f : .7f, .32f, victim, strike: [direction.X, direction.Y, direction.Z, metal ? 1 : 0], sound: i.Sound);
                    }
                    else if (i.Kind is not (12 or 14 or 17 or 22)) ObserveEffect("impact", i.Effect, i.At, .7f, .4f, victim, sound: i.Sound);
                    else ObserveSound(i.Sound, i.At, victim);
                    break;
                case Explosion x:
                    ObserveExplosion(x);
                    break;
                case WeaponClick c:
                    ObserveSound(c.Sound, c.Shooter.Pos.ToVector3(), c.Shooter.NetId, Combat.IsDriverSound(c.Sound) ? "driver" : "sound");
                    break;
            }
        foreach (var e in Setup.Damage.Events)
            switch (e)
            {
                case ZoneDamaged z: ObserveZoneDamaged(z.Vehicle, z.Zone); break;
                case IgnitionStarted ig: ObserveSound(ig.Sound, ig.Vehicle.Pos.ToVector3(), ig.Vehicle.NetId, "driver"); break;
                case VehicleKilled { DriverKilled: false } k: ObserveSound("vexplode.wav", k.Vehicle.Pos.ToVector3(), k.Vehicle.NetId); break;
                case TyreBlown t: ObserveSound("tblow.wav", t.Vehicle.Pos.ToVector3(), t.Vehicle.NetId); break;
                case SignKnocked k when _structureSerial.ContainsKey(k.Object): ObserveStructure(k.Object, k.Velocity); break;
                case StructureDestroyed s when _structureSerial.ContainsKey(s.Object):
                    ObserveStructure(s.Object);
                    foreach (int b in s.Booms)
                    {
                        var o = s.Object;
                        var at = b == -1 ? o.Marker ?? o.Centre : b >= 0 ? o.Nodes[b].Base ?? o.Centre : o.Origin;
                        ObserveSound(o.BoomSound(b), at);
                    }
                    break;
            }
        EndDamageEvents();
        foreach (var (car, _) in Session.Misfires) ObserveSound("wmiss.wav", car.Pos.ToVector3(), car.NetId, "driver");
        var step = Setup.World.Step;
        foreach (var v in step.Honks) ObserveSound(MotorRow(v).Horn, v.Pos.ToVector3(), v.NetId);
        foreach (var v in step.DriveOns) ObserveSound("vvbo1.wav", v.Pos.ToVector3(), v.NetId);
    }

    // The scenery the game has damaged, by placement (MapIndex): what a reader of the observation draws differently from the map.
    private readonly Dictionary<int, ObservedScenery> _damagedScenery = [];
    private ObservedScenery[]? _scenerySnapshot;
    /// <summary>The damaged scenery (the same array while nothing changes); null for none.</summary>
    internal ObservedScenery[]? ScenerySnapshot => _damagedScenery.Count == 0 ? null : _scenerySnapshot ??= [.. _damagedScenery.Values];

    /// <summary>Every structure as it stands now (the host's start, and a resumed savestate's).</summary>
    private void ObserveScenery()
    {
        _damagedScenery.Clear();
        _scenerySnapshot = null;
        foreach (var o in _structureSerial.Keys)
            if (o.Destroyed || o.Thrown || o.Nodes.Any(n => n.Destroyed)) ObserveStructure(o);
    }

    private void ObserveStructure(I76.Sim.Collision.StaticObject o, Vector3? velocity = null)
    {
        if (Setup.LinksOf.TryGetValue(o, out var links))
        {
            for (int i = 0; i < Math.Min(links.Count, o.Nodes.Count); i++)
                if (o.Nodes[i].Destroyed && _damagedScenery.TryAdd(links[i].MapIndex, new(links[i].MapIndex, "link")))
                    _scenerySnapshot = null;
            return;
        }
        if (!Setup.PlacementOf.TryGetValue(o, out var p) || p.MapIndex < 0) return;
        // A thrown copy keeps the parts shot away before it flew; the parts not listed stay whole, even where losing a post
        // also marked the placement's root dead.
        bool deadRoot = o.Destroyed && !o.Thrown;
        var variant = o.Nodes.Count == 0 ? (deadRoot ? "whole" : "") :
            (deadRoot ? "except:" : "only:") + string.Join(',', o.Nodes.Where(n => n.Destroyed != deadRoot).Select(n => n.Name));
        if (variant == "only:") variant = "";
        if (variant == "" && !o.Thrown) return;
        _damagedScenery.TryGetValue(p.MapIndex, out var previous);
        var next = new ObservedScenery(p.MapIndex, variant, velocity.HasValue ? DateTime.UtcNow : previous?.ThrownAt,
            velocity is { } v ? [v.X, v.Y, v.Z] : previous?.Velocity, o.Thrown);
        if (next == previous) return;
        _damagedScenery[p.MapIndex] = next;
        _scenerySnapshot = null;
    }

    // A drawing of the car alone uses the launch pose, so a fast-moving shooter doesn't drag its tracer along
    // the road. Keep only recent near-car segments, including the catch-up step and immediate hits.
    private sealed record LaunchPose(int Generation, Vector3 Origin, I76.Sim.Math.Rows Rotation);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Round, LaunchPose> _launchPoses = new();
    private readonly Queue<(uint Tick, int Car, int Generation, float Duration, float Fraction, uint Tag, Vector3 Start, Vector3 End, float Lead)> _launchSegments = new();
    private void ObserveLaunchFlight(Round r, Vector3 end, float dt, float fraction)
    {
        var owner = r.Shooter;
        if (dt == 0)
        {
            _launchPoses.Add(r, new(owner.NetGeneration, owner.Pos.ToVector3(), owner.Rot));
            return;
        }
        if (r.PrevPos == end || fraction <= 0 || !_launchPoses.TryGetValue(r, out var pose) || pose.Generation != owner.NetGeneration) return;
        var delta = end - r.PrevPos;
        float distance = delta.Length();
        float lead = Math.Max(0, r.Travelled - Vector3.Distance(r.PrevPos, r.Pos));
        // The far end of a rifle-length flight segment is not needed near the car.
        float cutoff = Math.Clamp((18f - lead) / distance, 0, 1);
        if (cutoff <= 0) return;
        if (_launchSegments.Count >= 512) _launchSegments.Dequeue();
        _launchSegments.Enqueue((Tick, owner.NetId, pose.Generation, dt / Session.TickSeconds, fraction * cutoff,
            ObservationCapture.MarkTag(r), pose.Rotation.ToLocal(r.PrevPos - pose.Origin),
            pose.Rotation.ToLocal(r.PrevPos + delta * cutoff - pose.Origin), Math.Min(10, lead)));
    }
    internal Dictionary<(int Car, int Generation), ArrayBufferWriter<byte>>? PortraitFlights()
    {
        uint tick = Tick;
        while (_launchSegments.TryPeek(out var old) && (tick - old.Tick) * Session.TickSeconds > .55) _launchSegments.Dequeue();
        if (_launchSegments.Count == 0) return null;
        var result = new Dictionary<(int, int), ArrayBufferWriter<byte>>();
        static void Point(Span<byte> bytes, Vector3 p)
        {
            static short Cm(float value) => (short)Math.Clamp(MathF.Round(value * 100), short.MinValue, short.MaxValue);
            BinaryPrimitives.WriteInt16LittleEndian(bytes, Cm(p.X));
            BinaryPrimitives.WriteInt16LittleEndian(bytes[2..], Cm(p.Y));
            BinaryPrimitives.WriteInt16LittleEndian(bytes[4..], Cm(p.Z));
        }
        foreach (var f in _launchSegments)
        {
            var key = (f.Car, f.Generation);
            if (!result.TryGetValue(key, out var data)) result[key] = data = new(128);
            // 18 bytes: tick offset, sub-tick duration and cutoff, tracer lead, tag, and two signed cm points.
            var segment = data.GetSpan(18);
            segment[0] = (byte)(tick - f.Tick);
            segment[1] = (byte)Math.Clamp(MathF.Round(f.Duration * 255), 1, 255);
            segment[2] = (byte)Math.Clamp(MathF.Round(f.Fraction * 255), 1, 255);
            segment[3] = (byte)MathF.Round(f.Lead * 25);
            BinaryPrimitives.WriteUInt16LittleEndian(segment[4..], (ushort)f.Tag);
            Point(segment[6..], f.Start); Point(segment[12..], f.End);
            data.Advance(18);
        }
        return result;
    }
    // As many as the observation's marks: 96 live rounds, and at most 32 ended flights.
    private readonly Queue<(uint Tick, uint Tag, Vector3 Start, Vector3 End)> _finishedFlights = new(32);
    private uint _lastFlightCapture;
    internal void ObserveFlightEnd(Round r, Vector3 end, bool expired)
    {
        uint tick = expired ? Tick - 1 : Tick;
        if (tick <= _lastFlightCapture || !Combat.TracksDirectHits(r.Kind) || r.Settled || r.PrevPos == end) return;
        if (_finishedFlights.Count == 32) _finishedFlights.Dequeue();
        _finishedFlights.Enqueue((tick, ObservationCapture.MarkTag(r), r.PrevPos, end));
    }
    internal float[]? TakeFinishedFlights()
    {
        _lastFlightCapture = Tick;
        if (_finishedFlights.Count == 0) return null;
        var data = new float[_finishedFlights.Count * 8]; int i = 0;
        while (_finishedFlights.TryDequeue(out var f))
        {
            if (Tick - f.Tick > 7) continue;
            data[i++] = Tick - f.Tick; data[i++] = f.Tag;
            data[i++] = f.Start.X; data[i++] = f.Start.Y; data[i++] = f.Start.Z;
            data[i++] = f.End.X; data[i++] = f.End.Y; data[i++] = f.End.Z;
        }
        if (i == 0) return null;
        if (i < data.Length) Array.Resize(ref data, i);
        return data;
    }
    private sealed record CockpitImpact(int Generation, DateTime At);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, CockpitImpact> _cockpitImpacts = new();
    // Struck sides for a roster's damage flash: per car, running counts of the hits that carried damage to
    // each zone (0 front, 1 left, 2 right, 3 rear, 4 top; a helicopter's hull counts as 4). Only packets through the
    // vehicle slot count: rounds, explosions, flames, rams and landings. The rough-ground wear (DamageModel.Rough), a
    // steady trickle of single chassis points to random sides that the game never shows, has no packet here.
    private sealed class StruckSides { public readonly int[] Hits = new int[5]; public readonly Queue<bool> Packets = new(); }
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, StruckSides> _struck = new();
    private readonly List<StruckSides> _struckPending = [];
    private static bool CarriesDamage(DamagePacket p) =>
        (p.Flags & 1) != 0 || Enumerable.Range(0, 4).Any(i => (p.Mask & (1 << i)) != 0 && p.Ch[i] > 0);
    // Damaging comes first; ZoneDamaged follows from the same call, for a living car with zoned health only.
    // Pair them in order, so a landing too soft to cost a point never flashes.
    private void ObserveDamaging(Vehicle v, DamagePacket p)
    {
        if (I76.Sim.Damage.DamageModel.IsDead(v)) return;
        var s = _struck.GetValue(v, _ => new());
        if (v.Heli is not null) { if (CarriesDamage(p)) s.Hits[4]++; return; }
        if (v.Emplacement is not null || v.Health is null) return;
        if (s.Packets.Count == 0) _struckPending.Add(s);
        s.Packets.Enqueue(CarriesDamage(p));
    }
    private void ObserveZoneDamaged(Vehicle v, int zone)
    {
        if (!_struck.TryGetValue(v, out var s) || !s.Packets.TryDequeue(out bool damaged)) return;
        if (damaged && zone is >= 0 and < 5) s.Hits[zone]++;
    }
    // A packet without its ZoneDamaged (a one-hit kill) must not pair with a later one.
    private void EndDamageEvents() { foreach (var s in _struckPending) s.Packets.Clear(); _struckPending.Clear(); }
    // Zeros for a car never hit, so its first hit is a change from a known count rather than the reader's baseline.
    internal int[]? StruckCounts(Vehicle v, bool wreck) => wreck ? null : _struck.GetValue(v, _ => new()).Hits.ToArray();
    // Kept across reads, so a reader that missed a sample still sees the change. They reset with the vehicle.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, int[]> _chassisHits = new();
    private void ObserveChassisStrike(Vehicle v, int zone) => _chassisHits.GetValue(v, _ => new int[4])[zone]++;
    internal int[]? ChassisHitCounts(Vehicle v) => Options.VehicleTelemetry && v.Health is not null && !v.Wreck && !DamageModel.IsDead(v)
        ? _chassisHits.GetValue(v, _ => new int[4]).ToArray() : null;
    internal static ObservedSpecial?[] SpecialRack(Vehicle v) => Enumerable.Range(0, 3).Select(i => Specials.Slot(v, i) is { } s ?
        new ObservedSpecial(s.Type, s.Charges, s.Max > 0 ? 100 * s.Hp / s.Max : 0, s.Charges >= 1 && s.SwitchedOn != 0,
            s.Hp, s.Max, I76.Sim.Damage.SpecialPart.FullCharges(s.Type)) : null).ToArray();
    internal ObservedCockpit CockpitReading(Vehicle v)
    {
        var rack = v.Armory;
        var weapons = rack?.Weapons.Take(5).Select((w, i) => new ObservedDashWeapon(w.Hardpoint.Id,
            rack.Selected == i || rack.Group.Contains(i) ? w.Def.PlateOn : w.Def.PlateOff, w.MountKind)).ToArray() ?? [];
        return new(Vector3.Dot(v.Accel, v.Rot.Forward), Vector3.Dot(v.Accel, v.Rot.Right), v.P.Track, v.P.Wheelbase,
            v.IsHeli ? v.Speed * 2.2369363f : v.Engine.Speedo, v.Steer, v.GearLever, weapons, SpecialRack(v),
            _cockpitImpacts.TryGetValue(v, out var impact) && impact.Generation == v.NetGeneration &&
                (DateTime.UtcNow - impact.At).TotalSeconds < 2 ? impact.At : null,
            Combat.IsLive(v), Setup.Combat?.RadarRange.GetValueOrDefault(v, 1) == 0 ? 100 : 600,
            Setup.Combat?.RadarTarget.GetValueOrDefault(v)?.NetId);
    }
    // Read-only: the sim's own jamming test (Specials.Jamming) ends a jam as a side effect, so the overlays repeat its
    // conditions instead of calling it.
    internal static float? JamLeft(Vehicle v, float now)
    {
        if ((v.Flags & VehicleFlags.Jamming) == 0 || Combat.IsDead(v) || Specials.FindActive(v, 1) is not { SwitchedOn: not 0, Hp: > 0 } jammer) return null;
        float left = jammer.OnSince + Specials.JamSeconds - now;
        return left > 0 ? Math.Min(left, Specials.JamSeconds) : null;
    }
    // Radar-guided rounds whose target the game warned (clockon.wav at launch). The warning is the target's, so a
    // round fired while its target jams, or seen once it jams (the jammer's click stops the warning), never warns again.
    private readonly HashSet<Round> _quietRounds = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Round> _flyingRounds = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<Vehicle> _warned = new(ReferenceEqualityComparer.Instance);
    // Observe edges each simulation tick: several cues can begin between two exported samples.
    internal void PrepareOverlays()
    {
        _warned.Clear();
        if (Setup.Combat is not { } combat) return;
        if (_quietRounds.Count != 0)
        {
            _flyingRounds.UnionWith(combat.Rounds);
            _quietRounds.RemoveWhere(r => !_flyingRounds.Contains(r));
            _flyingRounds.Clear();
        }
        float now = Session.World.Time;
        foreach (var r in combat.Rounds)
        {
            if (r.Kind is not (8 or 0x14) || r.Target is not Vehicle target || _quietRounds.Contains(r)) continue;
            // A server bot has no driver to hear it.
            if (!Session.World.IsHuman(target) || combat.IsBot(target) || JamLeft(target, now) != null) { _quietRounds.Add(r); continue; }
            if (Combat.IsLive(target)) _warned.Add(target);
        }
        foreach (var v in Session.World.Vehicles)
        {
            bool live = !v.Wreck && !Combat.IsDead(v);
            var (acquire, held) = live ? ObserveLocks(v, combat) : (null, null);
            var nitro = live && (v.Flags & VehicleFlags.TurboDrive) != 0 && v.Timer > 0;
            var jam = live && JamLeft(v, now) != null;
            var launch = live && _warned.Contains(v);
            var lockedOn = live && combat.LockedOn.Contains(v);
            var ignition = live && IsCranking(v);
            if (!_overlayTiming.TryGetValue(v, out var timing) || timing.Generation != v.NetGeneration)
            {
                if (!nitro && !jam && !launch && !lockedOn && acquire == null && held == null && !ignition) continue;
                timing = OverlayTimingOf(v);
            }
            timing.Nitro = Stamp(timing.Nitro, nitro);
            timing.Jam = Stamp(timing.Jam, jam);
            timing.Launch = Stamp(timing.Launch, launch);
            timing.LockedOn = Stamp(timing.LockedOn, lockedOn);
            timing.Acquire = Stamp(acquire < timing.Progress ? null : timing.Acquire, acquire != null);
            timing.Held = Stamp(held == timing.Target ? timing.Held : null, held != null);
            timing.Progress = acquire;
            timing.Target = held;
            timing.Ignition = Stamp(timing.Ignition, ignition);
        }
    }
    private sealed class OverlayTiming(int generation)
    {
        public int Generation { get; } = generation;
        public DateTime? Nitro, Jam, Launch, LockedOn, Acquire, Held, Ignition;
        public float? Progress;
        public int? Target;
        public float Duration;
    }
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, OverlayTiming> _overlayTiming = new();
    private DateTime _lastOverlayAt;
    private DateTime CueTime()
    {
        var now = DateTime.UtcNow;
        return _lastOverlayAt = now > _lastOverlayAt ? now : _lastOverlayAt.AddTicks(1);
    }
    private DateTime? Stamp(DateTime? prior, bool active) => active ? prior ?? CueTime() : null;
    private OverlayTiming OverlayTimingOf(Vehicle v)
    {
        if (_overlayTiming.TryGetValue(v, out var timing) && timing.Generation == v.NetGeneration) return timing;
        timing = new(v.NetGeneration);
        _overlayTiming.AddOrUpdate(v, timing);
        return timing;
    }
    private static bool IsCranking(Vehicle v) => (v.Flags & (VehicleFlags.Started | VehicleFlags.EngineOn)) == VehicleFlags.Started && v.Timer > 0;
    private void ObserveSpecial(Vehicle v, string sound)
    {
        if (sound == "cjamm.wav")
        {
            var jammer = OverlayTimingOf(v);
            if (JamLeft(v, Session.World.Time) != null) jammer.Jam ??= CueTime();
            return;
        }
        if (sound != "bnitro.wav") return;
        var timing = OverlayTimingOf(v);
        timing.Nitro = CueTime();
        timing.Duration = v.Timer;
    }
    private void ObserveIgnition(Vehicle v)
    {
        var timing = OverlayTimingOf(v);
        timing.Duration = v.Timer;
        timing.Ignition = CueTime();
    }
    private void ObserveOil(Vehicle v) => OverlayTimingOf(v).Duration = v.Timer;
    private sealed record DriverLifecycle(int Generation, ObservedDriverLifecycle Cue);
    private sealed record DriverMoment(int Generation, DateTime At);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, DriverLifecycle> _driverLifecycle = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, DriverMoment> _driverUpright = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, DriverMoment> _driverKills = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, DriverMoment> _flagScores = new();
    private void ObserveFlagScore(Vehicle car) => _flagScores.AddOrUpdate(car, new(car.NetGeneration, CueTime()));
    void IModeHost.ObserveDriverLifecycle(Vehicle car, bool respawn, bool regen, DeathCause cause)
    {
        // what ends a driver's life (/last), kept with the tallies
        if (!respawn && !regen && cause != DeathCause.Unspecified && DriverOf(car) is { } driver) driver.Tally.Ending.Cause = cause;
        // the modes call it on every kill and respawn: nothing more kept unless observed
        if (!Telemetry) return;
        string? label = cause switch
        {
            DeathCause.Fall => "fall",
            DeathCause.Rollover => "rollover",
            _ => null,
        };
        _driverLifecycle.AddOrUpdate(car, new(car.NetGeneration, new(CueTime(), respawn, regen, label)));
    }
    private void ObserveUpright(Vehicle car)
    {
        if (!Telemetry) return;
        _driverUpright.AddOrUpdate(car, new(car.NetGeneration, CueTime()));
        // The jump restarts interpolation but is still part of the same life.
        if (_driverLifecycle.TryGetValue(car, out var prior) && prior.Generation == car.NetGeneration - 1 &&
            (prior.Cue.Respawn || prior.Cue.Regen))
            _driverLifecycle.AddOrUpdate(car, prior with { Generation = car.NetGeneration });
    }
    private static (float? Acquire, int? Held) ObserveLocks(Vehicle v, Combat combat)
    {
        float? acquire = null; int? lockTarget = null;
        // The 4Get-U-Not tones are the shooter's: the sim names one only for a human's selected or linked
        // weapon with ammo and a target, so they also gate the overlays.
        if (combat.LockTone.TryGetValue(v, out var tone) && v.Armory is { } rack)
            for (int i = 0; i < rack.Weapons.Count; i++)
            {
                var w = rack.Weapons[i];
                if (w.Def.Class != 4 || w.Def.Tier != 4 || w.Style == 3 || w.Ammo == 0 || !(i == rack.Selected || rack.Group.Contains(i))) continue;
                if (tone.Equals("msllock2.wav", StringComparison.OrdinalIgnoreCase) && w.LockTime >= Combat.LockSeconds)
                { lockTarget = combat.AimTargetFor(v, w.MountKind) is Vehicle held ? held.NetId : -1; break; }
                if (w.LockTime < Combat.LockSeconds && w.LockTime > 0) acquire = Math.Max(acquire ?? 0, w.LockTime / Combat.LockSeconds);
            }
        return (lockTarget != null ? null : acquire, lockTarget);
    }
    internal ObservedOverlay? ObserveOverlay(Vehicle v, bool wreck)
    {
        var now = DateTime.UtcNow;
        var lifecycle = _driverLifecycle.TryGetValue(v, out var marker) && marker.Generation == v.NetGeneration &&
            (now - marker.Cue.At).TotalSeconds < 3 ? marker.Cue : null;
        DateTime? kill = _driverKills.TryGetValue(v, out var credit) && credit.Generation == v.NetGeneration &&
            (now - credit.At).TotalSeconds < 3 ? credit.At : null;
        DateTime? flagScore = _flagScores.TryGetValue(v, out var score) && score.Generation == v.NetGeneration &&
            (now - score.At).TotalSeconds < 3 ? score.At : null;
        if (wreck || Combat.IsDead(v) || Setup.Combat is not { } combat)
            return lifecycle is null && kill is null && flagScore is null ? null : new(Lifecycle: lifecycle, KillAt: kill, FlagScoreAt: flagScore);
        DateTime? upright = _driverUpright.TryGetValue(v, out var reset) && reset.Generation == v.NetGeneration &&
            (now - reset.At).TotalSeconds < 3 ? reset.At : null;
        // Both badges read the same timer: starting, nitrous and repeated oil contact can each overwrite it.
        float? nitro = (v.Flags & VehicleFlags.TurboDrive) != 0 && v.Timer > 0 ? Math.Min(v.Timer, Specials.NitroSeconds) : null;
        float? jam = JamLeft(v, Session.World.Time);
        var (acquire, lockTarget) = ObserveLocks(v, combat);
        bool lockedOn = combat.LockedOn.Contains(v), warned = _warned.Contains(v);
        var timing = _overlayTiming.TryGetValue(v, out var tracked) && tracked.Generation == v.NetGeneration ? tracked : null;
        ObservedIgnition? ignition = IsCranking(v) ? new(v.Timer, Math.Max(v.Timer, timing?.Duration ?? 0),
            nitro != null, (v.Flags & VehicleFlags.NoGripOnLowSurface) != 0) : null;
        if (nitro == null && jam == null && acquire == null && lockTarget == null && !lockedOn && !warned && lifecycle == null && upright == null && kill == null && ignition == null && flagScore == null) return null;
        Dictionary<string, DateTime>? starts = null;
        void Add(string kind, bool active, DateTime? at)
        {
            if (active && at is { } stamp) (starts ??= new())[kind] = stamp;
        }
        Add("nitro", nitro != null, timing?.Nitro);
        Add("jammer", jam != null, timing?.Jam);
        Add("launch", warned, timing?.Launch);
        Add("lockedOn", lockedOn, timing?.LockedOn);
        Add("held", lockTarget != null, timing?.Held);
        Add("acquire", acquire != null, timing?.Acquire);
        Add("ignition", ignition != null, timing?.Ignition);
        return new(nitro, jam, warned, acquire, lockTarget, lockedOn, lifecycle, upright, kill, ignition, starts, flagScore);
    }
    private (DriverTally Tally, int Team)? DriverOf(I76.Sim.Vehicles.Vehicle car)
    {
        if (Seats.FirstOrDefault(s => s.Actor.Car == car) is { } seat) return (seat.Tally, seat.Actor.Team);
        if (Bots.FirstOrDefault(b => b.Player.Car == car) is { } bot) return (bot.Tally, bot.Player.Team);
        return null;
    }
    private void RecordDriverKill(I76.Sim.Vehicles.Vehicle victim, object? attacker)
    {
        // what ended the victim's life (/last): the driver, bot or AI car credited, or its own
        if (DriverOf(victim) is { } dead && attacker is I76.Sim.Vehicles.Vehicle by)
        {
            var ending = dead.Tally.Ending;
            ending.Self = by == victim;
            var credited = ending.Self ? null : DriverOf(by);
            ending.Killer = ending.Self ? null
                : Seats.FirstOrDefault(s => s.Actor.Car == by)?.Name ?? Bots.FirstOrDefault(b => b.Player.Car == by)?.Name ?? AiCarName(by);
            ending.Teammate = credited is { } k && (Options.Coop != null || Mode.Rules.TeamPlay && k.Team == dead.Team);
        }
        if (attacker is not I76.Sim.Vehicles.Vehicle car || car == victim) return;
        if (DriverOf(car) is { } killer)
        {
            var target = DriverOf(victim);
            if (Options.Coop != null && Setup.World.IsPlayerSide(victim) || Mode.Rules.TeamPlay && target?.Team == killer.Team) return;
            killer.Tally.Kills++;
            if (Telemetry)
                _driverKills.AddOrUpdate(car, new(car.NetGeneration, CueTime()));
        }
        if (Options.Observe) ObserveContact(victim, car, "kill");
    }
    private sealed class GunCount { public long Fired, Hits; }
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<I76.Sim.Vehicles.Vehicle, GunCount> _gunCounts = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Weapon, GunCount> _mountCounts = new();
    private void CountMount(Weapon mount, int count, bool hit)
    {
        var m = _mountCounts.GetOrCreateValue(mount); if (hit) m.Hits += count; else m.Fired += count;
    }
    private void CountBullet(Vehicle v, int count, bool hit)
    {
        var c = _gunCounts.GetOrCreateValue(v); if (hit) c.Hits += count; else c.Fired += count;
        if (DriverOf(v) is { } driver)
        {
            if (hit) driver.Tally.Hits += count; else driver.Tally.Fired += count;
        }
    }
    private readonly Dictionary<string, DriverLoadout?> _loadouts = new(StringComparer.OrdinalIgnoreCase);
    private sealed record MountSlot(uint Id, string Label);
    private sealed record RackLayout(string Definition, int Generation, MountSlot[] Slots);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, RackLayout> _mounts = new();
    internal ObservedWeapon[] WeaponRack(Vehicle v, string definition)
    {
        definition = v.Definition ?? definition;
        // A reconfigured respawn rebuilds the same Vehicle object in place.
        if (!_mounts.TryGetValue(v, out var layout) || layout.Generation != v.NetGeneration || layout.Definition != definition)
        {
            MountSlot[] slots;
            if (definition.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase) && Vfs.TryRead(definition) is { } config &&
                I76.Formats.Shell.CarNames.BodyOf(config) is { } body && Vfs.TryRead(body) is { } data)
            {
                int Group(Hardpoint h) => h.Style == 4 ? 3 : h.Style is 1 or 3 ? 1 : h.Facing == 2 ? 2 : 0;
                string[] groups = ["Fwd", "Top", "Rear", "Dropper"];
                slots = Hardpoint.Read(new Bwd2File(data)).Where(h => h.Id < 5).GroupBy(Group).OrderBy(g => g.Key)
                    .SelectMany(g => g.Select((h, i) => new MountSlot(h.Id, $"#{i + 1} {groups[g.Key]}"))).ToArray();
            }
            else
            {
                // Without the body, occupied mounts alone cannot establish garage ordinals.
                slots = v.Armory?.Weapons.Where(w => w.Hardpoint.Id < 5).OrderBy(w => w.Hardpoint.Id)
                    .Select(w => new MountSlot(w.Hardpoint.Id, $"HP {w.Hardpoint.Id}")).ToArray() ?? [];
            }
            layout = new(definition, v.NetGeneration, slots);
            _mounts.AddOrUpdate(v, layout);
        }
        return layout.Slots.Select(s =>
        {
            var w = v.Armory?.Weapons.FirstOrDefault(w => w.Hardpoint.Id == s.Id);
            if (w == null) return new ObservedWeapon("", 0, 0, 0, false, s.Label, Slot: s.Id);
            var count = Combat.TracksDirectHits(w.Def.Kind) ? _mountCounts.GetOrCreateValue(w) : null;
            int ammo = Specials.HeatedSeatsAmmo((int)w.Def.Ammo, v.Build?.Specials ?? (IEnumerable<int>?)v.Loadout?.Specials ?? []);
            return new ObservedWeapon(w.Def.Name, w.Ammo, w.Hp, w.MaxHp, w.WasFiring, s.Label, w.Def.File, ammo, s.Id, count?.Fired, count?.Hits);
        }).ToArray();
    }
    private static int? TireCondition(Vehicle v, int slot) => v.Health?.Slots[slot] is I76.Sim.Damage.WheelPart w && w.Max > 0
        ? w.Wheel.Blown || w.Detached ? 0 : Math.Clamp((int)Math.Round(100.0 * w.Hp / w.Max), 0, 100) : null;
    internal int?[]? TireConditions(Vehicle v) => v.Health == null ? null : [TireCondition(v, 1), TireCondition(v, 0), TireCondition(v, 3), TireCondition(v, 2), TireCondition(v, 5), TireCondition(v, 4)];
    internal static int?[]? TireHitPoints(Vehicle v) => v.Health is { } h
        ? h.Slots.Take(6).Select(p => p is WheelPart { Detached: false, Max: > 0 } w ? (int?)w.Hp : null).ToArray() : null;
    private DriverLoadout? Loadout(string file)
    {
        if (_loadouts.TryGetValue(file, out var cached)) return cached;
        DriverLoadout? result = null;
        if (file.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase) && Vfs.TryRead(file) is { } bytes && I76.Formats.Shell.CarNames.BodyOf(bytes) is { } body)
        {
            var c = I76.Sim.Trip.TripCar.FromVcf(bytes, e => I76.Sim.Vehicles.VehicleFactory.EngineCompId(Vfs, e));
            result = new(I76.Formats.Shell.CarNames.Of(Vfs, body), c.Engine, c.Suspension, c.Brakes,
                c.Wdf.Select(w => string.IsNullOrWhiteSpace(w) || w.Equals("null", StringComparison.OrdinalIgnoreCase) ? null : w).ToArray(),
                c.Armour, c.Chassis, c.SpareArmour, c.Specials.Where(s => s > 0).Select(I76.Sim.Trip.WeaponRestrictions.SpecialName).ToArray(), c.Variant);
        }
        return _loadouts[file] = result;
    }
    private int? GunAccuracy(Vehicle v) => _gunCounts.TryGetValue(v, out var c) && c.Fired > 0 ? (int)Math.Round(100.0 * c.Hits / c.Fired) : null;
    internal ObservedStats? DriverStats(Vehicle v, DriverTally? tally) => tally is null ? null : new(tally.Match, tally.Life, GunAccuracy(v));
    public DriverVitals Vitals(I76.Sim.Vehicles.Vehicle v, string file)
    {
        static int? Percent(int current, int max) => max > 0 ? Math.Clamp((int)(current * (100f / max) + 0.5f), 0, 100) : null;
        var zones = new int?[8];
        if (v.Heli is { } heli) Array.Fill(zones, Percent(heli.Hp, heli.MaxHp), 0, 4);
        else if (v.Health is { } h) for (int i = 0; i < 4; i++)
            {
                zones[i] = Percent(h.Armour[i], h.ArmourMax[i]); zones[i + 4] = Percent(h.Chassis[i], h.ChassisMax[i]);
            }
        static int? Health(I76.Sim.Damage.Part? p) => p == null ? null : Percent(p.Detached ? 0 : p.Hp, p.Max);
        file = v.Definition ?? file;
        var loadout = Loadout(file);
        DriverAxle Axle(int axle, string position) => new(position, loadout?.AxleModels[axle], TireCondition(v, 2 * axle + 1), TireCondition(v, 2 * axle));
        DriverAxle[] axles = v.Heli != null || v.Health == null && loadout == null ? [] : v.MiddleLeft == null ?
            [Axle(0, "Front"), Axle(2, "Rear")] : [Axle(0, "Front"), Axle(1, "Middle"), Axle(2, "Rear")];
        var tally = DriverOf(v)?.Tally;
        return new((int)Math.Round(Math.Abs(v.Speed) * 2.2369363), GunAccuracy(v), zones, loadout,
            [Health(v.Health?.Engine), Health(v.Health?.Suspension), Health(v.Health?.Brake)], axles, WeaponRack(v, file), v.NetId, v.NetGeneration, ObservationCapture.PortraitKey(this, v, file),
            v.Health?.Armour.ToArray(), v.Health?.Chassis.ToArray(), v.Health?.ArmourMax.ToArray(), v.Health?.ChassisMax.ToArray(), tally?.Match, tally?.Life, v.Health == null ? null : SpecialRack(v),
            v.IsHeli || tally == null ? null : MathF.Round(tally.WheelSpeed * 2.2369363f, 1),
             // The same test the observation's rotor uses (ObservedAnimation.RotorRunning).
             v.IsHeli ? ((uint)v.Flags & (0x80 | (uint)VehicleFlags.Dead)) == 0 : null, TireHitPoints(v), ChassisHitCounts(v), Performance(v));
    }
    // A build's ratings hold for the build: the top speed runs the drive model to rest once per car and definition (a reconfigured
    // respawn rebuilds the same Vehicle object in place with another).
    private sealed record PerformanceEntry(string? Definition, DriverPerformance? Value);
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Vehicle, PerformanceEntry> _performance = new();
    private DriverPerformance? Performance(Vehicle v)
    {
        if (_performance.TryGetValue(v, out var entry) && entry.Definition == v.Definition) return entry.Value;
        entry = new(v.Definition, DriverPerformance.FromVehicle(v, Setup.World.Ground.Surface(DriverPerformance.AsphaltSurface), Setup.Combat.Effects));
        _performance.AddOrUpdate(v, entry);
        return entry.Value;
    }
    // A bounded read-only copy for the control plane: never consumes multiplayer events.
    private readonly Queue<ObservedEffect> _observedEffects = [];
    private long _observedEffectId;
    public ObservedEffect[] ObservationEffects()
    {
        var cutoff = DateTime.UtcNow.AddSeconds(-6);
        return _observedEffects.Where(e => e.At >= cutoff).ToArray();
    }
    private readonly Dictionary<int, (string? Engine, bool Revable, string? Horn)> _motorRows = [];
    private (string? Engine, bool Revable, string? Horn) MotorRow(Vehicle car)
    {
        if (!_motorRows.TryGetValue(car.EngineNumber, out var row))
            _motorRows[car.EngineNumber] = row = (VehicleFactory.EngineSound(Vfs, car.EngineNumber),
                VehicleFactory.EngineRevable(Vfs, car.EngineNumber), VehicleFactory.HornSound(Vfs, car.EngineNumber));
        return row;
    }
    private readonly List<string> _tyreSounds = [];
    internal ObservedMotor ObserveMotor(Vehicle car, bool wreck)
    {
        var row = MotorRow(car);
        bool running = !wreck && !car.Flags.HasFlag(VehicleFlags.Dead) && !car.IsEmplacement && (car.IsHeli || car.Flags.HasFlag(VehicleFlags.EngineOn));
        I76.Sim.Sound.TyreSounds.Wanted(car, !wreck && !car.IsEmplacement,
            car.Health?.Brake is { } brake && car.P.BrakeStrength < brake.Nominal * .5f, _tyreSounds);
        var horn = !car.Wreck && Setup.Script?.Host.Of(car)?.Siren == true ? VehicleFactory.SirenSound :
            !wreck && car.Flags.HasFlag(VehicleFlags.Honking) ? row.Horn : null;
        return new(running ? row.Engine : null, row.Revable, horn, _tyreSounds.ToArray(),
            Setup.Combat.LockTone.GetValueOrDefault(car), Setup.Combat.LockedOn.Contains(car));
    }
    private void ObserveSound(string? sound, Vector3 position, int? actor = null, string kind = "sound")
    {
        if (!string.IsNullOrWhiteSpace(sound) && !sound.Equals("null", StringComparison.OrdinalIgnoreCase))
            ObserveEffect(kind, "", position, 0, 0, actor, sound: sound);
    }
    private void ObserveEffect(string kind, string definition, Vector3 at, float size, float life, int? actor = null, string? weapon = null, float[]? strike = null, float[]? muzzle = null, string? sound = null, ObservedWreckBlast? wreckBlast = null, ObservedMountFire? mountFire = null)
    {
        var now = DateTime.UtcNow;
        _observedEffects.Enqueue(new(++_observedEffectId, now, kind, definition, [at.X, at.Y, at.Z], size, life, actor, weapon, strike, muzzle, sound, wreckBlast, mountFire));
        while (_observedEffects.Count > 256 || _observedEffects.TryPeek(out var first) && first.At < now.AddSeconds(-6)) _observedEffects.Dequeue();
    }
    private readonly Queue<ObservedContact> _observedContacts = [];
    private long _contactId;
    public ObservedContact[] ObservationContacts()
    {
        var cutoff = DateTime.UtcNow.AddSeconds(-6);
        return _observedContacts.Where(c => c.At >= cutoff).ToArray();
    }
    private void ObserveContact(I76.Sim.Vehicles.Vehicle victim, I76.Sim.Vehicles.Vehicle attacker, string kind)
    {
        var now = DateTime.UtcNow; var p = victim.Pos;
        _observedContacts.Enqueue(new(++_contactId, now, attacker.NetId, victim.NetId, kind, [(float)p.X, (float)p.Y, (float)p.Z]));
        while (_observedContacts.Count > 256 || _observedContacts.TryPeek(out var first) && first.At < now.AddSeconds(-6)) _observedContacts.Dequeue();
    }
    // CombatView.Blast's modern sizes and lifetimes; the original flipbook stays available by definition.
    private void ObserveExplosion(Explosion blast)
    {
        var e = blast.Effect;
        var n = Path.GetFileNameWithoutExtension(e.File).ToLowerInvariant();
        var (size, life) = n switch
        {
            _ when n.StartsWith("xcarx") => (6f, 3.2f),
            _ when n.StartsWith("xcars") => (3f, 2.2f),
            _ when n.StartsWith("xbld") => (10f, 4f),
            _ when n.StartsWith("xwhph") => (7f, 4.5f),
            _ when n.StartsWith("xgren") => (6f, 2.8f),
            _ when n.StartsWith("xclst") => (4.5f, 2.4f),
            _ when n.StartsWith("xmine") => (4f, 2.4f),
            _ when n.StartsWith("xmsl") => (3f, 2f),
            _ => (Math.Clamp(e.SplashRadius * .3f, 1f, 8f), Math.Clamp(e.Life, .2f, 4f))
        };
        var wreck = blast.WreckSource is { } source ? new ObservedWreckBlast(source.Car, source.Generation, [source.Offset.X, source.Offset.Y, source.Offset.Z]) : null;
        ObserveEffect("explosion", e.File, blast.At, size, life, wreckBlast: wreck);
    }
}
