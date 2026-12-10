using System.Security.Cryptography;
using I76.Net.Hud;
using I76.Sim.Missions;
using I76.Sim.Vehicles;

namespace I76.Server;

// What the server reports on its control channel (docs/server-control.md): read-only snapshots for a supervisor, written as
// JSON. Not part of the wire protocol or the simulation state. A field a server cannot fill is left out (null), never zero.
public sealed record ObservedModel(string Definition, byte[]? Config, byte[]? Paint = null, bool Wreck = false);
public sealed record ObservedWeapon(string Name, int Ammo, int Hp, int MaxHp, bool Firing, string? Mount = null, string? File = null, int? TotalAmmo = null, uint? Slot = null, long? Shots = null, long? Hits = null);
public sealed record PortraitShape(int Levels, int Blown, int MissingWheels, int MissingWeapons)
{
    public int Level(int zone) => (Levels >> (2 * zone)) & 3;
    public string Key(string model) => $"{model}:{Levels}:{Blown}:{MissingWheels}:{MissingWeapons}";
    public static PortraitShape Of(Vehicle car)
    {
        int levels = 0, blown = 0, wheels = 0, weapons = 0;
        if (car.Health is { } h)
        {
            for (int z = 0; z < 5; z++) levels |= Math.Clamp(h.ZoneLevel(z), 0, 3) << (2 * z);
            for (int i = 0; i < 6; i++)
            {
                if (car.WheelAt(i)?.Blown == true) blown |= 1 << i;
                if (h.Slots[i]?.Detached == true) wheels |= 1 << i;
            }
            foreach (var part in h.Slots.OfType<I76.Sim.Damage.WeaponPart>())
                if (part.Detached) weapons |= 1 << (int)part.Weapon.Hardpoint.Id;
        }
        return new(levels, blown, wheels, weapons);
    }
}
public sealed record ObservedWheel(int Slot, float Steer, float Roll, float Travel, float Radius);
public sealed record ObservedTurret(uint Slot, float Yaw, float Pitch);
public sealed record ObservedFlame(uint Slot, int Style, int Hit, byte[] Rings);
public sealed record ObservedAnimation(ObservedWheel[] Wheels, bool RotorRunning, bool Lights = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] List<ObservedTurret>? Turrets = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int Smoke = 0,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float[]? TyreContacts = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] List<ObservedFlame>? Flames = null,
    // Native brake switch and failed lamp circuits; omit the common all-clear state.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] byte LampFlags = 0,
    // What the game's wheel animation follows (DriverTally.WheelSpeed): signed m/s, held while the car is in the air.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] float WheelSpeed = 0,
    // A car whose engine has stopped (VehicleFlags.EngineOn clear: stalled by damage or stopped by a script).
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool EngineOff = false,
    // Actual motion for the damage-smoke trail, in model X/Z (forward is -Z), m/s.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float[]? SmokeMotion = null);
public sealed record ObservedEffect(long Id, DateTime At, string Kind, string Definition, float[] Position, float Size, float Life, int? Actor = null, string? Weapon = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float[]? Strike = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float[]? Muzzle = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Sound = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedWreckBlast? WreckBlast = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedMountFire? MountFire = null);
public sealed record ObservedMountFire(uint Slot, int Generation, uint Tick, bool Rapid);
public sealed record ObservedWreckBlast(int Car, int Generation, float[] Offset);
public sealed record ObservedContact(long Id, DateTime At, int Attacker, int Victim, string Kind, float[] Position);
public sealed record ObservedKill(DateTime At, string Text, string? Killer, string? Victim,
    string? KillerColour = null, string? VictimColour = null, int More = 0);
public sealed record ObservedServerMessage(long Id, DateTime At, string Text, string? Sender = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? SenderColour = null);
public sealed record ObservedObjective(int Number, string Text, string State);
public sealed record ObservedRadio(string Name, double StartedMs, double ElapsedMs);
public sealed record ObservedMovie(string Name, DateTime Started, DateTime? SourceStarted = null);
// A co-op lobby chat line (LobbyChat); To is the lobby member a command reply went to alone.
public sealed record ObservedLobbyChat(string Name, string Text,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? To = null);
public sealed record ObservedLobby(int Max, int? Host, int AutoMin, string OwnCar, I76.Net.LobbyMember[] Members, ObservedLobbyChat[] Chat, bool HasHumans = false);
public sealed record ObservedCamera(float[] Eye, float[] PreviousEye, float[]? LookAt, float[]? PreviousLookAt, float[]? Basis);
public sealed record ObservedMission(ObservedObjective[] Objectives, string? Outcome, string? Explanation, string Checkpoints,
    ObservedRadio? Radio = null, ObservedLobby? Lobby = null, ObservedMovie? Movie = null, ObservedCamera? Camera = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Transition = null);
public sealed record ObservedMotor(string? Engine, bool Revable, string? Horn, string[] Tyres, string? LockTone = null, bool LockedOn = false);
// A spectator view's event overlays: what a driver triggered or is being warned of, each only while the game has it running.
// Nitro and Jammer are seconds left; Acquire the 4Get-U-Not's lock progress (0..1) while the shooter hears msllock1;
// LockTarget the car it holds (-1 for a structure) while the shooter hears msllock2; LockedOn the target's msllock3;
// LaunchWarning a radar-guided round (Dr. Radar's kind, the 4Get-U-Not's shot) still flying at a driver the
// game warned with clockon.wav.
public sealed record ObservedDriverLifecycle(DateTime At, bool Respawn,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool Regen = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Cause = null);
public sealed record ObservedIgnition(float Left, float Duration, bool Nitro, bool Oil);
public sealed record ObservedOverlay(
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float? Nitro = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float? Jammer = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool LaunchWarning = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float? Acquire = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? LockTarget = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool LockedOn = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedDriverLifecycle? Lifecycle = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTime? UprightAt = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTime? KillAt = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedIgnition? Ignition = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, DateTime>? Starts = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DateTime? FlagScoreAt = null);
public sealed record ObservedResources(long MemoryBytes, double CpuMilliseconds);
public sealed record ObservedDashWeapon(uint Slot, string Plate, int MountKind);
public sealed record ObservedSpecial(int Type, int Charges, int Condition, bool On, int? Hp = null, int? MaxHp = null, int? TotalCharges = null);
public sealed record ObservedCockpit(float Forward, float Right, float Track, float Wheelbase, float Mph, float Steer, int Drive,
    ObservedDashWeapon[] Weapons, ObservedSpecial?[] Specials, DateTime? Impact, bool RadarContact, int RadarRange, int? RadarTarget);
public sealed record ObservedRace(int Position, int Racers, int Lap, int? LapLimit, int Checkpoint, int Checkpoints);
public sealed record ObservedTeam(string Name, string Color);
public sealed record ObservedDriverCard(
    int? Pedal, bool Handbrake, bool Horn, int Selected, ObservedRace? Race, ObservedTeam? Team, ObservedTeam? Flag);
public sealed record ObservedCar(int Id, int Generation, string Name, string Kind, string Model, string Definition, int Team,
    double[] Position, float[] Rotation, float Speed, float Rpm, int Gear, bool Wreck, int Kills, int Deaths,
    int? Rtt, int[] Armour, int[] Chassis, byte[] Parts, byte Blown, ObservedWeapon[] Weapons, ObservedAnimation? Animation = null,
    int[]? ArmourMax = null, int[]? ChassisMax = null, string? VehicleTitle = null, int? RaceProgress = null, int DamageFrames = 0, ObservedMotor? Motor = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? TeamColour = null, int?[]? TireHealth = null, PortraitShape? Shape = null, ObservedCockpit? Cockpit = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedSpecial?[]? WreckSpecials = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedOverlay? Overlay = null,
    // Running counts of damaging hits per zone (front, left, right, rear, top or a helicopter's hull); see MeleeHost.StruckCounts.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int[]? Hits = null,
    // The roster's driving statistics, on the ten-a-second feed as well as the one-a-second roster.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedStats? Stats = null,
    // The car's own shots' first segments in its own frame (for a drawing of the car alone), packed relative to the capture tick.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] byte[]? LaunchFlights = null,
    // Raw HP in model wheel-slot order, including blown wheels. TireHealth is rounded and shows flats as zero.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int?[]? TireHitPoints = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int[]? ChassisHits = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedDriverCard? Card = null);
public sealed record ObservedStats(DrivingStats Match, DrivingStats Life, int? GunAccuracy);
public sealed record ObservedScenery(int Placement, string Variant, DateTime? ThrownAt = null, float[]? Velocity = null, bool Gone = false);
public sealed record ObservedDrop(int Index, int Id, float Age, float[] Rotation, int Owner);
public sealed record ObservedGate(int Placement, string Node, float[] Shift);
public sealed record Observation(DateTime At, int Round, string Arena, bool Lobby, bool Over, string? Outcome,
    uint Tick, double TickSeconds, double TickMs, long BytesSent, long BytesReceived,
    ObservedCar[] Cars, Dictionary<string, ObservedModel> Models, ObservedCar[]? Wrecks = null, ObservedEffect[]? Effects = null,
    ObservedMission? Mission = null, ObservedResources? Resources = null, ObservedContact[]? Contacts = null, float[]? Ordnance = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedServerMessage[]? ServerMessages = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedServerMessage[]? PlayerMessages = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? PlaylistLoading = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool VehicleTelemetryDisabled = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedScenery[]? Scenery = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedDrop[]? Drops = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedGate[]? Gates = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] byte[]? TracerLead = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int[]? FlightIds = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float[]? FinishedFlights = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedKill[]? KillMessages = null,
    // The in-game console (SpectatorFeed). ServerMessages, PlayerMessages and KillMessages, its forerunners, are left out by
    // this server; readers of older samples still have them.
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservedFeed? Feed = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ObservationDelta? Delta = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int[]? FlagCarriers = null);

public static class ObservationCapture
{
    // Only current carriers rank. The pickup sequence orders them newest first.
    public static int? FlagCarrierSortOrder(CtfGame? ctf, MeleePlayer player, int lastPickup) =>
        ctf?.Carried(player) is not null ? -lastPickup : null;

    public static Dictionary<MeleePlayer, ObservedRace> RaceCards(MeleeGame game)
    {
        var field = game.Players.Select(p => (Player: p, Race: game.RaceOf(p)))
            .Where(p => p.Race?.HasCheckpoints == true)
            .Select(p => (p.Player, Race: p.Race!, Distance: System.Numerics.Vector3.DistanceSquared(
                p.Player.Car.Pos.ToVector3(), p.Race!.Route(1, out _)[0].ToVector3())))
            .OrderByDescending(p => p.Race.Laps).ThenByDescending(p => p.Race.Current).ThenBy(p => p.Distance).ToArray();
        int? limit = game.Rules.ResolvedGoal == MeleeGoal.Laps && game.Rules.ResolvedValue > 0 ? game.Rules.ResolvedValue : null;
        var cards = new Dictionary<MeleePlayer, ObservedRace>(field.Length);
        for (int i = 0; i < field.Length; i++)
        {
            var (player, race, _) = field[i];
            int lap = limit is int max ? Math.Min(race.Laps + 1, max) : race.Laps + 1;
            cards[player] = new(i + 1, field.Length, lap, limit, race.Current + 1, race.Count);
        }
        return cards;
    }

    private static ObservedTeam? TeamCard(MeleeKind kind, int team) =>
        HudTeamColours.Hex(kind, team) is { } color ? new(MeleeGame.TeamName(kind, team), color) : null;

    private static ObservedDriverCard DriverCard(Vehicle v, bool wreck, ObservedRace? race, ObservedTeam? team, ObservedTeam? flag)
    {
        bool alive = !wreck && !I76.Sim.Weapons.Combat.IsDead(v);
        int selected = 0;
        if (alive && v.Armory is { } rack)
            for (int i = 0; i < rack.Weapons.Count; i++)
                if (i == rack.Selected || rack.Group.Contains(i))
                    selected |= 1 << (int)rack.Weapons[i].Hardpoint.Id;
        bool pedals = alive && !v.IsHeli && !v.IsEmplacement;
        return new(pedals ? (int)MathF.Round(Math.Clamp(v.Throttle, -1f, 1f) * 100) : null,
            pedals && v.Handbrake != 0, alive && (v.Flags & VehicleFlags.Honking) != 0, selected, race, team, flag);
    }

    public static ObservedResources ProcessResources()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return new(process.WorkingSet64, process.TotalProcessorTime.TotalMilliseconds);
    }
    public static Observation Capture(NetMeleeServer server, ObservedResources? resources = null)
    {
        // OS accounting need not hold the network/simulation lock.
        resources ??= ProcessResources();
        return server.Invoke(h =>
        {
            var models = new Dictionary<string, ObservedModel>();
            var cars = new List<ObservedCar>();
            var rules = h.Mode.Rules;
            bool telemetry = h.Options.VehicleTelemetry;
            var game = (h.Mode as MeleeMode)?.Game;
            var raceCards = telemetry && game?.Rules.Kind == MeleeKind.Race ? RaceCards(game) : null;
            var launches = telemetry ? h.PortraitFlights() : null;
            var seats = telemetry ? h.Seats.DistinctBy(s => s.Actor.Car).ToDictionary(s => s.Actor.Car) : [];
            var bots = telemetry ? h.Bots.DistinctBy(b => b.Player.Car).ToDictionary(b => b.Player.Car) : [];
            var flames = telemetry ? CaptureFlames(h.Setup.Combat) : [];
            foreach (var v in telemetry ? h.Session.World.Vehicles : Enumerable.Empty<Vehicle>())
            {
                seats.TryGetValue(v, out var seat);
                bots.TryGetValue(v, out var bot);
                string definition = v.Definition ?? seat?.Actor.CarFile ?? bot?.Player.CarFile ?? "";
                if (definition.Length == 0) continue;
                var (model, asset, paint, wreck) = Appearance(h, v, definition);
                var shape = PortraitShape.Of(v);
                models.TryAdd(model, new(definition, asset?.Config, paint, wreck));
                var state = I76.Net.CarState.Capture(v);
                // only a melee seat has a melee player (a co-op seat is never read as one)
                var player = seat?.Actor is MeleeActor melee ? melee.Player : bot?.Player;
                var race = player is null ? null : h.Game.RaceOf(player);
                int damageFrames = 0;
                if (!wreck && v.Health is { } health)
                    for (int zone = 0; zone < 5; zone++) damageFrames |= I76.Formats.Assembly.DamageTextures.Frame(health.ZoneLevel(zone)) << (2 * zone);
                int smoke = wreck ? 0 : (v.Health?.SmokeStage() ?? -1) + 1;
                int team = seat?.Actor.Team ?? bot?.Player.Team ?? -1;
                cars.Add(new(v.NetId, v.NetGeneration, seat?.Name ?? bot?.Name ?? definition,
                    seat is not null ? "human" : bot is not null ? "bot" : "mission AI",
                    model, definition, team,
                    [v.Pos.X, v.Pos.Y, v.Pos.Z],
                    [v.Rot.Right.X, v.Rot.Right.Y, v.Rot.Right.Z, v.Rot.Up.X, v.Rot.Up.Y, v.Rot.Up.Z, v.Rot.Forward.X, v.Rot.Forward.Y, v.Rot.Forward.Z],
                    v.Speed, v.Engine.Rpm, v.Engine.Gear, wreck,
                    seat?.Tally.Kills ?? bot?.Tally.Kills ?? 0, seat?.Tally.Deaths ?? bot?.Tally.Deaths ?? 0, seat?.Rtt,
                    state.Zones.Take(5).ToArray(), state.Zones.Skip(5).ToArray(), state.Parts, state.Blown,
                    h.WeaponRack(v, definition),
                    new(Enumerable.Range(0, 6).Where(i => v.WheelAt(i) is not null).Select(i => { var w = v.WheelAt(i)!; return new ObservedWheel(i, w.SteerAngle, i is 2 or 3 ? v.FrontRight.Spin : w.Spin, w.Travel, Math.Max(.05f, w.Radius)); }).ToArray(),
                        !wreck && v.IsHeli && ((uint)v.Flags & (0x80 | (uint)VehicleFlags.Dead)) == 0,
                        !wreck && (v.Flags & VehicleFlags.Lights) != 0, !wreck && state.Turrets.Count != 0 ? CaptureTurrets(v.Armory!) : null,
                        smoke, Skids(v), flames.GetValueOrDefault(v),
                        (byte)((v.Throttle < -.2f ? 1 : 0) | (v.Health?.ZoneRatio(0) < .5f ? 2 : 0) | (v.Health?.ZoneRatio(3) < .5f ? 4 : 0)),
                        wreck ? 0 : (seat?.Tally ?? bot?.Tally)?.WheelSpeed ?? v.Speed * (System.Numerics.Vector3.Dot(v.Rot.Forward, v.Vel) < 0 ? -1 : 1),
                        !wreck && !v.IsHeli && !v.IsEmplacement && (v.Flags & (VehicleFlags.EngineOn | VehicleFlags.Dead)) == 0,
                        smoke > 0 && (seat is not null || bot is not null) ?
                        [MathF.Round(System.Numerics.Vector3.Dot(v.Vel, v.Rot.Right), 1),
                         MathF.Round(-System.Numerics.Vector3.Dot(v.Vel, v.Rot.Forward), 1)] : null),
                    v.Heli is { } heli ? [heli.MaxHp] : v.Health?.ArmourMax.ToArray(),
                    v.Heli is null ? v.Health?.ChassisMax.ToArray() : null,
                    asset?.Title, race is null ? null : race.Laps * (race.Count + 1) + race.Current, damageFrames, h.ObserveMotor(v, wreck),
                    rules.TeamPlay ? I76.Net.Hud.HudTeamColours.Hex(rules.Kind, team) : null, h.TireConditions(v), shape, wreck ? null : h.CockpitReading(v), wreck ? MeleeHost.SpecialRack(v) : null,
                    h.ObserveOverlay(v, wreck), h.StruckCounts(v, wreck), h.DriverStats(v, seat?.Tally ?? bot?.Tally),
                    seat is null && bot is null ? null : launches?.GetValueOrDefault((v.NetId, v.NetGeneration))?.WrittenSpan.ToArray(),
                    wreck ? null : MeleeHost.TireHitPoints(v), wreck ? null : h.ChassisHitCounts(v),
                    seat is null && bot is null ? null : DriverCard(v, wreck,
                        player is null ? null : raceCards?.GetValueOrDefault(player),
                        rules.TeamPlay ? TeamCard(rules.Kind, team) : null,
                        player is not null && game?.Ctf?.Carried(player) is { } flag ? TeamCard(MeleeKind.Ctf, flag.Team) : null)));
            }
            ObservedMission? mission = null;
            if (h.Mode is CoopMode coop && h.Setup.Script?.Host is { } script)
            {
                var objectives = script.Objectives;
                string? explanation = null;
                if (coop.Ended && script.End is { Success: false } end && end.FailMessage >= 0 && end.FailMessage < objectives.Text.Failures.Count)
                    explanation = objectives.Text.Failures[end.FailMessage];
                static float[] Point(System.Numerics.Vector3 p) => [p.X, p.Y, p.Z];
                var v = script.View;
                var lobby = server.ObserveLobby();
                if (!telemetry && lobby != null) lobby = lobby with { OwnCar = "", Members = lobby.Members.Select(m => m with { Car = "" }).ToArray() };
                mission = new(objectives.Flags.Select((flags, i) => new ObservedObjective(i + 1,
                    (flags & 1) != 0 ? "Hidden objective" : objectives.Text.Objectives[i].Text,
                    I76.Sim.Missions.Objectives.Describe(flags))).ToArray(), coop.Outcome, explanation,
                    "Co-op has no single-player save checkpoints; objective milestones are tracked.",
                    script.Cb.Current is { } line ? new(line.Name, line.StartedMs, script.Cb.NowMs - line.StartedMs) : null,
                    lobby, coop.SpectatorMovie, telemetry && v.Active && !v.Personal ? new(Point(v.Eye), Point(v.PrevEye),
                        v.LookAt is { } at ? Point(at) : null, v.PrevLookAt is { } prev ? Point(prev) : null, v.Basis?.ToEngine()) : null,
                    server.InLobby ? null : coop.SpectatorTransition);
            }
            byte[]? tracerLead = null;
            int[]? flightIds = null;
            var marks = telemetry ? CombatMarks(h.Setup.Combat, false, out tracerLead, out flightIds) : null;
            var flagCarriers = telemetry && game?.Ctf is { } ctf
                ? ctf.Flags.Select(f => f.Carrier?.Car).OfType<Vehicle>()
                    .OrderByDescending(car => seats.GetValueOrDefault(car)?.Tally.LastFlagPickup ??
                        bots.GetValueOrDefault(car)?.Tally.LastFlagPickup ?? 0)
                    .Select(car => car.NetId).ToArray()
                : null;
            return new Observation(DateTime.UtcNow, server.Round, h.Arena, server.InLobby, h.Over,
                (h.Mode as CoopMode)?.Outcome, h.Tick, h.Session.TickSeconds, server.TickMs, server.BytesSent,
                server.BytesReceived, cars.ToArray(), models, Effects: telemetry ? h.ObservationEffects() : null, Mission: mission,
                Resources: resources, Contacts: telemetry ? h.ObservationContacts() : null, Ordnance: marks,
                PlaylistLoading: h.Options.Rounds && h.Mode is MeleeMode ? h.Over : null, VehicleTelemetryDisabled: !telemetry,
                Scenery: telemetry ? h.ScenerySnapshot : null, Drops: telemetry ? DropPoses(h.Setup.Combat) : null, Gates: telemetry ? GateShifts(h) : null,
                TracerLead: tracerLead, FlightIds: flightIds, FinishedFlights: telemetry ? h.TakeFinishedFlights() : null, Feed: server.ObserveFeed(),
                FlagCarriers: flagCarriers);
        });
    }
    private static float[]? Skids(Vehicle v)
    {
        if (v.IsHeli || v.IsEmplacement || (v.Flags & (VehicleFlags.Sliding | VehicleFlags.Airborne | VehicleFlags.Dead)) != VehicleFlags.Sliding) return null;
        List<float> contacts = [];
        for (int slot = 4; slot <= 5; slot++)
        {
            var wheel = v.WheelAt(slot);
            if (wheel is null || wheel.AtLimit) continue;
            var p = v.Pos.ToVector3() + v.Rot.Right * wheel.Offset.X + v.Rot.Forward * wheel.Offset.Z + v.Rot.Up * wheel.Mount.Y;
            contacts.AddRange([slot, p.X, wheel.Ground, p.Z]);
        }
        return contacts.Count == 0 ? null : contacts.ToArray();
    }
    private static List<ObservedTurret> CaptureTurrets(I76.Sim.Weapons.Armory armory)
    {
        var aims = new List<ObservedTurret>();
        foreach (var w in armory.LoadOrder)
            if (w.Style == 3) aims.Add(new(w.Hardpoint.Id, w.AimYaw, w.AimPitch));
        return aims;
    }
    private sealed record Asset(byte[] Config, string Hash, string? Title, bool FromAddon);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MeleeHost, Dictionary<string, Asset>> Assets = new();
    private static (string Key, Asset? Asset, byte[]? Paint, bool Wreck) Appearance(MeleeHost host, Vehicle v, string definition)
    {
        var asset = definition.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase) ? ModelAsset(host, definition) : null;
        var paint = v.Paint?.ToBytes();
        var key = asset?.Hash ?? definition;
        if (paint is { Length: > 0 }) key += "-" + Convert.ToHexString(paint).ToLowerInvariant();
        bool wreck = v.Wreck || ((v.Flags & VehicleFlags.Dead) != 0 && ((uint)v.Flags & 0x4000) == 0);
        return (wreck ? key + "-wreck" : key, asset, paint, wreck);
    }
    internal static string PortraitKey(MeleeHost host, Vehicle v, string definition) => PortraitShape.Of(v).Key(Appearance(host, v, definition).Key);
    private static Asset? ModelAsset(MeleeHost host, string file)
    {
        var source = host.Vfs.Locate(file); if (source is null) return null;
        var cache = Assets.GetOrCreateValue(host);
        if (cache.TryGetValue(file, out var asset) && source switch
        {
            I76.Formats.Vfs.AssetSource.Memory m => ReferenceEquals(m.Data, asset.Config),
            I76.Formats.Vfs.AssetSource.Zfs or I76.Formats.Vfs.AssetSource.Pak => !asset.FromAddon,
            _ => false
        }) return asset;
        var config = host.Vfs.Read(source);
        var title = I76.Formats.Shell.CarNames.BodyOf(config) is { } body ? I76.Formats.Shell.CarNames.Of(host.Vfs, body) : null;
        if (cache.Count >= 512) cache.Clear();
        return cache[file] = new(config, Convert.ToHexString(SHA256.HashData(config)).ToLowerInvariant(), title, source is I76.Formats.Vfs.AssetSource.Memory);
    }

    // Seven numbers per mark. Reserve room for streams even in a field full of oil.
    private static Dictionary<Vehicle, List<ObservedFlame>> CaptureFlames(I76.Sim.Weapons.Combat combat)
    {
        Dictionary<Vehicle, List<ObservedFlame>> result = [];
        for (int n = 0; n < Math.Min(32, combat.Flames.Count); n++)
        {
            var f = combat.Flames[n];
            if (!f.Built || f.Count < 2 || f.Weapon?.Hardpoint is not { } hp) continue;
            // Signed centimetres, little endian, in the pose that built the flame.
            // Even the heavy hose's full chain takes only 342 bytes before base64.
            var bytes = new byte[f.Count * 18]; int offset = 0;
            void Pack(float value)
            {
                System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset), (short)Math.Clamp(MathF.Round(value * 100), short.MinValue, short.MaxValue));
                offset += 2;
            }
            for (int i = 0; i < f.Count * 3; i++)
            {
                var p = f.OwnerRot.ToLocal(f.Cross[i] - f.OwnerPos);
                Pack(p.X); Pack(p.Y); Pack(p.Z);
            }
            if (!result.TryGetValue(f.Owner, out var streams)) result.Add(f.Owner, streams = []);
            streams.Add(new(hp.Id, f.Style, f.FirstHit, bytes));
        }
        return result;
    }
    private static ObservedGate[]? GateShifts(MeleeHost h)
    {
        List<ObservedGate>? gates = null;
        foreach (var o in h.Setup.Statics.Gated)
            if (h.Setup.PlacementOf.TryGetValue(o, out var p))
                foreach (var n in o.Nodes)
                    if (n.Gate is { X: not 0 } gate)
                    {
                        var d = gate.Shift;
                        (gates ??= []).Add(new(p.MapIndex, n.Name, [d.X, d.Y, -d.Z]));
                    }
        return gates?.ToArray();
    }
    private static ObservedDrop[]? DropPoses(I76.Sim.Weapons.Combat combat)
    {
        List<ObservedDrop>? drops = null;
        int start = Math.Max(0, combat.Rounds.Count - 96);
        for (int i = start; i < combat.Rounds.Count; i++)
        {
            var r = combat.Rounds[i];
            if (r.Kind is 12 or 14 or 15 or 16 or 17 or 19)
                (drops ??= []).Add(new(i - start, r.NetId, r.Age, r.Rot.ToEngine(), r.Shooter.NetId));
        }
        return drops?.ToArray();
    }
    internal static uint MarkTag(I76.Sim.Weapons.Round r) =>
        r.Kind == 1 && r.Ord?.Tracer is > 0 and <= 255 ? 256 + r.Ord.Tracer : r.Kind;
    public static float[] CombatMarks(I76.Sim.Weapons.Combat combat, bool includeFlames = true) => CombatMarks(combat, includeFlames, out _, out _);
    private static float[] CombatMarks(I76.Sim.Weapons.Combat combat, bool includeFlames, out byte[]? tracerLead, out int[]? flightIds)
    {
        tracerLead = null; flightIds = null;
        int rounds = Math.Min(96, combat.Rounds.Count), flames = includeFlames ? Math.Min(32, combat.Flames.Count) : 0;
        if (rounds + flames == 0) return [];
        var data = new float[(rounds + flames) * 7]; int i = 0;
        void Mark(float kind, System.Numerics.Vector3 a, System.Numerics.Vector3 b)
        {
            data[i++] = kind;
            data[i++] = a.X; data[i++] = a.Y; data[i++] = a.Z;
            data[i++] = b.X; data[i++] = b.Y; data[i++] = b.Z;
        }
        for (int n = combat.Rounds.Count - rounds; n < combat.Rounds.Count; n++)
        {
            var r = combat.Rounds[n];
            // Tagged MG mark: carries ORDF's ACT palette entry in the existing kind slot.
            uint kind = MarkTag(r);
            if (!r.Settled && r.NetId != 0 && I76.Sim.Weapons.Combat.TracksDirectHits(r.Kind))
                (flightIds ??= new int[rounds])[i / 7] = I76.Sim.Session.NetIds.SerialOf(r.NetId);
            if (r.Kind == 22 && r.Settled) kind = 23; // Nitro chemical shell becomes a stationary gas emitter.
            if (r.Kind is 1 or 2 or 3 or 4 or 5 or 6 or 7 or 8 or 18 or 20 or 22 && r.Travelled > 0)
            {
                // Only the first 10 m before this step can contribute to a visible tail.
                var prior = r.Travelled - System.Numerics.Vector3.Distance(r.PrevPos, r.Pos);
                if (prior >= .04f) (tracerLead ??= new byte[rounds])[i / 7] = (byte)(Math.Min(prior, 10f) * 25);
            }
            Mark(kind, r.Age > 0 ? r.PrevPos : r.Pos, r.Pos);
        }
        static System.Numerics.Vector3 Centre(I76.Sim.Weapons.Flame f, int ring)
        {
            int j = ring * 3; return (f.Cross[j] + f.Cross[j + 1] + f.Cross[j + 2]) / 3;
        }
        for (int n = 0; n < flames; n++) { var f = combat.Flames[n]; if (f.Built && f.Count >= 2) Mark(-1, Centre(f, 0), Centre(f, f.Count - 1)); }
        if (i < data.Length) Array.Resize(ref data, i);
        return data;
    }
}
