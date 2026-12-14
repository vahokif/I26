using Godot;
using I76.Formats.Assembly;
using I76.Sim.Damage;
using I76.Sim.Sound;

namespace I76.Game.Sim;

/// <summary>
/// What damage looks and sounds like: body parts take their damaged
/// conditions zone by zone (front BDYF/HLGT, rear BDYB/TLGT, sides BDYM,
/// top BDYT; DamageTextures.Condition of the zone's level, a dead car the worst
/// there is) and the zone's face slots their damage textures (DamageTextures.Frame), destroyed
/// structures turn into their 'A' parts or vanish, flung wheels tumble as debris
/// (Godot physics, visual only); knocked-off signs, the pieces a destroyed node
/// breaks into (its SCHK list) and the CHUNK1/CHUNK2 debris fly as the original's
/// thrown pieces (ThrownPiece); tyres pop, cars explode.
/// </summary>
public partial class DamageView : Node3D
{
    public required DamageModel Damage { get; init; }
    public required Func<System.Numerics.Vector3> Origin { get; init; }
    public required World.MissionBuilder Builder { get; init; }
    public required Dictionary<I76.Sim.Vehicles.Vehicle, CarNode> Cars { get; init; }
    public required Dictionary<I76.Sim.Collision.StaticObject, Placement> PlacementOf { get; init; }
    /// <summary>A line object's root: its links' placements, node k the k-th (MissionSetup.LinksOf).</summary>
    public IReadOnlyDictionary<I76.Sim.Collision.StaticObject, IReadOnlyList<Placement>> LinksOf { get; init; } = new Dictionary<I76.Sim.Collision.StaticObject, IReadOnlyList<Placement>>();
    public Assets.AudioBank? Audio { get; init; }
    public I76.Sim.Terrain.IGround? Ground { get; init; }
    private readonly List<(RigidBody3D Body, double Until)> _debris = [];
    /// <summary>Loose pieces, each flown by its ThrownPiece: placements thrown whole (a knocked-off sign, named and logged), a destroyed node's pieces and the CHUNK debris.</summary>
    private readonly List<(Node3D Node, ThrownPiece Piece, string? Name)> _thrown = [];
    private readonly DebrisTable _debrisTable = new();
    private readonly HashSet<ThrownPiece> _rested = [];
    /// <summary>The modern look's fire on each burning wreck (WreckFire), until it has burnt out or the car is renewed.</summary>
    private readonly Dictionary<CarNode, WreckFire> _fires = [];

    /// <summary>The mission's light for the wrecks' smoke, as CombatView's: 1 by day, lower at night.</summary>
    private float SceneLight => Mathf.Clamp(Builder.Light.Intensity * 1.5f, 0.25f, 1f);

    /// <summary>A wreck starts burning (the modern look; hidden in 1997's): flames, smoke, the charred body's glow.</summary>
    private void Burn(CarNode car, bool live = false, FireZone zones = FireZone.All)
    {
        if (_fires.Remove(car, out var old)) { old.Detach(); old.QueueFree(); }
        if (!WreckFire.Enabled) return;
        var f = new WreckFire { Car = car, SceneLight = SceneLight, Live = live, Zones = zones, Name = $"Fire_{car.Name}" };
        AddChild(f);
        _fires[car] = f;
        GD.Print(live ? $"fire: {car.Name} alight ({zones})" : $"wreck fire: {car.Name} burning");
    }

    // I76_FIRE_IGNITE (FireStage; docs/dev-hooks.md): cars set alight for a capture, drawing only
    private readonly List<FireStage> _stages = FireStage.Parse(System.Environment.GetEnvironmentVariable("I76_FIRE_IGNITE"));

    private void StagedFires()
    {
        for (int i = _stages.Count - 1; i >= 0; i--)
        {
            var st = _stages[i];
            if (_t < st.Seconds) continue;
            var player = Voice3D.PlayerCar?.Invoke() as CarNode;
            var car = st.Car == 0 ? player : Cars.Values.Where(c => c != player && IsInstanceValid(c) && c.IsInsideTree())
                .OrderBy(c => player is null ? 0f : c.GlobalPosition.DistanceSquaredTo(player.GlobalPosition)).ElementAtOrDefault(st.Car - 1);
            if (car is null || !IsInstanceValid(car) || !car.IsInsideTree()) continue;
            _stages.RemoveAt(i);
            if (st.Wreck) { car.SetWrecked(true); Rebuild(car); }
            Burn(car, live: !st.Wreck, zones: st.Zones);
        }
    }
    private double _t;
    private BoxMesh _chunk = null!;
    private StandardMaterial3D _chunkMat = null!;

    public override void _Ready()
    {
        _chunk = new BoxMesh { Size = new Vector3(0.35f, 0.2f, 0.5f) };
        _chunkMat = new StandardMaterial3D { AlbedoColor = new Color(0.18f, 0.16f, 0.15f) };
        AddChild(new SkidMarks { Cars = Cars, Origin = Origin, Ground = Ground, Builder = Builder, SceneLight = SceneLight, Name = "SkidMarks" });
        AddChild(new TyreDust { Cars = Cars, Origin = Origin, Ground = Ground, Builder = Builder, SceneLight = SceneLight, Name = "TyreDust" });
        AddChild(new SmokeLayer { Name = "SmokeLayer" });   // the modern look's smoke is drawn and composited there, capped
        SmokeLight.SetMission(Builder.Light, Builder.SkyAverage);   // the rebuilt smoke's light level by night
        AddChild(new DamageSmoke { Cars = Cars, Builder = Builder, Origin = Origin, SceneLight = SceneLight, Ground = Ground, Name = "DamageSmoke" });
        if (SmokeAudit.On) AddChild(new SmokeAudit { Origin = Origin, Name = "SmokeAudit" });
    }

    private Vector3 G(System.Numerics.Vector3 p) => Coords.ToGodot(p - Origin());

    private static readonly Dictionary<int, string[]> ZoneParts = new()
    {
        [0] = ["BDYF", "HLGT"], [1] = ["BDYM"], [2] = ["BDYM"], [3] = ["BDYB", "TLGT", "BLGT"], [4] = ["BDYT"],
    };

    /// <summary>A car made whole again (a melee's regen): every part's condition back to intact, the wheels unblown.</summary>
    public void Restore(CarNode car)
    {
        // a driver killed at the wheel (the .45, Nitro's chemical cloud) sounded the horn until the wreck timer's end: a
        // respawn or a regen pad before then is a fresh driver
        car.StopHorn();
        CancelLook(car);
        car.Conditions.Clear();
        System.Array.Clear(car.ZoneFrames);
        if (_fires.Remove(car, out var fire)) { fire.Detach(); fire.QueueFree(); GD.Print($"wreck fire: {car.Name} renewed, out"); }
        car.SetWrecked(false);
        // the intact car's meshes, as the first of its kind was made (a respawn was 50 to 200 ms of assembling them again)
        if (System.Environment.GetEnvironmentVariable("I76_CAR_CONDITION") is null && car.Definition is { } def && !IsHeli(car)
            && Builder.CarParts.Get(def) is { Wheels: { } wheels } parts)
        {
            car.SetBody(parts.Body);
            car.RefreshHood();
            car.SetLamps(parts.Lamps);
            foreach (var (slot, mesh, _) in wheels) car.SetWheelMesh(slot, mesh, false);
            return;
        }
        Rebuild(car);
        if (Builder.Assembler!.Assemble(car.Definition) is { } m)
            for (int slot = 0; slot < 6; slot++) car.SetWheelMesh(slot, Builder.Meshes!.BuildWheel(m, slot, blown: false), false);
    }

    /// <summary>
    /// After a restore (a checkpoint's retry, docs/savestate.md): every car's and structure's look from the simulation's state,
    /// quietly. The zones' damage levels, a wreck burnt out (burning still while its death timer runs), a driver slumped on the
    /// horn, the pieces a dying car threw off, an emplacement's gun gone, a stopped engine; each destroyed structure's 'A' parts.
    /// The tyres follow Wheel.Blown each frame anyway.
    /// </summary>
    public void Resync()
    {
        foreach (var (v, car) in Cars) Resync(v, car);
        foreach (var o in PlacementOf.Keys)
            if (o.Destroyed || o.Thrown || o.Nodes.Any(n => n.Destroyed)) Destroy(o, quiet: true);
    }

    private void Resync(I76.Sim.Vehicles.Vehicle v, CarNode car)
    {
        uint f = (uint)v.Flags;
        bool dead = (f & (uint)I76.Sim.Vehicles.VehicleFlags.Dead) != 0, slumped = dead && (f & 0x4000) != 0, dying = (f & 0x8000) != 0;
        bool changed = false;
        if (v.Health is { } h && !(dead && !slumped))
            for (int z = 0; z < 5; z++)
                changed |= ShowZone(car, z, h.ZoneLevel(z));
        if (dead && !slumped)
        {
            car.SetWrecked(true);
            changed = true;
            if (dying) Burn(car);
            if (v.IsEmplacement) car.HideWeapon(0);
        }
        if (slumped && dying && I76.Sim.Vehicles.VehicleFactory.HornSound(Builder.Vfs, v.EngineNumber) is { } horn) car.StartHorn(Audio?.Get(horn, loop: true));
        if (changed) Rebuild(car);
        // the loop as the restored state has it: a car brought back to life or woken since the node last ran has its loop again
        if (EngineSoundPitch.LoopRuns(f, v.IsEmplacement, v.IsHeli)) car.RestartEngine();
        else car.StopEngine();
        if (v.Health is { } d)
            for (int slot = 0; slot < d.Slots.Length; slot++)
                if (d.Slots[slot] is { Detached: true })
                {
                    if (slot < 6) car.FlingWheel(slot);
                    else if (slot is >= 10 and <= 16) car.FlingWeapon(slot - 10);
                }
    }

    /// <summary>
    /// A zone at <paramref name="level"/> (0..3): its parts' shape and its slots' texture,
    /// never back toward whole; whether either changed.
    /// </summary>
    private static bool ShowZone(CarNode car, int zone, int level)
    {
        bool changed = false;
        char want = DamageTextures.Condition(level);
        foreach (var part in ZoneParts[zone])
            if (car.Conditions.GetValueOrDefault(part, '1') < want) { car.Conditions[part] = want; changed = true; }
        int frame = DamageTextures.Frame(System.Math.Min(level, 3));
        if (car.ZoneFrames[zone] < frame) { car.ZoneFrames[zone] = frame; changed = true; }
        return changed;
    }

    /// <summary>
    /// Builds a car's wreck once, unseen, at the mission's start (behind the loading card), and the fire's shared materials: the
    /// first death of a game cost 160 ms to assemble and build the wreck and 60 ms to start its fire (a second one 40 and 1), so
    /// a car that fell to its death froze the game for a quarter of a second as the explosion went up.
    /// </summary>
    public void Prewarm(CarNode car)
    {
        if (!IsHeli(car)) PrewarmWrecks([car.Definition], car.Modern);
        if (WreckFire.Enabled) WreckFire.Shared.Init();
    }

    /// <summary>
    /// The wrecks' and the tyres' meshes, made once a kind of car: a view's own, or one made ahead of it on another thread (a mission
    /// building under its briefing: <see cref="Prewarm"/> there, nothing of it reachable from the main thread until the view takes it).
    /// </summary>
    public sealed class WreckMeshes(World.MissionBuilder builder)
    {
        private readonly Dictionary<(string, int, bool), ArrayMesh?> _tyres = new();
        /// <summary>A model's burnt look (its body and lamp meshes), made once: the key is the car's kind and the parts the wreck keeps.</summary>
        private readonly Dictionary<string, (ArrayMesh? Body, CarNode.LampMeshes Lamps)> _wrecks = new();
        private readonly HashSet<(string, bool)> _prewarmed = [];

        /// <summary>A wheel's mesh, whole or blown, made once per kind of car: a dying car's tyres go flat in the frame of its death (7 ms for the first, 4 for each after).</summary>
        public ArrayMesh? TyreMesh(string def, int slot, bool blown, ref AssembledModel? model)
        {
            if (_tyres.TryGetValue((def, slot, blown), out var mesh)) return mesh;
            mesh = (model ??= builder.Assembler!.Assemble(def)) is { } am ? builder.Meshes!.BuildWheel(am, slot, blown) : null;
            return _tyres[(def, slot, blown)] = mesh;
        }

        /// <param name="pre">the wreck's pure geometry, made ahead on a worker thread (<see cref="LookGeometry.Look"/>), or null</param>
        public (ArrayMesh? Body, CarNode.LampMeshes Lamps) WreckLook(string def, bool modern, AssembledModel m, LookGeometry.Look? pre = null)
        {
            string key = def + "|" + modern + "|" + string.Join(',', m.Parts.Select(p => p.NodeName));
            if (_wrecks.TryGetValue(key, out var look)) return look;
            // the wreck's texture frames do not depend on the car (CarNode.TexFrame, wrecked), so every car of the kind shares them
            var body = builder.Meshes!.Build(m, wheels: false, include: CarNode.BodyParts(m), bothSides: modern,
                frameOf: t => DamageTextures.Zone(t) >= 0 ? (modern ? 2 : DamageTextures.WreckFrame) : 0, pairings: pre?.Body);
            var lamps = CarNode.BuildLamps(builder.Meshes, m, pre?.Intact ?? new ModelAssembler(builder.Vfs) { SkipParts = [] }.Assemble(def), pre?.Lamps);
            return _wrecks[key] = (body, lamps);
        }

        /// <summary>
        /// The burnt look of these kinds of car, made now: the first death of each kind cost 15 to 20 ms of assembling and building its
        /// wreck, a stall in the frame its explosion went up. The player's car and a melee's whole roster, behind the loading card.
        /// </summary>
        public void Prewarm(IEnumerable<string> defs, bool modern)
        {
            foreach (var def in defs.Distinct(System.StringComparer.OrdinalIgnoreCase))
            {
                if (!_prewarmed.Add((def.ToLowerInvariant(), modern))) continue;
                // as Rebuild will ask for it at the death of a car with nothing damaged before
                var asm = new ModelAssembler(builder.Vfs) { PartCondition = _ => '1', SkipParts = [], Wrecked = true, WreckShape = modern };
                try
                {
                    if (asm.Assemble(def) is { } m) WreckLook(def, modern, m);
                    AssembledModel? whole = null;
                    for (int slot = 0; slot < 6; slot++) TyreMesh(def, slot, true, ref whole);
                }
                catch (System.Exception e) { GD.Print($"wreck prewarm {def}: {e.Message}"); }
            }
        }
    }

    /// <summary>The wrecks' meshes made ahead (<see cref="WreckMeshes"/>), or null: the view makes its own.</summary>
    public WreckMeshes? Wrecks { get; init; }
    private WreckMeshes? _wreckMeshes;
    private WreckMeshes WreckCache => _wreckMeshes ??= Wrecks ?? new WreckMeshes(Builder);

    private ArrayMesh? TyreMesh(string def, int slot, bool blown, ref AssembledModel? model) => WreckCache.TyreMesh(def, slot, blown, ref model);

    public void PrewarmWrecks(IEnumerable<string> defs, bool modern) => WreckCache.Prewarm(defs, modern);

    /// <summary>
    /// A rehearsal of a death behind the loading card, on a stand-in for a car: burnt out and its fire lit, kept alive while the tree is paused so the
    /// renderer makes the wreck's and the fire's pipelines and the code that builds them has run once (the first death of a
    /// game cost half a second); <see cref="EndWarm"/> takes the fire and the debris away (the caller frees the stand-in).
    /// </summary>
    public void Warm(CarNode car)
    {
        if (IsHeli(car)) return;
        car.SetWrecked(true);
        Rebuild(car);
        Burn(car);
        if (_fires.TryGetValue(car, out var f)) f.ProcessMode = ProcessModeEnum.Always;
        // the smoke is drawn by a layer of its own (SmokeLayer), whose compositor compiles on the first puff it gets
        foreach (var n in new[] { "SmokeLayer", "DamageSmoke" }) if (GetNodeOrNull(n) is { } sn) sn.ProcessMode = ProcessModeEnum.Always;
        // the chunks a wreck throws off (a Standard material on a box)
        {
            _warmChunk = new MeshInstance3D { Mesh = _chunk, MaterialOverride = _chunkMat, Position = car.GlobalPosition };
            AddChild(_warmChunk);
            // and a piece thrown as a wheel or gun is (a copy of a node on a rigid body, the first of which costs the physics server a setup)
            int before = _debris.Count;
            ThrowPiece(_warmChunk, System.Numerics.Vector3.Zero);
            _warmDebris = _debris.Count > before ? _debris[^1].Body : null;
        }
    }

    /// <summary>
    /// A stand-in for a kind of car shown at each damage level and then burnt out, without its fire (the fire's materials are the
    /// same for every car, rehearsed once by <see cref="WarmSteps"/>): the damaged zones' textures and the wreck's materials are made
    /// as the kind's first hits and first death would make them. The first car of a kind other than the player's to die cost 15
    /// pipelines and 38 ms in the damage view, its first hits up to 20 ms each.
    /// </summary>
    public IEnumerable<object?> WarmLooksSteps(CarNode car, bool wreck)
    {
        if (IsHeli(car)) yield break;
        DamageSmoke.Current?.Prepare(car);
        for (int level = 1; level <= 3; level++)
        {
            bool any = false;
            for (int z = 0; z < 5; z++) any |= ShowZone(car, z, level);
            if (any) Rebuild(car);
            yield return null;
        }
        if (!wreck) yield break;
        car.SetWrecked(true);
        Rebuild(car);
        yield return null;
    }

    /// <summary>
    /// Each kind of structure on the field that can be destroyed, its destroyed look made once behind the loading card and drawn
    /// at <paramref name="at"/> (under the loading card) as its first destruction would make it (the wreck's textures, materials and pipelines),
    /// and a piece of debris thrown: the first building a cluster bomb brought down cost 97 ms in the damage view.
    /// <see cref="EndWarmStructures"/> takes them away.
    /// </summary>
    public IEnumerable<object?> WarmStructuresSteps(Vector3 at)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (o, p) in PlacementOf)
        {
            if (o.Destroyed || p.Definition is not { } def || !seen.Add(def) || seen.Count > 32) continue;
            var m = o.Nodes.Count > 0 ? new ModelAssembler(Builder.Vfs) { DestroyedNode = _ => true }.Assemble(def) : new ModelAssembler(Builder.Vfs) { Destroyed = true }.Assemble(def);
            if (m is not { Parts.Count: > 0 } || Builder.Meshes!.Build(m) is not { } mesh) continue;
            var mi = new MeshInstance3D { Mesh = mesh, Position = at, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            AddChild(mi);
            _warmStructures.Add(mi);
            yield return null;
        }
        int before = _debris.Count, thrown = _thrown.Count;
        Throw(Coords.ToGame(at) + Origin(), System.Numerics.Vector3.Zero);
        for (int i = before; i < _debris.Count; i++) _warmStructures.Add(_debris[i].Body);
        _debris.RemoveRange(before, _debris.Count - before);
        for (int i = thrown; i < _thrown.Count; i++) _warmStructures.Add(_thrown[i].Node);
        _thrown.RemoveRange(thrown, _thrown.Count - thrown);
    }

    private readonly List<Node3D> _warmStructures = [];

    public void EndWarmStructures()
    {
        foreach (var n in _warmStructures) if (IsInstanceValid(n)) n.QueueFree();
        _warmStructures.Clear();
    }

    private MeshInstance3D? _warmChunk;
    private RigidBody3D? _warmDebris;

    public void EndWarm(CarNode car)
    {
        _warmChunk?.QueueFree();
        _warmChunk = null;
        if (_warmDebris is { } wd) { _debris.RemoveAll(d => d.Body == wd); wd.QueueFree(); _warmDebris = null; }
        foreach (var n in new[] { "SmokeLayer", "DamageSmoke" }) if (GetNodeOrNull(n) is { } sn) sn.ProcessMode = ProcessModeEnum.Inherit;
        if (_fires.Remove(car, out var fire)) { fire.Detach(); fire.QueueFree(); }
        DamageSmoke.Current?.Clear();
    }

    private static bool IsHeli(CarNode car) => car.Sim?.IsHeli == true;

    /// <summary>A car's look as its damage and death have it, made here and now (a hit in play goes through <see cref="RebuildLater"/>).</summary>
    public void Rebuild(CarNode car)
    {
        CancelLook(car);
        if (PrepareLook(Builder.Vfs, car.Definition, car.Conditions, car.Wrecked, car.Modern, pairs: false) is { } look) ApplyLook(car, look);
    }

    // ---- a hit's new look, its geometry made on a worker thread ----

    /// <summary>Each kind of car assembled intact, once (the lamps' supports), on any thread.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, AssembledModel?> _intact = new(StringComparer.OrdinalIgnoreCase);

    private LookGeometry.Look? PrepareLook(I76.Formats.Vfs.AssetVfs vfs, string def, IReadOnlyDictionary<string, char> conditions, bool wrecked, bool modern, bool pairs) =>
        LookGeometry.Prepare(vfs, def, conditions, wrecked, modern, d => _intact.GetOrAdd(d, k => new ModelAssembler(vfs) { SkipParts = [] }.Assemble(k)), pairs);

    private void ApplyLook(CarNode car, LookGeometry.Look look)
    {
        var m = look.Model;
        if (car.Wrecked)
        {
            var (body, lamps) = WreckCache.WreckLook(car.Definition, car.Modern, m, look);
            car.SetBody(body);
            car.RefreshHood();
            car.SetLamps(lamps);
            return;
        }
        // the modern wreck's shape (WreckShape) is open where its zones' damaged parts leave gaps: drawn from both sides, so its insides show
        car.SetBody(Builder.Meshes!.Build(m, wheels: false, include: CarNode.BodyParts(m), bothSides: car.Wrecked && car.Modern, frameOf: car.TexFrame, pairings: look.Body));
        car.RefreshHood();
        car.SetLamps(CarNode.BuildLamps(Builder.Meshes, m, look.Intact, look.Lamps));
    }

    /// <summary>I76_DAMAGE_LOOK=now: a hit's new look made in its own frame, as before (for timing).</summary>
    private static readonly bool LookNow = System.Environment.GetEnvironmentVariable("I76_DAMAGE_LOOK") == "now";

    private sealed record LookJob(int Want, System.Threading.Tasks.Task<LookGeometry.Look?> Prep);
    private readonly Dictionary<CarNode, LookJob> _lookJobs = [];
    /// <summary>The look each car waits for (a number that grows with each change), its fire lit when it comes (a death).</summary>
    private readonly Dictionary<CarNode, int> _lookWant = [];
    private readonly HashSet<CarNode> _burnWithLook = [], _lookStart = [];
    private int _lookSeq;

    /// <summary>
    /// A car's look after a hit or its death, made a frame or two later: its geometry on a worker thread (<see cref="LookGeometry.Look"/>), then
    /// its meshes here (<see cref="PumpLooks"/>), the same meshes <see cref="Rebuild"/> makes. A death's fire is lit with the burnt look
    /// (it is laid out over the wreck's bounds). A change while one is being made is made after it.
    /// </summary>
    private void RebuildLater(CarNode car, bool burn = false)
    {
        if (LookNow) { Rebuild(car); if (burn) Burn(car); return; }
        _lookWant[car] = ++_lookSeq;
        if (burn) _burnWithLook.Add(car);
        _lookStart.Add(car);
    }

    /// <summary>A look made here and now instead: what was waiting for one is dropped (its fire with it).</summary>
    private void CancelLook(CarNode car)
    {
        _lookWant.Remove(car);
        _burnWithLook.Remove(car);
        _lookStart.Remove(car);
    }

    private void StartLook(CarNode car)
    {
        var vfs = Builder.Vfs;
        string def = car.Definition;
        var conditions = new Dictionary<string, char>(car.Conditions, StringComparer.OrdinalIgnoreCase);
        bool wrecked = car.Wrecked, modern = car.Modern;
        _lookJobs[car] = new LookJob(_lookWant[car], System.Threading.Tasks.Task.Run(() => PrepareLook(vfs, def, conditions, wrecked, modern, pairs: true)));
    }

    /// <summary>The looks whose geometry is ready, built and shown; those asked for this frame, started.</summary>
    private void PumpLooks()
    {
        foreach (var car in _lookStart)
            if (!IsInstanceValid(car)) { _lookWant.Remove(car); _burnWithLook.Remove(car); }
            else if (!_lookJobs.ContainsKey(car) && _lookWant.ContainsKey(car)) StartLook(car);
        _lookStart.Clear();
        if (_lookJobs.Count == 0) return;
        List<CarNode>? done = null;
        foreach (var (car, job) in _lookJobs) if (job.Prep.IsCompleted) (done ??= []).Add(car);
        if (done is null) return;
        foreach (var car in done)
        {
            var job = _lookJobs[car];
            _lookJobs.Remove(car);
            // freed, or made here and now since (Rebuild)
            if (!IsInstanceValid(car) || !_lookWant.TryGetValue(car, out int want)) continue;
            if (want != job.Want) { StartLook(car); continue; }
            _lookWant.Remove(car);
            if (job.Prep.Exception is { } ex) GD.PrintErr($"damage look {car.Name}: {ex.InnerException?.Message ?? ex.Message}");
            var look = job.Prep.IsCompletedSuccessfully ? job.Prep.Result : null;
            // a look switch (F12) changes a wreck's shape: made again as it is now
            if (look is null || look.Wrecked != car.Wrecked || (look.Wrecked && look.Modern != car.Modern)) Rebuild(car);
            else ApplyLook(car, look);
            if (CombatView.FxLog) GD.Print($"fx: frame {Engine.GetProcessFrames()} jitted 0 LookShown {car.Name}");
            if (_burnWithLook.Remove(car)) Burn(car);
        }
    }

    /// <summary>
    /// A one-shot where it happened, heard as DirectSound3D heard it
    /// (Voice3D): min distance 10 for voices, 100 for sound
    /// event 7's vexplode.wav (flagged 0x200).
    /// </summary>
    private void Sound(string name, System.Numerics.Vector3 at, float minDistance = Ds3d.MinDistance)
    {
        if (Audio?.Get(name) is not { } s) return;
        var p = Voice3D.OneShot(s, name, Audio.Limits(name), minDistance);
        p.Position = G(at);
        AddChild(p);
        p.Start();
    }

    /// <summary>A one-shot riding on a car, its position followed every frame (Voice3D).</summary>
    private void SoundOn(Node3D car, string name)
    {
        if (Audio?.Get(name) is not { } s) return;
        var p = Voice3D.OneShot(s, name, Audio.Limits(name));
        car.AddChild(p);
        p.Start();
    }

    /// <summary>
    /// A piece of debris as the original throws it: CHUNK1 or CHUNK2 (chunk1.geo, chunk2.geo; the original picks by rand()'s
    /// low bit) standing square at <paramref name="at"/>, flown by <see cref="ThrownPiece"/> from <paramref name="vel"/> with the
    /// table's jitter and spin, for 15 s. A box without the data's geometry.
    /// </summary>
    private void Throw(System.Numerics.Vector3 at, System.Numerics.Vector3 vel)
    {
        if (ChunkMesh(GD.Randi() % 2 == 1 ? "CHUNK1" : "CHUNK2") is not { } chunk)
        {
            var body = new RigidBody3D { Position = G(at) + new Vector3(0, 0.8f, 0), LinearVelocity = Coords.ToGodot(vel), AngularVelocity = new Vector3(3, 5, 2) };
            body.AddChild(new MeshInstance3D { Mesh = _chunk, MaterialOverride = _chunkMat });
            body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(0.4f, 0.4f, 0.4f) } });
            AddChild(body);
            _debris.Add((body, _t + 6));
            return;
        }
        Fly(chunk.Mesh, at, I76.Sim.Math.Rows.Identity, chunk.Pivot, vel, null);
    }

    /// <summary>A piece flown by <see cref="ThrownPiece"/>: its mesh in its own frame, standing at <paramref name="origin"/> turned by <paramref name="rot"/>.</summary>
    private void Fly(Mesh mesh, System.Numerics.Vector3 origin, I76.Sim.Math.Rows rot, System.Numerics.Vector3 pivot, System.Numerics.Vector3 vel, string? name)
    {
        var piece = ThrownPiece.Throw(origin, rot, pivot, vel, _debrisTable);
        var node = new Node3D { Transform = new Transform3D(Coords.ToGodot(rot.ToEngine()), G(origin)) };
        node.AddChild(new MeshInstance3D { Mesh = mesh });
        // tumbling, its back turns to the camera as often as not: the modern look draws it from both sides (1997's culled, as the original)
        if (Builder.Materials is { Mode1997: false } mats) mats.ShowBothSides(node);
        AddChild(node);
        _thrown.Add((node, piece, name));
    }

    /// <summary>The meshes of loose pieces by geometry name (CHUNK1, a billboard's AOC1SGN1), each with the middle of its bounds; null when the data has none.</summary>
    private readonly Dictionary<string, (Mesh Mesh, System.Numerics.Vector3 Pivot)?> _pieceMeshes = new(StringComparer.OrdinalIgnoreCase);

    private (Mesh Mesh, System.Numerics.Vector3 Pivot)? ChunkMesh(string geo) => PieceMesh(geo, geo, null, centred: true);

    /// <summary>
    /// A loose piece's mesh: its .geo alone, in its own frame, textured as the structure it came from (<paramref name="definition"/>,
    /// <paramref name="objectCode"/>). <paramref name="centred"/>: it turns about the middle of its bounds (a CHUNK's, copied
    /// from its geometry); else about its own origin (an SCHK piece's bounds are centred there).
    /// </summary>
    private (Mesh Mesh, System.Numerics.Vector3 Pivot)? PieceMesh(string geo, string definition, string? objectCode, bool centred)
    {
        if (_pieceMeshes.TryGetValue(geo, out var known)) return known;
        (Mesh, System.Numerics.Vector3)? made = null;
        if (Builder.Vfs.TryRead(geo + ".geo") is { } bytes)
        {
            var model = new AssembledModel { Definition = definition, Kind = "sdf", ObjectCode = objectCode };
            model.Parts.Add(new ModelPart(geo, I76.Formats.Geo.GeoMesh.Parse(bytes), Affine.Identity));
            if (Builder.Meshes!.Build(model) is { } mesh)
                made = (mesh, centred ? Coords.ToGame(mesh.GetAabb().GetCenter()) : System.Numerics.Vector3.Zero);
        }
        _pieceMeshes[geo] = made;
        return made;
    }

    /// <summary>The SCHK pieces of each definition, by the node they belong to.</summary>
    private readonly Dictionary<string, ILookup<string, I76.Formats.Bwd2.ChunkPiece>> _schk = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The nodes of each structure whose pieces are gone (thrown, or dead before this view saw them).</summary>
    private readonly Dictionary<I76.Sim.Collision.StaticObject, HashSet<int>> _broken = [];

    /// <summary>
    /// The pieces of each node of <paramref name="o"/> that has died since the last call, thrown from where they stood on it
    /// (<see cref="ThrownPiece.PieceLaunch"/>: away from the node's origin). Quiet (a join, a restore): the dead nodes are only
    /// noted, nothing is thrown.
    /// </summary>
    private void BreakNodes(I76.Sim.Collision.StaticObject o, Placement p, bool quiet)
    {
        if (o.Nodes.Count == 0 || p.Definition is not { } def) return;
        if (!_broken.TryGetValue(o, out var broken)) _broken[o] = broken = [];
        broken.RemoveWhere(i => i >= o.Nodes.Count || !o.Nodes[i].Destroyed);   // standing again (a checkpoint restored)
        if (!_schk.TryGetValue(def, out var pieces))
            _schk[def] = pieces = (Builder.Vfs.TryRead(def) is { } d ? new I76.Formats.Bwd2.Bwd2File(d).ChunkPieces() : [])
                .ToLookup(c => c.Node, StringComparer.OrdinalIgnoreCase);
        AssembledModel? intact = null;
        for (int i = 0; i < o.Nodes.Count; i++)
        {
            var n = o.Nodes[i];
            if (!n.Destroyed || !broken.Add(i) || quiet || !pieces.Contains(n.Name)) continue;
            intact ??= Builder.Assembler!.Assemble(def);
            var nodeAt = intact?.Parts.FirstOrDefault(x => x.NodeName.Equals(n.Name, StringComparison.OrdinalIgnoreCase))?.ToModel.T ?? System.Numerics.Vector3.Zero;
            var root = I76.Sim.Math.Rows.FromEngine(p.Object.Rotation);
            var at = Builder.World is { } sw ? sw.GroundedPosition(p) : p.Object.Position;
            foreach (var c in pieces[n.Name])
            {
                if (PieceMesh(c.Name, def, intact?.ObjectCode, centred: false) is not { } pm) continue;
                var local = new System.Numerics.Vector3(c.Transform.Translation[0], c.Transform.Translation[1], c.Transform.Translation[2]);
                var rot = I76.Sim.Math.Rows.Concat(I76.Sim.Math.Rows.FromEngine(c.Transform.Rotation), root);
                Fly(pm.Mesh, at + root.ToWorld(local), rot, pm.Pivot, ThrownPiece.PieceLaunch(root.ToWorld(local - nodeAt)), null);
            }
        }
    }

    /// <summary>A copy of a piece of a car, thrown from where it is on the car (its spin and steer as they were).</summary>
    private void ThrowPiece(Node3D piece, System.Numerics.Vector3 vel)
    {
        var copy = (Node3D)piece.Duplicate();
        copy.Transform = Transform3D.Identity;
        copy.Visible = true;
        // a piece off a burning wreck is as charred and as hot as the car it left (the modern look's shader reads it)
        var burn = piece is MeshInstance3D pm ? pm.GetInstanceShaderParameter("wreck") : piece.FindChildren("*", nameof(MeshInstance3D), owned: false).OfType<MeshInstance3D>().FirstOrDefault()?.GetInstanceShaderParameter("wreck");
        if (burn is { VariantType: Variant.Type.Vector4 } bv)
            foreach (var m in (copy is MeshInstance3D cm ? [cm] : copy.FindChildren("*", nameof(MeshInstance3D), owned: false).OfType<MeshInstance3D>()))
                m.SetInstanceShaderParameter("wreck", new Vector4(bv.AsVector4().X, bv.AsVector4().Y * 0.6f, 0f, 0f));
        // tumbling, its open side turns to the camera: the modern look draws it from both sides (1997's as the original, culled)
        if (Builder.Materials is { Mode1997: false } mats) mats.ShowBothSides(copy);
        var body = new RigidBody3D { LinearVelocity = Coords.ToGodot(vel), AngularVelocity = new Vector3(3, 5, 2) };
        body.AddChild(copy);
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D { Size = new Vector3(0.4f, 0.4f, 0.4f) } });
        AddChild(body);
        body.GlobalTransform = piece.GlobalTransform;
        _debris.Add((body, _t + 6));
    }

    private static readonly int? HookLevel = int.TryParse(System.Environment.GetEnvironmentVariable("I76_CAR_DAMAGE"), out int l) ? System.Math.Clamp(l, 0, 3) : null;
    private readonly HashSet<CarNode> _hooked = [];

    private AudioStreamPlayer? _ignition;
    private I76.Sim.Vehicles.Vehicle? _ignitionOf;

    private void StopIgnition()
    {
        _ignition?.Stop();
        _ignition?.QueueFree();
        _ignition = null;
    }

    public override void _Process(double delta)
    {
        using var _view = Hitch.Time(Hitch.Phase.Views);
        _t += delta;
        if (_stages.Count > 0) StagedFires();
        _roads?.Pump();
        foreach (var e in Damage.Events)
            switch (e)
            {
                case ZoneDamaged z when Cars.TryGetValue(z.Vehicle, out var car):
                    if (ShowZone(car, z.Zone, z.Level))
                    {
                        if (CombatView.FxLog) GD.Print($"fx: frame {Engine.GetProcessFrames()} jitted 0 Damaged {car.Name}:{z.Zone}:{z.Level}");
                        RebuildLater(car);
                    }
                    break;
                case VehicleKilled k when Cars.TryGetValue(k.Vehicle, out var car):
                    car.StopEngine();
                    if (k.DriverKilled)
                    {
                        // the .45's kill (the vehicle's .45-kill flag): no explosion and no wreck, the car as it was, its horn stuck on
                        if (I76.Sim.Vehicles.VehicleFactory.HornSound(Builder.Vfs, k.Vehicle.EngineNumber) is { } horn)
                            car.StartHorn(Audio?.Get(horn, loop: true));
                        break;
                    }
                    // every zone goes to state 4: the zones' nodes take their state-3 geometry, the burnt hull
                    // alone; the lamps go out with the lights and the brake lamp's hide flag
                    if (CombatView.FxLog) GD.Print($"fx: frame {Engine.GetProcessFrames()} jitted 0 Killed {car.Name}");
                    car.SetWrecked(true);
                    RebuildLater(car, burn: true);
                    // a gun emplacement: the zones' state 3 is the burnt pole, and its gun is hidden
                    if (k.Vehicle.IsEmplacement) car.HideWeapon(0);
                    Sound("vexplode.wav", k.Vehicle.Pos.ToVector3(), Ds3d.LoudMinDistance);   // Sound event 7
                    break;
                case WreckFound f when Cars.TryGetValue(f.Vehicle, out var car):
                    // a network late joiner's old wreck: the burnt hull, with no explosion and no fire (they were long before)
                    car.StopEngine();
                    car.SetWrecked(true);
                    RebuildLater(car);
                    if (f.Vehicle.IsEmplacement) car.HideWeapon(0);
                    break;
                case VehicleWrecked w when Cars.TryGetValue(w.Vehicle, out var wc):
                    wc.StopHorn();
                    break;
                case VehicleRenewed rn when Cars.TryGetValue(rn.Vehicle, out var rc):
                    // a network client's respawn or regen, after any death queued before it
                    Restore(rc);
                    if (rn.Respawn) rc.RestartEngine();
                    break;
                case IgnitionStarted ig:
                    // The player's ignition sound, not positional; it plays for the table's time, not the file's
                    StopIgnition();
                    _ignitionOf = ig.Vehicle;
                    if (Audio?.Get(ig.Sound!) is { } igs)
                    {
                        _ignition = new AudioStreamPlayer { Bus = "SFX", Stream = igs, VolumeDb = -4 };
                        AddChild(_ignition);
                        _ignition.Play();
                    }
                    break;
                case EngineStarted es when Cars.TryGetValue(es.Vehicle, out var ec):
                    if (es.Vehicle == _ignitionOf) StopIgnition();
                    ec.RestartEngine();   // the engine loop on, the ignition sound off
                    break;
                case EngineStopped st when Cars.TryGetValue(st.Vehicle, out var sc):
                    sc.StopEngine();
                    break;
                case TyreBlown t:
                    // on the car, as the original's object sounds are (only vexplode and the 0x200 voices are left where they began)
                    if (Cars.TryGetValue(t.Vehicle, out var tc)) SoundOn(tc, "tblow.wav");
                    else Sound("tblow.wav", t.Vehicle.Pos.ToVector3());   // the mesh follows Wheel.Blown below
                    break;
                case PartFlung f:
                {
                    // the wheel or the weapon itself leaves the car, from where it was
                    var pieces = new List<Node3D>();
                    if (Cars.TryGetValue(f.Vehicle, out var fc))
                        if (f.Slot >= 10) pieces.AddRange(fc.FlingWeapon(f.Slot - 10));
                        else if (fc.FlingWheel(f.Slot) is { } wn) pieces.Add(wn);
                    if (pieces.Count == 0) Throw(f.Vehicle.Pos.ToVector3(), f.Velocity);
                    foreach (var piece in pieces) ThrowPiece(piece, f.Velocity);
                    break;
                }
                case Debris d:
                    Throw(d.At, d.Velocity);
                    break;
                case SignKnocked k when PlacementOf.TryGetValue(k.Object, out var sp):
                {
                    Builder.Scenery!.Destroy(sp, null);
                    UnpaintThrown(sp);
                    // the thrown copy is the placement as it stood: a part shot down before is its wreck; its lot stays on the ground
                    var thrown = k.Object;
                    var model = sp.Definition is not { } d ? null : thrown.Nodes.Any(n => n.Destroyed)
                        ? new ModelAssembler(Builder.Vfs) { DestroyedNode = name => thrown.Nodes.FindIndex(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is var ni and >= 0 && thrown.Nodes[ni].Destroyed }.Assemble(d)
                        : Builder.Assembler!.Assemble(d);
                    var mesh = model is null ? null : Builder.Meshes!.Build(model, include: part => !model.Lots.Contains(part.NodeName));
                    // it flies as the original's thrown pieces do (ThrownPiece), turning about the middle of its bounds
                    var at = Builder.World is { } sw ? sw.GroundedPosition(sp) : sp.Object.Position;
                    var pivot = mesh is null ? System.Numerics.Vector3.Zero : Coords.ToGame(mesh.GetAabb().GetCenter());
                    var piece = ThrownPiece.Throw(at, I76.Sim.Math.Rows.FromEngine(sp.Object.Rotation), pivot, k.Velocity, _debrisTable);
                    var node = new Node3D { Transform = new Transform3D(Coords.ToGodot(sp.Object.Rotation), G(at)) };
                    if (mesh is not null) node.AddChild(new MeshInstance3D { Mesh = mesh });
                    // tumbling, and resting where it came down (a flat piece on its edge, half in the ground), its back turns to
                    // the camera as often as not: the modern look draws it from both sides (1997's as the original, culled)
                    if (Builder.Materials is { Mode1997: false } mats) mats.ShowBothSides(node);
                    AddChild(node);
                    _thrown.Add((node, piece, sp.Object.Name));
                    break;
                }
                case StructureDestroyed s:
                    Destroy(s.Object, quiet: false, s.Booms);
                    break;
            }
        Damage.Events.Clear();
        PumpLooks();
        // I76_CAR_DAMAGE=L: every car's zones shown at level L (0..3) as a hit would leave them, for captures of the damage looks
        if (HookLevel is { } hl)
            foreach (var car in Cars.Values)
                if (_hooked.Add(car))
                {
                    bool any = false;
                    for (int z = 0; z < 5; z++) any |= ShowZone(car, z, hl);
                    if (any) Rebuild(car);
                }
        foreach (var car in Cars.Values)
        {
            I76.Formats.Assembly.AssembledModel? m = null;
            car.SyncTyres((slot, blown) => TyreMesh(car.Definition, slot, blown, ref m));
        }
        for (int i = _debris.Count - 1; i >= 0; i--)
            if (_t > _debris[i].Until) { _debris[i].Body.QueueFree(); _debris.RemoveAt(i); }
        for (int i = _thrown.Count - 1; i >= 0; i--)
        {
            var (node, piece, name) = _thrown[i];
            if (!piece.Step((float)delta, GroundUnder))
            {
                if (name is not null) GD.Print($"thrown: {name} gone after {piece.Age:0.0} s{(piece.Age > ThrownPiece.Life ? "" : ", still rising at the ground")}");
                node.QueueFree();
                _thrown.RemoveAt(i);
                _rested.Remove(piece);
                continue;
            }
            if (piece.Resting && _rested.Add(piece) && name is not null)
                GD.Print($"thrown: {name} rests after {piece.Age:0.0} s at {piece.Centre.X:0.0},{piece.Centre.Y:0.0},{piece.Centre.Z:0.0}, up {piece.Rot.Up.X:0.00},{piece.Rot.Up.Y:0.00},{piece.Rot.Up.Z:0.00}");
            node.Transform = new Transform3D(Coords.ToGodot(piece.Rot.ToEngine()), G(piece.Origin));
        }
        foreach (var (car, fire) in _fires.Where(kv => kv.Value.Finished).ToList())
        {
            _fires.Remove(car);
            fire.QueueFree();
        }
    }

    /// <summary>
    /// A placement thrown whole takes its painted ground faces with it (an intersection piece's road, a building's floor):
    /// where it stood is bare ground. Its lot is not the placement's (it is drawn with the ground) and stays.
    /// </summary>
    private void UnpaintThrown(Placement p)
    {
        if (World.GroundDecals.Applies(p) && p.Definition is { } d && Builder.Assembler!.Assemble(d) is { } whole
            && Builder.Unpaint(p, World.GroundDecals.ThrownOut(whole)) is { } area)
            (_roads ??= new Editor.RoadTools.RoadPainter(Builder)).Request(area);
    }

    /// <summary>The ground under a thrown piece: the height and normal there (flat at 0 without a ground).</summary>
    private (float Height, System.Numerics.Vector3 Normal) GroundUnder(System.Numerics.Vector3 p) =>
        Ground is { } g ? g.Query(p.X, p.Y, p.Z) : (0f, System.Numerics.Vector3.UnitY);

    /// <summary>
    /// A structure's destroyed look: each dead node's 'A' part or nothing, the
    /// live ones intact (one without nodes: its 'A' parts, or gone), and the
    /// sound of each explosion that went with it. Quietly, for one already
    /// down when a network client joins: no sound.
    /// </summary>
    /// <summary>Paints the road layer of the chunks under a destroyed placement's painted-out ground faces again.</summary>
    private Editor.RoadTools.RoadPainter? _roads;

    public void Destroy(I76.Sim.Collision.StaticObject o, bool quiet, IReadOnlyList<int>? booms = null)
    {
        if (LinksOf.TryGetValue(o, out var links)) { DestroyLinks(o, links); return; }
        if (!PlacementOf.TryGetValue(o, out var p)) return;
        // a node that died breaks first, even in a placement thrown the same tick (a Sign-class billboard's board under a mortar)
        BreakNodes(o, p, quiet);
        // thrown (a restore, a join): gone from where it stood
        if (o.Thrown) { Builder.Scenery!.Destroy(p, null); UnpaintThrown(p); return; }
        Mesh? alt = null;
        I76.Formats.Assembly.AssembledModel? altModel = null;
        bool Dead(string name) => o.Nodes.FindIndex(n => n.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is var i and >= 0 ? o.Nodes[i].Destroyed : o.Destroyed;
        if (p.Definition is { } def && o.Nodes.Count > 0)
        {
            if (new ModelAssembler(Builder.Vfs) { DestroyedNode = Dead }.Assemble(def) is { Parts.Count: > 0 } m)
            {
                // a gate is drawn on its own, sliding (ScenerySpawner), whatever else of the structure is down; a dead one keeps
                // sliding as its wreck, or goes if it has none
                foreach (var n in o.Nodes)
                    if (n.Destroyed && n.Type == 7)
                        Builder.Scenery!.GateDied(p, n.Name, Builder.Meshes!.Build(m, include: part => n.Name.Equals(Builder.Scenery.GateOf(p, part.NodeName), StringComparison.OrdinalIgnoreCase), skipFace: GroundFaces(p, m)));
                // the camera-facing cards (the pine's stump) are the spawner's to draw
                alt = Builder.Meshes!.Build(m, include: part => !Builder.Scenery!.IsGatePart(p, part.NodeName) && !Builder.Scenery.IsCardPart(p, part.NodeName) && !NoLot(m, part), skipFace: GroundFaces(p, m));
                altModel = m;
            }
            else foreach (var n in o.Nodes) if (n.Destroyed && n.Type == 7) Builder.Scenery!.GateDied(p, n.Name, null);
        }
        else if (p.Definition is { } d0 && new ModelAssembler(Builder.Vfs) { Destroyed = true }.Assemble(d0) is { } m
            && Builder.Assembler!.Assemble(d0) is { } intact && m.Parts.Select(x => x.NodeName).SequenceEqual(intact.Parts.Select(x => x.NodeName)) == false)
        {
            alt = Builder.Meshes!.Build(m, include: part => !Builder.Scenery!.IsCardPart(p, part.NodeName) && !NoLot(m, part), skipFace: GroundFaces(p, m));
            altModel = m;
        }
        Builder.Scenery!.Destroy(p, alt, altModel, altModel is null ? null : GroundFaces(p, altModel), o.Nodes.Count > 0 ? Dead : null);
        // the ground faces painted into the terrain at load of what is now gone (a tunnel's road strips) are painted out
        if (World.GroundDecals.Applies(p) && p.Definition is { } pd && Builder.Assembler!.Assemble(pd) is { } whole
            && Builder.Unpaint(p, World.GroundDecals.PaintedOut(whole, altModel, Dead)) is { } area)
            (_roads ??= new Editor.RoadTools.RoadPainter(Builder)).Request(area);
        // event 7's vexplode.wav (min distance 100) for a node's own explosion and a "null" SDFC sound, a named one (10)
        if (quiet || booms is null) return;
        foreach (int b in booms)
        {
            var at = b == -1 ? o.Marker ?? o.Centre : b >= 0 ? o.Nodes[b].Base ?? o.Centre : o.Origin;
            var sound = o.BoomSound(b);
            Sound(sound, at, sound.Equals("vexplode.wav", StringComparison.OrdinalIgnoreCase) ? Ds3d.LoudMinDistance : Ds3d.MinDistance);
        }
    }

    /// <summary>A lot of a wreck on a map without road data, which draws none (RoadPieceObjects.GroundListDrawn).</summary>
    private bool NoLot(I76.Formats.Assembly.AssembledModel m, I76.Formats.Assembly.ModelPart part) => !Builder.GroundListDrawn && m.Lots.Contains(part.NodeName);

    /// <summary>A line object's wreck mesh by definition: every link of a line swaps to the same 'A' geometry.</summary>
    private readonly Dictionary<string, (Mesh? Mesh, AssembledModel? Model, Func<ModelPart, I76.Formats.Geo.GeoFace, bool>? Skip)> _linkWrecks = [];

    /// <summary>A line object (a guard rail, a tyre wall): each dead link's own wreck in its place, the live ones as they are.</summary>
    private void DestroyLinks(I76.Sim.Collision.StaticObject o, IReadOnlyList<Placement> links)
    {
        for (int k = 0; k < links.Count && k < o.Nodes.Count; k++)
        {
            var p = links[k];
            if (!o.Nodes[k].Destroyed || p.Definition is not { } def) continue;
            if (!_linkWrecks.TryGetValue(def, out var w))
            {
                var m = new ModelAssembler(Builder.Vfs) { Destroyed = true }.Assemble(def);
                var skip = m is null ? null : GroundFaces(p, m);
                _linkWrecks[def] = w = (m is null ? null : Builder.Meshes!.Build(m, skipFace: skip), m, skip);
            }
            Builder.Scenery!.Destroy(p, w.Mesh, w.Model, w.Skip);
        }
    }

    /// <summary>
    /// The wreck of a grounded building (a drive-on structure's too) keeps its lot painted into the terrain (GroundDecals), so
    /// leaves it out of its mesh too; a scorch mark or a flattened part its destruction lays on the ground was never painted, so
    /// is drawn.
    /// </summary>
    private Func<ModelPart, I76.Formats.Geo.GeoFace, bool>? GroundFaces(Placement p, AssembledModel m)
    {
        if (!World.GroundDecals.Applies(p) || p.Definition is not { } def || Builder.Assembler!.Assemble(def) is not { } intact) return null;
        return World.GroundDecals.Painted(intact);
    }
}
