using Godot;
using I76.Formats.Input;
using I76.Sim.Vehicles;

namespace I76.Game.Sim;

/// <summary>
/// The in-car view's live parts: the head (eye at
/// VLOC[0], 73.7° vertical field of view = the original's 90° horizontal on
/// 4:3, pitched −13°, the eight-state glance machine eased at 4·dt), the
/// panels composed into their textures (PRND21, compass, damage panel,
/// weapons and specials panels with their rolling counters), and the
/// animated strips (steering wheel, radar sweep, the arms). The panels are
/// kept up to date while the cockpit camera is current or the external
/// instruments are shown (hud || hud2d), the weapons panel
/// always; the head, wheel, arms, 3D needles and mirror only in
/// the car.
/// </summary>
public partial class Cockpit : Node
{
    public required Vehicle Car { get; init; }
    public required CarNode Node3D { get; init; }
    public required CockpitPanels Panels { get; init; }
    public required I76.Formats.Assembly.TextureResolver Resolver { get; init; }
    public required Assets.TextureFactory Textures { get; init; }
    public required Assets.MaterialLibrary Materials { get; init; }
    public I76.Sim.Weapons.Combat? Combat { get; init; }
    public Assets.AudioBank? Audio { get; init; }
    /// <summary>The art variant: the driver's (re-n3), 1 in the base game</summary>
    public int LightVariant { get; init; } = 1;
    /// <summary>The door mirrors' painted glass in the interior (MirrorGlass), which Side Mirrors puts the view behind into.</summary>
    public IReadOnlyList<I76.Formats.Assembly.MirrorGlass.Pane> Glass { get; init; } = [];
    /// <summary>The mirror's clear colour, palette index 0xea.</summary>
    public Color MirrorBackground { get; init; } = Colors.Black;
    /// <summary>The 1997 look: the mirror at the original's 256x64, nearest-sampled, and starting in objects-only mode.</summary>
    public bool Faithful
    {
        get => _faithful;
        set
        {
            bool changed = _faithful != value;
            _faithful = value;
            ApplyMirrorMode();
            // a hand-held's frames are drawn for the look (HandArt)
            if (changed && Hand != I76.Sim.Weapons.HandKind.Pistol && _armR.Member is not null) HandHeldFrames();
        }
    }
    private bool _faithful;

    private bool Active => Node3D.CockpitCamera?.Current == true;

    /// <summary>
    /// Graphic Detail's Ext. Instrum. Disp. (or the `[` key): the 2D panels
    /// are drawn outside the car too, so
    /// they are updated there as well.
    /// </summary>
    public Func<bool>? Instruments { get; set; }

    /// <summary>The radar's current frame, as the 2D panel shows it (rows bottom-up), or null before the first sweep.</summary>
    public Texture2D? RadarTexture => _radarTex;

    /// <summary>Made by <see cref="ReadySteps"/>, a step at a time, by whoever added it (a mission loading under its briefing), not all in <see cref="_Ready"/>.</summary>
    public bool Staged { get; init; }

    public override void _Ready()
    {
        if (!Staged) foreach (var _ in ReadySteps()) { }
    }

    /// <summary>What <see cref="_Ready"/> makes (the animated panels' frames, the radar's, the mirror), a null between the costly parts.</summary>
    public IEnumerable<object?> ReadySteps()
    {
        foreach (var step in ArtSteps()) yield return step;
        // the weapon camera is composed at the original's 256x128 under the original's mask
        if (Resolver.FindByStem("zradmask") is { } mm && Textures.GetRgba(mm) is { } mo) _radarMask = Godot.Image.CreateFromData(mo.Width, mo.Height, false, Godot.Image.Format.Rgba8, mo.Rgba);
        if (Resolver.FindByStem("zradmask") is { } rm && Resolver.Load(rm) is { } mt && mt.Width == 256) _radarClear = I76.Sim.Weapons.RadarScope.WeaponCameraClear(mt.Indices);
        _rng = new System.Random();
        yield return null;
        _headTurned = MirrorTuning.HeadTurned;
        _faceProud = FaceHook is { } fh ? DoorFace.Proud(fh) : MirrorTuning.FaceProud;
        _faceTurned = FaceHook is { } fh2 ? DoorFace.Turned(fh2) : MirrorTuning.FaceTurned;
        _tiltSetting = MirrorAim.TiltOverride(TiltHook) is { } tilt ? [tilt.L, tilt.R] : [MirrorTuning.TiltLeft, MirrorTuning.TiltRight];
        _doorFit = FitOff ? MirrorFit.Kind.Main : FitHook is { Length: > 0 } fw ? MirrorFit.Parse(fw) : MirrorTuning.Fit;
        if (_doorFit is MirrorFit.Kind.Art or MirrorFit.Kind.Outline or MirrorFit.Kind.Drawn)
        {
            // the view on the housing's own end, where the art places it: no turned glass, no plate, no tilt; its corners the art's or a
            // little round (MirrorFit.Drawn)
            _faceTurned = _faceProud = _headTurned = false;
            _tiltSetting = [0, 0];
            _glassRoundSetting = FitRound(_glassRoundSetting);
        }
        SetupMirror();
        Textures.Swapped += ArtSwapped;
    }

    public override void _ExitTree()
    {
        Textures.Swapped -= ArtSwapped;
        foreach (var d in _depth) d?.Free();
    }

    /// <summary>The frames the cockpit swaps in (wheel, arms, radar), as they are drawn: the originals or a pack's upscales.</summary>
    private IEnumerable<object?> ArtSteps()
    {
        _wheelFrames = Frames("zswls{0}{1:00}", 36);
        yield return null;
        _armR = Frames("zhr45{0}{1:00}", 6);
        _armL = Frames("zhl45{0}{1:00}", 6);
        _shotR = Frames("zsr45{0}{1:00}", 3);
        _shotL = Frames("zsl45{0}{1:00}", 3);
        // the strips are the .45's again: a hand-held's are made anew (or taken from the session's), the arms clear meanwhile
        _handDrawn = I76.Sim.Weapons.HandKind.Pistol;
        _handPending = false;
        HandHeldFrames();
        yield return null;
        // a pack's frames read as stored, then made RGBA8 on every core (62 frames of 2048x1024 at 8x, which one by one took seconds)
        var up = new Godot.Image?[62];
        for (int i = 0; i <= 30; i++)
        {
            up[i] = Resolver.FindByStem("zradf" + i.ToString("000")) is { } mf ? Textures.UpscaleImage(mf) : null;
            up[31 + i] = Resolver.FindByStem("zradb" + i.ToString("000")) is { } mb ? Textures.UpscaleImage(mb) : null;
        }
        System.Threading.Tasks.Parallel.For(0, up.Length, k =>
        {
            if (up[k] is not { } u) return;
            u.ClearMipmaps();
            if (u.IsCompressed()) u.Decompress();
            u.Convert(Godot.Image.Format.Rgba8);
        });
        for (int i = 0; i <= 30; i++)
        {
            _radarF[i] = up[i] ?? Image("zradf" + i.ToString("000"));
            _radarB[i] = up[31 + i] ?? Image("zradb" + i.ToString("000"));
            if (i % 10 == 9) yield return null;
        }
        _radarMember = Resolver.FindByStem("zradf000");
        _radarBaseW = _radarMember is not null && Textures.GetRgba(_radarMember) is { } r0 ? r0.Width : 256;
        _reticle = null;
    }

    /// <summary>
    /// A look change swapped what is drawn: the panels, the frames and the radar's are made again at the new scale (the 1997
    /// look's the originals) and everything is redrawn. The mirror's art is a drawn texture, swapped in place.
    /// </summary>
    private void ArtSwapped()
    {
        Panels.Reload();
        foreach (var _ in ArtSteps()) { }
        ResetPanels();
        _repaintWeapons = true;
        _wheelShown = -1;
        _armShown[0] = _armShown[1] = (-1, -1);
        _radarNext = 0;
    }

    /// <summary>
    /// A strip's frames as textures. A pack's frames are its pictures as the GPU takes them (block-compressed, with their mipmaps,
    /// as the cockpit's other art drawn from a pack): an 8x frame sent as RGBA8 was 8 MB, and without mipmaps an 8x wheel's rim
    /// stepped and shimmered as it turned.
    /// </summary>
    private (string? Member, ImageTexture?[] Tex) Frames(string pattern, int n)
    {
        var tex = new ImageTexture?[n + 1];
        for (int i = 1; i <= n; i++)
        {
            string stem = string.Format(pattern, LightVariant, i);
            if ((Resolver.FindByStem(stem) is { } m ? Textures.UpscaleImage(m) : null) is { } up) tex[i] = ImageTexture.CreateFromImage(up);
            else if (Image(stem) is { } img) tex[i] = ImageTexture.CreateFromImage(img);
        }
        return (Resolver.FindByStem(string.Format(pattern, 1, 1)), tex);
    }

    private Image? Image(string stem) => Drawn(stem)?.Img;

    /// <summary>A member as it is drawn (TextureFactory.GetDrawnRgba) and its texels per original pixel.</summary>
    private (Image Img, int Scale)? Drawn(string stem) =>
        Resolver.FindByStem(stem) is { } m && Textures.GetDrawnRgba(m) is var (t, s) ? (Godot.Image.CreateFromData(t.Width, t.Height, false, Godot.Image.Format.Rgba8, t.Rgba), s) : null;

    private void Sound(string name)
    {
        if (Audio?.Get(name) is { } s) Node3D.OneShot(s, bus: I76.Game.Boot.AudioMix.BusFor(name));
    }

    public override void _Process(double delta)
    {
        float dt = (float)System.Math.Clamp(delta, 0.001, 0.2);
        _steps = SimClock.Take(ref _lastTick);   // the ammo digits and the binocular glance step once a frame of the original: a sim tick
        bool pit = Active;
        Zoom(dt);
        if (!pit && Binoculars) SetBinoculars(false);   // any view but the binoculars: the ring is the ordinary one again (the camera view selection)
        // the draw returns at once unless hud || hud2d: in the car, or with the external instruments on
        bool shown = pit || Instruments?.Invoke() == true;
        if (!pit)
        {
            _wantArm[0] = _wantArm[1] = false;
            if (_mouseHead.HasOffset || _freeLooking)
            {
                _mouseHead.Reset();
                _freeLooking = false;
                _yaw = 0;
                _pitch = -13 * Mathf.Pi / 180;
                _roll = 0;
            }
            if (_mirrorView is not null) _mirrorView.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            MirrorsUnseen();
        }
        if (shown && !_wasShown) ResetPanels();
        _wasShown = shown;
        if (pit) Head(dt);
        if (shown)
        {
            Gear();
            Compass();
            DamagePanel();
            SpecialsPanel();
            Radar();
            Gauges();
        }
        WeaponsPanel();
        // the driver's handguns are fitted after the cockpit is made: a hand-held's frames are made once they are (in any view)
        if (Hand is var hand && hand != _handDrawn && hand != I76.Sim.Weapons.HandKind.Pistol && _armR.Member is not null) HandHeldFrames();
        TakeHandHeldFrames();
        FuzzAlert(dt);
        Pipe(pit, dt);
        if (pit)
        {
            Wheel(dt);
            Arms();
            Needles();
            Mirror();
        }
        Panels.Commit();
    }

    // ---- binoculars ----

    /// <summary>Camera mode 2: the cockpit eye at a fixed 8x zoom, a level head and its own glances; the hood's gunsight ring is the fine one (zretc_6), the low-resolution one (zretc_1) otherwise.</summary>
    public bool Binoculars { get; private set; }

    /// <summary>The camera's zoom (clamped to [0.5, 8]).</summary>
    public float CameraZoom => Mathf.Clamp(ZoomValue, 0.5f, 8f);

    /// <summary>The zoom_factor axis (8..10): PgDn/PgUp move it, End resets it; the camera clamps it back to 8, so it never shows.</summary>
    public float ZoomValue => (_zoomPos + 0x90000) / 65536f;
    private int _zoomPos = -0x10000, _zoomVel;
    private int _binoYaw;
    private float _binoAcc;
    private int _steps, _lastTick = SimClock.Now;

    private void Zoom(float dt)
    {
        // held every frame in every view: a ramp of trunc(182 dt)*3 << 6 to +-0x5555, zeroed on release or reversal
        int dir = (Controls.Down("zoom_factor_plus") ? 1 : 0) - (Controls.Down("zoom_factor_minus") ? 1 : 0);
        if (dir == 0 || System.Math.Sign(_zoomVel) == -dir) _zoomVel = 0;
        if (dir != 0) _zoomVel = System.Math.Clamp(_zoomVel + dir * (((int)(182 * dt) * 3) << 6), -0x5555, 0x5555);
        _zoomPos = System.Math.Clamp(_zoomPos + _zoomVel, -0x10000, 0x10000);
        if (Controls.Down("zoom_factor_reset")) _zoomPos = -0x10000;
    }

    /// <summary>B from the cockpit, or B / F1 / V back: the head snaps (to 0, 0, 0 in the binoculars, to the forward state out of them) and the ring swaps.</summary>
    public void SetBinoculars(bool on)
    {
        if (Binoculars == on) return;
        Binoculars = on;
        _binoYaw = 0; _binoAcc = 0;
        _yaw = 0; _roll = 0; _pitch = on ? 0 : -13 * Mathf.Pi / 180;
        _state = 2;
        if (Node3D.Rtc1 is { } r1) r1.Visible = !on;
        if (Node3D.Rtc6 is { } r6) r6.Visible = on;
        if (!on && Node3D.CockpitCamera is { } cam) { cam.Basis = Basis.FromEuler(new Vector3(-_pitch, 0, 0), EulerOrder.Yxz); cam.Fov = I76.Sim.Views.ViewFov.Main; }
    }

    /// <summary>The glance in mode 2, per frame (a sim tick; 30 a second on the original's reference machine): yaw in integer degrees; pitch and roll stay 0.</summary>
    private int BinoGlance(float dt)
    {
        bool l = Glance("pilot_glance_left", FreeLook.Pose.Left), r = Glance("pilot_glance_right", FreeLook.Pose.Right), down = Glance("pilot_glance_down", FreeLook.Pose.Dash);
        _binoAcc += _steps;
        for (; _binoAcc >= 1; _binoAcc -= 1)
        {
            if (l && !r) _binoYaw = down ? -45 : _binoYaw > -88 ? _binoYaw - 29 : _binoYaw;
            else if (r && !l) _binoYaw = down ? 45 : _binoYaw < 93 ? _binoYaw + 31 : _binoYaw;
            else _binoYaw = 0;
        }
        return _binoYaw;
    }

    private bool _wasShown;
    private System.Random _rng = null!;

    /// <summary>Redraw everything the next update (the weapons panel, updated in every view, keeps its rows and housings).</summary>
    private void ResetPanels()
    {
        _gear = -1; _compass = float.NaN; _parts.Clear(); _specRows = null; _speedFrame = _tachFrame = -1;
    }

    // ---- head ----

    private static readonly (float Yaw, float Pitch, float Roll)[] HeadStates =
        [(-88, -3, -2), (-45, 0, -2), (0, -13, 0), (0, 6, 0), (93, -3, 2), (45, 0, 2), (160, -2, 2), (160, 0, 2)];
    // rows: from-state pair; columns: L, L+down, none, down, R, R+down, up
    private static readonly int[][] Transitions = [[0, 1, 2, 3, 2, 3, 2], [0, 1, 2, 3, 4, 5, 4], [2, 3, 2, 3, 4, 5, 6], [4, 5, 4, 5, 4, 5, 6]];
    private int _state = 2;
    private float _yaw, _pitch = -13 * Mathf.Pi / 180, _roll;

    /// <summary>Whether the head is turned (the 2D panels and the gun are off while it is).</summary>
    public bool LookingAway => _state != 2 || _freeLooking;

    // the port's free look on the pad's look stick (FreeLook) and mouse (MouseCockpitOffset)
    private readonly FreeLook _look = new();
    private readonly I76.Sim.Views.MouseCockpitOffset _mouseHead = new();
    private FreeLook.Pose _pose;
    private bool _freeLooking;

    /// <summary>A glance key held, or the look stick pushed hard into its pose.</summary>
    private bool Glance(string command, FreeLook.Pose pose) => Controls.Down(command) || _pose == pose;

    // ---- the 2D dash (dash3d == 0): what Hud draws over the driver's view ----

    /// <summary>The 3D dash is on; off, the interior model is hidden and the panels are drawn flat (ExtInstruments).</summary>
    public bool Dash3D => Node3D.Dash3D;

    private Texture2D? _reticle;

    /// <summary>The 32x32 gunsight reticle texture (<c>zretc_1</c>) from the game's archive.</summary>
    public Texture2D? ReticleTexture => _reticle ??= Image("zretc_1") is { } img ? ImageTexture.CreateFromImage(img) : null;

    /// <summary>
    /// The reticle zretc_1 (32x32) the 2D dash draws, with its top-left on the 640x480 frame: the side reticle at (300, 240) when
    /// an arm is raised or busy and the head has turned to its window (yaw beyond 88° right or -83° left), else the forward gunsight at
    /// (306, 300) with both arms idle and the head within 4° of straight ahead. Not in the binoculars. Those are the places for the
    /// original's view; with another Field of View the gun line projects elsewhere, so the sprite's centre moves with it.
    /// </summary>
    public (Texture2D Tex, float X, float Y)? Reticle()
    {
        if (Binoculars) return null;
        if (ReticleTexture is not { } tex) return null;
        bool Up(int ch) => Car.Arms[ch].Busy || Car.Arms.Ready(ch);
        (Texture2D, float, float) At(int x, int y)
        {
            var (cx, cy) = I76.Sim.Views.ViewFov.ScreenPoint(x + 16, y + 16, I76.Sim.Views.ViewFov.Main);
            return (tex, cx - 16, cy - 16);
        }
        if ((Up(1) && _yaw > 1.5359f) || (Up(2) && _yaw < -1.4486f)) return At(300, 240);
        if (Car.Arms.Idle(1) && Car.Arms.Idle(2) && MathF.Abs(_yaw) < 0.0698f) return At(306, 300);
        return null;
    }

    private Texture2D? _mirrorArt;
    /// <summary>The side mirrors' smooth outline (MirrorEdge): the masks' field, and the art with its frame colours spread.</summary>
    private ImageTexture? _mirrorEdge, _mirrorFill;
    /// <summary>The view's columns the rear mirror shows: the whole picture, or its middle band when the side mirrors share its render (MirrorBands).</summary>
    public Vector2 MirrorBand { get; private set; } = new(0, 1);
    /// <summary>The mirror as the 2D dash shows it (slot 7): its live view and its art, or null with the mirror off.</summary>
    public (Texture2D View, Texture2D Art)? MirrorFace => _mirrorView is not null && _mirrorMode != 0 && _mirrorArt is not null ? (_mirrorView.GetTexture(), _mirrorArt) : null;

    /// <summary>The pilot's glance as it stands (yaw, pitch down-positive, roll; radians): what the F6 view reads.</summary>
    public (float Yaw, float Pitch, float Roll) HeadAngles => (_yaw, _pitch, _roll);

    private void Head(float dt)
    {
        var (sx, sy) = Controls.LookStick;
        _pose = _look.Update(sx, sy);
        _freeLooking = false;
        if (Binoculars) { BinoHead(dt); return; }
        bool l = Glance("pilot_glance_left", FreeLook.Pose.Left);
        bool r = Glance("pilot_glance_right", FreeLook.Pose.Right);
        bool up = Controls.Down("pilot_glance_up");       // towards the back (the stick's rear look is aimed below, over the shoulder on its side)
        bool down = Glance("pilot_glance_down", FreeLook.Pose.Dash);   // forward, tipped 6° down (the dash and the wheel)
        int col = (l, r, up, down) switch
        {
            (true, false, false, false) => 0,
            (true, false, false, true) => 1,
            (false, false, false, false) => 2,
            (false, false, false, true) => 3,
            (false, true, false, false) => 4,
            (false, true, false, true) => 5,
            (false, false, true, false) => 6,
            _ => -1,
        };
        if (col >= 0) _state = Transitions[_state / 2][col];
        // capture hook: I76_HEAD_STATE=N holds the glance state (4 looks out of the right window, 0 the left)
        if (int.TryParse(System.Environment.GetEnvironmentVariable("I76_HEAD_STATE"), out int hs) && hs is >= 0 and <= 7) _state = hs;
        var (ty, tp, tr) = HeadStates[_state];
        float yawT = ty * Mathf.Pi / 180, pitchT = tp * Mathf.Pi / 180, rollT = tr * Mathf.Pi / 180;
        // the free look: facing forward with no glance key held, the stick's or mouse's own aim (a little roll into the turn, as the glances lean)
        bool freeAllowed = _state == 2 && col == 2 && I76.Formats.Input.DashToggle.FreeLookAllowed(Node3D.Dash3D);
        var fh = freeAllowed ? FreeLook.Head(sx, sy) : null;
        if (MouseCamera.CockpitActive && freeAllowed)
        {
            var (my, mp) = MouseCamera.Take();
            _mouseHead.Step(dt, MouseCamera.ReturnBehind, fh is not null || Controls.Down("pilot_glance_target"), my, mp);
        }
        else
        {
            if (MouseCamera.CockpitActive) MouseCamera.Take();
            _mouseHead.Reset();
        }
        if (fh is { } stickHead)
        {
            yawT = stickHead.Yaw * Mathf.Pi / 180;
            pitchT = stickHead.Pitch * Mathf.Pi / 180;
            rollT = System.Math.Clamp(stickHead.Yaw / 90f, -1f, 1f) * 2 * Mathf.Pi / 180;
            _freeLooking = MathF.Abs(stickHead.Yaw) > 15 || MathF.Abs(stickHead.Pitch - FreeLook.Rest) > 10;
        }
        else if (_mouseHead.HasOffset)
        {
            yawT += _mouseHead.Yaw;
            pitchT += _mouseHead.Pitch;
            rollT = System.Math.Clamp(yawT / (Mathf.Pi / 2f), -1f, 1f) * 2 * Mathf.Pi / 180;
            _freeLooking = MathF.Abs(_mouseHead.Yaw) > 15 * Mathf.Pi / 180 || MathF.Abs(_mouseHead.Pitch) > 10 * Mathf.Pi / 180;
        }
        // capture hook: I76_HEAD=yaw,pitch in the game's degrees
        if (System.Environment.GetEnvironmentVariable("I76_HEAD") is { } hv && hv.Split(',') is [var hy, var hp]
            && float.TryParse(hy, System.Globalization.CultureInfo.InvariantCulture, out float fy) && float.TryParse(hp, System.Globalization.CultureInfo.InvariantCulture, out float fp))
            (yawT, pitchT) = (fy * Mathf.Pi / 180, fp * Mathf.Pi / 180);
        // the stick pushed all the way round: the look rear straight over that shoulder (the original's glance machine would swing a left
        // look forward and across to its one rear pose over the right shoulder, a step a tick)
        if (_pose == FreeLook.Pose.Rear)
        {
            float side = _look.RearLeft ? -1 : 1;
            yawT = side * 160 * Mathf.Pi / 180;
            pitchT = -2 * Mathf.Pi / 180;
            rollT = side * 2 * Mathf.Pi / 180;
            _freeLooking = true;
        }
        // glance at the target while pilot_glance_target is held (bearing within −130..160°, elevation ±16°)
        if (Controls.Down("pilot_glance_target") && Combat?.RadarTarget.GetValueOrDefault(Car) is { } t)
        {
            var d = t.Pos.ToVector3() - Car.Pos.ToVector3();
            var f = Car.Rot.Forward;
            float b = Mathf.Wrap(Mathf.Atan2(d.X, d.Z) - Mathf.Atan2(f.X, f.Z), -Mathf.Pi, Mathf.Pi);
            if (b > -130 * Mathf.Pi / 180 && b < 160 * Mathf.Pi / 180) yawT = b;
            float e = Mathf.Atan2(d.Y, new Vector2(d.X, d.Z).Length());
            pitchT = -Mathf.Clamp(e, -16 * Mathf.Pi / 180, 16 * Mathf.Pi / 180);   // game pitch is positive downwards
        }
        float k = (_mouseHead.HasOffset ? 18 : 4) * dt;
        float dy = Mathf.Wrap(yawT - _yaw, -Mathf.Pi, Mathf.Pi);
        if (MathF.Abs(dy) >= 0.005f) _yaw += MathF.Min(1f, k) * dy;
        _pitch = k <= 0.95f && MathF.Abs(pitchT - _pitch) >= 0.005f ? _pitch + k * (pitchT - _pitch) : pitchT;
        _roll = k <= 0.95f && MathF.Abs(rollT - _roll) >= 0.005f ? _roll + k * (rollT - _roll) : rollT;
        if (Node3D.CockpitCamera is { } cam)
        {
            // game yaw is to the right and Godot's Z is mirrored: a right turn is a negative Y rotation here
            cam.Basis = Sway(dt) * Basis.FromEuler(new Vector3(-_pitch, -_yaw, _roll), EulerOrder.Yxz);   // the Z mirror negates pitch and yaw, not roll
            cam.Fov = I76.Sim.Views.ViewFov.Main;
        }
        // arms rise past ±58° / 53° to the side windows (the handguns): the sim moves them with the next tick
        _wantArm[0] = (_state == 4 || _mouseHead.HasOffset) && _yaw > 1.0123f;
        _wantArm[1] = (_state == 0 || _mouseHead.HasOffset) && _yaw < -0.9250f;
    }

    // ---- head sway: the eye tilts with the car's acceleration; view only ----

    private readonly I76.Sim.Views.HeadSway _sway = new();

    /// <summary>The sway stepped one frame, as a rotation in the eye's frame applied after the head turn (Euler · Sway · Eye).</summary>
    private Basis Sway(float dt)
    {
        var rot = Car.Rot;
        _sway.Step(Car.Accel, rot.Right, rot.Forward, dt);
        var (r, u, f) = _sway.Basis(Car.P.Track, Car.P.Wheelbase);
        // the game's rows as columns, conjugated by the Z mirror: x and y keep their axes' z negated, z is negated whole
        static Vector3 M(System.Numerics.Vector3 v) => new(v.X, v.Y, -v.Z);
        return new Basis(M(r), M(u), -M(f));
    }

    private void BinoHead(float dt)
    {
        float yawT = BinoGlance(dt) * Mathf.Pi / 180, pitchT = 0;
        if (Controls.Down("pilot_glance_target") && Combat?.RadarTarget.GetValueOrDefault(Car) is { } t)
        {
            var d = t.Pos.ToVector3() - Car.Pos.ToVector3();
            var f = Car.Rot.Forward;
            float b = Mathf.Wrap(Mathf.Atan2(d.X, d.Z) - Mathf.Atan2(f.X, f.Z), -Mathf.Pi, Mathf.Pi);
            if (b > -130 * Mathf.Pi / 180 && b < 160 * Mathf.Pi / 180) yawT = b;
            float e = Mathf.Atan2(d.Y, new Vector2(d.X, d.Z).Length());
            pitchT = -Mathf.Clamp(e, -16 * Mathf.Pi / 180, 16 * Mathf.Pi / 180);
        }
        float k = 2 * dt;   // the cockpit eases at 4 dt
        float dy = Mathf.Wrap(yawT - _yaw, -Mathf.Pi, Mathf.Pi);
        if (MathF.Abs(dy) >= 0.005f) _yaw += k * dy;
        _pitch = k <= 0.95f && MathF.Abs(pitchT - _pitch) >= 0.005f ? _pitch + k * (pitchT - _pitch) : pitchT;
        _roll = 0;
        _wantArm[0] = _wantArm[1] = false;
        if (Node3D.CockpitCamera is { } cam)
        {
            cam.Basis = Sway(dt) * Basis.FromEuler(new Vector3(-_pitch, -_yaw, 0), EulerOrder.Yxz);
            // 8x: tan(h/2) = 1/8 across, so 0.75/8 down on 4:3 (10.71 degrees)
            cam.Fov = Mathf.RadToDeg(2 * MathF.Atan(0.75f / CameraZoom));
        }
    }

    // ---- PRND21 ----

    private int _gear = -1;
    private static readonly string[] GearAnchors = ["park", "reverse", "neutral", "drive", "second", "first"];

    private void Gear()
    {
        int g = Car.GearLever;
        if (g == _gear || g < 0 || g >= GearAnchors.Length) return;
        if (_gear >= 0) Sound("vshif1a.wav");
        _gear = g;
        Panels.Clear("zgear101.map");
        Panels.StampAt("prndback", "prnd");
        Panels.StampAt("arrow", GearAnchors[g]);
    }

    // ---- compass ----

    private float _compass = float.NaN;

    private void Compass()
    {
        var f = Car.Rot.Forward;
        float deg = Mathf.PosMod(Mathf.RadToDeg(Mathf.Atan2(f.X, f.Z)), 360f);
        if (MathF.Abs(deg - _compass) < 0.5f) return;
        _compass = deg;
        Panels.Window("zcm_.map", "compass_window", "left", "right", deg / 360f);
    }

    // ---- damage panel ----

    private readonly Dictionary<string, int> _parts = [];

    /// <summary>The panel's five bands: 100 exactly is the unlit plate, then green, yellow, red, and dark at 0.</summary>
    private static int Band(int pct) => pct == 100 ? 0 : pct >= 67 ? 1 : pct >= 34 ? 2 : pct >= 1 ? 3 : pct == 0 ? 4 : -1;
    private static readonly string[] PartSuffix = ["_off", "_grn", "_ylw", "_red", "_drk"];

    private void DamagePanel()
    {
        if (Car.Health is not { } h) return;
        static int Pct(int cur, int max) => max <= 0 ? 0 : (int)(cur * (100f / max) + 0.5f);
        var items = new List<(string Anchor, string Sprite, int Pct)>
        {
            ("engine", "engine", h.Engine is { } e ? Pct(e.Hp, e.Max) : 100),
            ("suspen", "suspen", h.Suspension is { } s ? Pct(s.Hp, s.Max) : 100),
            ("brakes", "brakes", h.Brake is { } b ? Pct(b.Hp, b.Max) : 100),
        };
        foreach (var (anchor, slot) in new[] { ("rrtire", 4), ("rltire", 5), ("frtire", 0), ("fltire", 1) })
            items.Add((anchor, "tire", h.Slots[slot] is { } w ? Pct(w.Hp, w.Max) : 100));
        string[] arm = ["farm", "larm", "rarm", "barm"], chas = ["fchas", "lchas", "rchas", "bchas"];
        for (int z = 0; z < 4; z++)
        {
            // a helicopter's hits take its one pool (the helicopter's damage), never the zones, so the original's plates stay unlit
            // however hurt it is; ours show the pool on every armour and chassis plate (docs/deviations.md, #38)
            if (Car.Heli is { } heli)
            {
                int pool = Pct(heli.Hp, heli.MaxHp);
                items.Add((arm[z], arm[z], pool));
                items.Add((chas[z], chas[z], pool));
                continue;
            }
            items.Add((arm[z], arm[z], Pct(h.Armour[z], h.ArmourMax[z])));
            items.Add((chas[z], chas[z], Pct(h.Chassis[z], h.ChassisMax[z])));
        }
        bool changed = false;
        foreach (var it in items)
        {
            int band = Band(it.Pct);
            if (band < 0 || _parts.TryGetValue(it.Anchor, out int was) && was == band) continue;
            if (_parts.ContainsKey(it.Anchor) && band == 4) Sound("cwstat.wav");
            _parts[it.Anchor] = band;
            changed = true;
        }
        if (!changed) return;
        Panels.Clear("zsy_.map");
        foreach (var it in items)
            if (_parts.TryGetValue(it.Anchor, out int band)) Panels.StampAt(it.Sprite + PartSuffix[band], it.Anchor);
    }

    // ---- weapons panel ----

    private sealed class Row
    {
        public int Housing, Diode = -1, Value = -1;
        public bool On;
        public int[] Digits = [10, 10, 10, 10];
    }
    private Row[]? _rows;
    private int _separator = -1;
    private static readonly string[] Places = ["ones", "tens", "hunds", "thous"];
    private static readonly string[] DiodeSprite = ["off", "green", "yellow", "red", "drk"];

    private static string Res(string name) => name.StartsWith('3') ? name[1..] : name;   // full-size art drops the '3'

    /// <summary>The weapons panel redraws on its next update whatever moved (its rows and housings kept): a look change.</summary>
    private bool _repaintWeapons;

    private void WeaponsPanel()
    {
        if (Car.Armory is not { } a) return;
        var ws = a.Weapons.Take(5).ToList();
        bool dirty = _repaintWeapons, force = _repaintWeapons;
        _repaintWeapons = false;
        if (_rows is null || _rows.Length != ws.Count)
        {
            // one of five housings per row, chosen at random once
            _rows = ws.Select(_ => new Row { Housing = 1 + _rng.Next(5) }).ToArray();
            int lastFront = -1;
            for (int i = 0; i < ws.Count; i++) if (ws[i].MountKind is 1 or 4) lastFront = i;
            _separator = lastFront + 1;
            dirty = force = true;
        }
        for (int i = 0; i < ws.Count; i++)
        {
            var w = ws[i]; var row = _rows[i];
            bool on = i == a.Selected || a.Group.Contains(i);
            int diode = Band(w.MaxHp <= 0 ? 0 : (int)((float)w.Hp / w.MaxHp * 100));
            if (on != row.On || diode != row.Diode) { row.On = on; row.Diode = diode; dirty = true; }
            if (Roll(row.Digits, w.Ammo, force)) dirty = true;
        }
        if (!dirty) return;
        Panels.Clear("zbk_.map");
        for (int i = 0; i < ws.Count; i++)
        {
            var w = ws[i]; var row = _rows[i]; int n = i + 1;
            Panels.StampAt("housing" + row.Housing, $"bracket_{n}");
            if (row.Diode >= 0) Panels.StampAt(DiodeSprite[row.Diode], $"diode_{n}");
            Panels.StampAt(Res(row.On ? w.Def.PlateOn : w.Def.PlateOff), $"dymo_{n}");
            for (int p = 0; p < 4; p++) Panels.VWindow("zbk_.map", $"num_{Places[p]}_{n}", "top", "bottom", row.Digits[p] * 0.1f);
        }
        if (_separator >= 0 && _separator < 5) Panels.StampAt("sepbar", $"separator_{_separator + 1}");
    }

    /// <summary>
    /// The rolling counter: each digit that differs from the value's steps down
    /// by one per update (an increase rolls down through 9). True if
    /// any digit moved.
    /// </summary>
    private bool Roll(int[] shown, int value, bool force)
    {
        bool moved = false;
        value = System.Math.Clamp(value, 0, 9999);
        for (int step = 0; step < System.Math.Max(_steps, force ? 1 : 0); step++)
            for (int p = 0; p < 4; p++)
            {
                int d = value / (int)System.Math.Pow(10, p) % 10;
                if (shown[p] == d && !force) continue;
                if (force) shown[p] = d;
                else { shown[p] -= 1; if (shown[p] < 0) shown[p] = 9; }
                moved = true;
            }
        return moved;
    }

    // ---- specials panel ----

    // the port's restored cut specials (12..14): the Fuzz-Buster's and the Dobbs Pipe's plates are lettered (PlateLettering), the
    // Spiked Hubs' ships in the sheet, which the original's plate table skips
    private static readonly string[] SpecialNames = ["sp_empty", "radar", "nitrous", "blower", "xaust", "structo", "curb", "mud", "heated", "cuphldr", "dash_mary", "tire_covr", "fuzz", "dobbs", "spiked", "dust"];
    private Row[]? _specRows;

    private void SpecialsPanel()
    {
        if (Car.Health is not { } h) return;
        var specs = Enumerable.Range(0, 3).Select(i => h.Slots[17 + i] as I76.Sim.Damage.SpecialPart).ToArray();
        bool dirty = false, force = false;
        // one of the weapons panel's five housings per row, chosen at random on the first draw: the olive plate
        // the dymo label and the counters sit on
        if (_specRows is null) { _specRows = specs.Select(_ => new Row { Housing = 1 + _rng.Next(5) }).ToArray(); dirty = force = true; }
        for (int i = 0; i < 3; i++)
        {
            var s = specs[i]; var row = _specRows[i];
            bool on = s is not null && (s.Charges >= 1 && s.SwitchedOn != 0 || s.Type == I76.Sim.Trip.PartsDatabase.FuzzBuster && s.Hp > 0 && _fuzzLit
                || s.Type == I76.Sim.Trip.PartsDatabase.ReindeerDust && I76.Sim.Vehicles.Specials.Flying(Car));
            int diode = s is null ? -1 : Band(s.Max <= 0 ? 0 : (int)((float)s.Hp / s.Max * 100));
            if (on != row.On || diode != row.Diode) { row.On = on; row.Diode = diode; dirty = true; }
            if (Roll(row.Digits, s?.Charges ?? 0, force)) dirty = true;
        }
        if (!dirty) return;
        Panels.Clear("zbks_.map");
        for (int i = 0; i < 3; i++)
        {
            var s = specs[i]; var row = _specRows[i]; int n = i + 1;
            Panels.StampAt("housing" + row.Housing, $"sp_bracket_{n}");
            // an empty slot (type 0) keeps the housing's own EMPTY plate and 0000: no plate, diode or counter is drawn
            if (s is null || s.Type == 0) continue;
            int type = s.Type < 0 || s.Type >= SpecialNames.Length ? 0 : s.Type;
            Panels.StampAt(SpecialNames[type] + (row.On ? "_on" : "_off"), $"sp_dymo_{n}");
            if (row.Diode >= 0) Panels.StampAt(DiodeSprite[row.Diode], $"sp_diode_{n}");
            for (int p = 0; p < 4; p++) Panels.VWindow("zbks_.map", $"sp_num_{Places[p]}_{n}", "top", "bottom", row.Digits[p] * 0.1f);
        }
    }

    // ---- the port's hand-held weapons' frames (docs/deviations.md) ----

    /// <summary>The hand-held whose frames the strips are being made for or hold (the .45: the install's own, nothing to make).</summary>
    private I76.Sim.Weapons.HandKind _handDrawn;
    /// <summary>A hand-held's frames are asked for and not in the strips yet: the arms draw nothing meanwhile, never the .45.</summary>
    private bool _handPending;
    private bool _handMissingLogged;

    /// <summary>
    /// The session's made strips, by hand-held, driver, look, frame size (a pack's upscales are bigger) and arm: a mission after the
    /// first, or a look switched back, takes them as they are. Main thread only.
    /// </summary>
    private static readonly Dictionary<(I76.Sim.Weapons.HandKind Kind, int Driver, bool Retro, int Width, bool Left), HandArt.Img?[]> MadeStrips = [];

    /// <summary>A clear frame: what an arm shows while its hand-held's frames are not made.</summary>
    private static ImageTexture? _clearArm;

    /// <summary>The car's hand slot, as its arms carry it (both the same): the .45 unless the variant names a hand-held.</summary>
    private I76.Sim.Weapons.HandKind Hand =>
        Car.Armory?.Handguns.OfType<I76.Sim.Weapons.Weapon>().Select(w => I76.Sim.Weapons.HandWeapons.OfDef(w.Def)?.Kind).FirstOrDefault(k => k is not null)
        ?? I76.Sim.Weapons.HandKind.Pistol;

    /// <summary>
    /// The hand-held's arm frames made behind the loading card (the mission's build waits for them): a step a frame until the worker
    /// is done, so the first glance of the mission, however soon, draws them. Nothing for the .45. The time it took is logged.
    /// </summary>
    public IEnumerable<object?> HandHeldSteps()
    {
        var kind = Hand;
        if (kind == I76.Sim.Weapons.HandKind.Pistol || _armR.Member is null) yield break;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        if (kind != _handDrawn) HandHeldFrames();
        while (_handWork is { } w && !w.Wait(5)) yield return null;
        TakeHandHeldFrames();
        GD.Print($"cockpit: {kind} arm frames ready behind the loading card in {clock.ElapsedMilliseconds} ms");
    }

    /// <summary>
    /// A hand-held in the hand: both arms' strips made again with it in the .45's place (<see cref="HandArt"/>), from the frames as they
    /// are drawn (the originals in the 1997 look, a pack's upscales in the modern one), the other drivers' strips telling the gun apart;
    /// or the session's, made before. The frames are read here (the texture cache is the main thread's), the drawing done on a worker.
    /// </summary>
    private void HandHeldFrames()
    {
        var kind = Hand;
        if (kind == I76.Sim.Weapons.HandKind.Pistol) return;
        _handDrawn = kind;
        _handPending = true;
        bool retro = Faithful;
        HandArt.Img? Load(string stem) =>
            Resolver.FindByStem(stem) is { } m && Textures.GetDrawnRgba(m) is var (t, _) ? new HandArt.Img(t.Width, t.Height, t.Rgba) : null;
        HandArt.Img?[] Strip(char side, int v) =>
            [.. Enumerable.Range(1, 6).Select(i => Load($"zh{side}45{v}{i:00}")), .. Enumerable.Range(1, 3).Select(i => Load($"zs{side}45{v}{i:00}"))];
        var made = new List<(bool Left, HandArt.Img?[] Frames)>();
        var todo = new List<(bool Left, (I76.Sim.Weapons.HandKind, int, bool, int, bool) Key, HandArt.Img?[] Mine, List<HandArt.Img?[]> Others)>();
        foreach (bool left in (bool[])[false, true])
        {
            char side = left ? 'l' : 'r';
            var mine = Strip(side, LightVariant);
            var key = (kind, LightVariant, retro, mine.FirstOrDefault(f => f is not null)?.W ?? 0, left);
            if (MadeStrips.TryGetValue(key, out var kept)) { made.Add((left, kept)); continue; }
            todo.Add((left, key, mine, [.. Enumerable.Range(1, 5).Where(v => v != LightVariant).Select(v => Strip(side, v))]));
        }
        int ticket = ++_handTicket;
        if (todo.Count == 0) { _handWork = System.Threading.Tasks.Task.FromResult<(int, List<(bool, HandArt.Img?[])>?)>((ticket, made)); return; }
        _handWork = System.Threading.Tasks.Task.Run(() =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                foreach (var t in todo)
                {
                    var frames = HandArt.Strip(t.Mine, kind, t.Left, retro, t.Others);
                    lock (MadeStrips) MadeStrips[t.Key] = frames;
                    made.Add((t.Left, frames));
                }
                GD.Print($"cockpit: {kind} arm frames made in {clock.ElapsedMilliseconds} ms ({(retro ? "1997" : "modern")} look, {todo.Count} arm{(todo.Count == 1 ? "" : "s")})");
                return (ticket, made);
            }
            catch (Exception ex) { GD.PrintErr($"cockpit: the {kind} frames could not be made: {ex}"); return (ticket, (List<(bool, HandArt.Img?[])>?)null); }
        });
    }

    private int _handTicket;
    private System.Threading.Tasks.Task<(int Ticket, List<(bool Left, HandArt.Img?[] Frames)>? Made)>? _handWork;

    /// <summary>The worker's frames, once done, into the strips (the latest asked for only: a look switched meanwhile asks again).</summary>
    private void TakeHandHeldFrames()
    {
        if (_handWork is not { IsCompleted: true } w) return;
        _handWork = null;
        var (ticket, made) = w.Result;
        if (ticket != _handTicket || made is null) return;
        foreach (var (left, frames) in made)
        {
            var (raise, shot) = left ? (_armL, _shotL) : (_armR, _shotR);
            for (int i = 0; i < frames.Length; i++)
            {
                if (frames[i] is not { } f) continue;
                var img = Godot.Image.CreateFromData(f.W, f.H, false, Godot.Image.Format.Rgba8, f.Px);
                // capture hook: I76_HAND_ART_DUMP=DIR writes the frames as drawn (r/l, raise 0..5, shot 6..8)
                if (System.Environment.GetEnvironmentVariable("I76_HAND_ART_DUMP") is { Length: > 0 } dump) img.SavePng(System.IO.Path.Combine(dump, $"{(left ? 'l' : 'r')}{i}.png"));
                var tex = ImageTexture.CreateFromImage(img);
                if (i < 6) { if (i + 1 < raise.Tex.Length) raise.Tex[i + 1] = tex; }
                else if (i - 5 < shot.Tex.Length) shot.Tex[i - 5] = tex;
            }
        }
        _handPending = false;
        _armShown[0] = _armShown[1] = (-1, -1);
    }

    // ---- the Dobbs Pipe (the port's restored cut special, docs/hidden-content.md §6.8) ----

    private DobbsPipe? _pipe;

    /// <summary>The pipe in the driver's mouth: in the cockpit view with the 3D dash alone (not the 2D dash, the binoculars, the chase views or the weapon camera), while the special is whole.</summary>
    private void Pipe(bool pit, float dt)
    {
        bool want = Node3D.CockpitCamera is not null
            && I76.Sim.Views.OwnCar.PipeShown(pit, Node3D.Dash3D, Binoculars, I76.Sim.Vehicles.Specials.Working(Car, I76.Sim.Trip.PartsDatabase.DobbsPipe) is not null);
        if (!want) { if (_pipe is not null) _pipe.Visible = false; return; }
        if (_pipe is null)
        {
            _pipe = new DobbsPipe { Name = "DobbsPipe", Smoke = SmokeSprite() };
            Node3D.CockpitCamera!.AddChild(_pipe);
        }
        _pipe.Build(Faithful, CarNode.CockpitLayer);
        _pipe.Visible = true;
    }

    /// <summary>The white damage smoke's first frame (xwp1_101), as it is drawn, for the pipe's wisp.</summary>
    private Texture2D? SmokeSprite()
    {
        if (Drawn("xwp1_101") is not var (img, _)) return null;
        return ImageTexture.CreateFromImage(img);
    }

    // ---- the Fuzz-Buster (the port's restored cut special, docs/hidden-content.md §6.8) ----

    /// <summary>The car's Fuzz-Buster warning this frame (the sim's, Combat.Fuzz; a network client's from the server), or none.</summary>
    private I76.Sim.Weapons.Combat.FuzzWarning? Fuzz =>
        Combat is not null && Combat.Fuzz.TryGetValue(Car, out var f) && I76.Sim.Vehicles.Specials.Working(Car, I76.Sim.Trip.PartsDatabase.FuzzBuster) is not null ? f : null;

    /// <summary>The plate is lit this frame: steady while a radar holds the car, flashing three times a second for a missile ready, eight for one in the air.</summary>
    private bool _fuzzLit;
    private int _fuzzLevel;
    private double _fuzzNextBeep, _fuzzClock;
    private static AudioStreamWav? _fuzzBeep;

    /// <summary>
    /// The driver's warning, in every view (the driver hears it, the plate shows it with the panels): a chirp when a radar takes the car,
    /// a beep twice a second while a radar missile is ready for it, six a second while one flies at it; the plate lights with it.
    /// </summary>
    private void FuzzAlert(float dt)
    {
        _fuzzClock += dt;
        int level = Fuzz?.Level ?? 0;
        double period = level switch { 3 => 1.0 / 8, 2 => 1.0 / 3, _ => 0 };
        _fuzzLit = level == 1 || level > 1 && (_fuzzClock % period) < period / 2;
        if (level > _fuzzLevel || level >= 2 && _fuzzClock >= _fuzzNextBeep)
        {
            Node3D.Cue(_fuzzBeep ??= Beep(), "fuzzbeep");
            _fuzzNextBeep = _fuzzClock + (level == 3 ? 1.0 / 6 : 0.5);
        }
        _fuzzLevel = level;
    }

    /// <summary>The Fuzz-Buster's beep, made here (no sound of the game's): a 70 ms two-tone chirp, 2.2 then 2.9 kHz, with soft edges.</summary>
    private static AudioStreamWav Beep()
    {
        const int Rate = 22050, N = Rate * 70 / 1000;
        var data = new byte[N * 2];
        double phase = 0;
        for (int i = 0; i < N; i++)
        {
            double t = (double)i / N, f = t < 0.5 ? 2200 : 2900;
            phase += 2 * Math.PI * f / Rate;
            double env = Math.Min(1, Math.Min(t / 0.08, (1 - t) / 0.15));
            short v = (short)(Math.Sin(phase) * env * 0.35 * short.MaxValue);
            data[2 * i] = (byte)v; data[2 * i + 1] = (byte)(v >> 8);
        }
        return new AudioStreamWav { Data = data, Format = AudioStreamWav.FormatEnum.Format16Bits, MixRate = Rate, Stereo = false };
    }

    /// <summary>
    /// The Fuzz-Buster on the radar: the warning's bearing as a red mark inside the scope's rim (the scope redraws a few times a second,
    /// so it stays lit while the plate flashes); and the cars
    /// it hears (police cars, radar-armed cars) past the range circle out to 1.25 times the range, on the rim at their bearing.
    /// </summary>
    private void FuzzRadar(Image img, float range, int iw, int ih, int k)
    {
        if (I76.Sim.Vehicles.Specials.Working(Car, I76.Sim.Trip.PartsDatabase.FuzzBuster) is null || Combat is null) return;
        var at = Car.Pos.ToVector3();
        foreach (var v in Combat.World.Vehicles)
        {
            if (v == Car || v.Wreck || !I76.Sim.Weapons.Combat.IsLive(v) || !I76.Sim.Vehicles.Specials.RadarEmitter(v)) continue;
            var d = Car.Rot.ToLocal(v.Pos.ToVector3() - at);
            float r = MathF.Sqrt(d.X * d.X + d.Z * d.Z);
            if (r <= range || r > range * I76.Sim.Vehicles.Specials.FuzzRangeFactor) continue;
            img.FillRect(BlipRect(0.97f * d.X / r, 0.97f * d.Z / r, 2, iw, ih, k), BlipColour(0x69));
        }
        if (Fuzz is { } f)
        {
            var red = new Color(1f, 0.15f, 0.1f);
            for (int i = 0; i < 3; i++)
            {
                float rr = 0.80f + 0.07f * i;
                img.FillRect(BlipRect(rr * MathF.Sin(f.Bearing), rr * MathF.Cos(f.Bearing), 2, iw, ih, k), red);
            }
        }
    }

    // ---- steering wheel and arms ----

    private (string? Member, ImageTexture?[] Tex) _wheelFrames, _armR, _armL;
    private float _wheel = 9;
    private int _wheelShown = -1;

    private void Wheel(float dt)
    {
        float s = Mathf.Clamp(Car.Steer, -0.9999f, 0.9999f);
        int tgt = s < 0 ? 9 + (int)(27 * -s) : 9 + (int)(9 * -s);
        float k = 2 * dt;
        _wheel = k > 0.95f || MathF.Abs(tgt - _wheel) < 0.005f ? tgt : _wheel + k * (tgt - _wheel);
        int frame = System.Math.Clamp((int)MathF.Round(_wheel), 1, 36);
        if (frame == _wheelShown || _wheelFrames.Member is null || _wheelFrames.Tex[frame] is not { } t) return;
        _wheelShown = frame;
        Materials.OverrideTexture(_wheelFrames.Member, t);
    }

    private (string? Member, ImageTexture?[] Tex) _shotR, _shotL;
    private readonly bool[] _wantArm = new bool[2];
    private readonly (int Axis, int Frame)[] _armShown = [(-1, -1), (-1, -1)];

    /// <summary>Whether the glance wants an arm raised to its window (crew channel 1 right, 2 left): the driver's input for the arms (<see cref="Vehicle.Arms"/>).</summary>
    public bool WantArm(int ch) => _wantArm[ch - 1];

    /// <summary>The arms as the sim has them (CrewArms, stepped once a tick): the raise strip's frame, or the shot's.</summary>
    private void Arms()
    {
        for (int i = 0; i < 2; i++)
        {
            var a = Car.Arms[i + 1];
            var (raise, shot) = i == 0 ? (_armR, _shotR) : (_armL, _shotL);
            int frame = System.Math.Clamp(a.Cur, 0, a.Axis == 0 ? 5 : 2) + 1, axis = a.Axis;
            // the Ingram's shots leave the arm raised (HandWeapons.HoldsArm): while its trigger is held the shot frames shake it, 15 a second
            if (axis == 0 && frame == 6 && Car.Armory?.Handguns[i] is { WasFiring: true } hg && !I76.Sim.Weapons.HandWeapons.HoldsArm(hg.Def))
                (axis, frame) = (1, 1 + (int)(_t * 15) % 3);
            if ((frame, axis) == (_armShown[i].Frame, _armShown[i].Axis) || raise.Member is null) continue;
            var tex = axis == 1 ? shot.Tex[frame] : raise.Tex[frame];
            // a hand-held's frames not made yet: no arm rather than the .45 (they are made behind the loading card, HandHeldSteps)
            if (_handPending)
            {
                if (!_handMissingLogged) { _handMissingLogged = true; GD.PrintErr($"cockpit: the {_handDrawn}'s arm frames are not made yet: the arms are left out until they are"); }
                if (_clearArm is null)
                {
                    var clear = Godot.Image.CreateEmpty(1, 1, false, Godot.Image.Format.Rgba8);
                    clear.Fill(new Color(0, 0, 0, 0));
                    _clearArm = ImageTexture.CreateFromImage(clear);
                }
                tex = _clearArm;
                frame = -frame;     // shown as "none", so the made frame replaces it the moment it is in
            }
            if (tex is null) continue;
            _armShown[i] = (axis, frame);
            Materials.OverrideTexture(raise.Member, tex);
        }
    }

    // ---- radar ----

    private readonly Image?[] _radarF = new Image?[31], _radarB = new Image?[31];
    private string? _radarMember;
    private int _radarCur, _radarPrev;
    private double _radarNext, _t;
    private readonly Dictionary<Vehicle, double> _sweptAt = [];
    /// <summary>The 256-colour palette the panels' bitmaps use (the radar's blip colours are indices into it).</summary>
    public I76.Formats.Imaging.Palette? Palette { get; init; }
    private bool _ledAny;
    /// <summary>Extra radar blips with their own colour: CTF's flags (class 0x5b, in the team's colour), each as a sim position and a colour. The vehicles' rule of range applies.</summary>
    public Func<IEnumerable<(System.Numerics.Vector3 Pos, Color Colour)>>? Blips { get; set; }
    public int RadarRange => Combat?.RadarRange.GetValueOrDefault(Car, 1) ?? 1;   // 0: 100 m, 1: 600 m: the sim's radar (R flips it)
    public bool RadarOn { get; set; } = true;  // radar +0xc bit 0

    private void Radar()
    {
        _t += GetProcessDeltaTime();
        if (_radarMember is null || Combat is null) return;
        // the radar object (class 0x22) is built switched on at range 1 with the cockpit's radar part, special or not
        bool has = RadarOn;
        Image? frame;
        if (WeaponCamera() is { } cam) { UploadRadar(cam); return; }
        var locked = has ? Combat.RadarTarget.GetValueOrDefault(Car) : null;
        if (!has) frame = _radarF[30];
        else if (locked is not null)
        {
            // flag 0x10 (a target selected): the sweep stops and the locked frame ZRADBnnn follows the target's bearing
            // the frame is written into the sweep's current step, the step it left stays where the sweep stopped: the ping
            // window below runs from there to the target's bearing, and the sweep resumes from the target's frame
            var d = Car.Rot.ToLocal(locked.Pos.ToVector3() - Car.Pos.ToVector3());
            _radarCur = I76.Sim.Weapons.RadarScope.LockedFrame(d.X, d.Z);
            frame = _radarB[_radarCur] ?? _radarF[30];
        }
        else
        {
            if (_t < _radarNext) return;
            _radarPrev = _radarCur;
            while (_radarNext < _t) { _radarNext += 0.2; _radarCur = I76.Sim.Weapons.RadarScope.NextSweep(_radarCur); }
            frame = _radarF[_radarCur];
        }
        if (frame is null) return;
        var img = (Image)frame.Duplicate();
        // a newly picked target's byte is 0 (the target pick and the GOG build's E/Q: the one it replaces goes back to 0x69)
        if (locked != _radarPicked)
        {
            if (_radarPicked is not null) _sweptAt.Remove(_radarPicked);
            if (locked is not null) _sweptAt[locked] = _t;
            _radarPicked = locked;
        }
        // a pack's frame is k texels a pixel: the scope's places and the stamps are the original's pixels times k
        int k = System.Math.Max(1, img.GetWidth() / _radarBaseW), iw = img.GetWidth(), ih = img.GetHeight();
        if (has)
        {
            Panels.StampInto(img, k, "zrad.map", RadarRange == 0 ? "range_1" : "range_3", "range_pos");
            float R = RadarRange == 0 ? 100 : 600;
            bool any = false, pinged = false;
            foreach (var v in Combat.World.Vehicles)
            {
                if (v.Wreck || !Combat.IsContact(Car, v)) continue;   // the contact list: 600 m on the ground, no dead or engine-off car
                any = true;   // the LED and the growl: any listed car, on the scope or past its range circle
                if (I76.Sim.Weapons.RadarScope.Project(Car.Rot, Car.Pos.ToVector3(), v.Pos.ToVector3(), R) is not var (nx, nz)) continue;
                // the sweep pings at its steps; a locked radar every tick, for every car but the target in the window from the
                // step the sweep stopped on to the target's bearing: the original's beeping while a target is held
                bool inWedge = v != locked && (locked is null || _steps > 0) && I76.Sim.Weapons.RadarScope.InPingWedge(_radarPrev, _radarCur, nx, nz);
                if (inWedge) { if (!pinged) { RadarPing(); pinged = true; } _sweptAt[v] = _t; }   // every pass pings; blips in one step share the sound
                // (a raw bitmap row: bottom-up, as the image stores it)
                // no team colours: palette index 0x69 when listed, 0 as the sweep passes or it is picked, +3 a second back to
                // 0x69; the target 0xff, which the 1997 CD build never writes (its target fades as the others do)
                bool soft = I76.Game.World.SoftwareLook.Active;
                int ci = !soft && Combat.RadarTarget.GetValueOrDefault(Car) == v ? 0xff
                    : _sweptAt.TryGetValue(v, out var st) ? System.Math.Min(0x69, (int)(3 * (_t - st))) : 0x69;
                img.FillRect(BlipRect(nx, nz, 2, iw, ih, k), soft ? SoftwareBlip(ci) : BlipColour(ci));
            }
            FuzzRadar(img, R, iw, ih, k);
            if (Blips is { } blips)
                foreach (var (fp, fc) in blips())
                {
                    if (I76.Sim.Weapons.RadarScope.Project(Car.Rot, Car.Pos.ToVector3(), fp, R) is not var (nx, nz)) continue;
                    img.FillRect(BlipRect(nx, nz, 3, iw, ih, k), fc);
                }
            if (any && !_ledAny) Sound("cgrowl.wav");
            _ledAny = any;
            Panels.StampInto(img, k, "zrad.map", any ? "radled_1" : "radled_2", "led_pos");
        }
        UploadRadar(img);
    }

    /// <summary>
    /// A blip's square on a radar frame of w x h texels at k texels a pixel: size x size of the original's pixels at
    /// (99 + 51 x, 65 + 51 z), the scope's centre and radius in the original frame's pixels, kept inside the frame.
    /// </summary>
    public static Rect2I BlipRect(float nx, float nz, int size, int w, int h, int k)
    {
        int px = System.Math.Clamp((int)(99 + 51 * nx), 0, w / k - size);
        int py = System.Math.Clamp((int)(65 + 51 * nz), 0, h / k - size);
        return new Rect2I(px * k, py * k, size * k, size * k);
    }

    private Vehicle? _radarPicked;
    /// <summary>The radar frame's original width, so its scale is known whatever is drawn.</summary>
    private int _radarBaseW = 256;

    /// <summary>The radar's current picture's texels per original pixel (a pack's frames; the weapon camera's is 1).</summary>
    public int RadarScale { get; private set; } = 1;

    /// <summary>CRADAR.WAV: its header's one voice, so a ping asked for while one sounds is dropped (a held target beeps at the sample's length).</summary>
    private void RadarPing()
    {
        if (Audio?.Get("cradar.wav") is { } s) Node3D.OneShotSingle("cradar.wav", s, bus: I76.Game.Boot.AudioMix.Cues);
    }
    private readonly Color?[] _softBlips = new Color?[256];

    /// <summary>
    /// A blip's palette index as the GOG build draws it. The mission palette's slot 255 is black (1,1,1), invisible on the
    /// green screen: the target's blip is drawn white, the colour a Windows 8-bit palette gives its last static slot.
    /// </summary>
    private Color BlipColour(int ci) => ci == 0xff ? Colors.White
        : Palette is { } pal ? Color.Color8(pal[ci].R, pal[ci].G, pal[ci].B) : new Color(ci / 255f, ci / 255f, ci / 255f);

    /// <summary>The Software renderer's blip: the 1997 CD build's green for the byte (SoftwarePalette.RadarGreen), as its palette entry.</summary>
    private Color SoftwareBlip(int ci)
    {
        if (_softBlips[ci] is { } c) return c;
        var (r, g, b) = I76.Formats.Imaging.SoftwarePalette.RadarGreen(ci);
        c = Palette is { } pal && I76.Formats.Imaging.SoftwarePalette.RadarBlip(pal, ci) is var i ? Color.Color8(pal[i].R, pal[i].G, pal[i].B) : new Color(r, g, b);
        return (_softBlips[ci] = c).Value;
    }

    private void UploadRadar(Image img)
    {
        RadarScale = System.Math.Max(1, img.GetWidth() / _radarBaseW);
        // a look change or the weapon camera (always the original's 256x128) changes the picture's size: a new picture, not an update
        if (_radarTex is null) _radarTex = ImageTexture.CreateFromImage(img);
        else if (_radarTex.GetWidth() != img.GetWidth() || _radarTex.GetHeight() != img.GetHeight()) _radarTex.SetImage(img);
        else _radarTex.Update(img);
        if (System.Environment.GetEnvironmentVariable("I76_PIT_DUMP") is { } dir && Godot.Engine.GetProcessFrames() >= 15 && !_radarDumped) { img.SavePng(System.IO.Path.Combine(dir, "radar.png")); _radarDumped = true; }
        if (!_radarBound) { Materials.OverrideTexture(_radarMember!, _radarTex); _radarBound = true; }
    }

    // ---- Toggle Weapon Cam: the turret's view in the radar screen ----

    private Image? _radarMask;
    private bool[]? _radarClear;   // the mask's corners outside the box, left transparent as the radar frames' are
    private SubViewport? _wcamView;
    private Camera3D? _wcamCam;
    /// <summary>The backdrop key: the camera's clear colour, replaced by the two greys; no object is this colour.</summary>
    private static readonly Color WcamKey = new(1, 0, 1);

    /// <summary>
    /// The radar picture while the weapon camera shows (the flag set, a target held, a turret, the radar on and
    /// zradmask.map found), else null: the turret's view read back from its 256x128 viewport,
    /// the two greys behind it, remapped to the green ramp by luminance, the mask over it. Raw rows, bottom-up.
    /// </summary>
    private Image? WeaponCamera()
    {
        var turret = Combat is null || !RadarOn || _radarMask is null || !Combat.RadarCamera.Contains(Car) || Combat.RadarTarget.GetValueOrDefault(Car) is null
            ? null : Car.Armory?.Weapons.LastOrDefault(w => w.Style == 3);
        if (turret is null)
        {
            if (_wcamView is not null) _wcamView.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            return null;
        }
        if (_wcamView is null)
        {
            _wcamView = new SubViewport { Size = new Vector2I(256, 128), Name = "WeaponCam", RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            // 2 * atan(64 / 424.2): the engine's 135 degrees clamped, zoom 8 (focal length 424.2 px), over 128 rows
            _wcamCam = new Camera3D { Fov = 17.16f, KeepAspect = Camera3D.KeepAspectEnum.Height, Near = 0.05f, Far = 4000, Current = true,
                // no terrain, no sky, and not the interior
                CullMask = 0xFFFFFu & ~World.TerrainNode.TerrainLayer & ~World.TerrainNode.SkyFogLayer & ~CarNode.CockpitLayer & ~SmokeLayer.QuadLayer,
                Environment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = WcamKey,
                    AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color(0.35f, 0.35f, 0.35f) } };
            _wcamView.AddChild(_wcamCam);
            AddChild(_wcamView);
        }
        _wcamView.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
        // the pitch node: the car's pose, the mount's base, the yaw and the pitch (Armory.MuzzleRot), at the turret's pivot, looking down +Z
        var mount = Node3D.GlobalTransform * new Transform3D(Coords.ToGodot(turret.MuzzleRot.ToEngine()), Coords.ToGodot(turret.TurretPivot ?? turret.MuzzlePos));
        // the view only, not the aim: a helicopter's turret hangs under the body, so its frame is turned over (or on its side) and the horizon
        // with it. The camera keeps the gun's line and rolls to the world's up; aimed straight up or down it has no horizon, and keeps the mount's roll.
        var gun = -mount.Basis.Z;
        if (new Vector3(gun.X, 0, gun.Z).LengthSquared() > 1e-4f) mount.Basis = Basis.LookingAt(gun, Vector3.Up);
        _wcamCam!.GlobalTransform = mount;
        var shot = _wcamView.GetTexture().GetImage();   // the last frame's render: one frame of lag, as the 3D dash had
        if (shot is null || shot.GetWidth() != 256) return _radarF[30] is { } blank ? (Image)blank.Duplicate() : null;
        shot.Convert(Godot.Image.Format.Rgba8);
        var px = shot.GetData();
        var outp = new byte[256 * 128 * 4];
        for (int y = 0; y < 128; y++)
            for (int x = 0; x < 256; x++)
            {
                int i = (y * 256 + x) * 4;
                float r = px[i] / 255f, g = px[i + 1] / 255f, b = px[i + 2] / 255f;
                // the backdrop: rows 0..47 of the picture grey 0.7 (sky), the rest 0.5 (ground)
                if (px[i] == 255 && px[i + 1] == 0 && px[i + 2] == 255) r = g = b = y < 48 ? 0.7f : 0.5f;
                float t = Mathf.Clamp((0.3f * r + 0.59f * g + 0.11f * b - 0.133f) / (0.617f - 0.133f), 0, 1);
                int o = ((127 - y) * 256 + x) * 4;   // raw rows are bottom-up
                outp[o] = (byte)Mathf.RoundToInt(255 * 0.388f * t);
                outp[o + 1] = (byte)Mathf.RoundToInt(255 * (0.225f + (0.776f - 0.225f) * t));
                outp[o + 2] = outp[o];
                outp[o + 3] = 255;
            }
        var img = Godot.Image.CreateFromData(256, 128, false, Godot.Image.Format.Rgba8, outp);
        img.BlendRect(_radarMask!, new Rect2I(0, 0, System.Math.Min(256, _radarMask!.GetWidth()), System.Math.Min(128, _radarMask.GetHeight())), Vector2I.Zero);
        if (_radarClear is { } clear)
        {
            // raw rows, bottom-up: the mask's index order, one row for one
            for (int i = 0; i < clear.Length && i < 256 * 128; i++)
                if (clear[i]) img.SetPixel(i % 256, i / 256, new Color(0, 0, 0, 0));
        }
        return img;
    }

    private ImageTexture? _radarTex;
    private bool _radarBound, _radarDumped;

    // ---- gauge needles ----

    /// <summary>
    /// The speedometer's mph: the engine's. A helicopter (class 9: the Huey, Cobra, balloon,
    /// UFO, Phantom) never runs the car update that keeps it, so in the original its speedometer stays at 0 however fast
    /// it flies (measured in the original game: mph 0 and both needles at rest at 107 u/s); here it reads the airspeed, |v| in mph as the
    /// engine scales it (docs/deviations.md).
    /// </summary>
    private float Mph => Car.Heli is null ? Car.Engine.Speedo : Car.Speed * 2.2369363f;

    private void Needles()
    {
        // speedo: 0..150 mph over 278°; tacho: 0..8400 rpm over 236.25°; past 180° wraps negative
        float Wrap(float deg) => deg > 180 ? deg - 360 : deg;
        float speedo = Wrap(System.Math.Clamp(Mph, 0, 150) * 1.8533334f);
        float tacho = Wrap(System.Math.Min(Car.Engine.Rpm, 8400) * 0.028125f);
        Turn(Node3D.Needles[0], speedo);
        Turn(Node3D.Needles[1], tacho);
        // RotY (the engine's [c 0 −s; 0 1 0; s 0 c]) ahead of the needle's VLOC; the Z mirror turns it the other way here
        static void Turn((Node3D Node, Transform3D Pose)? n, float deg)
        {
            if (n is { } x) x.Node.Transform = x.Pose * new Transform3D(new Basis(Vector3.Up, -Mathf.DegToRad(deg)), Vector3.Zero);
        }
    }

    // ---- the 2D gauges ----

    private int _speedFrame = -1, _tachFrame = -1;

    /// <summary>
    /// The external instruments' speedometer and tachometer: the dial
    /// (numerals only, no face) with one of zneedle6.map's 79x79 needle frames
    /// stamped at its anchor. Speed 0..150 mph over frames 9..38, rpm over
    /// 1..25 (8000 rpm). The original composes them only under the 2D dash
    /// (dash3d == 0), which leaves the default 3D dash's chase view without
    /// gauges; here they always work (docs/deviations.md).
    /// </summary>
    private void Gauges()
    {
        float s = System.Math.Clamp(Mph, 0, 150);
        Needle("zspeedo6.map", "speedneedleloc", System.Math.Min(9 - (int)(s * -0.19333334f), 38), ref _speedFrame);
        float r = System.Math.Clamp(Car.Engine.Rpm, 0, 8400);
        Needle("ztach6.map", "tachneedleloc", System.Math.Min((int)(r * 0.003f + 1f), 25), ref _tachFrame);

        // the anchor by its dial: the first speedneedleloc in the file is zspeedo3.map's
        void Needle(string dial, string anchor, int frame, ref int shown)
        {
            if (frame == shown || Panels.Layout.FindIn(dial, anchor) is not { } a) return;
            shown = frame;
            Panels.Clear(dial);
            Panels.Stamp(dial, $"needle_{frame}", a.X, a.Y);
        }
    }

    // ---- rear-view mirror ----

    private SubViewport? _mirrorView;
    private Camera3D? _mirrorCam;
    private ShaderMaterial? _mirrorMat;
    private Godot.Environment? _mirrorFlat;
    private int _mirrorMode = 2;
    private bool _mirrorTick;

    /// <summary>
    /// The mirror's field of view across its width. The original asks for 30 degrees, but its camera set-up keeps a field of
    /// view within 45..135, so its mirror shows 45 across (measured: about 43).
    /// </summary>
    public const float MirrorFov = 45f;

    /// <summary>
    /// The mirror's far clip: the main view's draw distance (Draw Distance's camera far, set by the game each frame), so the
    /// mirror shows what the view ahead would. The original's mirror stops at 100 m (docs/deviations.md).
    /// </summary>
    public float MirrorFar { get; set; } = I76.Formats.Imaging.DrawDistance.FarClip;

    /// <summary>The mirror's edge field and fill made ahead on a worker (ReadySteps), for SetupMirror to take; default otherwise.</summary>
    private (byte[]? Field, byte[]? Fill) _mirrorPre;

    private void SetupMirror() { foreach (var _ in SetupMirrorSteps()) { } }

    /// <summary><see cref="SetupMirror"/> in parts, a <c>null</c> between them (a mission attaching under its briefing).</summary>
    private IEnumerable<object?> SetupMirrorSteps()
    {
        if (Resolver.FindByStem("zmiri101") is not { } member || Node3D.CockpitMesh is not { Mesh: { } mesh } mi) yield break;
        var made = Materials.MadeFor(member).ToHashSet();
        var surfaces = Enumerable.Range(0, mesh.GetSurfaceCount()).Where(i => mesh.SurfaceGetMaterial(i) is { } m && made.Contains(m)).ToList();
        if (surfaces.Count == 0) yield break;
        _mirrorView = new SubViewport { Size = new Vector2I(1024, 256), RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled, Name = "Mirror" };
        _mirrorCam = new Camera3D { Fov = MirrorFov, KeepAspect = Camera3D.KeepAspectEnum.Width, Near = 0.1f, Far = MirrorFar, Current = true };
        _mirrorView.AddChild(_mirrorCam);
        SmokeLayer.MirrorCamera = _mirrorCam;
        AddChild(_mirrorView);
        yield return null;
        _mirrorFlat = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = MirrorBackground,
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color(0.35f, 0.35f, 0.35f) };
        _mirrorMat = new ShaderMaterial { Shader = RearShader };
        if (RimKeyHook) _mirrorMat.SetShaderParameter("rim_key", true);
        if (Textures.Get(member)?.Drawn is { } art) { _mirrorMat.SetShaderParameter("art", art); _mirrorArt = art; }
        if (Textures.GetRgba(member) is { } o)
        {
            _mirrorEdge = ImageTexture.CreateFromImage(Godot.Image.CreateFromData(o.Width * MirrorEdge.FieldScale, o.Height * MirrorEdge.FieldScale, false, Godot.Image.Format.Rg8, _mirrorPre.Field ?? MirrorEdge.Field(o.Rgba, o.Width, o.Height)));
            _mirrorMat.SetShaderParameter("edge", _mirrorEdge);
        }
        yield return null;
        MirrorFill();
        _mirrorMat.SetShaderParameter("smooth_edge", _mirrorEdge is not null && _mirrorFill is not null);
        if (Textures.GetRgba(member) is { } ro) { _mirrorOriginal = (ro.Rgba, ro.Width, ro.Height); yield return null; RoundCorners(); }
        yield return null;
        if (System.Environment.GetEnvironmentVariable("I76_PIT_DUMP") is { } dir) foreach (var n in new[] { "zmiri101", "zdash101", "zdash102" }) Image(n)?.SavePng(System.IO.Path.Combine(dir, n + ".png"));
        var vt = _mirrorView.GetTexture();
        _mirrorMat.SetShaderParameter("view", vt);
        _mirrorMat.SetShaderParameter("view_nearest", vt);
        foreach (int i in surfaces) mi.SetSurfaceOverrideMaterial(i, _mirrorMat);
        _mirrorHost = mi; _mirrorSurface = surfaces[0];
        // the rear glass's box, for whether it is in the driver's view (MirrorCull)
        foreach (int i in surfaces)
            foreach (var p in mesh.SurfaceGetArrays(i)[(int)Mesh.ArrayType.Vertex].AsVector3Array())
                _rearBox = _rearBox is { } b ? b.Expand(p) : new Aabb(p, Vector3.Zero);
        yield return null;
        _mirrorMode = _mirrorSetting;
        ApplyMirrorMode();
    }

    /// <summary>The modern look's rounder rear mirror (MirrorRound, mirror_round (MirrorTuning)): the frame's outline and glass fitted from the original art, their corners that many of its pixels round (the glass's less the frame's width at the top); 0, the art's own. The 1997 look's path never reads them.</summary>
    private void RoundCorners()
    {
        if (_mirrorMat is not { } m || _mirrorOriginal.Rgba is not { } rgba) return;
        var (_, w, h) = _mirrorOriginal;
        float r = MirrorRound.Radius(System.Environment.GetEnvironmentVariable("I76_MIRROR_ROUND"), _roundSetting);
        var (outline, glass) = MirrorRound.Masks(rgba, w, h);
        _fit = MirrorRound.Fit(outline, w, h) is { } o && MirrorRound.Fit(glass, w, h) is { } g ? (o, g) : null;
        if (r <= 0 || _fit is not { } fit) m.SetShaderParameter("round_corners", false);
        else
        {
            var (fo, fg) = fit;
            float ri = Mathf.Max(r - (fg.TL.Y - fo.TL.Y), 1f);
            Shape(m, MirrorRound.Shrink(fo, r), r, MirrorRound.Shrink(fg, ri), ri, false);
            if (System.Environment.GetEnvironmentVariable("I76_MIRROR_CULL_LOG") == "1") GD.Print($"mirror-round: r {r} outline {fo} glass {fg} glass r {ri}");
        }
        foreach (var sm in new[] { _sideMatL, _sideMatR }) if (sm is not null) AddedFrame(sm);
    }

    private (MirrorRound.Quad Outline, MirrorRound.Quad Glass)? _fit;

    private void Shape(ShaderMaterial m, MirrorRound.Quad outer, float r, MirrorRound.Quad inner, float ri, bool glassFromShape)
    {
        m.SetShaderParameter("round_corners", true);
        if (_mirrorOriginal.Rgba is not null) m.SetShaderParameter("art_px", new Vector2(_mirrorOriginal.W, _mirrorOriginal.H));
        m.SetShaderParameter("outer_tl", outer.TL); m.SetShaderParameter("outer_tr", outer.TR); m.SetShaderParameter("outer_br", outer.BR); m.SetShaderParameter("outer_bl", outer.BL);
        m.SetShaderParameter("inner_tl", inner.TL); m.SetShaderParameter("inner_tr", inner.TR); m.SetShaderParameter("inner_br", inner.BR); m.SetShaderParameter("inner_bl", inner.BL);
        m.SetShaderParameter("outer_r", r); m.SetShaderParameter("inner_r", ri);
        m.SetShaderParameter("glass_from_shape", glassFromShape);
    }

    /// <summary>
    /// The added side glasses (side_mirrors=on, a car without door-mirror glass): the rear art's ends, their frame narrowed to 0.15 of its
    /// width as the door mirrors' rim is (MirrorRim.Narrowing): the glass is the outline drawn in by that, its corners the door mirrors' rounding
    /// (side_mirror_round: that share of the outline's height, at most half of it).
    /// </summary>
    private void AddedFrame(ShaderMaterial sm)
    {
        if (_fit is not { } fit) return;
        var (o, g) = fit;
        float t = (g.TL.Y - o.TL.Y) * MirrorRim.RimShare / (MirrorRim.RearFrameShare * 2f / 3f);   // MirrorRim.Narrowing of the frame's width (I76_MIRROR_RIM=wide: two thirds)
        float height = o.BL.Y - o.TL.Y;
        float r = Mathf.Clamp(GlassRound.Share(GlassRoundHook, _glassRoundSetting) / 100f * height, 1f, 0.49f * height), ri = Mathf.Max(r - t, 1f);
        Shape(sm, MirrorRound.Shrink(o, r), r, MirrorRound.Shrink(o, t + ri), ri, true);
        // the shader draws the frame t wide as seen across the glass and that many screen pixels all round
        sm.SetShaderParameter("frame_t", t);
    }

    /// <summary>The mirror's fill as made for the art served now (kept with a look's art, LookArt).</summary>
    private Godot.Image? _mirrorFillImage;

    /// <summary>The smooth outline's fill from the art served now (the originals or a pack's upscale), in the same texture; <paramref name="kept"/>: made before for it.</summary>
    private void MirrorFill(Godot.Image? kept = null)
    {
        if (_mirrorMat is null || Resolver.FindByStem("zmiri101") is not { } member) return;
        var img = kept;
        if (img is null)
        {
            if (Textures.GetRgba(member) is not { } a) return;
            img = Godot.Image.CreateFromData(a.Width, a.Height, false, Godot.Image.Format.Rgba8, _mirrorPre.Fill ?? MirrorEdge.Fill(a.Rgba, a.Width, a.Height, 1));
        }
        _mirrorFillImage = img;
        if (_mirrorFill is null) { _mirrorFill = ImageTexture.CreateFromImage(img); _mirrorMat.SetShaderParameter("fill", _mirrorFill); }
        else _mirrorFill.SetImage(img);
    }

    /// <summary>Puts a 2D overlay into the mirror's own picture (the target brackets, inMirror = 1); false with no mirror.</summary>
    public bool AddMirrorOverlay(Control c)
    {
        if (_mirrorView is null) return false;
        _mirrorView.AddChild(c);
        return true;
    }

    /// <summary>Graphic Detail's Rear Mirror (I76PLYR.DEF +0x4d): Off, Low (objects only), High (full) — the mode the mirror starts in.</summary>
    public int MirrorSetting
    {
        get => _mirrorSetting;
        set { _mirrorSetting = System.Math.Clamp(value, 0, 2); _mirrorMode = _mirrorSetting; ApplyMirrorMode(); }
    }
    private int _mirrorSetting = 2;

    /// <summary>` (TOGGLE_REARVIEW) cycles off, objects only (no sky or terrain), full; the state is kept in any view.</summary>
    public void CycleMirror()
    {
        if (_mirrorMat is null) return;
        _mirrorMode = (_mirrorMode + 1) % 3;
        ApplyMirrorMode();
    }

    /// <summary>The mirror's current mode (0 off, 1 objects only, 2 full), and whether the cockpit has a mirror at all.</summary>
    public int MirrorMode => _mirrorMode;
    public bool HasMirror => _mirrorView is not null;

    /// <summary>The rear mirror's own shader, and the one it and the door mirrors' glass are drawn with while Side Mirrors is on.</summary>
    private static Shader RearShader => GD.Load<Shader>("res://Shaders/cockpit_mirror.gdshader");
    private static Shader WideShader => GD.Load<Shader>("res://Shaders/cockpit_mirror_wide.gdshader");
    /// <summary>Side Mirrors draws (the modern look, the row on, a glass to draw in): otherwise the rear mirror is drawn as without the row.</summary>
    private bool _sideOn;

    /// <summary>The rear mirror alone, as without Side Mirrors: the door mirrors' glass, cameras and render put away.</summary>
    private void ApplyRearAlone()
    {
        if (_mirrorView is null || _mirrorCam is null || _mirrorMat is null) return;
        SideMirrors(false, MirrorFov);
        GlassMirrors(false, MirrorFov);
        OwnCameras(false);
        _warpPeriod = 0;
        DepthPass();
        MirrorBand = new Vector2(0, 1);
        if (_mirrorMat.Shader != RearShader) _mirrorMat.Shader = RearShader;
        _mirrorCam.Fov = MirrorFov;
        _mirrorView.Size = _faithful ? new Vector2I(256, 64) : new Vector2I(1024, 256);
        _mirrorMat.SetShaderParameter("faithful", _faithful);
        _mirrorMat.SetShaderParameter("hidden", _mirrorMode == 0);
        _mirrorCam.CullMask = (_mirrorMode == 1 ? ~World.TerrainNode.TerrainLayer : 0xFFFFFu) & ~CarNode.CockpitLayer & ~SmokeLayer.QuadLayer & 0xFFFFF;
        _mirrorCam.Environment = _mirrorMode == 1 ? _mirrorFlat : null;
    }

    private void ApplyMirrorMode()
    {
        if (_mirrorView is null || _mirrorCam is null || _mirrorMat is null) return;
        // the side-view mirrors' one wide render (MirrorBands): the rear mirror's band keeps its 1024 columns across its 45 degrees
        var (glass, quads) = MirrorBands.Shown(_sideMirrors, Glass.Count > 0);
        bool wide = !_faithful && (glass || quads);
        _sideOn = wide;
        if (!wide) { ApplyRearAlone(); return; }
        if (_mirrorMat.Shader != WideShader) _mirrorMat.Shader = WideShader;
        float sideFov = MirrorBands.Fov(_mirrorFov);
        // with the side mirrors drawn by their own cameras the rear render shows its own 45 degrees alone: the same picture as the
        // wide render's middle band (the same 1024 columns across them), without the 90-degree pass's outer bands nobody sees
        // (I76_MIRROR_REAR_WIDE=1 draws it wide as before, for a measurement)
        bool rearWide = wide && (_sideRender != SideMirrorRender.Own || RearWideHook);
        float fov = rearWide ? sideFov : MirrorFov;
        var shown = _faithful ? new Vector2I(256, 64) : new Vector2I(rearWide ? MirrorWidthOverride ?? MirrorBands.Width(fov, 1024) : 1024, 256);
        // Mirror Rate's Smooth values (MirrorWarp): the render a little wider and taller than the glass, at the glass's pixels per degree
        _warpPeriod = _faithful ? 0 : MirrorWarp.Period(_mirrorRate);
        var (ow, oh) = MirrorWarp.Size(shown.X, shown.Y, MirrorWarp.Overscan(_warpPeriod));
        _mirrorShown = shown;
        _mirrorView.Size = new Vector2I(ow, oh);
        float tx = MathF.Tan(fov * MathF.PI / 360f);
        _rearTan = ((tx, tx * shown.Y / shown.X), (tx * ow / shown.X, tx * oh / shown.X));
        _mirrorCam.Fov = ow == shown.X ? fov : 2f * MathF.Atan(_rearTan.Drawn.X) * 180f / MathF.PI;
        _warpDrawn[0] = _warpDrawn[1] = _warpDrawn[2] = null;
        var rear = rearWide ? MirrorBands.Rear(fov) : (0f, 1f);
        MirrorBand = new Vector2(rear.Item1, rear.Item2);
        _mirrorMat.SetShaderParameter("band", MirrorBand);
        _mirrorMat.SetShaderParameter("faithful", _faithful);
        _mirrorMat.SetShaderParameter("hidden", _mirrorMode == 0);
        SideMirrors(wide && quads, sideFov);
        GlassMirrors(wide && glass, sideFov);
        OwnCameras(wide && _sideRender == SideMirrorRender.Own, quads);
        // the modern terrain's far tier for the mirror (TerrainNode.NearTierLayer left out: terrain_modern.gdshaderinc reads no
        // material, relief or asphalt for a camera without it), as for the shadow passes
        _mirrorCam.CullMask = (_mirrorMode == 1 ? ~World.TerrainNode.TerrainLayer : 0xFFFFFu) & ~CarNode.CockpitLayer & ~SmokeLayer.QuadLayer & ~CarNode.OwnBodyLayer & 0xFFFFF;   // its smoke: the layer's own view (SmokeLayer)
        _mirrorCam.Far = MirrorFar;
        _mirrorCam.Environment = _mirrorMode == 1 ? _mirrorFlat : MirrorEnvironment();
        DepthPass();
        ApplyHaze();
        ApplyAa();
        Warp();
    }

    /// <summary>
    /// The full mirror's environment in the modern look: the world's own, copied, without its SSAO (the world's Ambient Occlusion is
    /// not drawn in a picture 160 pixels tall, and it makes the mirror's depth pre-pass draw every surface's normals: docs/perf/costs.md,
    /// 1 of the mirror's 3.5 ms at 3440x1440) and, at the original's 100 m reach, with a depth fog into the sky over the last stretch, so
    /// the clip is a fade as the original's was (its fog table ends the 100 m) and not a cut. Null in the 1997 look (the world's, which has
    /// neither). I76_MIRROR_SSAO=1 draws it through the world's environment, SSAO and all, for a measurement.
    /// </summary>
    private Godot.Environment? MirrorEnvironment()
    {
        if (_faithful || MirrorWorldEnv || GetViewport()?.World3D?.Environment is not { } we) return null;
        if (_mirrorEnvSource != we || _mirrorEnv is null) { _mirrorEnv = (Godot.Environment)we.Duplicate(); _mirrorEnvSource = we; }
        SyncMirrorEnvironment(we, _mirrorEnv);
        return _mirrorEnv;
    }

    /// <summary>What the world's environment changes after the mission is built (the lighting calibration, the sky, Monitor Brightness) carried into the mirror's copy; SSAO and the fog are the mirror's own.</summary>
    private void SyncMirrorEnvironment(Godot.Environment we, Godot.Environment me)
    {
        if (me.Sky != we.Sky) me.Sky = we.Sky;
        me.AmbientLightEnergy = we.AmbientLightEnergy;
        me.TonemapMode = we.TonemapMode;
        me.TonemapExposure = we.TonemapExposure;
        me.AdjustmentEnabled = we.AdjustmentEnabled;
        me.AdjustmentBrightness = we.AdjustmentBrightness;
        me.AdjustmentColorCorrection = we.AdjustmentColorCorrection;
        me.SsaoEnabled = false;
        me.SsrEnabled = false;     // Reflections and Glow are the main view's (EnvExtras): not drawn in a mirror's picture
        me.GlowEnabled = false;
        float far = _mirrorCam?.Far ?? MirrorCameraSettings.FarMetres;
        bool fog = MirrorFog && far <= MirrorCameraSettings.FarMetres + 1f;
        me.FogEnabled = fog;
        if (fog)
        {
            me.FogMode = Godot.Environment.FogModeEnum.Depth;
            me.FogDepthBegin = MirrorCameraSettings.FogBeginMetres;
            me.FogDepthEnd = far;
            me.FogDepthCurve = 1f;
            me.FogDensity = 1f;
            me.FogAerialPerspective = 1f;   // the fog takes the sky's colour behind it
            me.FogSkyAffect = 0f;
            me.FogLightEnergy = 1f;
        }
    }

    /// <summary>
    /// The mirror's cadence: every second frame, as the original's (docs/deviations.md); I76_MIRROR_RATE=1 every frame in the modern
    /// look, as it was before (perf survey). I76_MIRROR_SSAO=1 gives it the world's environment; I76_MIRROR_FOG=0 no fog at 100 m.
    /// </summary>
    private static readonly bool RearWideHook = System.Environment.GetEnvironmentVariable("I76_MIRROR_REAR_WIDE") == "1";
    private static readonly bool MirrorEveryFrame = System.Environment.GetEnvironmentVariable("I76_MIRROR_RATE") == "1";
    private static readonly bool MirrorWorldEnv = System.Environment.GetEnvironmentVariable("I76_MIRROR_SSAO") == "1";
    private static readonly bool MirrorFog = System.Environment.GetEnvironmentVariable("I76_MIRROR_FOG") != "0";
    /// <summary>
    /// I76_MIRROR_DUMP=PATH@N: the rear mirror's render saved as drawn (before the glass shows it), at the mirror's Nth frame; N 0, every
    /// frame (the last one drawn stays); no PATH, beside --screenshot's (NAME_mirror.png).
    /// </summary>
    private static readonly (string Path, long Frame)? MirrorDump = System.Environment.GetEnvironmentVariable("I76_MIRROR_DUMP") is { } mdv && mdv.LastIndexOf('@') is int at and >= 0
        && long.TryParse(mdv[(at + 1)..], out long mdf) && (at > 0 ? mdv[..at] : ShotBeside()) is { } mdp ? (mdp, mdf) : null;

    private static string? ShotBeside()
    {
        var a = OS.GetCmdlineUserArgs();
        int i = System.Array.IndexOf(a, "--screenshot");
        return i >= 0 && i + 1 < a.Length ? System.IO.Path.ChangeExtension(a[i + 1], null) + "_mirror.png" : null;
    }
    private bool _mirrorDumped;
    private long _mirrorCalls;
    private Godot.Environment? _mirrorEnv, _mirrorEnvSource;
    private int _mirrorSync;

    /// <summary>The mirror drawn on its cadence while the tree is paused under the Esc menu, so the frame rate measured there is play's (the picture is the same frozen view).</summary>
    public void MirrorWhilePaused() { if (Active) Mirror(); }

    private void Mirror()
    {
        if (_mirrorView is null || _mirrorCam is null) return;
        if (_mirrorMode == 0) { _mirrorView.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled; MirrorsUnseen(); return; }
        // the eye, not head-turned, its right and forward negated: looking backwards
        _mirrorCam.GlobalTransform = Node3D.GlobalTransform * new Transform3D(new Basis(Vector3.Up, Mathf.Pi), Node3D.Eye);
        _mirrorCam.Far = MirrorFar;
        if (!_sideOn)
        {
            // the original redraws it every second frame; the modern look every frame
            _mirrorTick = !_mirrorTick;
            _mirrorView.RenderTargetUpdateMode = !_faithful ? SubViewport.UpdateMode.Always : _mirrorTick ? SubViewport.UpdateMode.Once : SubViewport.UpdateMode.Disabled;
            return;
        }
        if (_sideL is { Visible: true }) SideMirrorYaw();
        // the original redraws it every second frame, and so do both looks (I76_MIRROR_RATE=1: the modern look every frame)
        _mirrorTick = !_mirrorTick;
        // the modern look draws it only while something shows it (MirrorCull): its glass in view, the 2D dash's mirror, or a side glass
        // that shows a band of it; back in view, it is drawn that frame, not on the next tick
        InView();
        bool rear = _faithful || CullOff || !Node3D.Dash3D || _rearInView || !_ownOn && (_sideInView[0] || _sideInView[1]);
        bool rearBack = rear && !_rearSeen && !_faithful && !CullOff;   // the 1997 look and I76_MIRROR_CULL=0 keep the tick alone
        _rearSeen = rear;
        if (CullLog && rearBack) GD.Print($"mirror-cull: rear back in view at frame {Godot.Engine.GetFramesDrawn()}, drawn that frame");
        // Mirror Rate (MirrorRateRow): every second frame (Alternate, Half), or every frame (Full; I76_MIRROR_RATE=1 too)
        var rate = _faithful ? MirrorRate.Half : _mirrorRate;
        if (_warpPeriod > 0)
        {
            // Smooth (MirrorWarp): each mirror on its frame of the period, in turn; the glass re-projected on the frames between
            _warpFrame++;
            bool draw = rear && (MirrorWarp.Draws(_warpPeriod, _warpFrame, 0) || rearBack || _warpDrawn[0] is null);
            _mirrorView.RenderTargetUpdateMode = draw ? SubViewport.UpdateMode.Once : SubViewport.UpdateMode.Disabled;
            if (draw) _warpDrawn[0] = _mirrorCam.GlobalTransform;
        }
        else
            _mirrorView.RenderTargetUpdateMode = !rear ? SubViewport.UpdateMode.Disabled
                : MirrorRateRow.Draws(!_faithful && MirrorEveryFrame ? MirrorRate.Full : rate, _mirrorTick) || rearBack ? SubViewport.UpdateMode.Once : SubViewport.UpdateMode.Disabled;
        OwnCamerasFrame(_mirrorTick, rate);
        Warp();
        if (MirrorDump is { } md && !_mirrorDumped && ++_mirrorCalls >= md.Frame) { _mirrorDumped = md.Frame > 0; _mirrorView.GetTexture().GetImage().SavePng(md.Path); }
        // the world's environment as it is now, about twice a second (the lighting calibration's solve ends after the mirror is made)
        if (_mirrorEnv is not null && _mirrorEnvSource is not null && _mirrorCam.Environment == _mirrorEnv && ++_mirrorSync % 30 == 0)
            SyncMirrorEnvironment(_mirrorEnvSource, _mirrorEnv);
    }

    // ---- Mirror Rate's Smooth values: the frames between a mirror's draws re-projected (MirrorWarp) ----

    /// <summary>The draw period under Smooth (2, 3, 4), 0 otherwise; the frames counted under it; each camera's place at its last draw (rear, left, right).</summary>
    private int _warpPeriod;
    private long _warpFrame;
    private readonly Transform3D?[] _warpDrawn = new Transform3D?[3];
    /// <summary>The rear render's size as the glass shows it (the render is larger by the overscan), and the half tangents shown and drawn, the rear's and the side cameras'.</summary>
    private Vector2I _mirrorShown = new(1024, 256);
    private ((float X, float Y) Shown, (float X, float Y) Drawn) _rearTan = ((1, 1), (1, 1)), _ownTan = ((1, 1), (1, 1));
    /// <summary>
    /// The re-projection: the rear mirror for the camera's turn and move (the move from its render's depth, MirrorDepth, a compositor
    /// effect on the camera), the side mirrors for the turn alone with the car's own flank held still (the move from their depth put
    /// the ground beside the flank wrong and measured no better). I76_MIRROR_WARP=turn: the turn alone on the rear too; "0", the
    /// schedule without any warp (the stale picture repeated, as Alternate shows it); both for comparisons.
    /// </summary>
    private static readonly string? WarpHook = System.Environment.GetEnvironmentVariable("I76_MIRROR_WARP");
    private static readonly bool WarpDepth = WarpHook is not ("turn" or "0"), WarpNone = WarpHook == "0";
    /// <summary>Each mirror camera's depth effect (rear, left, right) under Smooth.</summary>
    private readonly MirrorDepth?[] _depth = new MirrorDepth?[3];

    private static readonly StringName SWarpOn = "warp_on", SViewWarp = "view_warp", SWarpDepth = "warp_depth", SWarpTurn = "warp_turn", SWarpShift = "warp_shift",
        STanNow = "tan_now", STanThen = "tan_then", SViewDepth = "view_depth", SHazeVeil = "haze_veil", SHazeBlur = "haze_blur", SHazeTint = "haze_tint", SAttach = "attach_m", SViewScale = "view_scale";

    /// <summary>One glass's re-projection this frame: off, or the homography and (with depth) the turn and move, the fields' tangents and the render holding the depth.</summary>
    private readonly record struct WarpState(bool On, Basis H, Basis Turn, Vector3 Shift, Vector2 TanNow, Vector2 TanThen, Texture2D? Depth, bool Move, float Attach);

    /// <summary>
    /// Metres within which a door mirror camera's render is the car's own flank (MirrorWarp's attach rule): level and looking back from
    /// beside the cab at a door's height, the ground first shows about 6 m out, the flank is within 5.
    /// </summary>
    private const float AttachMetres = 5f;

    private WarpState WarpOf(int mirror, Camera3D? cam, ((float X, float Y) Shown, (float X, float Y) Drawn) tan, Texture2D? depth)
    {
        if (_warpPeriod == 0 || cam is null || _warpDrawn[mirror] is not { } then) return default;
        var now = WarpNone ? then : cam.GlobalTransform;   // I76_MIRROR_WARP=0: the overscan's crop alone, the picture as drawn
        var h = MirrorWarp.Homography(then.Basis, now.Basis, tan.Shown, tan.Drawn);
        // the depth only once its effect runs on the camera and has made its texture: before, the texture is the engine's placeholder
        // (a checkerboard), so the turn alone (MirrorWarp.DepthUsable)
        bool usable = MirrorWarp.DepthUsable(_depthOn[mirror], _depth[mirror]?.Made == true);
        if (!usable) depth = null;
        // the side cameras keep the car's own flank still (their depth, MirrorDepth); the move from the depth with I76_MIRROR_WARP=depth
        float attach = mirror > 0 && depth is not null && OwnSelfHook ? AttachMetres : 0f;
        return new(true, h, MirrorWarp.Turn(then.Basis, now.Basis), MirrorWarp.Shift(then, now.Origin), new(tan.Shown.X, tan.Shown.Y), new(tan.Drawn.X, tan.Drawn.Y),
            depth, mirror == 0 && WarpDepth && depth is not null && !WarpNone, attach);
    }

    private void SetWarp(ShaderMaterial? m, in WarpState w)
    {
        if (m is null) return;
        m.SetShaderParameter(SWarpOn, w.On);
        if (!w.On) return;
        m.SetShaderParameter(SViewWarp, w.H);
        m.SetShaderParameter(SWarpDepth, w.Move);
        m.SetShaderParameter(SAttach, w.Attach);
        if (w.Depth is null) return;
        m.SetShaderParameter(SViewScale, new Vector2(w.TanNow.X / w.TanThen.X, w.TanNow.Y / w.TanThen.Y));
        m.SetShaderParameter(SWarpTurn, w.Turn);
        m.SetShaderParameter(SWarpShift, w.Shift);
        m.SetShaderParameter(STanNow, w.TanNow);
        m.SetShaderParameter(STanThen, w.TanThen);
        m.SetShaderParameter(SViewDepth, w.Depth);
    }

    private WarpState _rearWarp;
    private bool _warpWas;

    /// <summary>Each glass given its camera's re-projection for this frame (off outside Smooth: the shader's one test).</summary>
    private void Warp()
    {
        if (_mirrorMat is null) return;
        if (_warpPeriod == 0 && !_warpWas) return;
        _warpWas = _warpPeriod > 0;
        DepthPass();
        foreach (var d in _depth) d?.Sync();
        _rearWarp = WarpOf(0, _mirrorCam, _rearTan, _depth[0]?.Texture);
        SetWarp(_mirrorMat, _rearWarp);
        for (int i = 0; i < 2; i++)
        {
            bool left = i == 0;
            var w = _ownOn ? WarpOf(1 + i, _ownCams[i], _ownTan, _depth[1 + i]?.Texture) : _rearWarp;
            SetWarp(left ? _sideMatL : _sideMatR, w);
            foreach (var g in _glass) if (g.Left == left) SetWarp(g.Mat, w);
        }
    }

    /// <summary>The 2D dash's mirror (slot 7) given the rear glass's re-projection and haze.</summary>
    public void MirrorLookTo(ShaderMaterial m)
    {
        SetWarp(m, _rearWarp);
        Haze(m);
    }

    /// <summary>
    /// The depth effects (MirrorDepth) under Smooth: on the rear camera (its move re-projected) and the side cameras (their flank held
    /// still); none otherwise.
    /// </summary>
    private void DepthPass()
    {
        for (int i = 0; i < 3; i++)
        {
            _depthOn[i] = false;
            if ((i == 0 ? _mirrorCam : _ownCams[i - 1]) is not { } cam) continue;
            bool on = _warpPeriod > 0 && !_faithful && (WarpDepth || (i > 0 && OwnSelfHook));
            if (on && _depth[i] is null) _depth[i] = new MirrorDepth();
            // in the camera's compositor beside the smoke layer's effect (CompositorShare), checked each frame (Warp)
            if (_depth[i] is { } d) _depthOn[i] = _depthSlots[i].Keep(cam, d, on);
        }
    }

    /// <summary>Each depth effect's place on its camera (rear, left, right), and whether it is in the camera's compositor.</summary>
    private readonly CompositorShare.Slot[] _depthSlots = [new(), new(), new()];
    private readonly bool[] _depthOn = new bool[3];

    // ---- Mirror Haze (MirrorHazeRow): the modern look's glass a little milky and soft ----

    private int _mirrorHaze = MirrorHazeRow.Default;
    /// <summary>I76_MIRROR_HAZE=0..3 (off, low, med, high): the level instead of the setting's (captures).</summary>
    private static readonly int? HazeHook = int.TryParse(System.Environment.GetEnvironmentVariable("I76_MIRROR_HAZE"), out int hh) ? MirrorHazeRow.Clamp(hh) : null;

    private void Haze(ShaderMaterial? m)
    {
        if (m is null) return;
        var (veil, blur, tint) = _faithful ? (0f, 0f, Vector3.One) : MirrorHazeRow.Of(HazeHook ?? _mirrorHaze);
        m.SetShaderParameter(SHazeVeil, veil);
        m.SetShaderParameter(SHazeBlur, blur);
        m.SetShaderParameter(SHazeTint, new Color(tint.X, tint.Y, tint.Z));
    }

    private void ApplyHaze()
    {
        Haze(_mirrorMat);
        Haze(_sideMatL);
        Haze(_sideMatR);
        foreach (var g in _glass) Haze(g.Mat);
    }

    // ---- Mirror AA (MirrorAaRow): the mirror renders' own anti-aliasing (a SubViewport takes none from the main view) ----

    private int _mirrorAa = MirrorAaRow.Default, _viewMsaa;
    private bool _viewSmaa;
    /// <summary>I76_MIRROR_AA=0..6 (off, 2x, 4x, 8x, smaa, 2x+smaa, as view): the choice instead of the setting's (captures).</summary>
    private static readonly int? AaHook = int.TryParse(System.Environment.GetEnvironmentVariable("I76_MIRROR_AA"), out int ah) ? MirrorAaRow.Clamp(ah) : null;

    private void ApplyAa()
    {
        var aa = MirrorAaRow.Of(AaHook ?? _mirrorAa, _faithful, I76.Game.Boot.RenderBackend.Compatibility, _viewMsaa, _viewSmaa);
        if (_mirrorView is not null) MirrorAaRow.Apply(_mirrorView, aa);
        foreach (var vp in _ownViews) if (vp is not null) MirrorAaRow.Apply(vp, aa);
    }

    // ---- side-view mirrors (the port's own, docs/deviations.md: two more glasses of the one render, MirrorBands) ----

    private MeshInstance3D? _sideL, _sideR;
    private ShaderMaterial? _sideMatL, _sideMatR;
    private MeshInstance3D? _mirrorHost;
    private int _mirrorSurface = -1;
    private Vector3 _mirrorCentre;
    private float _mirrorHeight;
    private SideMirrorMode _sideMirrors = SideMirrorMode.Off;
    /// <summary>I76_SIDE_MIRRORS=off, left, both or on: Side Mirrors for the run, whatever the settings file says (captures).</summary>
    private static readonly SideMirrorMode? SideHook = System.Environment.GetEnvironmentVariable("I76_SIDE_MIRRORS") is { Length: > 0 } smh ? SideMirrorRow.Parse(smh) : null;
    private SideMirrorRender _sideRender = SideMirrorRender.Own;
    private MirrorRate _mirrorRate = MirrorRate.Alternate;
    private int _roundSetting = MirrorRound.DefaultRadius, _glassRoundSetting = GlassRound.DefaultShare;
    private static readonly string? GlassRoundHook = System.Environment.GetEnvironmentVariable("I76_SIDE_MIRROR_ROUND");
    private (byte[]? Rgba, int W, int H) _mirrorOriginal;
    private float _mirrorFov = MirrorBands.DefaultFov, _sideShare = 1f, _sideAngle = MirrorBands.DefaultYaw, _sideDrop = MirrorBands.DefaultDrop, _sideOverlap = MirrorBands.DefaultOverlap, _sideYaw = float.NaN;
    /// <summary>I76_MIRROR_WIDTH: the wide render's width in pixels instead of the one keeping the rear mirror's pixels per degree (a cost measurement); I76_SIDE_MIRROR_MAP=cylinder: the side glasses' columns spread by angle (docs/dev-hooks.md).</summary>
    private static readonly int? MirrorWidthOverride = int.TryParse(System.Environment.GetEnvironmentVariable("I76_MIRROR_WIDTH"), out int w) && w >= 256 ? w : null;
    private static readonly bool SideCylindrical = System.Environment.GetEnvironmentVariable("I76_SIDE_MIRROR_MAP") == "cylinder";

    /// <summary>[port] side_mirrors, mirror_fov, side_mirror_share, side_mirror_angle, side_mirror_drop, side_mirror_overlap (docs/playing.md), applied with the settings.</summary>
    public void ApplySideMirrors(I76.Game.Shell.ShellSettings s)
    {
        _sideMirrors = SideHook ?? s.SideMirrors;
        _mirrorFov = MirrorTuning.Fov;
        _sideShare = MirrorTuning.Share / 100f;
        _sideAngle = MirrorTuning.Angle;
        _sideDrop = MirrorTuning.Drop / 100f;
        _sideOverlap = MirrorTuning.Overlap;
        _sideRender = MirrorTuning.Render;
        _mirrorRate = MirrorTuning.Rate;
        _mirrorHaze = MirrorTuning.Haze;
        (_mirrorAa, _viewMsaa, _viewSmaa) = (MirrorTuning.Aa, 0, false);
        _rimOutSetting = _doorFit is MirrorFit.Kind.Art or MirrorFit.Kind.Outline or MirrorFit.Kind.Drawn ? 0 : MirrorTuning.RimOut;
        _drawnSetting = (MirrorTuning.FitWidth, MirrorTuning.FitSlant, MirrorTuning.FitRound, MirrorTuning.FitBorder, MirrorTuning.FitFar);
        _faceOverSetting = [MirrorTuning.FaceOverLeft, MirrorTuning.FaceOverRight];
        if (_roundSetting != MirrorTuning.Round || _glassRoundSetting != FitRound(MirrorTuning.GlassRound)) { _roundSetting = MirrorTuning.Round; _glassRoundSetting = FitRound(MirrorTuning.GlassRound); RoundCorners(); }
        _sideYaw = float.NaN;
        ApplyMirrorMode();
    }

    /// <summary>The side mirrors shown or hidden and their bands of the render set; made on first use from the rear mirror's own face.</summary>
    private void SideMirrors(bool on, float fov)
    {
        if (on && _sideL is null) MakeSideMirrors();
        if (_sideL is null || _sideR is null || _sideMatL is null || _sideMatR is null) return;
        _sideL.Visible = on && MirrorBands.SideShown(_sideMirrors, true);
        _sideR.Visible = on && MirrorBands.SideShown(_sideMirrors, false);
        if (!on) return;
        float t = MathF.Tan(MirrorBands.Fov(fov) * MathF.PI / 360f);
        foreach (var (m, left) in new[] { (_sideMatL, true), (_sideMatR, false) })
        {
            var band = MirrorBands.Side(fov, _sideShare, _sideOverlap, left);
            var angles = MirrorBands.Angles(band, fov);
            m.SetShaderParameter("band", new Vector2(band.From, band.To));
            m.SetShaderParameter("band_angles", new Vector2(angles.From, angles.To));
            m.SetShaderParameter("fov_tan", t);
            m.SetShaderParameter("cylindrical", SideCylindrical);
            m.SetShaderParameter("hidden", _mirrorMode == 0);
        }
        _sideYaw = float.NaN;
        SideMirrorYaw();
    }

    /// <summary>
    /// The two side mirrors from the rear mirror's face: the same quad half as wide about its middle (the art's two end quarters,
    /// the shader's art_crop) in the car's frame, each turned about the eye to its side by SideMirrorYaw. On the cockpit's layer, so
    /// the mirror camera does not see them, and under the interior's node, so they go with it.
    /// </summary>
    private void MakeSideMirrors()
    {
        if (_mirrorHost is not { Mesh: ArrayMesh mesh } host || _mirrorSurface < 0 || _mirrorMat is null) return;
        var arrays = mesh.SurfaceGetArrays(_mirrorSurface);
        var v = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        if (v.Length < 3) return;
        var centre = Vector3.Zero;
        foreach (var p in v) centre += p;
        centre /= v.Length;
        // the quad about its own middle, half as wide: SideMirrorYaw puts it where it goes
        var half = new Vector3[v.Length];
        for (int i = 0; i < v.Length; i++) half[i] = (v[i] - centre) * new Vector3(0.5f, 1, 1);
        _mirrorCentre = centre;
        _mirrorHeight = v.Max(p => p.Y) - v.Min(p => p.Y);
        var side = new ArrayMesh();
        var a = new Godot.Collections.Array();
        a.Resize((int)Mesh.ArrayType.Max);
        a[(int)Mesh.ArrayType.Vertex] = half;
        a[(int)Mesh.ArrayType.Normal] = arrays[(int)Mesh.ArrayType.Normal];
        a[(int)Mesh.ArrayType.TexUV] = arrays[(int)Mesh.ArrayType.TexUV];
        I76.Game.MeshArrays.AddSurfaceArrays(side, Mesh.PrimitiveType.Triangles, a);   // the arrays held while the engine reads them
        _sideMatL = (ShaderMaterial)_mirrorMat.Duplicate();
        _sideMatR = (ShaderMaterial)_mirrorMat.Duplicate();
        _sideMatL.SetShaderParameter("art_crop", true);
        _sideMatR.SetShaderParameter("art_crop", true);
        if (_mirrorOriginal.Rgba is { } rgba)
        {
            var (fr, fg, fb) = MirrorRim.FrameColour(rgba, _mirrorOriginal.W, _mirrorOriginal.H);
            foreach (var sm in new[] { _sideMatL, _sideMatR }) sm.SetShaderParameter("rim_colour", new Color(fr / 255f, fg / 255f, fb / 255f));
        }
        // the quad's plane by the art's pixels the shader's frame is measured in (each half shows a quarter of the art across)
        var uvs = arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        var art = _mirrorOriginal.Rgba is not null ? new Vector2(_mirrorOriginal.W, _mirrorOriginal.H) : new Vector2(256, 64);
        if (uvs.Length == half.Length && GlassRound.Plane([.. half.Select((p, i) => (new Vector2(uvs[i].X * 0.5f * art.X, uvs[i].Y * art.Y), p))]) is { } plane)
            foreach (var sm in new[] { _sideMatL, _sideMatR })
            {
                sm.SetShaderParameter("pane_mid", half.Aggregate(Vector3.Zero, (a, b) => a + b) / half.Length);
                sm.SetShaderParameter("pane_a", plane.A); sm.SetShaderParameter("pane_b", plane.B); sm.SetShaderParameter("pane_half", new Vector2(0.25f * art.X, 0.5f * art.Y));
            }
        AddedFrame(_sideMatL);
        AddedFrame(_sideMatR);
        _sideL = new MeshInstance3D { Mesh = side, MaterialOverride = _sideMatL, Layers = CarNode.CockpitLayer, Name = "MirrorL" };
        _sideR = new MeshInstance3D { Mesh = side, MaterialOverride = _sideMatR, Layers = CarNode.CockpitLayer, Name = "MirrorR" };
        host.AddChild(_sideL);
        host.AddChild(_sideR);
    }

    /// <summary>
    /// Where the side mirrors sit: the wanted yaw from straight ahead, kept inside the window's view (MirrorBands.Yaw: the view's
    /// half field across follows the window's shape and the Field of View row), each the rear mirror's place turned about the eye's
    /// vertical axis from straight ahead (the rear mirror itself hangs to the right of the driver's eye, and on a wide window its
    /// right end reaches 50 degrees: a side mirror in its row would lie over it), hung below the rear mirror's row by side_mirror_drop
    /// of its height, at its distance, the sides facing the eye as the rear does.
    /// </summary>
    private void SideMirrorYaw()
    {
        if (_sideL is null || _sideR is null || Node3D.CockpitCamera is not { } cam) return;
        var size = cam.GetViewport()?.GetVisibleRect().Size ?? new Vector2(4, 3);
        float half = cam.KeepAspect == Camera3D.KeepAspectEnum.Width ? cam.Fov / 2 : MirrorBands.HalfFovAcross(cam.Fov, size.X / MathF.Max(size.Y, 1));
        float yaw = MirrorBands.Yaw(_sideAngle, half);
        if (MathF.Abs(yaw - _sideYaw) < 0.05f) return;
        _sideYaw = yaw;
        var eye = Node3D.Eye;
        var o = _mirrorCentre - eye;
        // the rear mirror's height and distance put straight ahead of the eye (forward is -Z here), then turned to each side: a
        // point ahead turned about the eye's up by a positive angle goes to the driver's left in this frame
        var ahead = new Vector3(0, o.Y - _sideDrop * _mirrorHeight, -MathF.Sqrt(o.X * o.X + o.Z * o.Z));
        var l = new Basis(Vector3.Up, Mathf.DegToRad(yaw));
        var r = new Basis(Vector3.Up, Mathf.DegToRad(-yaw));
        _sideL.Transform = new Transform3D(l, eye + l * ahead);
        _sideR.Transform = new Transform3D(r, eye + r * ahead);
    }

    // ---- the door mirrors' own glass (MirrorGlass: the Piranha's two, the CC cars' left one) ----

    /// <summary>A door mirror's glass: its mesh (Faces, the pane's own; or the plane's grown one while the moulding's outer edge reaches past it), its material, side, picture aspect, middle, convex outline in the shader's units, the plane its picture coordinates map onto, the driver's eye in its frame, and the outline the ring covers (GlassRound.Housing: the glass's and the housing's rim seen past it).</summary>
    private sealed record GlassPane(MeshInstance3D Mesh, ShaderMaterial Mat, bool Left, float Aspect, Vector3 Centre, List<Vector2> Hull, ArrayMesh Faces, (Vector3 O, Vector3 A, Vector3 B)? Plane, Vector3 Eye, List<Vector2> Cover)
    {
        public (float Grow, bool Dark, float R) GrownFor = (float.NaN, false, float.NaN);
        /// <summary>The glass tilted in its housing (MirrorAim.Tilt): Faces is then the head's own surface the tilted glass is drawn on as seen (TiltedGlass).</summary>
        public bool Tilted { get; init; }
        /// <summary>The proud face (DoorFace, side_mirror_face=proud): its plane and the housing end's outline it covers; Grown is its mesh, made for GrownFor's reach and share.</summary>
        public FacePlate? Face { get; init; }
        public ArrayMesh? Grown;
        /// <summary>The turned glass on the art's housing (side_mirror_face=turned): the node holding the glass turned as the turned head's, and whether it has been brought in front of the housing yet (TurnedClear).</summary>
        public Node3D? Holder { get; init; }
        public bool Cleared;
        /// <summary>The turned glass's housing: the corners of the art-placed housing's open end as the eye sees them on the glass's plane (TurnedGlass.Corners), which the ring's outer edge is taken out to (GlassRound.Reach); none otherwise.</summary>
        public List<Vector2> Corners { get; init; } = [];
        public (float E, float Over) ReachLogged = (float.NaN, float.NaN);
        public bool FitLogged;
        /// <summary>MirrorFit's a and d: the housing end's top and bottom rows as the seat's eye sees them, lines on the glass's plane; and d's end points (the head's frame), whose rows the shader finds each frame.</summary>
        public (MirrorFit.Line Top, MirrorFit.Line Bottom)? Rows { get; init; }
        public List<Vector3> End { get; init; } = [];
        /// <summary>MirrorFit's e: the face drawn (MirrorFit.Drawn, from Corners: here the art's own end as the eye sees it on the pane's plane), for the levers it was made for.</summary>
        public MirrorFit.DrawnFace? Drawn;
        /// <summary>Whether e's face is the far mirror's, matched to the near one's proportions.</summary>
        public bool DrawnFar;
        public (int Width, int Slant, int Round, float Border, int Far) DrawnFor = (-1, -1, -1, -1, -1);
    }
    /// <summary>
    /// A proud face's plane (picture units as seen, u times Aspect and v, onto the head's frame: the end's plane, or the plane the face
    /// is turned to, through the end's middle), the end's points (the pane's corners and the housing's rim round it), the head's
    /// triangles (its housing and painted glass: the face stands in front of them) and the driver's eye, all in the head's frame.
    /// </summary>
    private sealed record FacePlate((Vector3 O, Vector3 A, Vector3 B) Plane, List<Vector3> End, List<(Vector3 A, Vector3 B, Vector3 C)> Tris, Vector3 Eye)
    {
        /// <summary>The plane's picture units in its own metres: an orthonormal frame (E1 along A, E2 the rest of B), M p = (A1 p.x + B1 p.y, B2 p.y).</summary>
        public (Vector3 E1, Vector3 E2, float A1, float B1, float B2) Metric
        {
            get
            {
                var e1 = Plane.A.Normalized(); var e2 = (Plane.B - e1 * Plane.B.Dot(e1)).Normalized();
                return (e1, e2, Plane.A.Dot(e1), Plane.B.Dot(e1), Plane.B.Dot(e2));
            }
        }
        public Vector2 ToMetres(Vector2 p) { var m = Metric; return new Vector2(m.A1 * p.X + m.B1 * p.Y, m.B2 * p.Y); }
        public Vector2 FromMetres(Vector2 q) { var m = Metric; float y = q.Y / m.B2; return new Vector2((q.X - m.B1 * y) / m.A1, y); }
    }
    private readonly List<GlassPane> _glass = [];
    /// <summary>I76_MIRROR_RIM_KEY=1: the rim flat magenta and the pane's outline outside it cyan (the grown glass then takes in the pane's outline, as with dark corners).</summary>
    private static readonly bool RimKeyHook = System.Environment.GetEnvironmentVariable("I76_MIRROR_RIM_KEY") == "1";
    /// <summary>I76_MIRROR_POINTS=1: the door mirror head's vertices drawn as yellow dots and its glass's as green ones over everything, and both logged in the glass's picture units (mirror-points:), to find which points show past the ring.</summary>
    /// <summary>
    /// I76_MIRROR_RIM_POINTS: unset or "even", the ring one width all round, its outer edge a smooth outline the rim's reach past the
    /// housing's (GlassRound.EvenShape), "even:N" N rim widths (MirrorRim.OuterShare) past it instead; "corners" the outer edge's
    /// corners tighter than the glass's where the outline's are sharper, the band thicker there (the look before); "uniform" the whole
    /// ring grown evenly round the glass's rounded shape until the outline's corners fit inside it; "off" the outer edge as round as
    /// the glass's, the corners left to stick out.
    /// </summary>
    private static readonly string? PointsVariant = System.Environment.GetEnvironmentVariable("I76_MIRROR_RIM_POINTS");
    /// <summary>How far inside the ring's outer edge the glass outline's corners lie, in the glass's heights (about a pixel at 3440x1440).</summary>
    private const float PointMargin = TurnedGlass.PointMargin;
    private static readonly bool PointsHook = System.Environment.GetEnvironmentVariable("I76_MIRROR_POINTS") == "1";

    private void MarkPoints(Node3D host, List<Vector3> glass, (Vector3 O, Vector3 A, Vector3 B) pl, Vector3 eye, bool left, float aspect, System.Numerics.Vector2[][] uvs)
    {
        var head = Node3D.MirrorHeads.FirstOrDefault(h => h.Left == left).Mesh;
        var verts = HeadPoints(left);
        // a point's picture units as seen from the eye: where the eye's ray through it meets the glass's plane
        Vector2? Seen(Vector3 q) => GlassRound.Seen(eye, pl, q)?.Uv;
        var n = pl.A.Cross(pl.B).Normalized(); if ((eye - pl.O).Dot(n) < 0) n = -n;
        var seen = new HashSet<(int, int)>();
        foreach (var q in verts.Distinct())
            if (Seen(q) is { } uv && seen.Add(((int)MathF.Round(uv.X * 1000), (int)MathF.Round(uv.Y * 1000))))
                GD.Print($"mirror-points: {(left ? "L" : "R")} head {uv.X:0.0000} {uv.Y:0.0000} plane {(q - pl.O).Dot(n):0.0000}");
        foreach (var uv in uvs.SelectMany(f => f)) GD.Print($"mirror-points: {(left ? "L" : "R")} glass {uv.X * aspect:0.0000} {uv.Y:0.0000}");
        foreach (var (pts, colour) in new[] { (verts, new Color(1, 1, 0)), (glass, new Color(0, 1, 0)) })
        {
            var a = new Godot.Collections.Array(); a.Resize((int)Mesh.ArrayType.Max);
            a[(int)Mesh.ArrayType.Vertex] = pts.Distinct().ToArray();
            var pm = new ArrayMesh(); I76.Game.MeshArrays.AddSurfaceArrays(pm, Mesh.PrimitiveType.Points, a);
            var mat = new ShaderMaterial { Shader = new Shader { Code = "shader_type spatial; render_mode unshaded, depth_test_disabled, cull_disabled; uniform vec3 c; void vertex() { POINT_SIZE = 5.0; } void fragment() { ALBEDO = c; }" } };
            mat.SetShaderParameter("c", colour);
            var mi = new MeshInstance3D { Mesh = pm, MaterialOverride = mat, Layers = CarNode.CockpitLayer, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            if (colour.R > 0.5f && head is not null) head.AddChild(mi); else host.AddChild(mi);
        }
    }
    /// <summary>The door mirror head's vertices (its own frame, as the glass under it), none where the car has no head.</summary>
    private List<Vector3> HeadPoints(bool left)
    {
        var verts = new List<Vector3>();
        if (Node3D.MirrorHeads.FirstOrDefault(h => h.Left == left).Mesh?.Mesh is { } hm)
            for (int si = 0; si < hm.GetSurfaceCount(); si++) verts.AddRange(hm.SurfaceGetArrays(si)[(int)Mesh.ArrayType.Vertex].AsVector3Array());
        return verts;
    }

    private static readonly string? RimOutHook = System.Environment.GetEnvironmentVariable("I76_SIDE_MIRROR_RIM_OUT");
    private int _rimOutSetting = GlassRound.DefaultRimOut;
    private readonly List<(MeshInstance3D Mesh, bool Left)> _rims = [];
    private ShaderMaterial? _rimMat;

    /// <summary>The door mirrors' glass shown or hidden and each given its band of the render; made on first use.</summary>
    private void GlassMirrors(bool on, float fov)
    {
        if (on && _glass.Count == 0) MakeGlass();
        // the heads turned to the driver while their glass shows the view (MirrorAim); the art's own place otherwise, the 1997 look's
        // Side Mirrors Left: the right one stays as the art paints and places it
        foreach (var (head, left) in Node3D.MirrorHeads) head.Transform = on && _aimed && MirrorBands.SideShown(_sideMirrors, left) ? _aim[left ? 0 : 1].Turn : Transform3D.Identity;
        int share = GlassRound.Share(GlassRoundHook, _glassRoundSetting);
        var rimOut = GlassRound.Out(RimOutHook, _rimOutSetting);
        foreach (var (r, left) in _rims) r.Visible = on && _mirrorMode != 0 && MirrorBands.SideShown(_sideMirrors, left) && !_glass.Any(g => g.Left == left && (g.Face is not null || g.Corners.Count > 0 && _doorFit == MirrorFit.Kind.Drawn || GlassRound.Shape(g.Hull, share) is not null));
        // the housing's painted glass hidden behind a glass whose moulding is rounded outside too (its corners cut away)
        foreach (var (paint, left) in Node3D.MirrorPaint) { paint.Visible = true; paint.MaterialOverride = null; }
        foreach (var g in _glass)
        {
            g.Mesh.Visible = on && MirrorBands.SideShown(_sideMirrors, g.Left);
            if (!g.Mesh.Visible) { g.Mesh.Mesh = g.Faces; continue; }
            // the turned glass keeps the turned head's rounded ring (at least GlassRound.RoundedRimOut of the moulding's widths past the housing)
            var gRim = g.Holder is null ? rimOut : GlassRound.Out(RimOutHook, Math.Max(_rimOutSetting, GlassRound.RoundedRimOut));
            if (RoundGlass(g, share, gRim) && _mirrorMode != 0 && g.Holder is null)
                foreach (var (paint, left) in Node3D.MirrorPaint)
                {
                    if (left != g.Left) continue;
                    // e's glass covers the painted end, a little nearer the eye: drawn as the housing, so a hair of its corner seen past
                    // the glass with the head moved reads as the housing's end, not as its sky blue or as a hole in it
                    if (g.Drawn is not null) paint.MaterialOverride = Node3D.MirrorHeads.FirstOrDefault(h => h.Left == g.Left).Mesh?.GetActiveMaterial(0) ?? ShellMaterial();
                    else paint.Visible = false;
                }
            if (g.Holder is not null && _mirrorMode != 0)
            {
                // the art's painted glass behind the turned glass: drawn as the housing where a hair of its corner shows past the ring
                // (the fit keeps the ring within the housing's height, which a rounded ring cannot do while covering a sharp highest corner)
                var headMesh = Node3D.MirrorHeads.FirstOrDefault(h => h.Left == g.Left).Mesh;
                var shell = headMesh?.GetActiveMaterial(0) ?? ShellMaterial();
                foreach (var (paint, left) in Node3D.MirrorPaint) if (left == g.Left) paint.MaterialOverride = FitOff ? ShellMaterial() : shell;
                if (!g.Cleared) TurnedClear(g);
            }
            if (g.Tilted && _mirrorMode != 0)
                foreach (var (paint, left) in Node3D.MirrorPaint) if (left == g.Left) paint.MaterialOverride = ShellMaterial();
            g.Mat.SetShaderParameter("view", _mirrorView?.GetTexture());
            var size = _mirrorView is null ? new Vector2I(1024, 256) : _mirrorShown;
            var band = MirrorBands.Glass(fov, _sideOverlap, g.Aspect, size.X / (float)size.Y, g.Left);
            g.Mat.SetShaderParameter("band", new Vector2(band.From, band.To));
            g.Mat.SetShaderParameter("hidden", _mirrorMode == 0);
        }
        if (HousingKeyHook && on)
        {
            // I76_SIDE_MIRROR_KEY=housing: the glass and rims hidden, the housing flat cyan and its end's painted glass flat yellow (their extent in a capture)
            _housingKey ??= new StandardMaterial3D { AlbedoColor = new Color(0, 1, 1), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
            _paintKey ??= new StandardMaterial3D { AlbedoColor = new Color(1, 1, 0), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
            foreach (var g in _glass) g.Mesh.Visible = false;
            foreach (var (r, _) in _rims) r.Visible = false;
            foreach (var (head, _) in Node3D.MirrorHeads) head.MaterialOverride = _housingKey;
            foreach (var (paint, _) in Node3D.MirrorPaint) { paint.Visible = true; paint.MaterialOverride = _paintKey; }
        }
    }
    private static readonly bool HousingKeyHook = System.Environment.GetEnvironmentVariable("I76_SIDE_MIRROR_KEY") == "housing";
    private StandardMaterial3D? _housingKey, _paintKey;

    /// <summary>
    /// A mesh over each pane of glass, its faces 3 mm toward the eye (over the painted blue), both windings, on the cockpit's layer
    /// and under the interior's node; its UVs the glass as the driver sees it (MirrorGlass.Picture), so the band fills the glass's shape.
    /// </summary>
    private void MakeGlass()
    {
        if (Node3D.CockpitMesh is not { } cockpit || _mirrorMat is null) return;
        var eye = Node3D.Eye;
        var gameEye = new System.Numerics.Vector3(eye.X, eye.Y, -eye.Z);
        Aim();
        foreach (var pane in Glass)
        {
            // under the door mirror's head, so the glass and its rim turn with it; the picture as the driver sees the turned glass
            Node3D host = Node3D.MirrorHeads.FirstOrDefault(h => h.Left == pane.Left).Mesh ?? cockpit;
            Node3D? holder = null;
            if (_faceTurned && !_headTurned && host != cockpit)
            {
                // the turned head's glass and ring, exactly as side_mirror_head=turned draws them, on a node of its own turned as that head
                // is: the housing stays where the art puts it; TurnedClear later brings the glass in front of it along the eye's rays
                holder = new Node3D { Name = "TurnedGlass" + (pane.Left ? "L" : "R"), Transform = _glassTurn[pane.Left ? 0 : 1] };
                host.AddChild(holder);
                host = holder;
            }
            else if (_faceProud && !_headTurned && host != cockpit && FaceGlass(pane, _tilt[pane.Left ? 0 : 1]?.Q ?? System.Numerics.Quaternion.Identity, (MeshInstance3D)host, gameEye) is { } face)
            {
                _glass.Add(face);
                continue;
            }
            if (holder is null && _tilt[pane.Left ? 0 : 1] is { } tilt && !_headTurned && host != cockpit && TiltedGlass(pane, tilt, (MeshInstance3D)host, gameEye) is { } tilted)
            {
                _glass.Add(tilted);
                continue;
            }
            var (turn, pivot) = _aimTurn[pane.Left ? 0 : 1];
            var near = (holder is not null ? _glassTurn[pane.Left ? 0 : 1] : _aim[pane.Left ? 0 : 1].Turn).AffineInverse() * eye;   // the eye in the head's (or the turned glass's) frame
            var seen = TurnedGlass.See(pane, turn, pivot, gameEye, near);
            var (uvs, aspect) = (seen.Uv, seen.Aspect);
            var v = new List<Vector3>();
            var t = new List<Vector2>();
            for (int f = 0; f < seen.Faces.Count; f++)
            {
                var pts = seen.Faces[f];
                for (int k = 1; k + 1 < pts.Length; k++)
                    foreach (var i in new[] { 0, k, k + 1, 0, k + 1, k })
                    {
                        v.Add(pts[i]);
                        t.Add(new Vector2(uvs[f][i].X, uvs[f][i].Y));
                    }
            }
            var a = new Godot.Collections.Array();
            a.Resize((int)Mesh.ArrayType.Max);
            a[(int)Mesh.ArrayType.Vertex] = v.ToArray();
            a[(int)Mesh.ArrayType.TexUV] = t.ToArray();
            var mesh = new ArrayMesh();
            I76.Game.MeshArrays.AddSurfaceArrays(mesh, Mesh.PrimitiveType.Triangles, a);
            var mat = (ShaderMaterial)_mirrorMat.Duplicate();
            mat.SetShaderParameter("pane", true);
            if (GlassKeyHook) mat.SetShaderParameter("glass_key", true);
            var mi = new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Layers = CarNode.CockpitLayer, Name = "Glass" + (pane.Left ? "L" : "R"),
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
            host.AddChild(mi);
            var centre = Vector3.Zero; foreach (var q in v) centre += q; centre /= Math.Max(1, v.Count);
            var plane = seen.Plane;
            var hull = seen.Hull;
            var cover = plane is { } hp ? GlassRound.Housing(hull, HeadPoints(pane.Left).Distinct().Select(q => GlassRound.Seen(near, hp, q)).OfType<(Vector2, float)>()) : hull;
            List<Vector2> corners = [];
            (MirrorFit.Line Top, MirrorFit.Line Bottom)? rows = null;
            List<Vector3> end = [];
            if (holder is not null && plane is { } tp)
            {
                cover = TurnedCover(hull, cover, tp, near, pane.Left); (hull, cover) = TurnedFit(hull, cover, tp, near, pane.Left);
                // the corners of the art-placed housing's open end, which the ring reaches (RoundGlass)
                var back = _glassTurn[pane.Left ? 0 : 1].AffineInverse();
                if (!ReachOff) corners = TurnedGlass.Corners([.. PaintPoints(pane.Left)], HeadPoints(pane.Left).Distinct(), tp, near, back);
                if (_doorFit is MirrorFit.Kind.Slab or MirrorFit.Kind.Live && corners.Count > 0)
                {
                    rows = MirrorFit.Rows(tp, near, back.Basis * Vector3.Up, corners);
                    end = TurnedGlass.End([.. PaintPoints(pane.Left)], HeadPoints(pane.Left).Distinct());
                }
            }
            else if (_doorFit == MirrorFit.Kind.Drawn && host != cockpit && plane is { } ep)
                // e: the art's own end, the pane's plane in the head's frame (the head where the art puts it), which the face widens
                corners = TurnedGlass.Corners([.. PaintPoints(pane.Left)], HeadPoints(pane.Left).Distinct(), ep, near, Transform3D.Identity);
            _glass.Add(new GlassPane(mi, mat, pane.Left, aspect, centre, hull, mesh, plane, near, cover) { Holder = holder, Corners = corners, Rows = rows, End = end });
            if (PointsHook && plane is { } pl) MarkPoints(host, v, pl, near, pane.Left, aspect, uvs);
            // the rim inside the pane's outline, a hair nearer the eye than the glass, the rear frame's colour (MirrorRim)
            _rimMat ??= RimMaterial();
            var shifted = pane.Faces.Select(f => f.Select(q => { var g = Coords.ToGodot(q); return g + (near - g).Normalized() * 0.004f; }).ToArray()).ToList();
            foreach (var loop in MirrorRim.Outline(shifted))
            {
                var (rv, ruv) = MirrorRim.Ring(loop, MirrorRim.Width(loop));
                var ra = new Godot.Collections.Array();
                ra.Resize((int)Mesh.ArrayType.Max);
                ra[(int)Mesh.ArrayType.Vertex] = rv;
                ra[(int)Mesh.ArrayType.TexUV] = ruv;
                var rm = new ArrayMesh();
                I76.Game.MeshArrays.AddSurfaceArrays(rm, Mesh.PrimitiveType.Triangles, ra);
                var rim = new MeshInstance3D { Mesh = rm, MaterialOverride = _rimMat, Layers = CarNode.CockpitLayer, Name = "Rim" + (pane.Left ? "L" : "R"), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
                host.AddChild(rim);
                _rims.Add((rim, pane.Left));
            }
        }
    }

    /// <summary>
    /// A door mirror's glass tilted in its housing (MirrorAim.Tilt): the pane turned about its outer corner, its picture coordinates as
    /// the driver sees the turned glass (MirrorGlass.Picture), and the glass drawn where the eye sees it, on the head's own faces (housing
    /// and painted glass, each moved 3 mm toward the eye along the eye's ray, so nothing moves on screen): the shader finds each pixel's
    /// point on the turned glass's plane along the eye's ray (cockpit_mirror.gdshader's decal) and draws the glass where that lies
    /// inside its outline. So the glass is never seen outside the housing's outline, whatever the angle, the housing hides and is hidden
    /// as before, and the housing's painted glass where the turned glass leaves it shows the shell's dark inside (ShellMaterial).
    /// </summary>
    private GlassPane? TiltedGlass(I76.Formats.Assembly.MirrorGlass.Pane pane, (System.Numerics.Quaternion Q, System.Numerics.Vector3 Pivot) tilt, MeshInstance3D head, System.Numerics.Vector3 gameEye)
    {
        if (_mirrorMat is null || head.Mesh is not { } hm) return null;
        var faces = MirrorAim.Tilted(pane.Faces, tilt.Q, tilt.Pivot);
        var (uvs, aspect) = I76.Formats.Assembly.MirrorGlass.Picture(pane with { Faces = faces }, gameEye);
        var pts = new List<(Vector2, Vector3)>();
        for (int f = 0; f < faces.Count; f++)
            for (int k = 0; k < faces[f].Length; k++) pts.Add((new Vector2(uvs[f][k].X * aspect, uvs[f][k].Y), Coords.ToGodot(faces[f][k])));
        if (GlassRound.Plane(pts) is not { } plane) return null;
        var hull = GlassRound.Hull(pts.Select(q => q.Item1));
        if (hull.Count < 3 || hull.Count > GlassRound.MaxCorners) return null;
        var eye = Node3D.Eye;   // the head is at the art's place: its frame is the cockpit's
        var v = new List<Vector3>();
        foreach (var m in new[] { hm }.Concat(Node3D.MirrorPaint.Where(p => p.Left == pane.Left).Select(p => p.Mesh.Mesh)).OfType<Mesh>())
            for (int si = 0; si < m.GetSurfaceCount(); si++)
            {
                var arr = m.SurfaceGetArrays(si);
                var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var idx = arr[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? null : arr[(int)Mesh.ArrayType.Index].AsInt32Array();
                int n = idx?.Length ?? verts.Length;
                for (int k = 0; k < n; k++) { var q = verts[idx?[k] ?? k]; v.Add(q + (eye - q).Normalized() * 0.003f); }
            }
        if (v.Count < 3) return null;
        var a = new Godot.Collections.Array();
        a.Resize((int)Mesh.ArrayType.Max);
        a[(int)Mesh.ArrayType.Vertex] = v.ToArray();
        var mesh = new ArrayMesh();
        I76.Game.MeshArrays.AddSurfaceArrays(mesh, Mesh.PrimitiveType.Triangles, a);
        var mat = (ShaderMaterial)_mirrorMat.Duplicate();
        mat.SetShaderParameter("pane", true);
        mat.SetShaderParameter("decal", true);
        mat.SetShaderParameter("decal_o", plane.O); mat.SetShaderParameter("decal_a", plane.A); mat.SetShaderParameter("decal_b", plane.B);
        mat.SetShaderParameter("pane_aspect", aspect);
        var hullArr = new Vector2[GlassRound.MaxCorners];
        for (int i = 0; i < hull.Count; i++) hullArr[i] = hull[i];
        mat.SetShaderParameter("pane_hull", hullArr);
        mat.SetShaderParameter("pane_hull_n", hull.Count);
        if (GlassKeyHook) mat.SetShaderParameter("glass_key", true);
        var mi = new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Layers = CarNode.CockpitLayer, Name = "Glass" + (pane.Left ? "L" : "R"),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        head.AddChild(mi);
        var centre = faces.SelectMany(f => f).Aggregate(System.Numerics.Vector3.Zero, (x, y) => x + y) / faces.Sum(f => f.Length);
        return new GlassPane(mi, mat, pane.Left, aspect, Coords.ToGodot(centre), hull, mesh, plane, eye, hull) { Tilted = true };
    }

    /// <summary>
    /// A door mirror's proud face (DoorFace): the pane turned by <paramref name="turn"/> about its middle (side_mirror_tilt_right /
    /// _left; none, the end's own plane), its picture coordinates as the driver sees it (MirrorGlass.Picture), and the housing end's
    /// outline (the pane's corners and the housing's rim round it, GlassRound.Housing's points) as the eye sees it on that plane. The
    /// face's mesh and shape are made by FaceRound, with the glass's corner share and the sides' reach.
    /// </summary>
    private GlassPane? FaceGlass(I76.Formats.Assembly.MirrorGlass.Pane pane, System.Numerics.Quaternion turn, MeshInstance3D head, System.Numerics.Vector3 gameEye)
    {
        if (_mirrorMat is null) return null;
        var all = pane.Faces.SelectMany(f => f).ToArray();
        var mid = all.Aggregate(System.Numerics.Vector3.Zero, (a, b) => a + b) / all.Length;
        var faces = MirrorAim.Tilted(pane.Faces, turn, mid);
        var (uvs, aspect) = I76.Formats.Assembly.MirrorGlass.Picture(pane with { Faces = faces }, gameEye);
        var pts = new List<(Vector2, Vector3)>();
        for (int f = 0; f < faces.Count; f++)
            for (int k = 0; k < faces[f].Length; k++) pts.Add((new Vector2(uvs[f][k].X * aspect, uvs[f][k].Y), Coords.ToGodot(faces[f][k])));
        if (GlassRound.Plane(pts) is not { } plane) return null;
        var eye = Node3D.Eye;   // the head is at the art's place: its frame is the cockpit's
        var endMid = Coords.ToGodot(mid);
        var n = Coords.ToGodot(pane.Normal).Normalized();
        if ((eye - endMid).Dot(n) < 0) n = -n;
        // the end: the pane's corners and the head's points on its plane or just behind it (the housing's rim), as the eye sees them on the face's plane
        var endPts = all.Select(Coords.ToGodot).Concat(HeadPoints(pane.Left).Distinct().Where(q => (q - endMid).Dot(n) is >= -GlassRound.HousingDepth and <= 0.01f));
        List<Vector3> end = [.. endPts];
        if (GlassRound.Hull(end.Select(q => GlassRound.Seen(eye, plane, q)).OfType<(Vector2 Uv, float Depth)>().Select(q => q.Uv)).Count < 3) return null;
        var mat = (ShaderMaterial)_mirrorMat.Duplicate();
        mat.SetShaderParameter("pane", true);
        mat.SetShaderParameter("pane_aspect", aspect);
        if (GlassKeyHook) mat.SetShaderParameter("glass_key", true);
        var mesh = new ArrayMesh();
        var mi = new MeshInstance3D { Mesh = mesh, MaterialOverride = mat, Layers = CarNode.CockpitLayer, Name = "Glass" + (pane.Left ? "L" : "R"),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off };
        head.AddChild(mi);
        if (TiltLog)
            GD.Print($"mirror-face: {(pane.Left ? "L" : "R")} turned {MirrorAim.AngleDegrees(turn):0.0} degrees, seen {MirrorAim.OffFace(gameEye, mid, System.Numerics.Vector3.Transform(pane.Normal, turn)):0.0} off its face ({MirrorAim.OffFace(gameEye, mid, pane.Normal):0.0} as the art sets it)");
        var tris = new List<(Vector3, Vector3, Vector3)>();
        foreach (var hm in new[] { head.Mesh }.Concat(Node3D.MirrorPaint.Where(p => p.Left == pane.Left).Select(p => p.Mesh.Mesh)).OfType<Mesh>())
            for (int si = 0; si < hm.GetSurfaceCount(); si++)
            {
                var arr = hm.SurfaceGetArrays(si);
                var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var idx = arr[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? null : arr[(int)Mesh.ArrayType.Index].AsInt32Array();
                int count = idx?.Length ?? verts.Length;
                for (int k = 0; k + 2 < count; k += 3) tris.Add((verts[idx?[k] ?? k], verts[idx?[k + 1] ?? k + 1], verts[idx?[k + 2] ?? k + 2]));
            }
        return new GlassPane(mi, mat, pane.Left, aspect, endMid, [], mesh, plane, eye, []) { Face = new FacePlate(plane, end, tris, eye) };
    }

    /// <summary>I76_SIDE_MIRROR_FACE: proud or inset in place of side_mirror_face (MirrorTuning); I76_SIDE_MIRROR_FACE_OVER=L,R the sides' reach in place of side_mirror_face_over_left / _right (review sheets).</summary>
    private static readonly string? FaceHook = System.Environment.GetEnvironmentVariable("I76_SIDE_MIRROR_FACE");
    private static readonly (int L, int R)? FaceOverHook = DoorFace.OverOverride(System.Environment.GetEnvironmentVariable("I76_SIDE_MIRROR_FACE_OVER"));
    /// <summary>side_mirror_face (MirrorTuning) (DoorFace.Proud): the proud face, the default; read with the cockpit (the glass is made once). side_mirror_face_over_left / _right: the sides' reach, live.</summary>
    private bool _faceProud;
    /// <summary>side_mirror_face (MirrorTuning)=turned (DoorFace.Turned): the turned head's glass and ring on the art's housing; read with the cockpit.</summary>
    private bool _faceTurned;
    /// <summary>Each side's turn of the turned head (MirrorAim.Turn about the glass's middle, Godot axes, the cockpit's frame), for side_mirror_face=turned; left first.</summary>
    private readonly Transform3D[] _glassTurn = [Transform3D.Identity, Transform3D.Identity];
    private int[] _faceOverSetting = [DoorFace.DefaultOverLeft, DoorFace.DefaultOverRight];
    /// <summary>How far proud of the end's plane the face's nearest point stands, metres (I76_SIDE_MIRROR_FACE_CLEAR=mm for a review sheet).</summary>
    private static readonly float FaceClear = float.TryParse(System.Environment.GetEnvironmentVariable("I76_SIDE_MIRROR_FACE_CLEAR"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float fc) ? Math.Clamp(fc, 0f, 100f) / 1000f : 0.003f;

    /// <summary>
    /// The proud face's shape (DoorFace.Fit, in the plane's metres) for the glass's corner share and the sides' reach, fitted to the
    /// end's outline as the eye sees it on the face's plane; the plane slid along its normal until the whole face stands FaceClear in
    /// front of the housing along every eye's ray that meets it (a face turned about the end's middle would put its inner half inside
    /// the housing: it stands out on the driver's side instead, as a glass on its own mount; refitted at each step). Its mesh, and the shader's ring: the outer
    /// edge the rounded rectangle, the glass one rim's width inside it, the shape's units its own (face_ux, face_uy, face_c from the
    /// picture units), the whole picture spread over the glass.
    /// </summary>
    private void FaceRound(GlassPane g, FacePlate f, int share)
    {
        var m = g.Mat;
        int over = FaceOverHook is { } oh ? (g.Left ? oh.L : oh.R) : _faceOverSetting[g.Left ? 0 : 1];
        var metric = f.Metric;
        var up = new Vector2(Vector3.Up.Dot(metric.E1), Vector3.Up.Dot(metric.E2));
        var (o, a, b) = f.Plane;
        var nt = a.Cross(b).Normalized();
        if ((f.Eye - o).Dot(nt) < 0) nt = -nt;
        float slide = 0;
        DoorFace.Shape shape = default;
        List<Vector2> end = [];
        var plane = f.Plane;
        for (int step = 0; step < 6; step++)
        {
            plane = (o + nt * slide, a, b);
            var pl = plane;
            end = GlassRound.Hull(f.End.Select(q => GlassRound.Seen(f.Eye, pl, q)).OfType<(Vector2 Uv, float Depth)>().Select(q => q.Uv));
            shape = DoorFace.Fit([.. end.Select(f.ToMetres)], up, share, over);
            var sh = shape;
            // each sample's shortfall along its ray, as a slide of the plane along its normal
            float shortBy = DoorFace.Samples(shape).Select(q => { var p = f.FromMetres(sh.ToPlane(q)); var x = pl.Item1 + pl.Item2 * p.X + pl.Item3 * p.Y;
                float sb = DoorFace.Short(f.Eye, x, f.Tris, FaceClear); return sb == float.MinValue ? sb : sb * MathF.Abs((x - f.Eye).Normalized().Dot(nt)); })
                // and the housing's corners seen inside the face (a corner between the samples would poke through it)
                .Concat(f.Tris.SelectMany(t => new[] { t.A, t.B, t.C }).Distinct().Select(v =>
                {
                    if (GlassRound.Seen(f.Eye, pl, v) is not { } seen || !sh.Inside(sh.ToFace(f.ToMetres(seen.Uv)))) return float.MinValue;
                    return seen.Depth + FaceClear;
                })).Max();
            if (shortBy == float.MinValue || MathF.Abs(shortBy) < 1e-4f) break;
            slide += shortBy;
        }
        Vector2 Q(Vector2 p) => shape.ToFace(f.ToMetres(p));
        Vector2 P(Vector2 q) => f.FromMetres(shape.ToPlane(q));
        var q0 = Q(Vector2.Zero);
        float ringW = DoorFace.RimShare;
        m.SetShaderParameter("pane_round", true);
        m.SetShaderParameter("rim_round", true);
        m.SetShaderParameter("face_on", true);
        m.SetShaderParameter("face_ux", Q(new Vector2(1, 0)) - q0); m.SetShaderParameter("face_uy", Q(new Vector2(0, 1)) - q0); m.SetShaderParameter("face_c", q0);
        var core = new Vector2[GlassRound.MaxCorners];
        for (int i = 0; i < shape.Core.Count; i++) core[i] = shape.Core[i];
        m.SetShaderParameter("pane_ocore", core);
        m.SetShaderParameter("pane_ocorners", shape.Core.Count);
        m.SetShaderParameter("pane_or", shape.R);
        m.SetShaderParameter("rim_out", 0f);
        m.SetShaderParameter("ring_w", ringW);
        m.SetShaderParameter("ring_from_outer", true);
        m.SetShaderParameter("rim_dark", false);
        _rimMat ??= RimMaterial();
        m.SetShaderParameter("rim_colour", _rimMat.GetShaderParameter("colour"));
        // the end's outline in the face's units: the key's (I76_MIRROR_RIM_KEY) housing outline
        var endQ = GlassRound.Hull(end.Select(Q));
        var hull = new Vector2[GlassRound.MaxCorners];
        for (int i = 0; i < endQ.Count && i < hull.Length; i++) hull[i] = endQ[i];
        m.SetShaderParameter("pane_hull", hull);
        m.SetShaderParameter("pane_hull_n", endQ.Count <= GlassRound.MaxCorners ? endQ.Count : 0);
        // the picture over the glass's box (the rounded rectangle less the rim), as the shader's UV
        var glass = GlassRound.Around(shape.Core, MathF.Max(shape.R - ringW, 1e-3f)).Select(P).ToList();
        m.SetShaderParameter("view_box", new Vector4(glass.Min(q => q.X) / g.Aspect, glass.Min(q => q.Y), glass.Max(q => q.X) / g.Aspect, glass.Max(q => q.Y)));
        // the ring as many screen pixels wide all round as it is across the face as seen: the face's units' steps in the head's frame
        Vector3 At(Vector2 q) { var p = P(q); return plane.Item1 + plane.Item2 * p.X + plane.Item3 * p.Y; }
        m.SetShaderParameter("pane_mid", At(Vector2.Zero)); m.SetShaderParameter("pane_a", At(new Vector2(1, 0)) - At(Vector2.Zero)); m.SetShaderParameter("pane_b", At(new Vector2(0, 1)) - At(Vector2.Zero));
        m.SetShaderParameter("pane_half", new Vector2(shape.Width / 2, 0.5f));
        if (g.Grown is null || g.GrownFor != (over, false, share))
        {
            g.Grown = GrownGlass(plane, g.Aspect, GlassRound.Around(shape.Core, shape.R + FaceMargin).Select(P), f.Eye);
            g.GrownFor = (over, false, share);
            if (TiltLog) GD.Print($"mirror-face: {(g.Left ? "L" : "R")} {shape.Width:0.000} heights wide, {shape.Height * 100:0.0} cm tall, corners {shape.R:0.00}, slid {slide * 100:0.0} cm out, reach {over} %, its top {MathF.Asin(MathF.Min(1f, MathF.Abs(shape.X.Dot(up.Normalized())))) * 180f / MathF.PI:0.0} degrees off level");
        }
        g.Mesh.Mesh = g.Grown;
    }

    /// <summary>
    /// The turned glass's outline to cover (side_mirror_face=turned): the turned head's (as side_mirror_head=turned has it) and the
    /// corners of the art-placed housing's end and painted glass that the eye sees just past the ring's outer edge (within TurnedGlass.Tuck of its heights), so
    /// no point of the housing's end shows past the ring; the housing's body, further out, shows behind the glass as the turned head's does.
    /// </summary>
    private List<Vector2> TurnedCover(List<Vector2> hull, List<Vector2> cover, (Vector3 O, Vector3 A, Vector3 B) plane, Vector3 near, bool left) =>
        // the art's points in the turned glass's frame: the eye's view of them unchanged
        TurnedGlass.Cover(hull, cover, TurnedGlass.OnPlane(ArtPoints(left), plane, near, _glassTurn[left ? 0 : 1].AffineInverse()),
            GlassRound.Share(GlassRoundHook, _glassRoundSetting), TurnedGlass.Grow(RimOutHook, _rimOutSetting));
    /// <summary>I76_SIDE_MIRROR_REACH=off: the turned glass's ring as before it reached the corners of its housing's open end (GlassRound.Reach), for a before | after.</summary>
    private static readonly bool ReachOff = string.Equals(System.Environment.GetEnvironmentVariable("I76_SIDE_MIRROR_REACH"), "off", StringComparison.OrdinalIgnoreCase);

    /// <summary>I76_SIDE_MIRROR_FIT=off: the face as it is, the turned glass as it was first placed, its ring free to stand above or below the housing (a before | after); none or a to e: one of MirrorFit's versions in place of side_mirror_fit (MirrorTuning).</summary>
    private static readonly string? FitHook = System.Environment.GetEnvironmentVariable("I76_SIDE_MIRROR_FIT");
    private static readonly bool FitOff = string.Equals(FitHook, "off", StringComparison.OrdinalIgnoreCase);
    /// <summary>side_mirror_fit (MirrorTuning) (MirrorFit): how the face is kept to its housing's height; read with the cockpit (the glass is made once).</summary>
    private MirrorFit.Kind _doorFit;
    /// <summary>The door glass's corner share under the fit: the art's own corners (b, and e where it draws no face of its own), a little round (c), else the setting.</summary>
    private int FitRound(int setting) => _doorFit switch { MirrorFit.Kind.Art or MirrorFit.Kind.Drawn => 0, MirrorFit.Kind.Outline => MirrorFit.OutlineShare, _ => setting };

    /// <summary>
    /// The turned glass (side_mirror_face=turned) kept within the art-placed housing's height as the driver sees it (DoorFace.FitTurned):
    /// its ring's top no higher than the housing's top and its bottom no lower than its bottom, the glass shifted and, where it is
    /// taller, scaled; its sides still wrap the housing's end. The screen's up on the glass's plane is the cockpit's up through the
    /// cover's middle as the eye sees it.
    /// </summary>
    private (List<Vector2> Hull, List<Vector2> Cover) TurnedFit(List<Vector2> hull, List<Vector2> cover, (Vector3 O, Vector3 A, Vector3 B) plane, Vector3 near, bool left)
    {
        if (FitOff) return (hull, cover);
        var back = _glassTurn[left ? 0 : 1].AffineInverse();   // the art's points in the turned glass's frame
        if (TurnedGlass.Fit(hull, cover, plane, near, back, ArtPoints(left), PaintPoints(left), GlassRound.Share(GlassRoundHook, _glassRoundSetting), TurnedGlass.Grow(RimOutHook, _rimOutSetting)) is not { } fit)
            return (hull, cover);
        if (TiltLog)
            GD.Print($"mirror-fit: {(left ? "L" : "R")} ring {fit.Top:+0.0000;-0.0000} above the housing's top, {fit.Bottom:+0.0000;-0.0000} below its bottom (glass heights); scaled {fit.Scale:0.000}, widened {fit.Wide:0.000}, moved {fit.Shift.X:+0.0000;-0.0000} across and {fit.Shift.Y:+0.0000;-0.0000} up; worst left {fit.Left:+0.0000;-0.0000}");
        return (fit.Hull, fit.Cover);
    }

    /// <summary>The art-placed housing's points (the head's own frame): the head's vertices and its painted glass's.</summary>
    private IEnumerable<Vector3> ArtPoints(bool left) => HeadPoints(left).Concat(PaintPoints(left)).Distinct();

    /// <summary>The art-placed housing's painted glass's points (the head's own frame): the corners of its open end.</summary>
    private IEnumerable<Vector3> PaintPoints(bool left) => Node3D.MirrorPaint.Where(p => p.Left == left).SelectMany(p => p.Mesh.Mesh is { } m
        ? Enumerable.Range(0, m.GetSurfaceCount()).SelectMany(si => m.SurfaceGetArrays(si)[(int)Mesh.ArrayType.Vertex].AsVector3Array()) : []).Distinct();

    /// <summary>
    /// The turned glass (side_mirror_face=turned) brought in front of the art's housing without changing what the driver sees: its
    /// node scaled about the eye by the least share of its distance that puts every point of it (its mesh, sampled) FaceClear in front
    /// of the housing and its painted glass along the eye's ray, and every corner of the housing seen through it behind it. Scaling
    /// about the eye keeps its outline, picture and ring on screen exactly the turned head's.
    /// </summary>
    private void TurnedClear(GlassPane g)
    {
        if (g.Holder is not { } holder || g.Mesh.Mesh is not ArrayMesh gm || gm.GetSurfaceCount() == 0) return;
        g.Cleared = true;
        var head = Node3D.MirrorHeads.FirstOrDefault(h => h.Left == g.Left).Mesh;
        if (head?.Mesh is null) return;
        var eye = Node3D.Eye;   // the head at the art's place: its frame is the cockpit's
        var turn = _glassTurn[g.Left ? 0 : 1];
        var tris = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        foreach (var hm in new[] { head.Mesh }.Concat(Node3D.MirrorPaint.Where(p => p.Left == g.Left).Select(p => p.Mesh.Mesh)).OfType<Mesh>())
            for (int si = 0; si < hm.GetSurfaceCount(); si++)
            {
                var arr = hm.SurfaceGetArrays(si);
                var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var idx = arr[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? null : arr[(int)Mesh.ArrayType.Index].AsInt32Array();
                int count = idx?.Length ?? verts.Length;
                for (int k = 0; k + 2 < count; k += 3) tris.Add((verts[idx?[k] ?? k], verts[idx?[k + 1] ?? k + 1], verts[idx?[k + 2] ?? k + 2]));
            }
        var gv = gm.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array().Select(p => turn * p).ToArray();
        var glassTris = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        for (int k = 0; k + 2 < gv.Length; k += 3) glassTris.Add((gv[k], gv[k + 1], gv[k + 2]));
        float share = DoorFace.TurnedShare(eye, glassTris, tris, FaceClear);
        holder.Transform = new Transform3D(Basis.Identity.Scaled(new Vector3(share, share, share)), eye * (1 - share)) * turn;
        SlabPoints(g);
        if (TiltLog)
        {
            var mid = turn * g.Centre;
            GD.Print($"mirror-turned: {(g.Left ? "L" : "R")} scaled {share:0.000} about the eye: its middle {(mid - eye).Length() * (1 - share) * 100:0.0} cm nearer the eye ({(mid - eye).Length() * 100:0.0} cm away)");
        }
    }

    /// <summary>How far the face's mesh reaches past its rounded outline, in its heights: room for the edge's one-pixel blend.</summary>
    private const float FaceMargin = 0.03f;

    /// <summary>I76_SIDE_MIRROR_KEY=1: a door glass's picture drawn flat green and its moulding magenta, to count its pixels in a capture.</summary>
    private static readonly bool GlassKeyHook = System.Environment.GetEnvironmentVariable("I76_SIDE_MIRROR_KEY") == "1";
    private StandardMaterial3D? _shellMat;
    /// <summary>The shell's inside where a tilted glass leaves its housing's painted glass: the moulding's colour, darker, unlit.</summary>
    private StandardMaterial3D ShellMaterial()
    {
        _rimMat ??= RimMaterial();
        var c = _rimMat.GetShaderParameter("colour").AsColor();
        return _shellMat ??= new StandardMaterial3D { AlbedoColor = new Color(c.R * 0.45f, c.G * 0.45f, c.B * 0.45f), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
    }

    /// <summary>
    /// A door mirror's glass rounded (GlassRound, side_mirror_round): the core and radius in the pane's units, the rim's width and colour;
    /// the rounded glass draws its own moulding, so the pane's straight rim (MirrorRim) is hidden while it is. 0, the glass's own corners
    /// and the straight rim.
    /// </summary>
    /// <remarks>
    /// With the moulding's outer edge rounded too (GlassRound.RimOut, side_mirror_rim_out) the glass is drawn on a flat polygon in the
    /// pane's plane holding the ring (and, with its corners dark, the pane's outline), the pane's picture coordinates carried onto it;
    /// true then, and the housing's painted glass is hidden. Otherwise the pane's own faces, as before.
    /// </remarks>
    private bool RoundGlass(GlassPane g, int share, GlassRound.RimOut rimOut)
    {
        var m = g.Mat;
        if (g.Face is { } plate) { FaceRound(g, plate, share); return true; }
        if (_doorFit == MirrorFit.Kind.Drawn && g.Holder is null && !g.Tilted && DrawnGlass(g)) return true;
        if (g.Tilted)
        {
            // the tilted glass keeps its moulding in the shader, straight-cornered at 0 (its own outline, no radius); no outer ring
            var (tcore, tr) = GlassRound.Shape(g.Hull, share) ?? (g.Hull, 0f);
            var tc = new Vector2[GlassRound.MaxCorners];
            for (int i = 0; i < tcore.Count && i < tc.Length; i++) tc[i] = tcore[i];
            m.SetShaderParameter("pane_round", true); m.SetShaderParameter("rim_round", false);
            m.SetShaderParameter("pane_core", tc); m.SetShaderParameter("pane_corners", Math.Min(tcore.Count, GlassRound.MaxCorners)); m.SetShaderParameter("pane_r", tr);
            m.SetShaderParameter("rim_w", MirrorRim.RimShare);
            _rimMat ??= RimMaterial();
            m.SetShaderParameter("rim_colour", _rimMat.GetShaderParameter("colour"));
            g.Mesh.Mesh = g.Faces;
            return false;
        }
        if (GlassRound.Shape(g.Hull, share) is not { } shape)
        {
            m.SetShaderParameter("pane_round", false); m.SetShaderParameter("rim_round", false);
            g.Mesh.Mesh = g.Faces;
            return false;
        }
        var core = new Vector2[GlassRound.MaxCorners];
        for (int i = 0; i < shape.Core.Count; i++) core[i] = shape.Core[i];
        m.SetShaderParameter("pane_round", true);
        m.SetShaderParameter("pane_aspect", g.Aspect);
        m.SetShaderParameter("pane_core", core);
        m.SetShaderParameter("pane_corners", shape.Core.Count);
        m.SetShaderParameter("pane_r", shape.R);
        m.SetShaderParameter("rim_w", MirrorRim.RimShare);
        _rimMat ??= RimMaterial();
        m.SetShaderParameter("rim_colour", _rimMat.GetShaderParameter("colour"));
        bool round = rimOut.On && g.Plane is not null && g.Hull.Count <= GlassRound.MaxCorners && g.Cover.Count <= GlassRound.MaxCorners;
        m.SetShaderParameter("rim_round", round);
        if (!round) { g.Mesh.Mesh = g.Faces; return false; }
        // the outer edge in the rim's widths before the halving (MirrorRim.OuterShare): where it covered the housing's edges
        float grow = rimOut.Cover ? GlassRound.Cover(g.Hull, shape.Core, shape.R) : rimOut.Widths * MirrorRim.OuterShare;
        float ringW = MirrorRim.RingWidth(grow);
        // the outer edge holds every corner of the glass's outline (the housing's edge) inside it, so none shows past the ring as a
        // point: by default one smooth outline the rim's reach past the housing's all round, the glass's edge one band's width inside it
        // (the band one width everywhere, the glass grown to it); or (I76_MIRROR_RIM_POINTS) its corners tighter where the outline's are
        // sharper (the band thicker there), the whole ring grown evenly round the glass's rounded shape, or as round as the glass's
        var outer = (Core: shape.Core, R: shape.R);
        bool even = PointsVariant is null or "even" || PointsVariant.StartsWith("even:");
        // the outline the key marks and the grown mesh holds: the glass's and the housing's rim seen past it, whichever shape
        var outline = g.Cover;
        var box = (Min: Vector2.Zero, Max: Vector2.One);
        if (even)
        {
            float over = PointsVariant is { } pv && pv.StartsWith("even:") && float.TryParse(pv[5..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float ow) ? ow * MirrorRim.OuterShare : grow;
            var es = GlassRound.EvenShape(g.Cover, shape.R, over, PointMargin, ringW);
            outer = (es.Core, es.E); grow = es.Over;
            box = GlassRound.PictureBox(es.Core, es.E + es.Over - ringW, g.Aspect);
            if (g.Corners.Count > 0)
            {
                // the turned glass on the art-placed housing: the outer edge taken out to each corner of the housing's open end the even
                // ring leaves outside (GlassRound.Reach: the edge moves toward that corner alone, its radius and the band kept); the
                // picture as it was, spread evenly further only where the glass now reaches past its box
                var reached = GlassRound.Reach(es.Core, es.E + es.Over, g.Corners, PointMargin);
                if (TiltLog && g.ReachLogged != (es.E, es.Over))
                {
                    g.ReachLogged = (es.E, es.Over);
                    float r0 = es.E + es.Over, a0 = TurnedGlass.Area(es.Core, r0), a1 = TurnedGlass.Area(reached, r0);
                    GD.Print(FormattableString.Invariant($"mirror-reach: {(g.Left ? "L" : "R")} {g.Corners.Count} corners of the housing's end, the worst {g.Corners.Max(c => GlassRound.Distance(es.Core, c) - r0):+0.0000;-0.0000} past the ring before and {g.Corners.Max(c => GlassRound.Distance(reached, c) - r0):+0.0000;-0.0000} after (glass heights); the face's area {a0:0.0000} to {a1:0.0000} ({(a1 / a0 - 1) * 100:0.00} %); core {es.Core.Count} to {reached.Count} corners, radius {r0:0.0000}"));
                }
                // MirrorFit's a and d: the edge cut at the housing end's top and bottom rows instead, and taken sideways along them to hold its corners
                if (g.Rows is { } rows && MirrorFit.Slab(es.Core, es.E + es.Over, g.Corners, rows.Top, rows.Bottom, PointMargin, _doorFit == MirrorFit.Kind.Live ? MirrorFit.Slack : 0f, _doorFit == MirrorFit.Kind.Live ? MirrorFit.Aside : 0f) is { } slab)
                {
                    reached = slab.Core;
                    if (TiltLog && !g.FitLogged)
                    {
                        g.FitLogged = true;
                        float sr = es.E + es.Over;
                        GD.Print(FormattableString.Invariant($"mirror-slab: {(g.Left ? "L" : "R")} cut at the housing's rows, taken {slab.Wide:0.0000} along them (glass heights); the face's area {TurnedGlass.Area(es.Core, sr):0.0000} to {TurnedGlass.Area(slab.Core, sr):0.0000}; core {slab.Core.Count} corners, radius {sr:0.0000}"));
                    }
                }
                if (reached.Count <= GlassRound.MaxCorners)
                {
                    outer = (reached, es.E);
                    box = GlassRound.Holding(box, GlassRound.PictureBox(reached, es.E + es.Over - ringW, g.Aspect));
                }
            }
        }
        else if (PointsVariant == "uniform") grow = GlassRound.UniformGrow(g.Hull, shape.Core, shape.R, grow, PointMargin);
        else if (PointsVariant != "off") outer = GlassRound.OuterShape(g.Hull, shape.Core, shape.R, grow, PointMargin);
        if (PointsHook)
            foreach (var v in outline)
                GD.Print($"mirror-points: {(g.Left ? "L" : "R")} corner {v.X:0.0000} {v.Y:0.0000} past-round {GlassRound.Distance(shape.Core, v) - shape.R - grow:0.0000} past-outer {GlassRound.Distance(outer.Core, v) - outer.R - grow:0.0000} outer-r {outer.R + grow:0.0000} glass-r {shape.R:0.0000} reach {grow:0.0000} ring {ringW:0.0000}");
        var hull = new Vector2[GlassRound.MaxCorners];
        for (int i = 0; i < outline.Count; i++) hull[i] = outline[i];
        var ocore = new Vector2[GlassRound.MaxCorners];
        for (int i = 0; i < outer.Core.Count; i++) ocore[i] = outer.Core[i];
        m.SetShaderParameter("pane_ocore", ocore);
        m.SetShaderParameter("pane_ocorners", outer.Core.Count);
        m.SetShaderParameter("pane_or", outer.R);
        m.SetShaderParameter("rim_out", grow);
        m.SetShaderParameter("ring_w", ringW);   // the band as wide as before whichever way the outer edge reaches
        m.SetShaderParameter("ring_from_outer", even);
        m.SetShaderParameter("slab_r", outer.R + grow);
        SlabPoints(g);
        m.SetShaderParameter("view_box", new Vector4(box.Min.X, box.Min.Y, box.Max.X, box.Max.Y));
        m.SetShaderParameter("rim_dark", rimOut.Dark);
        m.SetShaderParameter("pane_hull", hull);
        m.SetShaderParameter("pane_hull_n", outline.Count);
        var (po, pa, pb) = g.Plane!.Value;
        // the ring as many screen pixels wide all round as it is across the glass as seen (the shader's px_per_unit)
        m.SetShaderParameter("pane_mid", po + pa * (g.Aspect / 2) + pb / 2); m.SetShaderParameter("pane_half", new Vector2(g.Aspect / 2, 0.5f)); m.SetShaderParameter("pane_a", pa); m.SetShaderParameter("pane_b", pb);
        if (g.Grown is null || g.GrownFor != (grow, rimOut.Dark, outer.R))
        {
            g.Grown = GrownGlass(g.Plane!.Value, g.Aspect, GlassRound.GrownOutline(outline, outer.Core, outer.R + grow, GrowMargin), g.Eye);
            g.GrownFor = (grow, rimOut.Dark, outer.R);
        }
        g.Mesh.Mesh = g.Grown;
        return true;
    }

    /// <summary>side_mirror_fit_width (MirrorTuning), _slant, _round, _border, _far: MirrorFit's e's levers (live: the face is made again when one changes).</summary>
    private (int Width, int Slant, int Round, float Border, int Far) _drawnSetting = (MirrorFit.DefaultWidth, MirrorFit.DefaultSlant, MirrorFit.DefaultRound, MirrorFit.DefaultBorder, MirrorFit.DefaultFar);
    /// <summary>e's border: near black (the drawing's is 28, 28, 28), drawn as the screen shows it.</summary>
    private static readonly Color DrawnBorder = Color.Color8(28, 28, 28);

    /// <summary>
    /// MirrorFit's e: the art's end widened as it was drawn on a capture (MirrorFit.Drawn) on a flat polygon in the pane's plane: the view inside
    /// the outline less the border, spread over the glass; the border flat near black, as many screen pixels wide all round; nothing
    /// outside the outline. The shader draws the outline on the seat's screen (drawn_on: each pixel's point of the plane as the seat's
    /// eye sees it), as the face was made, and the picture spread over the face's inside on that screen (seat_box: even on screen
    /// however steeply the plane runs). The far mirror of a pair matches the near one's proportions (MirrorFit.Face, side_mirror_fit_far).
    /// The glass brought in front of the housing wherever the housing would cover it (DrawnClear). False where the end gives no face (the
    /// pane's own faces are drawn, as b).
    /// </summary>
    private bool DrawnGlass(GlassPane g)
    {
        if (g.Plane is not { } plane || g.Corners.Count < 3) return false;
        if (g.DrawnFor != _drawnSetting)
        {
            g.DrawnFor = _drawnSetting;
            var (w, slant, round, border, far) = _drawnSetting;
            // the far mirror of a pair (further from the eye) takes the near one's finished face's proportions
            var other = _glass.FirstOrDefault(o => o != g && o.Holder is null && !o.Tilted && o.Plane is not null && o.Corners.Count >= 3);
            MirrorFit.DrawnFace? near = null;
            if (other is not null && (g.Centre - g.Eye).Length() > (other.Centre - other.Eye).Length())
                near = MirrorFit.Face(other.Plane!.Value, other.Eye, Vector3.Up, other.Corners, other.Left, w, round, border, slant);
            g.Drawn = MirrorFit.Face(plane, g.Eye, Vector3.Up, g.Corners, g.Left, w, round, border, slant, near, far);
            g.DrawnFar = near is not null;
            g.Grown = null;
        }
        if (g.Drawn is not { } face || face.Core.Count > GlassRound.MaxCorners) return false;
        var m = g.Mat;
        var core = new Vector2[GlassRound.MaxCorners];
        for (int i = 0; i < face.Core.Count; i++) core[i] = face.Core[i];
        m.SetShaderParameter("pane_round", true);
        m.SetShaderParameter("rim_round", true);
        m.SetShaderParameter("face_on", false);
        m.SetShaderParameter("pane_aspect", g.Aspect);
        m.SetShaderParameter("pane_ocore", core); m.SetShaderParameter("pane_ocorners", face.Core.Count); m.SetShaderParameter("pane_or", face.Radius);
        m.SetShaderParameter("rim_out", 0f);
        m.SetShaderParameter("ring_w", face.Border);
        m.SetShaderParameter("ring_from_outer", true);
        m.SetShaderParameter("rim_dark", false);
        m.SetShaderParameter("border_flat", true);
        m.SetShaderParameter("border_colour", DrawnBorder);
        m.SetShaderParameter("slab_on", false);
        // the seat's screen in the glass's frame: the plane's picture units onto it
        var (po, pa, pb) = plane;
        m.SetShaderParameter("drawn_on", true);
        m.SetShaderParameter("seat_o", po); m.SetShaderParameter("pane_a", pa); m.SetShaderParameter("pane_b", pb);
        m.SetShaderParameter("seat_eye", face.Eye); m.SetShaderParameter("seat_fwd", face.Forward); m.SetShaderParameter("seat_right", face.Right); m.SetShaderParameter("seat_up", face.Up);
        // the end on that screen: the key's (I76_MIRROR_RIM_KEY) housing outline
        var end = GlassRound.Hull(g.Corners.Select(q => face.See(po + pa * q.X + pb * q.Y)));
        var hull = new Vector2[GlassRound.MaxCorners];
        for (int i = 0; i < end.Count && i < hull.Length; i++) hull[i] = end[i];
        m.SetShaderParameter("pane_hull", hull);
        m.SetShaderParameter("pane_hull_n", end.Count <= GlassRound.MaxCorners ? end.Count : 0);
        // the whole picture over the glass inside the border, its box on the seat's screen
        var inside = GlassRound.Around(face.Core, MathF.Max(face.Radius - face.Border, 1e-6f), 16);
        m.SetShaderParameter("seat_box", new Vector4(inside.Min(q => q.X), inside.Min(q => q.Y), inside.Max(q => q.X), inside.Max(q => q.Y)));
        if (g.Grown is null)
        {
            // the mesh: the outline a little wider (the edge's one-pixel blend) and the end, on the plane
            float grow = GrowMargin * (end.Max(q => q.Y) - end.Min(q => q.Y));
            g.Grown = GrownGlass(plane, g.Aspect, [.. face.Outline(plane, grow), .. g.Corners], g.Eye);
            g.Mesh.Mesh = g.Grown;
            float share = DrawnClear(g);
            if (TiltLog)
                GD.Print(FormattableString.Invariant($"mirror-drawn: {(g.Left ? "L" : "R")} {face.Wide:0.000} of the end's width as seen ({_drawnSetting.Width} % asked, slant {_drawnSetting.Slant} %, {(g.DrawnFar ? $"the far mirror matched {_drawnSetting.Far} %, " : "")}its width over height {MirrorFit.Ratio(face):0.000}), corners {_drawnSetting.Round} % and border {_drawnSetting.Border:0.0} % of its height, core {face.Core.Count} corners; scaled {share:0.0000} about the eye"));
        }
        g.Mesh.Mesh = g.Grown;
        return true;
    }

    /// <summary>
    /// e's glass in front of the art's housing and its painted end without moving on screen: its mesh scaled about the eye (as
    /// TurnedClear's holder) by the least share of its distance that leaves every point of it FaceClear in front of them along the eye's
    /// ray (DoorFace.TurnedShare), so where the face reaches over the housing's wall beside the end the wall does not cut it. The share.
    /// </summary>
    private float DrawnClear(GlassPane g)
    {
        var head = Node3D.MirrorHeads.FirstOrDefault(h => h.Left == g.Left).Mesh;
        if (head?.Mesh is null || g.Grown is not { } gm || gm.GetSurfaceCount() == 0) { g.Mesh.Transform = Transform3D.Identity; return 1f; }
        var tris = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        foreach (var hm in new[] { head.Mesh }.Concat(Node3D.MirrorPaint.Where(p => p.Left == g.Left).Select(p => p.Mesh.Mesh)).OfType<Mesh>())
            for (int si = 0; si < hm.GetSurfaceCount(); si++)
            {
                var arr = hm.SurfaceGetArrays(si);
                var verts = arr[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var idx = arr[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? null : arr[(int)Mesh.ArrayType.Index].AsInt32Array();
                int count = idx?.Length ?? verts.Length;
                for (int k = 0; k + 2 < count; k += 3) tris.Add((verts[idx?[k] ?? k], verts[idx?[k + 1] ?? k + 1], verts[idx?[k + 2] ?? k + 2]));
            }
        var gv = gm.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var glass = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        for (int k = 0; k + 2 < gv.Length; k += 3) glass.Add((gv[k], gv[k + 1], gv[k + 2]));
        float share = DoorFace.TurnedShare(g.Eye, glass, tris, FaceClear);
        g.Mesh.Transform = new Transform3D(Basis.Identity.Scaled(new Vector3(share, share, share)), g.Eye * (1 - share));
        return share;
    }

    /// <summary>
    /// MirrorFit's d: the housing end's points given to the glass's shader in the glass's own frame (its holder's, as TurnedClear left
    /// it), which cuts the ring at their highest and lowest rows as the eye sees them each frame.
    /// </summary>
    private void SlabPoints(GlassPane g)
    {
        bool live = _doorFit == MirrorFit.Kind.Live && g.Holder is not null && g.Rows is not null && g.End.Count > 0;
        g.Mat.SetShaderParameter("slab_on", live);
        if (!live) return;
        var inv = g.Holder!.Transform.AffineInverse();
        var pts = new Vector3[SlabMax];
        int n = Math.Min(g.End.Count, SlabMax);
        for (int i = 0; i < n; i++) pts[i] = inv * g.End[i];
        g.Mat.SetShaderParameter("slab_pts", pts);
        g.Mat.SetShaderParameter("slab_n", n);
    }
    private const int SlabMax = 12;

    /// <summary>How far the grown glass's mesh reaches past the ring's outer edge, in the glass's heights: room for the edge's one-pixel blend.</summary>
    private const float GrowMargin = 0.02f;

    /// <summary>
    /// The grown glass: the hull of the outline's points as one flat fan in the pane's plane, the UVs the shader's picture coordinates;
    /// one-sided, its face toward <paramref name="eye"/> (the driver's, in the head's frame), so nothing of it is drawn from behind.
    /// </summary>
    private static ArrayMesh GrownGlass((Vector3 O, Vector3 A, Vector3 B) plane, float aspect, IEnumerable<Vector2> outline, Vector3 eye)
    {
        var poly = GlassRound.Hull(outline);
        var v = new List<Vector3>(); var t = new List<Vector2>();
        var at = poly.Select(q => plane.O + plane.A * q.X + plane.B * q.Y).ToArray();
        // Godot's front faces wind clockwise as seen: the face toward the eye has its right-handed normal pointing away from it
        bool flip = at.Length >= 3 && (at[1] - at[0]).Cross(at[2] - at[0]).Dot(eye - at[0]) > 0;
        for (int k = 1; k + 1 < poly.Count; k++)
            foreach (var i in flip ? new[] { 0, k + 1, k } : new[] { 0, k, k + 1 }) { v.Add(at[i]); t.Add(new Vector2(poly[i].X / aspect, poly[i].Y)); }
        var a = new Godot.Collections.Array();
        a.Resize((int)Mesh.ArrayType.Max);
        a[(int)Mesh.ArrayType.Vertex] = v.ToArray();
        a[(int)Mesh.ArrayType.TexUV] = t.ToArray();
        var mesh = new ArrayMesh();
        I76.Game.MeshArrays.AddSurfaceArrays(mesh, Mesh.PrimitiveType.Triangles, a);
        return mesh;
    }

    /// <summary>Each side's picture (the own camera's forward) and its head's turn (in the car's frame, Godot axes), made once by Aim; left first.</summary>
    private readonly (Transform3D Turn, Vector3 Forward)[] _aim = [(Transform3D.Identity, OwnCamera.ForwardGodot(true, OwnCamera.YawDegrees, OwnCamera.PitchDegrees)), (Transform3D.Identity, OwnCamera.ForwardGodot(false, OwnCamera.YawDegrees, OwnCamera.PitchDegrees))];
    /// <summary>The same turns in game axes, about their pivots, for the glass's picture as the driver sees it.</summary>
    private readonly (System.Numerics.Quaternion Q, System.Numerics.Vector3 Pivot)[] _aimTurn = [(System.Numerics.Quaternion.Identity, default), (System.Numerics.Quaternion.Identity, default)];
    private bool _aimed;
    /// <summary>side_mirror_head (MirrorTuning) (MirrorAim.HeadTurned): the heads turned to the driver; false, the default, the art's place. Read with the cockpit (the glass is made once).</summary>
    private bool _headTurned;
    /// <summary>side_mirror_tilt_left (MirrorTuning) / _right (MirrorAim.Tilt): degrees each glass turns toward the driver in its housing, the head at the art's place; read with the cockpit, as side_mirror_head.</summary>
    private int[] _tiltSetting = [MirrorAim.DefaultTiltLeft, MirrorAim.DefaultTiltRight];
    /// <summary>Each side's glass tilt and the corner it turns about (game axes), made by Aim; null for none (0, the head turned, no head).</summary>
    private readonly (System.Numerics.Quaternion Q, System.Numerics.Vector3 Pivot)?[] _tilt = new (System.Numerics.Quaternion, System.Numerics.Vector3)?[2];
    /// <summary>I76_MIRROR_TILT=L,R: the glasses' tilt in degrees instead of the settings (a review sheet); I76_MIRROR_TILT_LOG=1 logs each tilt and how far off its face the glass is seen.</summary>
    private static readonly string? TiltHook = System.Environment.GetEnvironmentVariable("I76_MIRROR_TILT");
    private static readonly bool TiltLog = System.Environment.GetEnvironmentVariable("I76_MIRROR_TILT_LOG") == "1";
    private static readonly (bool Art, float InwardL, float InwardR) AimHook = MirrorAim.Hook(System.Environment.GetEnvironmentVariable("I76_MIRROR_AIM"));

    /// <summary>
    /// Each side mirror aimed from the driver's eye (MirrorAim): the picture back along the side with the flank a sliver at its inner
    /// edge, and the door mirror's head (where the car has one) turned about its middle to the plane that reflects the eye's ray into it.
    /// </summary>
    private void Aim()
    {
        if (_aimed) return;
        _aimed = true;
        var eye = Node3D.Eye;
        var gameEye = new System.Numerics.Vector3(eye.X, eye.Y, -eye.Z);
        var body = Node3D.BodyBounds;
        for (int i = 0; i < 2; i++)
        {
            bool left = i == 0;
            float s = left ? -1 : 1;
            var pane = Glass.FirstOrDefault(p => p.Left == left);
            var at = OwnCameraBase(left, pane);
            var cam = new System.Numerics.Vector3(at.X + s * OwnAim.Outboard, at.Y, -at.Z);
            float inward = left ? AimHook.InwardL : AimHook.InwardR;
            float yaw = AimHook.Art ? OwnAim.Yaw : MirrorAim.YawDegrees(left, cam, left ? -body.Position.X : body.End.X, -body.End.Z, OwnAim.Fov, 2 * inward);
            var turn = Transform3D.Identity;
            if (!AimHook.Art && pane is not null && Node3D.MirrorHeads.FirstOrDefault(h => h.Left == left).Mesh is { Mesh: not null })
            {
                // about the glass's middle, as a door mirror's glass turns in its housing: the glass stays where the art puts it (the
                // right one clear of the windscreen pillar; turned about the head's middle it went in behind it) and the housing behind it
                var all = pane.Faces.SelectMany(f => f).ToArray();
                var centre = all.Aggregate(System.Numerics.Vector3.Zero, (a, b) => a + b) / all.Length;
                var gamePivot = centre;
                var q = MirrorAim.Turn(gameEye, centre, pane.Normal, gamePivot, MirrorAim.Axis(left, yaw, OwnAim.Pitch));
                if (_headTurned || _faceTurned)
                {
                    var pivot = Coords.ToGodot(gamePivot);
                    var basis = new Basis(MirrorAim.ToGodot(q));
                    _glassTurn[i] = new Transform3D(basis, pivot - basis * pivot);
                    if (_headTurned) turn = _glassTurn[i];
                    _aimTurn[i] = (q, gamePivot);
                }
                else if (MirrorAim.GlassTilt(_headTurned, _tiltSetting[i]) is > 0 and var degrees)
                {
                    // the head where the art puts it and its glass alone turned part of the way, about its outer corner (MirrorAim.Tilt)
                    var tq = MirrorAim.Tilt(q, degrees);
                    _tilt[i] = (tq, MirrorAim.TiltPivot(all, tq, gameEye));
                    if (TiltLog)
                        GD.Print($"mirror-tilt: {(left ? "L" : "R")} {MathF.Min(degrees, MirrorAim.AngleDegrees(q)):0.0} of {MirrorAim.AngleDegrees(q):0.0} degrees, seen "
                            + $"{MirrorAim.OffFace(gameEye, centre, pane.Normal):0.0} off its face, tilted {MirrorAim.OffFace(gameEye, centre, System.Numerics.Vector3.Transform(pane.Normal, tq)):0.0}; it reflects the eye's ray "
                            + $"{Outward(pane.Normal):0.0} degrees out from straight back as the art sets it, {Outward(System.Numerics.Vector3.Transform(pane.Normal, tq)):0.0} tilted; the picture looks {yaw:0.0} out");
                    float Outward(System.Numerics.Vector3 n) { var r = MirrorAim.Reflect(gameEye, centre, System.Numerics.Vector3.Normalize(n)); return MathF.Atan2(s * r.X, -r.Z) * 180f / MathF.PI; }
                }
            }
            _aim[i] = (turn, OwnCamera.ForwardGodot(left, yaw, OwnAim.Pitch));
        }
    }

    /// <summary>Where a side's own camera stands before its outboard step: the door mirror's glass (as the art places it), or a door's height beside the cab.</summary>
    private Vector3 OwnCameraBase(bool left, I76.Formats.Assembly.MirrorGlass.Pane? pane)
    {
        if (pane is not null)
        {
            var all = pane.Faces.SelectMany(f => f).ToArray();
            return Coords.ToGodot(all.Aggregate(System.Numerics.Vector3.Zero, (a, b) => a + b) / all.Length);
        }
        var bounds = Node3D.CockpitBounds;
        return new Vector3(left ? (bounds?.Position.X ?? -0.9f) : (bounds?.End.X ?? 0.9f), Node3D.Eye.Y - 0.15f, Node3D.Eye.Z - 0.3f);
    }

    /// <summary>The rim's material: the rear mirror frame's colour, the mean of the art's frame rows (MirrorRim.FrameColour).</summary>
    private ShaderMaterial RimMaterial()
    {
        var m = new ShaderMaterial { Shader = GD.Load<Shader>("res://Shaders/mirror_rim.gdshader") };
        if (Resolver.FindByStem("zmiri101") is { } member && Textures.GetRgba(member) is { } o)
        {
            var (r, g, b) = MirrorRim.FrameColour(o.Rgba, o.Width, o.Height);
            m.SetShaderParameter("colour", new Color(r / 255f, g / 255f, b / 255f));
        }
        return m;
    }

    // ---- the side mirrors' own cameras (side_mirror_render=own, the default: two more scene renders every second frame) ----

    private readonly SubViewport?[] _ownViews = new SubViewport?[2];
    private readonly Camera3D?[] _ownCams = new Camera3D?[2];
    private static readonly (float Fov, float Yaw, float Outboard, float Pitch) OwnAim = OwnCamera.Aim(System.Environment.GetEnvironmentVariable("I76_OWN_MIRROR"));
    /// <summary>I76_MIRROR_SELF=0: the own body left out of the side pictures, so a capture's difference from one with it measures the body's share of the glass.</summary>
    private static readonly bool OwnSelfHook = System.Environment.GetEnvironmentVariable("I76_MIRROR_SELF") != "0";
    private bool _ownOn;
    private readonly bool[] _ownUsed = [true, true];
    private bool _ownTurn;
    /// <summary>I76_OWN_MIRROR_FAR=metres: the side cameras' reach cut short, for a measurement (the default is the rear mirror's, mirror_range).</summary>
    private static readonly float? OwnFar = float.TryParse(System.Environment.GetEnvironmentVariable("I76_OWN_MIRROR_FAR"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float of) && of >= 50 ? of : null;
    private static readonly bool OwnAlternate = System.Environment.GetEnvironmentVariable("I76_OWN_MIRROR_ALT") != "0";

    /// <summary>Each side glass (the door mirror's or the added one's) given its own camera's picture whole, or the shared render's band back.</summary>
    private void OwnCameras(bool on, bool quads = false)
    {
        // a side is drawn only where something shows it: its door mirror's glass, or the added glasses (the CC cars have a left glass alone)
        for (int i = 0; i < 2; i++) _ownUsed[i] = (quads || Glass.Any(p => p.Left == (i == 0))) && MirrorBands.SideShown(_sideMirrors, i == 0);
        if (on && _ownViews[0] is null)
            for (int i = 0; i < 2; i++)
            {
                var vp = new SubViewport { Size = new Vector2I(OwnCamera.Width, OwnCamera.Height), RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled, Name = i == 0 ? "MirrorOwnL" : "MirrorOwnR" };
                var cam = new Camera3D { Fov = OwnCamera.FovDegrees, KeepAspect = Camera3D.KeepAspectEnum.Width, Near = 0.05f, Current = true };
                vp.AddChild(cam);
                AddChild(vp);
                _ownViews[i] = vp; _ownCams[i] = cam;
            }
        _ownOn = on;
        if (on) Aim();
        Node3D.BodyForMirrors(on);
        for (int i = 0; i < 2; i++)
        {
            if (_ownViews[i] is not { } vp || _ownCams[i] is not { } cam) continue;
            if (!on) { vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled; continue; }
            bool left = i == 0;
            var (ow, oh) = MirrorWarp.Size(OwnCamera.Width, OwnCamera.Height, MirrorWarp.Overscan(_warpPeriod));
            if (vp.Size != new Vector2I(ow, oh)) vp.Size = new Vector2I(ow, oh);
            cam.Far = OwnFar ?? MirrorFar;
            cam.Environment = _mirrorMode == 1 ? _mirrorFlat : MirrorEnvironment();
            cam.CullMask = ((_mirrorMode == 1 ? ~World.TerrainNode.TerrainLayer : 0xFFFFFu) & ~CarNode.CockpitLayer & ~SmokeLayer.QuadLayer & ~CarNode.OwnBodyLayer & 0xFFFFF) | (OwnSelfHook ? CarNode.OwnBodyLayer : 0u);
            foreach (var g in _glass.Where(g => g.Left == left)) { g.Mat.SetShaderParameter("view", vp.GetTexture()); g.Mat.SetShaderParameter("band", new Vector2(0, 1)); }
            var sm = left ? _sideMatL : _sideMatR;
            if (sm is not null) { sm.SetShaderParameter("view", vp.GetTexture()); sm.SetShaderParameter("band", new Vector2(0, 1)); sm.SetShaderParameter("cylindrical", false); }
        }
        if (!on)
        {
            var shared = _mirrorView?.GetTexture();
            foreach (var sm in new[] { _sideMatL, _sideMatR }) sm?.SetShaderParameter("view", shared);
        }
    }

    /// <summary>
    /// Where the own cameras stand this frame: at each door mirror's glass (or, for a car without one, a door's height beside the
    /// cab), OwnCamera.OutboardMetres outboard of it, looking back along the side turned outward and a little down
    /// (OwnCamera.Forward), drawn on the rear mirror's ticks by Mirror Rate (MirrorRateRow).
    /// </summary>
    private void OwnCamerasFrame(bool draw, MirrorRate rate)
    {
        if (!_ownOn) return;
        // one side a mirror tick, in turn: each side mirror every fourth frame, the rear one every second (with both every second
        // frame the two cameras cost 1.6 ms of GPU a frame over the shared render at 3440x1440, docs/deviations.md); a side the
        // other has no glass for is drawn every tick; I76_OWN_MIRROR_ALT=0 draws both every tick, as Mirror Rate Half does
        if (draw) _ownTurn = !_ownTurn;
        // a side whose glass is out of the driver's view gets no render (MirrorCull), and the other is then drawn on every tick; back
        // in view, a side is drawn that frame, so its glass never shows a picture from when it went out
        Span<bool> seen = [_ownUsed[0] && (CullOff || _sideInView[0]), _ownUsed[1] && (CullOff || _sideInView[1])];
        for (int i = 0; i < 2; i++)
        {
            if (_ownViews[i] is not { } vp || _ownCams[i] is not { } cam) continue;
            bool left = i == 0;
            // the glass's middle where the head has turned it (the glass mesh is the head's child)
            var at = _glass.FirstOrDefault(g => g.Left == left) is { Mesh: not null } g ? (g.Mesh.GetParent() is MeshInstance3D head && head != Node3D.CockpitMesh ? head.Transform * g.Centre : g.Centre)
                : OwnCameraBase(left, null);
            at.X += left ? -OwnAim.Outboard : OwnAim.Outboard;
            float tx = MathF.Tan(OwnAim.Fov * MathF.PI / 360f);
            _ownTan = ((tx, tx * OwnCamera.Height / OwnCamera.Width), (tx * vp.Size.X / OwnCamera.Width, tx * vp.Size.Y / OwnCamera.Width));
            cam.Fov = vp.Size.X == OwnCamera.Width ? OwnAim.Fov : 2f * MathF.Atan(_ownTan.Drawn.X) * 180f / MathF.PI;
            var forward = _aim[i].Forward;   // the engine's back is this frame's +Z: no mirroring of the forward's x
            var local = Transform3D.Identity.LookingAt(forward, Vector3.Up);
            cam.GlobalTransform = Node3D.GlobalTransform * new Transform3D(local.Basis, at);
            bool back = seen[i] && !_ownSeen[i] && !CullOff;
            bool due = _warpPeriod > 0 ? MirrorWarp.Draws(_warpPeriod, _warpFrame, 1 + i) || _warpDrawn[1 + i] is null
                : MirrorRateRow.Draws(rate == MirrorRate.Alternate && !OwnAlternate ? MirrorRate.Half : rate, draw, side: true, turn: _ownTurn == left, otherSeen: seen[left ? 1 : 0]);
            vp.RenderTargetUpdateMode = seen[i] && (due || back) ? SubViewport.UpdateMode.Once : SubViewport.UpdateMode.Disabled;
            if (_warpPeriod > 0 && vp.RenderTargetUpdateMode == SubViewport.UpdateMode.Once) _warpDrawn[1 + i] = cam.GlobalTransform;
            if (CullLog && vp.RenderTargetUpdateMode == SubViewport.UpdateMode.Once) _ownDrawn[i]++;
            if (CullLog && back) GD.Print($"mirror-cull: {(left ? "L" : "R")} back in view at frame {Godot.Engine.GetFramesDrawn()}, drawn that frame");
        }
        _ownSeen[0] = seen[0];
        _ownSeen[1] = seen[1];
    }

    // ---- which mirrors are in the driver's view (MirrorCull; the modern look) ----

    /// <summary>I76_MIRROR_CULL=0: every mirror drawn on its tick whether or not its glass is in view (main's, for a measurement); I76_MIRROR_CULL_LOG=1: a line a second, where each glass lies against the view and how often each was drawn.</summary>
    private static readonly bool CullOff = System.Environment.GetEnvironmentVariable("I76_MIRROR_CULL") == "0";
    private static readonly bool CullLog = System.Environment.GetEnvironmentVariable("I76_MIRROR_CULL_LOG") == "1";
    /// <summary>Degrees the view is widened by on every side for the test: a glass at the edge is drawn a little early, never late.</summary>
    private const float CullMarginDegrees = 2f;
    private readonly bool[] _sideInView = [true, true], _ownSeen = new bool[2];
    private readonly int[] _ownDrawn = new int[2];
    private bool _rearInView = true, _rearSeen;
    private int _cullFrames, _rearDrawn;
    /// <summary>The rear mirror's glass, its surfaces' box in the interior's frame (SetupMirror).</summary>
    private Aabb? _rearBox;
    private readonly System.Numerics.Vector3[] _corners = new System.Numerics.Vector3[8];

    /// <summary>Out of the car or the mirror off: nothing is in view, so each mirror is drawn afresh when it shows again.</summary>
    private void MirrorsUnseen()
    {
        _rearSeen = false;
        _ownSeen[0] = _ownSeen[1] = false;
        foreach (var vp in _ownViews) if (vp is not null) vp.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
    }

    /// <summary>Whether the rear glass and each side's glass (the door mirror's, or the added one) is in the eye's view this frame, the head's turn, the head tracker and the Field of View in it: the eye's camera as it stands, in the car's frame.</summary>
    private void InView()
    {
        if (Node3D.CockpitCamera is not { } cam) return;
        var size = cam.GetViewport()?.GetVisibleRect().Size ?? new Vector2(4, 3);
        var (tx, ty) = MirrorCull.HalfTangents(cam.Fov, cam.KeepAspect == Camera3D.KeepAspectEnum.Height, size.X / MathF.Max(size.Y, 1), CullMarginDegrees);
        var toEye = InCar(cam).AffineInverse();
        (float, float, float, float)? rearAt = null;
        _rearInView = _mirrorHost is not null && _rearBox is { } rb && Seen(_mirrorHost, rb, toEye, tx, ty, out rearAt);
        var at = new (float, float, float, float)?[2];
        for (int i = 0; i < 2; i++)
        {
            bool left = i == 0, any = false;
            foreach (var g in _glass)
            {
                if (g.Left != left || g.Mesh.Mesh is not { } m) continue;
                if (Seen(g.Mesh, m.GetAabb(), toEye, tx, ty, out var a)) any = true;
                at[i] ??= a;
            }
            var quad = left ? _sideL : _sideR;
            if (quad?.Mesh is { } qm && Seen(quad, qm.GetAabb(), toEye, tx, ty, out _)) any = true;
            _sideInView[i] = any;
        }
        if (!CullLog) return;
        if (_mirrorView?.RenderTargetUpdateMode is SubViewport.UpdateMode.Once or SubViewport.UpdateMode.Always) _rearDrawn++;
        if (++_cullFrames % 60 != 0) return;
        static string A((float X0, float X1, float Y0, float Y1)? a) => a is { } v ? FormattableString.Invariant($"x {v.X0:0.0}..{v.X1:0.0} y {v.Y0:0.0}..{v.Y1:0.0}") : "-";
        float hx = MathF.Atan(tx) * 180 / MathF.PI - CullMarginDegrees, hy = MathF.Atan(ty) * 180 / MathF.PI - CullMarginDegrees;
        GD.Print(FormattableString.Invariant($"mirror-cull: half {hx:0.0} x {hy:0.0} | L in={_sideInView[0]} drawn={_ownDrawn[0]}/60 {A(at[0])} | R in={_sideInView[1]} drawn={_ownDrawn[1]}/60 {A(at[1])} | rear in={_rearInView} drawn={_rearDrawn}/60 {A(rearAt)}"));
        _ownDrawn[0] = _ownDrawn[1] = _rearDrawn = 0;
    }

    /// <summary>A mesh's box (in its own frame) in view: shown in the tree and not wholly outside the view's sides (MirrorCull.InView); where its corners lie, for the log.</summary>
    private bool Seen(MeshInstance3D mesh, Aabb box, Transform3D toEye, float tx, float ty, out (float, float, float, float)? at)
    {
        at = CullLog ? Where(mesh, box, toEye) : null;
        if (!mesh.IsVisibleInTree()) return false;
        Corners(mesh, box, toEye);
        return MirrorCull.InView(_corners, tx, ty);
    }

    private (float, float, float, float)? Where(MeshInstance3D mesh, Aabb box, Transform3D toEye)
    {
        Corners(mesh, box, toEye);
        return MirrorCull.Angles(_corners);
    }

    private void Corners(Node3D node, Aabb box, Transform3D toEye)
    {
        var t = toEye * InCar(node);
        for (int k = 0; k < 8; k++)
        {
            var p = t * box.GetEndpoint(k);
            _corners[k] = new System.Numerics.Vector3(p.X, p.Y, p.Z);
        }
    }

    /// <summary>A node's transform in the car's frame (the eye and the interior are under the car; the car's own place in the world is left out, so the test is the frame's head turn whatever the car does).</summary>
    private Transform3D InCar(Node3D n)
    {
        var t = n.Transform;
        for (var p = n.GetParent() as Node3D; p is not null && p != Node3D; p = p.GetParent() as Node3D) t = p.Transform * t;
        return t;
    }
}
