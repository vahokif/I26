using Godot;
using I76.Formats.Input;
using I76.Sim.Damage;
using I76.Sim.Vehicles;
using I76.Sim.Weapons;

namespace I76.Game;

/// <summary>
/// The port's bass-shaker output (Audio Control's LFE Level above 0; the original has none): <see cref="TactileSynth"/>'s
/// signal from the player's car on a bus of its own ("Tactile", into Master; the LFE Level is the synth's gain, inside its limiter). In 5.1 and 7.1 it is
/// on the LFE channel alone, for a shaker on an amplifier's or receiver's sub output: Godot's buses carry the output as stereo
/// pairs (front, centre and LFE, rear, side), a player with the centre mix target writes the centre/LFE pair, its frame's right
/// half the LFE, so the frames go out as (0, s). With a stereo device there is no LFE pair (the right half would land on the
/// right speaker): nothing plays. Godot's 3D panner also sends every positional sound to the LFE at full level, so the shaker
/// feels the game's sounds under the synth; no effect a script can add reaches one channel of a pair, so that stays. In Stereo
/// (and Phones) the frames go out as (s, s) on the front pair, for a sub or shaker fed from the stereo output below its own
/// crossover, or however a rig takes it (the effects' own bass is boosted there too: <see cref="I76.Game.Boot.Main.ApplyAudio"/>). Presentation only.
/// </summary>
public partial class BassShaker : Node
{
    /// <summary>Audio Control's Output.</summary>
    public static AudioOutput Output { get; private set; }
    /// <summary>True while something is over the game that does not pause it (as <see cref="ForceFeedback.Held"/>).</summary>
    public static Func<bool>? Held { get; set; }
    public const string BusName = "Tactile";
    private static BassShaker? _instance;

    public Func<Vehicle?>? Player { get; set; }
    /// <summary>The world's ground, for the wheels' crossings onto and off a road or a bridge (none: no crossing knocks).</summary>
    public Func<I76.Sim.Terrain.IGround?>? Ground { get; set; }

    private static TactileEq? _eq;
    private static float _crossover = AudioOutputs.DefaultCrossover;
    private static float _gain = AudioOutputs.ShakerGain(AudioOutputs.DefaultLevel);
    private static int _level = AudioOutputs.DefaultLevel;

    private static int[] _sources = TactileSources.Defaults();

    /// <summary>Audio Control's Output and LFE Level (0 to 200 %, the synth's gain; the Tactile bus muted at 0), [port] tactile_eq, crossover and the sources' levels (lfe_engine ...): live.</summary>
    public static void Apply(AudioOutput output, int levelPercent, TactileEq? eq, float crossover, int[] sources)
    {
        _sources = sources;
        Output = output;
        _eq = eq;
        _crossover = crossover;
        _gain = AudioOutputs.ShakerGain(levelPercent);
        _level = levelPercent;
        int bus = TactileBus();
        AudioServer.SetBusMute(bus, levelPercent <= 0);
        // the level is the synth's, before its limiter: a gain on the bus would put the loud thumps over the Master limiter
        AudioServer.SetBusVolumeDb(bus, 0f);
        if (_instance is { } me)
        {
            // the worker owns the synth while it runs: it takes the settings whole, before its next sample
            if (me._stream is { } st) st.Settings = Settings();
            else Settings().ApplyTo(me._synth);
        }
    }

    private static TactileSettings Settings() => new(_gain, _eq, _crossover, [.. _sources]);

    /// <summary>
    /// I76_SHAKER_THREAD=0: the synthesis on the main thread as before (filled each frame, stepped each tick), for a measurement
    /// or a fallback. Otherwise a worker of its own synthesises and pushes (<see cref="TactileStream"/>).
    /// </summary>
    private static readonly bool Threaded = System.Environment.GetEnvironmentVariable("I76_SHAKER_THREAD") != "0";
    /// <summary>The frames the worker keeps queued: 50 ms, as the generator's length was meant (it rounds to a power of two: 85-93 ms, which the old path filled).</summary>
    public const float QueueSeconds = 0.05f;

    private static int TactileBus()
    {
        int bus = AudioServer.GetBusIndex(BusName);
        if (bus < 0) { AudioServer.AddBus(); bus = AudioServer.BusCount - 1; AudioServer.SetBusName(bus, BusName); AudioServer.SetBusSend(bus, "Master"); }
        return bus;
    }

    /// <summary>The shaker signal is wanted: the LFE Level above 0.</summary>
    public static bool On => AudioOutputs.Tactile(_level);

    /// <summary>The output the shaker plays on now (true both channels, false the LFE of 5.1/7.1 with an LFE channel), or null for none.</summary>
    private static bool? Playing => !On ? null : !AudioOutputs.Discrete(Output) ? true : HasLfe ? false : null;
    private bool _stereoPair;

    /// <summary>The synth, its randomness from a seed drawn as the mission starts (a node of the mission's SimDriver).</summary>
    private readonly TactileSynth _synth = new((uint)System.Random.Shared.Next(1, int.MaxValue));
    private readonly TactileEvents _events = new();
    private readonly List<(int Channel, int Amount)> _hits = [];
    private readonly WheelCrossings _crossings = new();
    /// <summary>I76_LFE_LOG: 1 for a line every half second, or the interval in seconds (0.05: about a line a tick); 0 none.</summary>
    private static readonly double LogEvery = System.Environment.GetEnvironmentVariable("I76_LFE_LOG") is { } l
        && double.TryParse(l, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sec) && sec > 0
        ? (sec == 1 ? 0.5 : sec) : 0;
    private double _logIn, _logSq, _logClock;
    private int _logN;
    private Vehicle? _crossingsOf;
    private AudioStreamPlayer? _out;
    private AudioStreamGeneratorPlayback? _playback;
    private float[] _block = [];
    private Vector2[] _frames = [];
    private TactileStream? _stream;
    private long _logMade;
    private double _logSqWas;

    /// <summary>The generator's playback as the worker's sink: the mono block into frames, one push a block (the worker is its only writer).</summary>
    private sealed class GeneratorSink(AudioStreamGeneratorPlayback playback, bool stereoPair, int capacity) : ITactileSink
    {
        private readonly Vector2[] _frames = new Vector2[TactileStream.Block];
        public int Capacity => capacity;
        public int Space => playback.GetFramesAvailable();
        public void Push(ReadOnlySpan<float> block)
        {
            for (int i = 0; i < block.Length; i++) _frames[i] = new Vector2(stereoPair ? block[i] : 0, block[i]);
            playback.PushBuffer(_frames);
        }
    }

    /// <summary>The output has an LFE channel (3.1, 5.1 or 7.1).</summary>
    public static bool HasLfe => AudioServer.GetSpeakerMode() != AudioServer.SpeakerMode.ModeStereo;

    /// <summary>A line for a log: the mode, the output, and the signal's peak over the last block.</summary>
    public static string Status
    {
        get
        {
            string speakers = AudioServer.GetSpeakerMode() switch
            {
                AudioServer.SpeakerMode.Surround31 => "3.1",
                AudioServer.SpeakerMode.Surround51 => "5.1",
                AudioServer.SpeakerMode.Surround71 => "7.1",
                _ => "stereo",
            };
            if (Playing is null) return $"bass shaker: {speakers} output, no LFE channel: silent";
            float peak = _instance?._out is null ? 0 : _instance.Peak;
            string to = Playing == true ? $"both channels of {speakers}, under {_crossover:0} Hz" : $"LFE of {speakers}";
            return $"bass shaker: {to}{(_eq is null ? "" : ", EQ on")}, peak {(peak > 0 ? $"{20 * MathF.Log10(peak):0.0} dBFS" : "silent")}"
                + (_instance is { } me ? "\n" + me.Readout() : "");
        }
    }

    private static readonly string[] KindLetters = ["-", "O", "D", "P", "B"];

    /// <summary>The panel's second line: the surface under the car, the bed's band and level, the four wheels' ground (Off-road, Dirt road, Paved, Bridge) and the crossing knocks so far.</summary>
    private string Readout()
    {
        var s = _synth;
        string name = (uint)s.Surface < (uint)TactileSynth.SurfaceNames.Length ? TactileSynth.SurfaceNames[s.Surface] : "?";
        string wheels = string.Concat(_crossings.Kinds.Select(k => KindLetters[(int)k]));
        float road = s.RoadNow * _gain;
        return $"LFE road: {name}, bed {s.BedHz:0} Hz at {(road > 1e-4f ? $"{20 * MathF.Log10(road):0.0} dB" : "off")}, wheels {wheels}{(s.Strip ? " shoulder" : "")}, bumps {s.Bumps}, lumps {s.Lumps}";
    }

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;     // it fills the stream under the pause too, with silence
        _instance = this;
    }

    /// <summary>
    /// I76_LFE_LOG: the panel's road line on stdout, with the clock (s since the shaker opened), the car's x, z and speed (m/s),
    /// and the signal's RMS and peak over the interval (dBFS), for a scripted drive (tools/TactileRender/plot_sweeps.py reads it).
    /// </summary>
    private float Peak => _stream?.Peak ?? _synth.Peak;

    private void Log(int n, double delta)
    {
        _logClock += delta;
        if (_stream is { } st)
        {
            // the worker's running totals since the last line
            long made = st.Made;
            double sq = st.SumSquares;
            _logSq += sq - _logSqWas; _logN += (int)(made - _logMade);
            _logSqWas = sq; _logMade = made;
        }
        else
        {
            for (int i = 0; i < n; i++) _logSq += _block[i] * _block[i];
            _logN += n;
        }
        if ((_logIn -= delta) > 0) return;
        _logIn = LogEvery;
        float rms = _logN > 0 ? MathF.Sqrt((float)(_logSq / _logN)) : 0;
        _logSq = 0; _logN = 0;
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string car = Player?.Invoke() is { } v ? string.Create(inv, $"x {v.Pos.X:0.0}, z {v.Pos.Z:0.0}, speed {v.Vel.Length():0.0} m/s") : "no car";
        float peak = Peak;
        GD.Print(string.Create(inv, $"lfe: t {_logClock:0.000}, {car}, {Readout()}, rms {(rms > 0 ? 20 * MathF.Log10(rms) : -999):0.0} dBFS, peak {(peak > 0 ? 20 * MathF.Log10(peak) : -999):0.0} dBFS"));
    }

    public override void _ExitTree()
    {
        Close();
        if (_instance == this) _instance = null;
    }

    private void Open(bool stereoPair)
    {
        TactileBus();
        _stereoPair = stereoPair;
        Settings().ApplyTo(_synth);
        float rate = AudioServer.GetMixRate();
        // Godot rounds the ring up to a power of two (4096 frames: 85 ms at 48 kHz); the main-thread path keeps it full, the
        // worker keeps QueueSeconds in it, so a hit is felt about 35-40 ms sooner
        var gen = new AudioStreamGenerator { MixRate = rate, BufferLength = 0.05f };
        // the centre target sends the frame's right half to the LFE at full level whatever VolumeDb says: the level is the synth's and the bus's
        _out = new AudioStreamPlayer { Name = "BassShaker", Stream = gen, Bus = BusName, ProcessMode = ProcessModeEnum.Always,
            MixTarget = stereoPair ? AudioStreamPlayer.MixTargetEnum.Stereo : AudioStreamPlayer.MixTargetEnum.Center };
        AddChild(_out);
        _out.Play();
        _playback = (AudioStreamGeneratorPlayback)_out.GetStreamPlayback();
        _capacity = _playback.GetFramesAvailable();   // nothing pushed yet: the generator's whole ring
        if (Threaded)
        {
            _stream = new TactileStream(_synth, new GeneratorSink(_playback, stereoPair, _capacity), (int)rate, QueueSeconds);
            if (Times.On) Times.Attach(_stream, (int)rate);
            _stream.Start();
            _logMade = 0; _logSqWas = 0;
            if (Times.On) GD.Print($"bass shaker: worker started, {TactileStream.Running} running");
        }
        if (Times.On) Times.Opened(Threaded, (int)rate, _capacity, _stream?.Depth ?? _capacity);
    }

    private int _capacity;
    private bool _errorShown;

    private void Close()
    {
        // the worker first: after Stop the synth is this thread's again, and nothing pushes into a freed player
        if (_stream is { } st)
        {
            st.Dispose();
            if (Times.On) GD.Print($"bass shaker: worker stopped, {TactileStream.Running} running, {st.Dropped} ticks dropped");
        }
        _stream = null;
        _out?.QueueFree();
        _out = null;
        _playback = null;
        _hits.Clear();
        _synth.Reset();
        _crossings.Reset();
    }

    public override void _Process(double delta)
    {
        long t0 = Times.On ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        Process(delta);
        if (Times.On) Times.Frame(delta, System.Diagnostics.Stopwatch.GetTimestamp() - t0, GetTree());
    }

    private void Process(double delta)
    {
        bool? want = Playing;
        if (_out is not null && want != _stereoPair) Close();
        if (want is { } pair && _out is null) Open(pair);
        if (_playback is null) return;
        bool held = GetTree().Paused || Held?.Invoke() == true;
        if (held) { _hits.Clear(); _crossings.Reset(); }
        if (_stream is { } st)
        {
            // the worker synthesises and pushes; this thread only says whether the game is held
            st.Hold = held;
            if (st.Error is { } err && !_errorShown) { _errorShown = true; GD.PrintErr($"bass shaker: the worker stopped: {err}"); }
            if (LogEvery > 0) Log(0, delta);
            return;
        }
        if (held) _synth.Reset();
        int n = _playback.GetFramesAvailable();
        if (n <= 0) return;
        if (_block.Length < n) { _block = new float[n]; _frames = new Vector2[n]; }
        _synth.Fill(_block.AsSpan(0, n), (int)AudioServer.GetMixRate());
        if (LogEvery > 0) Log(n, delta);
        for (int i = 0; i < n; i++) _frames[i] = new Vector2(_stereoPair ? _block[i] : 0, _block[i]);
        _playback.PushBuffer(_frames.AsSpan(0, n));   // a span: the slice was a new array most frames
    }

    /// <summary>A damage packet reaching the player's car (DamageModel.Damaging): felt at the next tick.</summary>
    public static void Damaging(Vehicle v, DamagePacket p)
    {
        if (_instance is not { _out: not null } me || v != me.Player?.Invoke()) return;
        for (int ch = 0; ch < 4; ch++)
            if (p.Ch[ch] != 0) me._hits.Add((ch, p.Ch[ch]));
    }

    /// <summary>One sim tick of <paramref name="dt"/> seconds has run: the player's car, its shots among <paramref name="events"/> from <paramref name="from"/> on, the explosions, the hits queued since.</summary>
    public static void Tick(IReadOnlyList<CombatEvent>? events, int from, float dt)
    {
        if (_instance is not { _out: not null } me || me.GetTree().Paused || Held?.Invoke() == true) return;
        long t0 = Times.On ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        // threaded: the tick's inputs go into the worker's next slot (none free: the worker has stalled over a second, the tick is dropped)
        var st = me._stream;
        var e = st is null ? me._events : st.Begin();
        if (e is null) { me._hits.Clear(); return; }
        if (st is null) e.Clear();
        Gather(me, e, events, from, dt);
        if (st is not null) st.Commit();
        else me._synth.Step(e);
        if (Times.On)
        {
            Times.Tick(System.Diagnostics.Stopwatch.GetTimestamp() - t0);
            // the old path's step lands after what the generator holds now: its delay (outside the timed span)
            if (st is null && me._playback is { } pb) Times.Latency(me._capacity - pb.GetFramesAvailable());
        }
    }

    private static void Gather(BassShaker me, TactileEvents e, IReadOnlyList<CombatEvent>? events, int from, float dt)
    {
        e.Hits.AddRange(me._hits);
        me._hits.Clear();
        if (me.Player?.Invoke() is { } v)
        {
            var flags = v.Flags;
            e.EngineOn = (flags & VehicleFlags.EngineOn) != 0;
            e.Cranking = (flags & VehicleFlags.Started) != 0;
            e.Rpm = v.Engine.Rpm;
            // the car's own speed, not the speedometer's (which follows the engine): the road is felt with the engine off too
            e.Mph = MathF.Min(v.Vel.Length() * 2.2369363f, 165f);
            e.Surface = (flags & VehicleFlags.Airborne) != 0 ? 9 : v.Surface + 1;
            e.FlatTyres = (v.FrontRight.Blown ? 1 : 0) + (v.FrontLeft.Blown ? 1 : 0) + (v.RearRight.Blown ? 1 : 0) + (v.RearLeft.Blown ? 1 : 0);
            // each corner's travel over its limit (a negative rest reverses the limits: the span is the larger's size)
            int k = 0;
            foreach (var w in v.Wheels)
            {
                float span = MathF.Max(MathF.Abs(w.TravelMax), MathF.Abs(w.TravelMin));
                e.Travel[k++] = span > 1e-4f ? Math.Clamp(w.Travel / span, -1f, 1f) : 0f;
            }
            e.TickSeconds = dt;
            // each wheel onto or off a road or a bridge; a new car (a respawn, a car change) starts unseen
            if (v != me._crossingsOf) { me._crossings.Reset(); me._crossingsOf = v; }
            if (me.Ground?.Invoke() is { } ground) { me._crossings.Step(ground, v, dt, e.Crossings); e.Shoulder = me._crossings.Shoulder; }
            if (events is not null)
            {
                var at = v.Pos.ToVector3();
                for (int i = Math.Max(from, 0); i < events.Count; i++)
                    switch (events[i])
                    {
                        case ShotFired s when s.Shooter == v:
                            e.Shots.Add(new WeaponShot(0, s.Weapon.Def.Class, s.Weapon.Def.Tier, s.Weapon.Def.Rate));
                            break;
                        case Explosion x:
                            e.Blasts.Add((x.At - at).Length());
                            break;
                    }
            }
        }
        // the helicopters' rotor loops sounding now, by their distance from the listener (none parked, none stopped)
        I76.Game.Sim.Voice3D.RotorDistances(e.Rotors);
    }
}
