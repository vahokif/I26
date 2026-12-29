using Godot;
using I76.Formats.Input;
using I76.Formats.Shell;

namespace I76.Game.Shell;

/// <summary>
/// One of the Joe's Fish Shack notepad overlays: a full 640x480 picture with its own palette, an item
/// table of text rows (font 0x46, ink 1 drawn as palette 200), hit-tested
/// x &lt;= mx &lt; x + w on press, the whole table redrawn after any click
/// and no hover feedback. Esc goes back to the Options Menu.
/// </summary>
public abstract class OverlayScreen : ShellScreen
{
    protected abstract int Record { get; }
    public override bool EscapeOpensOptions => false;
    protected ShellFont Label = null!, Small = null!;
    protected readonly List<Item> Items = [];

    /// <summary>A row: text at (x, y) in a font, its rectangle from the text unless given, and what a click does.</summary>
    protected sealed class Item
    {
        public int X, Y, W = -1, H = -1;
        public Func<string> Text = () => "";
        public ShellFont? Font;
        public Action? Click;
        /// <summary>A scroll arrow: held, it clicks again (HoldRepeat).</summary>
        public bool Repeats;
        /// <summary>Scrolled out of view: not drawn, not hit, not focusable.</summary>
        public bool Hidden;
        public bool Hit(Vector2I m) => Click is not null && !Hidden && X <= m.X && m.X < X + W && Y <= m.Y && m.Y < Y + H;
    }

    protected Item Add(int x, int y, Func<string> text, Action? click, ShellFont? font = null, int w = -1, int h = -1)
    {
        var it = new Item { X = x, Y = y, Text = text, Click = click, Font = font, W = w, H = h };
        Items.Add(it);
        return it;
    }

    private readonly I76.Formats.Input.HoldRepeat _hold = new();

    protected Item Add(int x, int y, string text, Action? click, ShellFont? font = null) => Add(x, y, () => text, click, font);

    public override void Enter()
    {
        Label = Shell.Db.Font(0x46);
        Small = Shell.Db.Font(0x47);
        // no black frame between the screens: the sheet and its text come up together, a flash of black is a flicker
        Frame.LoadBackground(Shell.Db, Record, black: false);
        Build();
        Redraw();
    }

    protected abstract void Build();

    /// <summary>The background back, every row drawn again.</summary>
    protected virtual void Redraw()
    {
        Frame.RestoreAll();
        foreach (var it in Items)
        {
            if (it.Hidden) continue;
            var f = it.Font ?? Label;
            var s = it.Text();
            if (it.W < 0) it.W = Math.Max(1, f.Measure(s.TrimStart('~')));
            if (it.H < 0) it.H = f.Height;
            Frame.Text(f, it.X, it.Y, s, ShellFrame.OverlayInk);
        }
        DrawExtra();
    }

    protected virtual void DrawExtra() { }

    public override IReadOnlyList<PadRegion> PadRegions =>
        [.. Items.Where(i => i.Click is not null && i.W > 0 && !i.Hidden).Select(i => PadRegion.Of(i.X, i.Y, i.W, i.H))];

    public override void Tick()
    {
        if (Shell.Keys.Contains(Key.Escape)) { Escape(); return; }
        if (Shell.Wheel != 0 && Wheeled(Shell.WheelRows)) Redraw();
        int held = _hold.Id;
        if (_hold.Update(Shell.MouseHeld, Items.FindIndex(i => i.Repeats && i.Hit(Shell.Mouse)), Shell.Delta) is var reps and > 0)
        {
            for (int r = 0; r < reps; r++) Items[held].Click!();
            Redraw();
        }
        if (!Shell.Clicked) return;
        var m = Shell.Mouse;
        var hit = Items.FirstOrDefault(i => i.Hit(m));
        if (hit is null) { ClickElsewhere(m); return; }
        if (hit.Repeats) _hold.Begin(Items.IndexOf(hit));
        hit.Click!();
        if (Shell.Current == this) Redraw();
    }

    protected virtual void ClickElsewhere(Vector2I m) { }

    /// <summary>The mouse wheel turned (rows to scroll, positive down): true when the screen needs drawing again.</summary>
    protected virtual bool Wheeled(int rows) => false;

    protected virtual void Escape() => Shell.Overlay(new OptionsScreen());

    protected string Check(bool on) => on ? "x" : "";
}

/// <summary>Options Menu, overlay 0: record 6, three item tables by where it was opened.</summary>
public sealed class OptionsScreen : OverlayScreen
{
    protected override int Record => 6;

    public override void Enter()
    {
        Shell.ReloadSettings();                // I76PLYR.DEF is read again, so Esc out of an edit screen discards its changes
        Shell.StopVoice();                     // The salvage intro (0x49) and garage (0x4e) voices end
        base.Enter();
        Shell.Sound(72);       // once on entry
    }

    protected override void Build()
    {
        bool inTrip = Shell.InTrip, fromMain = Shell.Underneath is MainMenuScreen;
        if (Shell.Install.IsNitro)
        {
            // Nitro's one table: Play Options wherever it is opened, no bookmarks, no trip
            Add(202, 119, "Play Options", () => Shell.Overlay(new PlayOptionsScreen()));
            Add(202, 142, "Graphic Detail", () => Shell.Overlay(new GraphicsScreen()));
            Add(202, 165, "Audio Control", () => Shell.Overlay(new AudioScreen()));
            Add(202, 211, "Control Configuration", () => Shell.Overlay(new ControlsScreen()));
            Add(202, 234, "Mouse Options", () => Shell.Overlay(new MouseOptionsScreen()));
            Add(202, 280, "Credits", () => Shell.Overlay(new CreditsScreen { FromOptions = true }));
            if (fromMain && I76.Game.Boot.GameChooser.SwitchAvailable) Add(202, 303, "Switch Game", () => Shell.SwitchGame());
            Add(202, 326, "Exit Interstate '76", () => Shell.Overlay(new ExitScreen()));
            Add(402, 438, () => "Done", () => Shell.Overlay(null), Small, w: 100);
            return;
        }
        if (inTrip || fromMain) Add(202, 119, "Play Options", () => Shell.Overlay(new PlayOptionsScreen()));
        Add(202, 142, "Graphic Detail", () => Shell.Overlay(new GraphicsScreen()));
        Add(202, 165, "Audio Control", () => Shell.Overlay(new AudioScreen()));
        Add(202, 211, "Control Configuration", () => Shell.Overlay(new ControlsScreen()));
        Add(202, 234, "Mouse Options", () => Shell.Overlay(new MouseOptionsScreen()));
        Add(202, 280, "Load Bookmark", () => Shell.Overlay(new LoadBookmarkScreen()));
        if (inTrip) Add(202, 303, "Save Bookmark", () => Shell.Overlay(new SaveBookmarkScreen()));
        Add(202, 349, "Credits", () => Shell.Overlay(new CreditsScreen { FromOptions = true }));
        if (fromMain && I76.Game.Boot.GameChooser.SwitchAvailable) Add(202, 372, "Switch Game", () => Shell.SwitchGame());
        Add(202, 395, "Exit Interstate '76", () => Shell.Overlay(new ExitScreen()));
        if (inTrip) Add(202, 418, "Exit\tTrip".Replace('\t', ' '), () => { Shell.Overlay(null); Shell.Go(new MainMenuScreen()); });
        Add(402, 438, () => "Done", () => Shell.Overlay(null), Small, w: 100);
    }

    protected override void Escape() => Shell.Overlay(null);
}

/// <summary>
/// An overlay whose rows, the original's and the port's, are one scrolling list on the sheet's ruled lines (Graphic Detail, Play
/// Options): the mouse wheel, Up/Down and Page Up/Down, or the pad past the first or last visible row move the list; a thin bar in
/// the sheet's ink, with an arrow at an end where there is more, marks it. The rest of the sheet (Reset, Done, Cancel) stays put.
/// </summary>
public abstract class ScrollingOverlayScreen : OverlayScreen
{
    protected readonly ScrollRows<Item> List = new();
    /// <summary>The scroll mark's x: a thumb 5 px wide, its track on x + 2.</summary>
    protected abstract int MarkX { get; }

    /// <summary>An item of the scrolling list, in its slot, <paramref name="dy"/> px below its line.</summary>
    protected Item Listed(Item it, int slot, int dy = 0) => List.Add(it, slot, dy);

    protected override void Redraw()
    {
        foreach (var (it, y, shows) in List.Layout()) { it.Y = y; it.Hidden = !shows; }
        PrepareLines();
        base.Redraw();
    }

    /// <summary>The sheet under the visible lines made ready for the rows now on them (before anything is drawn).</summary>
    protected virtual void PrepareLines() { }

    protected override bool Wheeled(int rows) => List.ScrollBy(Math.Sign(rows));

    public override void Tick()
    {
        var k = Shell.Keys;
        int by = List.KeyStep(k.Contains(Key.Up), k.Contains(Key.Down), k.Contains(Key.Pageup), k.Contains(Key.Pagedown));
        bool moved = by != 0 && List.ScrollBy(by);
        base.Tick();
        if (moved && Shell.Current == this) Redraw();
    }

    // a press past the top or bottom visible row scrolls the list a row
    public override IReadOnlyList<PadRegion> PadRegions =>
        [.. Items.Where(i => i.Click is not null && i.W > 0 && !i.Hidden)
            .Select(i => PadRegion.Of(i.X, i.Y, i.W, i.H, List.SlotOf(i) < 0 ? null : d => List.EdgeStep(i, d) is var by && by != 0 && ScrollThenDraw(by)))];

    private bool ScrollThenDraw(int by)
    {
        if (!List.ScrollBy(by)) return false;
        Redraw();
        return true;
    }

    protected override void DrawExtra()
    {
        if (List.Mark() is not { } m) return;
        int x = MarkX;
        Frame.Fill(x + 2, m.Top, 1, m.H, 200);
        Frame.Fill(x, m.ThumbAt, 5, m.Thumb, 200);
        for (int k = 0; k < 4; k++)
        {
            if (m.MoreAbove) Frame.Fill(x + 2 - k, m.Top - 7 + k, 1 + 2 * k, 1, 200);
            if (m.MoreBelow) Frame.Fill(x + 2 - (3 - k), m.Top + m.H + 3 + k, 1 + 2 * (3 - k), 1, 200);
        }
    }
}

/// <summary>Play Options, overlay 4: record 10, the cheat and salvage flags and the difficulty.</summary>
public sealed class PlayOptionsScreen : ScrollingOverlayScreen
{
    protected override int Record => 10;
    // in the value column's right end: the labels run up to the column's rule
    protected override int MarkX => 458;
    private int _savedFlags;
    private I76.Formats.Input.RumbleMode _savedRumble;
    private int _savedRumbleStrength;
    private bool _savedSteering;
    private bool _savedAutoReverse, _savedModern, _savedForce, _savedCheckpoints, _savedHidden, _savedTurrets, _savedCb, _savedUpdate, _savedCrosshair, _savedBriefing, _savedTurrets1997, _savedSkipIntro, _savedSmooth;
    private int _savedRate, _savedDownloads, _savedHudTop, _savedHudBottom;
    private I76.Sim.Views.ChaseHudPosition _savedHudPosition;
    /// <summary>The original's six check rows and their bits (Nitro's sheet has only Arcade Phys. and Unlim. Wiper Fluid).</summary>
    private static readonly (string Label, int Bit)[] Checks =
    [
        ("Arcade Phys.", 0x01), ("No Salv. Manag.", 0x02), ("Unlim. Ammo", 0x04),
        ("Unlim. Armor", 0x08), ("Unlim. Chas. Rein.", 0x10), ("Unlim. Wiper Fluid", 0x20),
    ];
    private static int NextRate(int hz)
    {
        var o = I76.Sim.Session.SimRate.Offered;
        int i = Array.FindIndex(o, r => r.Label == hz);
        return o[(i + 1) % o.Length].Label;
    }
    private static readonly string[] Levels = ["Wimp", "Champion", "Badass"];
    /// <summary>The choice after the current one for a Chase HUD row (1/4, 1/2, 1/1, then round again), and its label.</summary>
    private (I76.Game.HeadTrackMode Mode, float Sens, int Reach, I76.Game.HeadTrackCentre Centre, bool Auto) _head;
    private I76.Game.OpenTrackState _otState;
    private string _otProfile = "";
    /// <summary>The next of a row's steps over <paramref name="now"/>, past the last back to the first.</summary>
    private static T Next<T>(T[] steps, T now) where T : IComparable<T> => Array.FindIndex(steps, v => v.CompareTo(now) > 0) is var i and >= 0 ? steps[i] : steps[0];
    private static int NextHudRow(int choice) => (I76.Sim.Views.HudScale.Clamp(choice) + 1) % I76.Sim.Views.HudScale.Fractions.Length;
    private static string HudRowName(int choice) => I76.Sim.Views.HudScale.Names[I76.Sim.Views.HudScale.Clamp(choice)];
    /// <summary>The list slots that are check rows (the others a value): their line gets the sheet's check box.</summary>
    private readonly HashSet<int> _checks = [];

    /// <summary>
    /// Where the list scrolls: every row, one to a ruled line, over the sheet's lines from the original's first row (139) to its
    /// last (415), thirteen of them, in both games (the sheet's first line, 116, stays blank, as the original left it).
    /// </summary>
    public static (int Top, int Shown) ListLines(bool nitro) => (139, 13);

    public const string Difficulty = "Difficulty Level";

    /// <summary>The port's rows, in the list's order after the original's (a check row, or a value row stepped by a click).</summary>
    public static readonly string[] PortRows =
    [
        "Hidden Wpns & Cars", "Modern Physics", "Simulation Rate", "Checkpoints", "Force Feedback", "Auto Reverse", "Map Downloads",
        "Unlim. Turrets", "CB Voice", "Check for Updates", "Chase Crosshair", "Rumble", "Rumble Strength", "Load During Briefing",
        "Turrets", "Keyboard Steering Assist", SkipIntroRow, HudPositionRow, HudTopPartRow, HudBottomPartRow, SmoothTerrainRow,
        "Head Tracking", "Head Track Sens.", "Head Track Reach", "Head Track Centre", "Opentrack", "Opentrack Auto", "Opentrack Profile",
    ];
    /// <summary>
    /// The port's Smooth Terrain row (<see cref="ShellSettings.SmoothTerrain"/>): smoother cliffs and ground, and the cars drive on them:
    /// the modern look draws the smoothed terrain and the cars drive and collide on it instead of the original's stepped heightfield
    /// (on by default; off: the classic terrain over that heightfield; docs/deviations.md).
    /// </summary>
    public const string SmoothTerrainRow = "Smooth Terrain";
    /// <summary>The port's Skip Intro Movies row (<see cref="ShellSettings.SkipIntro"/>) in the front end's and the mission menu's Play Options.</summary>
    public const string SkipIntroRow = "Skip Intro Movies";
    /// <summary>The port's two Chase HUD rows (<see cref="ShellSettings.HudTopRow"/> and <see cref="ShellSettings.HudBottomRow"/>): the size
    /// of each half of the external instruments over a chase view, stepped 1/4, 1/2, 1/1.</summary>
    public const string HudTopPartRow = "Chase HUD Top Part", HudBottomPartRow = "Chase HUD Bottom Part";
    /// <summary>The port's Chase HUD Position row (<see cref="ShellSettings.HudPosition"/>): the top row of the external instruments
    /// where the original hangs it, or down with the bottom row.</summary>
    public const string HudPositionRow = "Chase HUD Position";

    /// <summary>Every row of the list, in order: the original's check rows (Nitro's two), Difficulty, then the port's rows.</summary>
    public static string[] ListRows(bool nitro) =>
        [.. Checks.Where(c => !nitro || (c.Bit & PlayProfile.NitroMask) != 0).Select(c => c.Label), Difficulty, .. PortRows];

    protected override void Build()
    {
        var s = Shell.Settings;
        _savedFlags = s.PlayOptions;
        _savedAutoReverse = s.AutoReverse;
        _savedModern = s.ModernPhysics;
        _savedForce = s.ForceFeedback;
        _savedCheckpoints = s.Checkpoints;
        _savedRate = s.SimRate;
        _savedDownloads = s.MapDownloads;
        _savedHidden = s.HiddenContent;
        _savedTurrets = s.UnlimTurrets;
        _savedCb = s.CbVoice;
        _savedUpdate = s.UpdateCheck;
        _savedCrosshair = s.ChaseCrosshair;
        _savedRumble = s.RumbleMode;
        _savedRumbleStrength = s.RumbleStrength;
        _savedBriefing = s.BriefingWhileLoading;
        _savedTurrets1997 = s.Turrets1997;
        _savedSteering = s.AssistedSteering;
        _savedSkipIntro = s.SkipIntro;
        _savedSmooth = s.SmoothTerrain;
        _savedHudTop = s.HudTopRow;
        _savedHudBottom = s.HudBottomRow;
        _savedHudPosition = s.HudPosition;
        bool nitro = Shell.Install.IsNitro;
        (List.Top, List.Shown) = ListLines(nitro);

        // every row in one list, one to a ruled line: a check row (its label, and the check strip x 205..404, y+1..y+12, "x" at
        // (205, y+1) when set; the sheet's printed box drawn on its line wherever it scrolls to, PrepareLines) or a value row (its
        // label, a click strip, the value at 398). To add a row, add it here in its place (and its label to PortRows)
        int slot = 0;
        void Toggle(string label, Func<bool> get, Action flip)
        {
            _checks.Add(slot);
            Listed(Add(222, 0, label, null), slot);
            Listed(Add(205, 0, () => Check(get()), flip, Small, w: 200, h: 12), slot, 1);
            slot++;
        }
        void Step(string label, Action click, Func<string> value)
        {
            Listed(Add(222, 0, label, null), slot);
            Listed(Add(205, 0, () => "", click, Small, w: 300, h: 12), slot, 1);
            Listed(Add(398, 0, value, null), slot, 2);
            slot++;
        }
        // the original's six check rows (Nitro's sheet: Arcade Phys. and Unlim. Wiper Fluid; the salvage-management and cheat rows
        // are the base game's), then Difficulty, the original's last row
        foreach (var (label, bit) in Checks)
            if (!nitro || (bit & PlayProfile.NitroMask) != 0) Toggle(label, () => (s.PlayOptions & bit) != 0, () => s.PlayOptions ^= bit);
        Step(Difficulty, () => s.Difficulty = s.Difficulty >= 2 ? 0 : s.Difficulty + 1, () => Levels[Math.Clamp(s.Difficulty, 0, 2)]);

        // the port's own rows
        // Hidden Weapons & Cars (docs/hidden-content.md)
        Toggle(PortRows[0], () => s.HiddenContent, () => s.HiddenContent = !s.HiddenContent);
        Toggle(PortRows[1], () => s.ModernPhysics, () => s.ModernPhysics = !s.ModernPhysics);   // Ctrl+F7 flips it in play
        // Simulation Rate (docs/frame-rate.md): a click steps to the next rate
        Step(PortRows[2], () => { s.SimRate = NextRate(s.SimRate); WarnRate(); }, () => $"{s.SimRate} Hz");
        Toggle(PortRows[3], () => s.Checkpoints, () => s.Checkpoints = !s.Checkpoints);            // docs/savestate.md
        Toggle(PortRows[4], () => s.ForceFeedback, () => s.ForceFeedback = !s.ForceFeedback);   // the pad's rumble
        Toggle(PortRows[5], () => s.AutoReverse, () => s.AutoReverse = !s.AutoReverse);
        // Map Downloads (docs/multiplayer.md "Custom maps"): a network host's map this game lacks is asked about, always
        // downloaded or never; a click steps
        Step(PortRows[6], () => s.MapDownloads = (s.MapDownloads + 1) % 3, () => ShellSettings.MapDownloadNames[Math.Clamp(s.MapDownloads, 0, 2)]);
        Toggle(PortRows[7], () => s.UnlimTurrets, () => s.UnlimTurrets = !s.UnlimTurrets);
        // CB Voice: push-to-talk in network games (the Poem key); its microphone is chosen in Audio Control
        Toggle(PortRows[8], () => s.CbVoice, () => s.CbVoice = !s.CbVoice);
        // Check for Updates: whether the next start asks GitHub if a newer release exists (a line under the version says so)
        Toggle(PortRows[9], () => s.UpdateCheck, () => s.UpdateCheck = !s.UpdateCheck);
        // Chase Crosshair: the aiming mark in the F2 chase view (a network game shows it only when the host allows it)
        Toggle(PortRows[10], () => s.ChaseCrosshair, () => s.ChaseCrosshair = !s.ChaseCrosshair);
        // Rumble (docs/playing.md): the game's own effects, with the port's pulses added, or off; and the strength of every level
        Step(PortRows[11], () => s.RumbleMode = (I76.Formats.Input.RumbleMode)(((int)s.RumbleMode + 1) % 3), () => s.RumbleMode.ToString());
        Step(PortRows[12], () => s.RumbleStrength = I76.Formats.Input.RumbleStrength.Next(s.RumbleStrength), () => s.RumbleStrength + " %");
        // Load During Briefing (docs/deviations.md): a mission's briefing plays while the mission builds, the loading card before it
        // (and after it, while the build finishes, if it is skipped); off, the original's order: the load, then the briefing
        Toggle(PortRows[13], () => s.BriefingWhileLoading, () => s.BriefingWhileLoading = !s.BriefingWhileLoading);
        // Turrets (docs/deviations.md): the turret slew of the 1998 build (GOG's and the Nitro Pack's, the default) or the 1997 CD
        // build's; a network game plays the host's
        Step(PortRows[14], () => s.Turrets1997 = !s.Turrets1997, () => HostFormArt.TurretsShort(s.Turrets1997));
        // Keyboard Steering Assist (docs/deviations.md): the steer keys eased, held inside the grip and steering into a slide; off, the original's ramp; in play at once
        Toggle(PortRows[15], () => s.AssistedSteering, () => I76.Game.Sim.SimDriver.AssistedSteering = s.AssistedSteering = !s.AssistedSteering);
        // Skip Intro Movies: the next start goes straight to the menu (briefings, outros and cut-scenes still play)
        Toggle(PortRows[16], () => s.SkipIntro, () => s.SkipIntro = !s.SkipIntro);
        // Chase HUD Position (docs/deviations.md): the top row of the 2D instruments over a chase view where the original hangs it,
        // or down at the bottom edge with the other row, clear of the road ahead (I76.Sim.Views.HudScale.Arrange)
        Step(PortRows[17], () => s.HudPosition = s.HudPosition == I76.Sim.Views.ChaseHudPosition.Bottom ? I76.Sim.Views.ChaseHudPosition.Original : I76.Sim.Views.ChaseHudPosition.Bottom,
            () => I76.Sim.Views.HudScale.PositionNames[(int)s.HudPosition]);
        // Chase HUD Top / Bottom Part (docs/deviations.md): how big each half of the 2D instruments over a chase view is drawn.
        // The original draws both at full size; a click steps 1/4, 1/2, 1/1, the row shrinking about the frame's middle line and
        // its own edge so its panels stay as close together as they were. The cockpit's dash is always full size, and a network game draws each player's own choice.
        Step(PortRows[18], () => s.HudTopRow = NextHudRow(s.HudTopRow), () => HudRowName(s.HudTopRow));
        Step(PortRows[19], () => s.HudBottomRow = NextHudRow(s.HudBottomRow), () => HudRowName(s.HudBottomRow));
        // Smooth Terrain (docs/deviations.md): the modern look draws the smoothed terrain and the cars drive and collide on it, cliffs
        // and all, not the original's stepped heightfield; from the next mission start, in either look; a network game plays the host's
        Toggle(PortRows[20], () => s.SmoothTerrain, () => s.SmoothTerrain = !s.SmoothTerrain);
        // Head Tracking (opentrack's UDP or FreeTrack output, docs/playing.md): Off / Analog / Digital, its sensitivity, how far round
        // the view goes at the full head turn, and the still zone round straight ahead; each click applies at once
        _head = (s.HeadTrack, s.HeadTrackSensitivity, s.HeadTrackReach, s.HeadTrackCentre, s.OpenTrackAuto);
        _otState = I76.Game.OpenTrackLauncher.State(s);
        _otProfile = I76.Game.OpenTrackLauncher.SetupLabel(s);
        Step(PortRows[21], () => { s.HeadTrack = (I76.Game.HeadTrackMode)(((int)s.HeadTrack + 1) % 3); I76.Game.HeadTracker.Apply(s); }, () => s.HeadTrack.ToString());
        Step(PortRows[22], () => { s.HeadTrackSensitivity = Next(I76.Game.HeadLook.Sensitivities, s.HeadTrackSensitivity + 0.01f); I76.Game.HeadTracker.Apply(s); },
            () => s.HeadTrackSensitivity.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        Step(PortRows[23], () => { s.HeadTrackReach = Next(I76.Game.HeadLook.Reaches, s.HeadTrackReach); I76.Game.HeadTracker.Apply(s); }, () => s.HeadTrackReach.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Step(PortRows[24], () => { s.HeadTrackCentre = (I76.Game.HeadTrackCentre)(((int)s.HeadTrackCentre + 1) % 4); I76.Game.HeadTracker.Apply(s); }, () => s.HeadTrackCentre.ToString());
        // Opentrack: whether it runs (a click starts it, in the tray); Opentrack Auto: the game's start starts it when Head Tracking is on;
        // Opentrack Profile: a click writes opentrack's I26 profile (webcam tracker, UDP to this machine) and its Game detection entry
        Step(PortRows[25], () => { if (_otState == I76.Game.OpenTrackState.Stopped && I76.Game.OpenTrackLauncher.Start(s)) _otState = I76.Game.OpenTrackState.Running; }, () => I76.Game.OpenTrack.Label(_otState));
        Toggle(PortRows[26], () => s.OpenTrackAuto, () =>
        {
            s.OpenTrackAuto = !s.OpenTrackAuto;
            if (s.OpenTrackAuto && s.HeadTrack != I76.Game.HeadTrackMode.Off && _otState == I76.Game.OpenTrackState.Stopped && I76.Game.OpenTrackLauncher.Start(s)) _otState = I76.Game.OpenTrackState.Running;
        });
        Step(PortRows[27], () => _otProfile = I76.Game.OpenTrack.Label(I76.Game.OpenTrackLauncher.WriteProfile(s)), () => _otProfile);
        Add(350, 438, "Done", Done, Small);
        Add(402, 438, "Cancel", Cancel, Small);
    }

    /// <summary>
    /// Each visible line of the list is wiped to blank paper (the sheet prints check boxes only on some lines, on Nitro's sheet
    /// fewer) and gets the sheet's printed check box (Arcade Phys.'s, copied) when a check row is on it, so a row's box moves with it.
    /// </summary>
    protected override void PrepareLines()
    {
        for (int line = 0; line < List.Shown; line++)
        {
            int y = List.Top + List.LineH * line;
            Frame.CopyBackground(300, y, 22, 18, 200, y);
            if (_checks.Contains(List.SlotOn(line))) Frame.CopyOriginal(200, 139, 22, 18, 200, y);   // the line it comes from may be wiped by now
        }
    }

    /// <summary>The CB Microphone choices: none (the empty string), the system's default, then each input device.</summary>
    internal static List<string> MicChoices()
    {
        try { return MicNames.Choices(Godot.AudioServer.GetInputDeviceList()); } catch { return MicNames.Choices([]); }
    }

    /// <summary>The choice after the current one (none, the default, each device, then none again).</summary>
    internal static string NextMic(string now)
    {
        var all = MicChoices();
        int i = all.IndexOf(now);
        return all[(i + 1) % all.Count];
    }

    internal static string MicLabel(string mic)
    {
        string t = MicNames.Of(mic);
        return t.Length > 26 ? t[..25] + "." : t;
    }

    private void Cancel()
    {
        var s = Shell.Settings;
        s.CbVoice = _savedCb; s.UpdateCheck = _savedUpdate; s.ChaseCrosshair = _savedCrosshair; s.RumbleMode = _savedRumble; s.RumbleStrength = _savedRumbleStrength; s.BriefingWhileLoading = _savedBriefing; s.Turrets1997 = _savedTurrets1997; s.SkipIntro = _savedSkipIntro; s.SmoothTerrain = _savedSmooth;
        s.HudTopRow = _savedHudTop; s.HudBottomRow = _savedHudBottom; s.HudPosition = _savedHudPosition;
        (s.HeadTrack, s.HeadTrackSensitivity, s.HeadTrackReach, s.HeadTrackCentre, s.OpenTrackAuto) = _head;
        I76.Game.HeadTracker.Apply(s);
        I76.Game.Sim.SimDriver.AssistedSteering = s.AssistedSteering = _savedSteering;
        s.PlayOptions = _savedFlags; s.AutoReverse = _savedAutoReverse; s.ModernPhysics = _savedModern; s.ForceFeedback = _savedForce; s.Checkpoints = _savedCheckpoints;
        s.SimRate = _savedRate; s.MapDownloads = _savedDownloads; s.HiddenContent = _savedHidden; s.UnlimTurrets = _savedTurrets;   // the difficulty is not restored
        Shell.Overlay(new OptionsScreen());
    }

    /// <summary>The first time the rate leaves 20 Hz, once ever: it can break the game (docs/frame-rate.md); going back to 20 never warns.</summary>
    private void WarnRate()
    {
        var s = Shell.Settings;
        if (s.SimRateWarned || s.SimRate == I76.Sim.Session.SimRate.Default.Label) return;
        s.SimRateWarned = true;
        Shell.Modal(new NoticePopup
        {
            Sprite = 17, Ok = new Rect2I(119, 61, 42, 16), Closed = Redraw,
            Text = "This can break the game. Leave it at 20 Hz for the best results.",
        });
    }

    private void Done()
    {
        if ((Shell.Settings.PlayOptions & 0x1c) == 0) { Shell.Settings.Save(); Shell.Overlay(new OptionsScreen()); return; }
        Shell.Modal(new ConfirmPopup
        {
            Lines = ["You have chosen an option which", "will not allow you to advance in", "the trip. Do you wish to continue?"],
            Answer = yes => { if (yes) { Shell.Settings.Save(); Shell.Overlay(new OptionsScreen()); } else Redraw(); },
        });
    }
}

/// <summary>The port's rows under Audio Control's levels: the CB microphone, and HiFi Audio's switch only when a pack is installed (the front end's and the mission menu's).</summary>
public static class AudioControlRows
{
    public const string Mic = "CB Microphone", HiFiAudio = "HiFi Audio";
    public static IReadOnlyList<string> Labels(bool pack) => pack ? [Mic, HiFiAudio] : [Mic];
}

/// <summary>Audio Control, overlay 6: record 7, the music, effects and voice levels with a value and a row of check boxes each.</summary>
public sealed class AudioScreen : OverlayScreen
{
    protected override int Record => 7;
    private byte[] _saved = [];
    private string _savedMic = "";
    private bool _savedHiFi;
    // Number Of Channels (+0x53, 347) is gone: it capped the sound hardware's voices, and this port plays every sound
    private static readonly (int Y, string Label, int Boxes)[] Rows = [(140, "Music Level", 10), (209, "Sfx Level", 10), (278, "Voice Level", 10)];

    protected override void Build()
    {
        var s = Shell.Settings;
        _saved = (byte[])s.Audio.Clone();
        _savedMic = s.CbMic;
        _savedHiFi = s.HiFiAudio;
        for (int r = 0; r < Rows.Length; r++)
        {
            int row = r;
            var (y, label, boxes) = Rows[r];
            Add(204, y, label, null);
            Add(400, y, () => s.Audio[row] < 2 ? "Off" : $"{s.Audio[row]}.00", () => { s.Audio[row] = (byte)(s.Audio[row] >= boxes ? 0 : s.Audio[row] + 1); Apply(row); });
            for (int i = 1; i <= boxes; i++)
            {
                int n = i;
                Add(202 + 17 * (i - 1), y + 24, () => Check(s.Audio[row] >= n), () => { s.Audio[row] = (byte)n; Apply(row); }, Small, w: 12, h: 15);
            }
        }
        // the port's: the microphone the CB voice chat uses (network games), under the levels; a click steps through the input devices
        Frame.CopyBackground(200, 324, 150, 18, 200, 371);      // (the sheet's unused check boxes on that line, wiped)
        var rows = AudioControlRows.Labels(I76.Game.Assets.HiFiAudio.Installed);
        Add(204, 347, AudioControlRows.Mic, null);
        Add(204, 371, () => PlayOptionsScreen.MicLabel(s.CbMic), () => s.CbMic = PlayOptionsScreen.NextMic(s.CbMic), w: 300, h: 18);
        // HiFi Audio's sounds and movie tracks, on or off (only with a pack installed, its name under it): sounds and movies started after a change follow it
        if (rows.Contains(AudioControlRows.HiFiAudio))
        {
            // (the two unused check boxes in the sheet's bottom box, wiped)
            Frame.CopyBackground(240, 405, 14, 16, 206, 405);
            Frame.CopyBackground(240, 405, 14, 16, 332, 405);
            Add(204, 400, AudioControlRows.HiFiAudio, null);
            Add(400, 400, () => s.HiFiAudio ? "On" : "Off", () => ApplyHiFi(!s.HiFiAudio));
            Add(204, 420, () => I76.Game.Assets.HiFiAudio.Label ?? "", null, Small);
        }
        Add(350, 438, "Done", () => { s.Save(); Shell.Overlay(new OptionsScreen()); }, Small);
        // Cancel puts the four bytes back but resets only the music live (as written)
        Add(402, 438, "Cancel", () => { Array.Copy(_saved, s.Audio, 4); s.CbMic = _savedMic; ApplyHiFi(_savedHiFi); Apply(0); Shell.Overlay(new OptionsScreen()); }, Small);
    }

    private void ApplyHiFi(bool on) { Shell.Settings.HiFiAudio = on; I76.Game.Assets.HiFiAudio.Enabled = on; }

    // the music level is live; the SFX and voice levels reach their buses and play their preview (cammo.wav for the SFX level, croger.wav for the voice level)
    private void Apply(int row)
    {
        if (row == 0) Shell.ApplyMusicLevel();
        else { I76.Game.Boot.Main.ApplyAudio(Shell.Settings); I76.Game.Ui.LevelPreview.Play(Shell, Shell.Vfs, row); }
    }
}

/// <summary>
/// Graphic Detail, overlay 5: record 9, the sixteen-byte graphics block. The original has one sheet of rows; here the sheet holds
/// only the entries for the pages (<see cref="GraphicsPages"/>), each row, the original's too, on its page; a page is the same sheet
/// with its name on the first line, its rows under it and a Back (Esc goes back too), each row on its own ruled line
/// (<see cref="GraphicsLayout"/>). Reset on a page puts its rows back; on the sheet every page's (the original's rows and the block
/// to the default profile, as the original's Reset); Done and Cancel, on any page, save or restore every page from the snapshot taken
/// when Graphic Detail was opened.
/// </summary>
public sealed class GraphicsScreen : OverlayScreen
{
    protected override int Record => 9;
    /// <summary><see cref="GraphicsPages.Sheet"/>, or the page shown.</summary>
    public int Page { get; init; }
    /// <summary>The settings as Graphic Detail was opened, which Cancel restores on any page: taken on the sheet, handed on to a page and back.</summary>
    public ShellSettings? Snapshot { get; init; }
    private ShellSettings _saved = null!;

    private static int LineY(int line) => GraphicsLayout.LineY(line);

    /// <summary>One row on a line: its label and its value (a click on the value is <paramref name="click"/>); a label longer than its column pushes its value along.</summary>
    private void Row(int line, string label, Func<string> value, Action click)
    {
        Add(200, LineY(line), label, null);
        Add(Math.Max(397, 200 + Label.Measure(label) + 16), LineY(line), value, click);
    }

    protected override void Build()
    {
        _saved = Snapshot ?? GraphicsPages.CopyAll(Shell.Settings, new ShellSettings());
        var place = GraphicsLayout.Shell(Page);
        int line = place.First;
        if (Page != GraphicsPages.Sheet) Add(200, LineY(GraphicsPages.HeadingLine), GraphicsPages.Names[Page], null);
        foreach (var r in GraphicsPages.Rows[Page]) if (PageRow(r, line)) line++;
        for (int k = 0; k < place.Entries.Length; k++)
        {
            int page = GraphicsPages.FirstPage + k;
            Add(200, LineY(place.Entries[k]), () => GraphicsPages.Names[page] + "...", () => Shell.Overlay(new GraphicsScreen { Page = page, Snapshot = _saved }), w: 262, h: 18);
        }
        if (Page != GraphicsPages.Sheet) Add(246, GraphicsLayout.ButtonY, "Back", Back, Small);
        Add(288, GraphicsLayout.ButtonY, "Reset", Reset, Small);
        Add(350, GraphicsLayout.ButtonY, "Done", Done, Small);
        Add(402, GraphicsLayout.ButtonY, "Cancel", Cancel, Small);
    }

    /// <summary>A row of the graphics block: the byte's value word, a click the next.</summary>
    private void ByteRow(int line, string label, int at, string[] values)
    {
        var g = Shell.Settings.Graphics;
        Row(line, label, () => values[Math.Min(g[at], values.Length - 1)], () => g[at] = (byte)((g[at] + 1) % values.Length));
    }

    /// <summary>A row on a line; false for a row not shown (a pack's row with no pack).</summary>
    private bool PageRow(GraphicsRow r, int line)
    {
        var st = Shell.Settings;
        switch (r)
        {
            // the original's first row, the port's window: Desktop (fullscreen, as the game starts) or a window of that size, applied at once
            case GraphicsRow.Resolution:
                Row(line, "Resolution", () => I76.Game.Boot.WindowSizes.Label(I76.Game.Boot.WindowSizes.Parse(st.Resolution)), () =>
                {
                    var (dw, dh) = I76.Game.Boot.WindowApplier.Desktop;
                    var n = I76.Game.Boot.WindowSizes.Next(I76.Game.Boot.WindowSizes.Parse(st.Resolution), dw, dh);
                    st.Resolution = n is { } z ? I76.Game.Boot.WindowSizes.Format(z.W, z.H) : "";
                    I76.Game.Boot.WindowApplier.Apply(st);
                });
                break;
            case GraphicsRow.MonitorBrightness: ByteRow(line, "Monitor Brightness", 0xc, ["0.00", "1.00", "2.00", "3.00", "4.00", "5.00", "6.00", "7.00", "8.00", "9.00", "10.00"]); break;
            // how far the world is drawn, in either look: the original's Visibility Range's place
            case GraphicsRow.DrawDistance:
                Row(line, "Draw Distance", () => I76.Formats.Imaging.DrawDistance.Names[st.DrawDistance], () => st.DrawDistance = 1 - st.DrawDistance);
                break;
            // the modern look's cost (Main.ApplyModernQuality); the original's own rows and bytes
            case GraphicsRow.TerrainDetail: ByteRow(line, "Terrain Detail", 0x2, ["Low", "High"]); break;
            case GraphicsRow.ShadowDetail: ByteRow(line, "Shadow Detail", 0x6, ["Off", "Low", "High"]); break;
            case GraphicsRow.ExtInstruments: ByteRow(line, "Ext. Instrum. Disp", 0xe, ["Off", "On"]); break;
            case GraphicsRow.RearMirror: ByteRow(line, "Rear Mirror", 0xd, ["Off", "Low", "High"]); break;
            // the 1997 look: off, the original's 3D card or its software renderer (the shell keeps the look it started in; a change shows
            // from the next start or mission)
            // the port's preset over the costly rows (QualityPreset): its word read back from them, a click the next column, each row
            // set and applied as its own click would
            case GraphicsRow.Quality:
                Row(line, QualityPreset.Label, () => QualityPreset.Word(st), () => { QualityPreset.Step(st); Apply(QualityPreset.Rows); });
                break;
            case GraphicsRow.Look1997:
                string[] modes = ["Off", "3D Card", "Software"];
                Row(line, "1997 Mode", () => modes[!st.Look1997 ? 0 : st.SoftwareRenderer ? 2 : 1], () =>
                {
                    int m = ((!st.Look1997 ? 0 : st.SoftwareRenderer ? 2 : 1) + 1) % 3;
                    st.Look1997 = m != 0; st.SoftwareRenderer = m == 2;
                });
                break;
            case GraphicsRow.AntiAliasing: ByteRow(line, "Anti-Aliasing", 0x8, I76.Game.Boot.RenderScale.AntiAliasing); break;   // the original's byte, the port's MSAA: Off, 2x, 4x and 8x
            // the 3D view supersampled at 100, 150 or 200 % of the window, live (the HUD and menus are not scaled)
            case GraphicsRow.RenderScale:
                Row(line, "Render Scale", () => I76.Game.Boot.RenderScale.Names[Math.Clamp(st.RenderScale, 0, I76.Game.Boot.RenderScale.Names.Length - 1)], () => { st.RenderScale = (st.RenderScale + 1) % I76.Game.Boot.RenderScale.Names.Length; I76.Game.Boot.RenderScale.Apply(st); });
                break;
            // the frame rate limiter and vsync: drawing only, the simulation keeps the Play Options rate; both live
            case GraphicsRow.VSync: Row(line, "VSync", () => st.VSync ? "On" : "Off", () => { st.VSync = !st.VSync; I76.Game.FrameLimiter.Apply(st); }); break;
            case GraphicsRow.MaxFps:
                Row(line, "Max FPS", () => I76.Sim.Views.FrameLimit.Names[Math.Clamp(st.MaxFps, 0, I76.Sim.Views.FrameLimit.Names.Length - 1)], () => { st.MaxFps = (st.MaxFps + 1) % I76.Sim.Views.FrameLimit.Names.Length; I76.Game.FrameLimiter.Apply(st); });
                break;
            // the renderer: Auto, Vulkan, D3D12 (Windows only) or OpenGL, read by Godot at start (an unavailable choice falls back there)
            case GraphicsRow.Renderer:
                Row(line, "Renderer (restart)", () => I76.Game.Boot.StartupSettings.RowText(st.Renderer, I76.Game.Boot.StartupSettings.D3D12Offered, RenderingServer.GetCurrentRenderingDriverName()), () =>
                {
                    var all = I76.Game.Boot.StartupSettings.D3D12Offered ? new[] { I76.Game.Boot.RendererChoice.Auto, I76.Game.Boot.RendererChoice.Vulkan, I76.Game.Boot.RendererChoice.D3D12, I76.Game.Boot.RendererChoice.OpenGL }
                        : new[] { I76.Game.Boot.RendererChoice.Auto, I76.Game.Boot.RendererChoice.Vulkan, I76.Game.Boot.RendererChoice.OpenGL };
                    st.Renderer = all[(Math.Max(0, Array.IndexOf(all, st.Renderer)) + 1) % all.Length];
                });
                break;
            // the log file: Godot reads it only at start, so a change shows from the next start (docs/dev-hooks.md: --log forces it for a run)
            case GraphicsRow.LogFile: Row(line, "Log (restart)", () => st.LogFile ? "On" : "Off", () => st.LogFile = !st.LogFile); break;
            // the menu art pack's (only when one is installed), with the pack's name beside it
            case GraphicsRow.HdMenuArt:
                if (!HdAssets.Installed) return false;
                Row(line, "HD Menu Art", () => st.HdMenuArt ? "On" : "Off", () => ApplyMenuArt(!st.HdMenuArt));
                Add(318, LineY(line) + 3, () => HdAssets.Label ?? "", null, Small);
                break;
            // the world, car and cockpit texture pack's (only when one is installed; from the next mission or garage visit)
            case GraphicsRow.HdTextures:
                if (!I76.Game.Assets.HdTextures.Installed) return false;
                Row(line, "HD Textures", () => st.HdTextures ? "On" : "Off", () => ApplyTextures(!st.HdTextures));
                break;
            // the modern look's plants (docs/modern-vegetation.md)
            case GraphicsRow.Vegetation:
                string[] veg = ["Off", "Low", "High"];
                Row(line, "Vegetation", () => veg[Math.Clamp(st.Vegetation, 0, 2)], () => st.Vegetation = (st.Vegetation + 1) % 3);
                break;
            // the modern look's clouds: volumetric (the default) or the flat layer (Forward+ and Mobile)
            case GraphicsRow.Clouds:
                Row(line, "Clouds", () => I76.Formats.Imaging.CloudNoise.Names[Math.Clamp(st.Clouds, 0, 1)], () => st.Clouds = 1 - Math.Clamp(st.Clouds, 0, 1));
                break;
            // the modern look's dust at the tyres on loose ground (Sim/TyreDust.cs), live
            case GraphicsRow.TyreDust:
                Row(line, "Tyre Dust", () => st.TyreDust ? "On" : "Off", () => { st.TyreDust = !st.TyreDust; I76.Game.Sim.TyreDust.Enabled = st.TyreDust; });
                break;
            // the modern sky's clouds shade the ground, the cars and the plants under them (docs/cloud-shadows.md), live
            case GraphicsRow.CloudShadows:
                Row(line, "Cloud Shadows", () => st.CloudShadows ? "On" : "Off", () => { st.CloudShadows = !st.CloudShadows; I76.Game.World.CloudShadow.SetEnabled(st.CloudShadows); });
                break;
            // the main 3D views' field of view, degrees across a 4:3 view (the original's is 90); the mirror and binoculars keep their own, live
            case GraphicsRow.FieldOfView:
                Row(line, "Field of View", () => I76.Sim.Views.ViewFov.Names[Math.Clamp(st.FieldOfView, 0, I76.Sim.Views.ViewFov.Names.Length - 1)], () => { st.FieldOfView = (st.FieldOfView + 1) % I76.Sim.Views.ViewFov.Names.Length; I76.Sim.Views.ViewFov.Apply(st.FieldOfView); });
                break;
            // the modern look's cabin and driver behind a car's windows (off: plain reflective glass), live
            case GraphicsRow.CarInteriors:
                Row(line, "Car Interiors", () => st.CarInteriors ? "On" : "Off", () => { st.CarInteriors = !st.CarInteriors; I76.Game.Assets.MaterialLibrary.ApplyCarInteriors(st.CarInteriors); });
                break;
            // CONFIGURE CHASSIS as the 3D garage (on) or the original's 2D form (off)
            case GraphicsRow.Garage3D: Row(line, "3D Garage", () => st.Garage3D ? "On" : "Off", () => st.Garage3D = !st.Garage3D); break;
            // the modern look's palette grade (SoftwareLook)
            case GraphicsRow.PaletteGrade: Row(line, "Palette Grade", () => st.PaletteGrade ? "On" : "Off", () => st.PaletteGrade = !st.PaletteGrade); break;
            // the software renderer's double image on a big cockpit hit
            case GraphicsRow.CrashBlur:
                Row(line, "Crash Blur", () => I76.Sim.Views.CrashBlurMode.Names[Math.Clamp(st.CrashBlur, 0, 1)], () => st.CrashBlur = 1 - Math.Clamp(st.CrashBlur, 0, 1));
                break;
            // the modern look's motion blur (Forward+ only)
            case GraphicsRow.MotionBlur: Row(line, "Motion Blur", () => st.MotionBlur ? "On" : "Off", () => st.MotionBlur = !st.MotionBlur); break;
        }
        return true;
    }

    private void ApplyMenuArt(bool on) { Shell.Settings.HdMenuArt = on; HdAssets.Enabled = on; }
    private void ApplyTextures(bool on) { Shell.Settings.HdTextures = on; I76.Game.Assets.HdTextures.Enabled = on; }

    /// <summary>A page's live rows applied after Reset or Cancel put them back (a click applies its own); the graphics block's bytes apply in a mission.</summary>
    private void Apply(int page) => Apply(GraphicsPages.Rows[page]);

    /// <summary>Rows' live parts applied after something other than their own click set them (Reset, Cancel, the Quality preset).</summary>
    private void Apply(IEnumerable<GraphicsRow> rows)
    {
        var st = Shell.Settings;
        foreach (var r in rows)
            switch (r)
            {
                case GraphicsRow.Resolution: I76.Game.Boot.WindowApplier.Apply(st); break;
                case GraphicsRow.VSync or GraphicsRow.MaxFps: I76.Game.FrameLimiter.Apply(st); break;
                case GraphicsRow.RenderScale: I76.Game.Boot.RenderScale.Apply(st); break;
                case GraphicsRow.FieldOfView: I76.Sim.Views.ViewFov.Apply(st.FieldOfView); break;
                case GraphicsRow.HdMenuArt: HdAssets.Enabled = st.HdMenuArt; break;
                case GraphicsRow.HdTextures: I76.Game.Assets.HdTextures.Enabled = st.HdTextures; break;
                case GraphicsRow.CarInteriors: I76.Game.Assets.MaterialLibrary.ApplyCarInteriors(st.CarInteriors); break;
            }
    }

    private void Reset()
    {
        GraphicsPages.Reset(Shell.Settings, Page);
        // the sheet's Reset is every page's
        for (int p = 0; p < GraphicsPages.Names.Length; p++) if (Page == GraphicsPages.Sheet || p == Page) Apply(p);
    }

    private void Back() => Shell.Overlay(new GraphicsScreen { Snapshot = _saved });

    private void Done() { Shell.Settings.Save(); Shell.Overlay(new OptionsScreen()); }

    private void Cancel()
    {
        GraphicsPages.CopyAll(_saved, Shell.Settings);
        for (int p = 0; p < GraphicsPages.Names.Length; p++) Apply(p);
        Shell.Overlay(new OptionsScreen());
    }

    protected override void Escape() { if (Page == GraphicsPages.Sheet) base.Escape(); else Back(); }
}

/// <summary>Exit Game, overlay 2: record 8, the only quit confirmation.</summary>
public sealed class ExitScreen : OverlayScreen
{
    protected override int Record => 8;

    protected override void Build()
    {
        Add(213, 142, "Are you gonna", null);
        Add(208, 164, "leave me, Sweetheart ?", null);
        Add(218, 254, "Yes", () => Shell.Quit());
        Add(318, 254, "No", () => Shell.Overlay(new OptionsScreen()));
    }
}

/// <summary>
/// Credits, overlay 9: record 13 (black), record 83's lines
/// centred at 320 (measured in font 0x46, drawn in 0x42, as written), from
/// y = 480 + 17·i, scrolling up 1 px whenever 30 ms have passed. Ends when
/// the last line is gone, on a click or on Esc. The CD plays track 8 under
/// it, then track 13 again.
/// </summary>
public sealed class CreditsScreen : OverlayScreen
{
    protected override int Record => 13;
    public bool FromOptions { get; init; }
    /// <summary>Where the end of the campaign's credits leads (the main menu).</summary>
    public Func<ShellScreen>? Then { get; init; }
    private readonly List<(string Text, int Y)> _lines = [];
    private ShellFont _measure = null!, _draw = null!;
    private double _since;

    public override bool EscapeOpensOptions => false;

    protected override void Build()
    {
        _measure = Label;
        _draw = Shell.Db.Font(0x42);
        var lines = Shell.Db.Credits();
        for (int i = 0; i < lines.Length; i++) _lines.Add((lines[i], 480 + (_draw.Height + 2) * i));
        Shell.StopMusic();
        Shell.PlayMusic(8, loop: false);
    }

    protected override void Redraw() => Frame.RestoreAll();

    public override void Tick()
    {
        if (Shell.Clicked || Shell.Keys.Contains(Key.Escape) || _lines.Count == 0) { End(); return; }
        _since += Shell.Delta;
        if (_since < 0.030) return;
        _since = 0;
        int step = _draw.Height + 2;
        for (int i = _lines.Count - 1; i >= 0; i--)
        {
            var (text, y) = _lines[i];
            if (y < 480) Frame.Restore(0, y, 640, step);
            y--;
            if (y < -step) { _lines.RemoveAt(i); continue; }
            _lines[i] = (text, y);
        }
        foreach (var (text, y) in _lines)
            if (y < 480 && text.Length > 0) Frame.Text(_draw, 320 - _measure.Measure(text) / 2, y, text);
    }

    private void End()
    {
        Shell.StopMusic();
        Shell.PlayMusic(13);
        if (FromOptions) Shell.Overlay(new OptionsScreen());
        else { Shell.Overlay(null); Shell.Go(Then?.Invoke() ?? new MainMenuScreen()); }
    }
}

/// <summary>
/// The confirm dialog: bank 0x24 sprite 11, the "Tad's Auto
/// Salvage" receipt, at (115, 130) with a 6 px shadow, its text from
/// (224, 166) in font 0x45; YES and NO rectangles relative to the dialog.
/// </summary>
public sealed class ConfirmPopup : ShellScreen
{
    public required string[] Lines { get; init; }
    public required Action<bool> Answer { get; init; }
    /// <summary>Where each line goes, when the caller places them itself (the garage's "Groove…" at (225, 180), (215, 200), (265, 220)).</summary>
    public Vector2I[]? At { get; init; }
    public override bool EscapeOpensOptions => false;
    private static readonly Rect2I Yes = new(369, 245, 49, 27), No = new(428, 245, 44, 27);   // screen coordinates: the buttons are drawn into the 410x220 receipt at (115, 130)

    public override void Enter()
    {
        Frame.Blit(Shell.Db.Bank(0x24)[11], 115, 130);
        Frame.Fill(121, 350, 410, 6, 0x0f);
        Frame.Fill(525, 136, 6, 220, 0x0f);
        var f = Shell.Db.Font(0x45);
        for (int i = 0; i < Lines.Length; i++)
        {
            var at = At is { } a && i < a.Length ? a[i] : new Vector2I(224, 166 + 15 * i);
            Frame.Text(f, at.X, at.Y, Lines[i]);
        }
    }

    public override IReadOnlyList<PadRegion> PadRegions => [PadRegion.Of(Yes), PadRegion.Of(No)];

    public override void Tick()
    {
        bool esc = Shell.Keys.Contains(Key.Escape);        // the pad's B and Start: No
        if (!Shell.Clicked && !esc) return;
        bool yes = !esc && Yes.HasPoint(Shell.Mouse), no = esc || No.HasPoint(Shell.Mouse);
        if (!yes && !no) return;
        Frame.Restore(115, 130, 428, 238);
        Shell.Modal(null);
        Answer(yes);
    }
}

/// <summary>A notice: a bank 0x24 sprite (282x93) at (179, 194) with a shadow, closed by a press on its OK.</summary>
public sealed class NoticePopup : ShellScreen
{
    public required int Sprite { get; init; }
    /// <summary>A Nitro notice with no base twin: its sprite in the Nitro shell's popup bank (30).</summary>
    public int? NativeSprite { get; init; }
    /// <summary>The OK rectangle, relative to the notice.</summary>
    public required Rect2I Ok { get; init; }
    /// <summary>Text drawn on a blank notice (sprite 17), for messages the original never had.</summary>
    public string? Text { get; init; }
    /// <summary>What happens once it is closed (the screen's repaint, or the next screen).</summary>
    public Action? Closed { get; init; }
    public override bool EscapeOpensOptions => false;

    public override void Enter()
    {
        var s = NativeSprite is { } ns ? Shell.Db.BankNative(30)[ns] : Shell.Db.Bank(0x24)[Sprite];
        Frame.Blit(s, 179, 194);
        int w = s?.Width ?? 282, h = s?.Height ?? 93;
        Frame.Fill(185, 194 + h, w, 6, 0x0f);
        Frame.Fill(179 + w, 200, 6, h, 0x0f);
        if (Text is null) return;
        // a long message (a custom map's missing terrain) is wrapped into up to three centred lines above OK
        var font = Shell.Db.Font(0x45);
        var lines = Wrap(font, Text, w - 24, 3);
        int y0 = 194 + 22 - (lines.Count - 1) * 8;
        for (int i = 0; i < lines.Count; i++) Frame.Text(font, 179 + w / 2, y0 + i * 15, "~" + lines[i]);
    }

    /// <summary>Words into lines no wider than <paramref name="width"/>, at most <paramref name="max"/> (the last one cut to fit).</summary>
    public static List<string> Wrap(ShellFont f, string text, int width, int max)
    {
        var lines = new List<string>();
        var line = "";
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var next = line.Length == 0 ? word : line + " " + word;
            if (f.Measure(next) <= width || line.Length == 0) { line = next; continue; }
            lines.Add(line);
            line = word;
        }
        if (line.Length > 0) lines.Add(line);
        if (lines.Count > max) { lines = lines.Take(max).ToList(); lines[^1] += "..."; }
        for (int i = 0; i < lines.Count; i++) lines[i] = AddressBookPopup.Fit(f, lines[i], width);
        return lines;
    }

    public override IReadOnlyList<PadRegion> PadRegions => [PadRegion.Of(new Rect2I(179 + Ok.Position.X, 194 + Ok.Position.Y, Ok.Size))];

    public override void Tick()
    {
        bool esc = Shell.Keys.Contains(Key.Escape);        // the pad's B and Start
        if (!esc && (!Shell.Clicked || !new Rect2I(179 + Ok.Position.X, 194 + Ok.Position.Y, Ok.Size).HasPoint(Shell.Mouse))) return;
        Frame.Restore(179, 194, 300, 110);
        Shell.Modal(null);
        Closed?.Invoke();
    }
}
