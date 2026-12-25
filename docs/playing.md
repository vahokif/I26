# Playing I26

Details for players. The [README](../README.md) has the features and a short install guide; [jumps.md](jumps.md) explains
how a car flies off a ramp and lands (T05's canyon worked through).

## System requirements

- Windows 10 or later, or a 64-bit Linux (x86_64 or ARM64), with your own copy of Interstate '76 (and the Nitro Pack for its
  content), or macOS (one app for Apple silicon and Intel; signed ad hoc, not notarized by Apple, and so far
  tried on one Apple-silicon Mac with macOS 26, not on an Intel Mac).
- A GPU with a Vulkan 1.2 driver (or, on Windows, Direct3D 12) for the intended look. A machine with neither falls back to
  OpenGL (Godot's Compatibility renderer): the game runs, with no SSAO and some small differences; it says so once in the
  shell and in the log (see [docs/compatibility-renderer.md](compatibility-renderer.md)). If the picture is wrong on your
  machine, Graphic Detail's **Renderer** row switches between Vulkan, Direct3D 12 (Windows) and OpenGL at the next start.
  Auto says which one it runs on ("Auto (Vulkan)"); on Windows with an AMD card it is Direct3D 12 from the second start.

## Installing and starting

1. Download the release zip for your system (`i26-<version>-windows.zip`, `-linux.zip`, `-linux-arm64.zip` or
   `-macos.zip`) from the GitHub releases page.
2. Run `i26.exe` (Windows) or `i26.x86_64` (Linux) from inside the unpacked `i26-<version>` folder, or open `I26.app`
   there (macOS). Nothing needs installing. On macOS, first clear the quarantine flag the browser put on the download, in
   Terminal: `xattr -dr com.apple.quarantine i26-<version>`. Otherwise macOS stops the app (it is not notarized), and an
   app opened while it still has the flag runs from a temporary copy elsewhere (App Translocation), where the `i76` and
   `nitro` folders beside it are not found. Give it the game in one of these ways; if
   it cannot find one it says so and lists the places it looked.
   - **Installed GOG game (including GOG Galaxy):** either copy your game folder into the I26 folder as `i76` (and
     `nitro` for the Nitro Pack), or unpack the I26 folder into your game's folder (only that game is found then).
   - **GOG offline installers:** put `setup_*.exe` next to `i26.exe` (or in the folder above it). I26 unpacks it into
     `i76` / `nitro` itself, once (about 465 MB for Interstate '76, 290 MB for the Nitro Pack; the launchers, most DLLs
     and GOG Galaxy files are left out; the game's own executable is kept, as I26 reads the computer drivers' tactics
     from it). You can also choose **Use a GOG installer...** on the "could not find" screen, or run
     `i26 -- --from-installer setup_interstate76_2.1.0.17.exe [--to DIR]`.
   - **The original CDs (the 1997 release):** copy everything on disc 1 into the I26 folder as `i76`, then copy the
     `.smk` files in disc 2's `CUTSCENE` folder into `i76/CUTSCENE` (disc 1 has only the intro and the credits there).
     Nothing needs renaming or installing; the music is a separate step (below, "From the original CDs").
   - **Anywhere else:** a shortcut with `-- --install "C:\path\to\game"`.
   - **Updating I26:** move your `i76` and `nitro` folders into the new version's folder (or keep them in the local user
     folder, which every version checks).

Extraction goes into `i76` / `nitro` inside the I26 folder if that folder is writable, the subfolder is absent, empty or
I26's own earlier extraction, and there is space; otherwise into `i76` / `nitro` in the local user folder
(`~/.local/share/I26/` on Linux, `%LOCALAPPDATA%\I26\` on Windows). I26 never unpacks into a folder that holds
something else. Those folders hold any valid install, so a game folder copied in by hand works the same. Wine is not
needed. The small "GOG Galaxy" downloader `.exe` holds no game data and cannot be used; installers split into
`setup_...-1.bin` parts need the parts next to the `.exe`.

**Which game starts.** At start I26 collects the games it can run: installs (Interstate '76 and the Nitro Pack) and GOG
offline installers (`setup_interstate76_*.exe`, `setup_interstate76_nitro_pack_*.exe`) lying next to the executable, in
its parent folder or in the local user folder (installs: see above); a game counts once, its install preferred over its installer. One game starts
at once (an installer is unpacked first, with a progress bar). Both: a chooser shows the two games' main-menu logos side
by side (mouse, Left/Right and Enter, or the pad's D-pad and A; Esc quits); the last choice is preselected, and a game
that is still an installer is unpacked when you pick it (Cancel returns to the chooser). The main menu's Esc options have
**Switch Game** to come back to it (`--choose-game` on the command line). `--install`, `I76_INSTALL`, `--mission` and
network options skip the chooser.

The install is looked for in this order: `--install DIR`, the `I76_INSTALL` environment variable, the executable's
folder and its parent, `i76` and `nitro` inside the executable's folder, `i76` and `nitro` in the local user folder, then
GOG offline installers (in the executable's folder, its parent and the local user folder). I26 remembers no install
location between runs; an old `[install]` entry in `settings.cfg` is ignored.

**From the original CDs.** The 1997 discs hold the game's files as they are, so a copy of them is an install: I26 reads
the CDs' own folders, `MISSIONS` for the missions (GOG's are `miss16` and `miss8`) and `CUTSCENE` for the movies (GOG's
is `smk`). Disc 2 is the play disc: its `CUTSCENE` folder has the briefings and the other movies, and its audio tracks 2
to 17 are the soundtrack, which a file copy does not bring. Rip them to MP3 into `i76/music`, named as GOG names them:
`N.mp3` for disc track N, except four that GOG's numbering swaps: disc track 3 is `16.mp3`, 15 is `17.mp3`, 16 is
`15.mp3` and 17 is `3.mp3`. A mission whose track is missing plays without music. The CDs' data is the 1997 build's,
not the 1998 build's that GOG sells and I26 is measured against: the trip, the melee, the movies and both looks run from
it, but it has had far less play. It has no cockpit layout file, so the cockpit shows without the live dashboard, and
whether a network game works between a CD copy and a GOG install is not known (joining compares the arena's files).

**Settings and saves** live in your user folder, never in the game folder: `~/.local/share/I26/` on Linux,
`%APPDATA%\I26\` on Windows. Delete it to start from scratch. The first run copies
the settings and saves of the older "Interstate '76 (Godot)" folder if there is one.

**Update check.** At every start I26 asks GitHub (one request, nothing about you or your machine is sent) whether a newer release exists and, if so, shows "version X available" under the version in the corner of the chooser and the main menu; click it to open the release page. Options > Play Options > Check for Updates (near the end of the sheet's scrolling list) turns it off, and then nothing is requested. A build run from source never asks.

**Bringing in saves.** Load Bookmark is the original's sheet plus a Delete button. Two tools for bringing bookmarks in are
on the Developer panel of the main menu instead (Ctrl+F2 or Ctrl+` there, with `developer=true` under `[port]` in
shell.cfg or `--dev`; Interstate '76 only, the Nitro Pack has no trip):

- **Import Saves** lists the bookmarks the original game saved in its folder (`savegame.dir` and the `saveNNN.cmp`
  files; on Windows also their copy in `%LOCALAPPDATA%\VirtualStore` when the game sits under Program Files), as the
  original's Load board lists them, and Import turns each into an I26 bookmark with the same name and scene. The car
  comes with it: the body, paint, armour and chassis, every part fitted, in the van, in the repair order or left in
  Field Salvage, each in the condition it was saved in. A part is fitted only where the original's garage would show it
  fitted, and weapons past the garage's eleventh go to Field Salvage, as the original does on loading. Importing again
  skips the bookmarks already imported. The original's files are only read.
- **All Scenes** makes a bookmark for every scene of the trip, "Scene N. <the mission's title>", each at the start of
  its scene in that mission's own stock car, so a fresh install can start any scene without a save. It asks first and
  never overwrites a bookmark of the same name.

Both end on Load Bookmark with the new bookmarks listed.

**Checkpoints.** With Play Options' Checkpoints on, a trip mission keeps a checkpoint once its intro is over and at each
objective done, and Retry from Checkpoint (the Esc menu's Abort Mission pad, and the menu after a failure) starts again
from the latest. Beside it, **Save Bookmark** adds a new "Scene N. Checkpoint" row to Load Bookmark: your trip as the
mission started, with that checkpoint. Loading it starts the mission and puts you back at the checkpoint, with the car,
its weapons and damage and the mission as they were; your current trip is not changed by saving one. A checkpoint
bookmark is for this version of I26: after an update the bookmark still loads, and the mission starts from its beginning
(a note says so).

**Logs and bug reports.** The game keeps a log of every run in the `logs` folder of its user folder:

- Windows: `%APPDATA%\I26\logs` (paste it into Explorer's address bar; usually `C:\Users\<you>\AppData\Roaming\I26\logs`)
- Linux: `~/.local/share/I26/logs`

`godot.log` is the run going on now (or the last one); the 19 before it are kept as `godot<date and time>.log`
(older ones are deleted at a start, any file named `godot...log` among them: copy one elsewhere to keep it). Each
log starts with the version, the system, the graphics card and driver, the renderer, the look and Smooth Terrain. When
the game meets an error it cannot go on from, or one a network game's server or a background job ran into, it also
writes `crash-<date and time>.txt` beside them: the error, what the game was doing (the mission or arena, host or
client, the players) and the log's last lines (the newest ten are kept). If the game closed unexpectedly, the main menu
says so at the next start, with a button that opens the folder and one, Report on GitHub, that opens a new issue in your
browser with the error filled in and puts the full report on the clipboard, to paste into it. Nothing is sent until you
submit the page (it needs a GitHub account). The issue is public,
and so is a log attached to it, so the logs leave people out: other players are "Player 1", "Player 2", an address is
"[address 1]", a chat line only its length, your home folder "~" (in `godot.log`, the run going on now, the folder can still
show until the next start).

For a bug report, send the `crash-` file if there is one and the log of the run it happened in (after a restart that is
the newest `godot<date>.log`, not `godot.log`), and say what you were doing: the mission or arena, single player or
network (host, joiner or dedicated server), and the look. A log names no players or addresses (above).

Graphic Detail's Log (restart) switch turns the log off from the next start; `--log` (or `I76_LOG=1`) forces it on for one
run. Older versions kept no log unless it was switched on.

**Custom maps.** Install community maps as for the original game: unzip them into the game's own folders. For the
Nitro Pack, the map files (`.cbt` combat, `.rac` race, `.cf2`/`.cf3`/`.cf4` capture the flag, with their `.ter`) go
into `miss16` (and `miss8`), or into `addon`; for Interstate '76, a level's `.lvl` and `.ter` go into `addon`. Car
variants and parts (`.vcf`, `.wdf`) go into `addon`. They appear in the melee and network arena lists under their own
names, Nitro's by game type. In a network game every player needs the same map: a player whose copy is missing or
different is told so when joining. Maps made for the 1997 release (`.lvl` files without a horizon) and maps whose
terrain file is misnamed or short play too, and so do Interstate '76 `.lvl` maps dropped into the Nitro Pack's folders
(as combat arenas). A map left in a folder of its own inside `addon` (as Windows' "Extract All" does) is found too. A
map whose terrain file is missing is still listed, as in the original, but choosing it brings you back to the form
with a note naming the file. Interstate '82 maps (`.msa`)
are for another game and are not listed.

**Head tracking.** [opentrack](https://github.com/opentrack/opentrack) (a webcam, a phone, a TrackIR-style clip) can turn
your head in the car. The game reads either of two opentrack outputs, whichever is sending: **freetrack 2.0 Enhanced** (opentrack's
default profile, the one TrackIR-style games read; Windows only) or **UDP over network** (settings **127.0.0.1** port **4242**;
any system). Press Start in opentrack; then set Options > Play Options > Head Tracking to **Analog** (the view follows your head) or **Digital** (turning past a
threshold glances left, right or down at the dash, or turned right round looks out of the back, as the glance keys do). Three rows
shape Analog: **Head Track Reach** is how far round the view goes at your full head turn (80, 120, 160 or **180**: straight out of
the rear window; 160 is the original's own look rear); **Head Track Sens.** sets that full turn, reach ÷ sensitivity past the
still zone (**7**: about 26° of head looks right behind you; at 180 a 19° turn looks 90° round); **Head Track Centre** is a still
zone round straight ahead and a softer curve out of it, so small head movements leave the view dead ahead and a bigger turn
swings it round: **Snap** (the default: 1.7°, a 1.7 power curve, as the opentrack layer for the original game had), Light (1°,
1.4), Strong (3°, 2.2) or Off (in proportion). The zone is subtracted, so the view never jumps as you leave it. Nodding moves the
view about 3° a degree whatever the reach, and as you look round past 90° the view lifts to the look rear's level. Off at The glance keys and the pad's right stick win while held;
when opentrack stops the view eases back ahead. If the view turns the wrong way, invert that axis in opentrack's Options > Output.
Analog needs the 3D dash (F1). Both outputs give the same angles: FreeTrack's shared memory (FT_SharedMem) holds radians with yaw
and pitch the other way round and millimetres, which the game turns back into the UDP output's degrees and centimetres, so a
profile that turns the view right over UDP does so over FreeTrack too. shell.cfg `[port]`: `head_track` (off / analog / digital), `head_track_sensitivity` (6), `head_track_reach` (180), `head_track_centre`
(snap),
`head_track_port` (4242), `head_track_bind` (127.0.0.1; 0.0.0.0 to take a tracker on another machine) and
`head_track_position` (true moves the eye with your head, up to 10 cm; off) and `head_track_source` (`auto`, the default: the
output that is sending, and while both are, the one already in use; `udp` or `freetrack`: that one only).

**Starting opentrack from the game.** Under Head Track Sens., Play Options has three rows for opentrack. **Opentrack** shows
its state: Missing (the game cannot find it), Stopped, Running, or Tracking (poses are arriving over UDP or FreeTrack; a tracker
on another machine counts too); a click when Stopped starts it. **Opentrack Auto** (`[port] opentrack_auto`, off): with Head
Tracking on, the game starts opentrack as soon as it starts itself (before the loading, never when a mission starts) when none is
running, and when the game exits it closes the opentrack it started; an opentrack you started yourself is left alone and never
closed. Turning it on in the sheet starts opentrack at once. On Windows opentrack is started minimized without the focus
(STARTF_USESHOWWINDOW, SW_SHOWMINNOACTIVE), and with the I26 profile set up it shows no window at all, only its tray icon; for its
first 20 seconds, if a window of opentrack's still takes the focus from the game, the game minimizes it and takes the focus back.
**Opentrack Profile** shows Write (no I26 profile yet), Update (something below is missing) or Ready; a click sets up hands-free
tracking: it writes `I26.ini` into opentrack's profiles (the neuralnet webcam face tracker, no markers needed, sending UDP to
127.0.0.1 on `head_track_port`, opentrack in the tray from its start: `[opentrack-ui] use-system-tray` and `start-in-tray`), or,
when an `I26.ini` is there, adds only those two keys to it (your camera and every other line stay; a tray key you set yourself
keeps your value); then it adds the game's program to opentrack's **Game detection** (Options > Game detection) with the I26
profile, ticks its box, and makes I26 the profile opentrack opens with. opentrack has no command-line switch for any of this (it
reads no arguments); Game detection is its own way of starting tracking without a click: once a second it looks at the running
programs, and while one in its list runs it loads that program's profile and tracks, stopping when it exits. The programs added
are the one running (a release's `i26.exe`; a development build's Godot executable, which every Godot program shares) and
`i26.exe`; rows of yours stay as they are, one for the same program included. The detection list is opentrack's global setting:
Windows' registry (HKCU\Software\opentrack-2.3), a portable opentrack's `globals.ini`, Linux's ~/.config/opentrack-2.3.conf; on
macOS the game cannot write it, so add the game there by hand. The row says No folder until opentrack has made its profile folder
(Documents/opentrack-2.3; the `ini` folder beside a portable opentrack; on Linux also ~/.config/opentrack-2.3): run opentrack
once first. When Opentrack Auto is on and no poses arrive two seconds into a mission, one line at the bottom of the view says
why (opentrack not found, not running, or not tracking: press its Start, or set it up here); no window pops up. The game looks for opentrack in Program Files,
Program Files (x86) and the per-user Programs folder on Windows, /Applications and ~/Applications on macOS, on PATH, and on
Linux in /usr/local/bin, /usr/bin, /opt/opentrack/bin and ~/.local/bin; `[port] opentrack_path` names it anywhere else (the
program, its folder or its .app).

On Windows the profile is not needed: opentrack's default profile, with its FreeTrack output, works as it is (the same profile
the original game's head-look tools read). Once, by hand, in opentrack: open the tracker's settings (the hammer) with the I26
profile chosen and pick your camera. With your own profile instead (no Opentrack Profile click), Opentrack Auto does the Game
detection part by itself: at the game's start, before it starts opentrack, it adds the game's program to the list with the profile
opentrack already opens with (default.ini when none is named) and ticks the box, changing nothing else, so tracking starts without
a click (the program's name is the one in Task Manager: `i26.exe` for a release, the Godot executable's name for a development
build). With Opentrack Auto off, press Start each time, bind a key to Start Tracking in Options > Shortcuts, or add that row by hand. macOS: there is no official opentrack build for the Mac; community builds
run, and the game starts one in /Applications like any other, but which trackers they carry (and the camera permission they
need) is theirs; the UDP output works the same.

**Graphic Detail.** The main menu's sheet (Options) and the Esc menu's pad. The original has one sheet of rows; here the sheet holds **1997 Mode** (the switch between the two looks, which decides which pages' rows apply), **Quality** (below) and, under a blank line, four entries, each a page, with every other row, the original's too, on the page it belongs to and the original's rows first in the original's order: **Display...** (Resolution, Monitor Brightness, Anti-Aliasing, Render Scale, VSync, Max FPS, Renderer, Log, HD Menu Art), **World...** (Draw Distance, Terrain Detail, Shadow Detail, HD Textures, Vegetation, Tyre Dust, Clouds, Cloud Shadows), **Car & Cockpit...** (Field of View, Ext. Instrum. Disp., Rear Mirror, Car Interiors, 3D Garage) and **Effects...** (Palette Grade, Crash Blur, Motion Blur). A page closes with Back (or Esc); Done and Cancel on any page keep or undo everything changed since Graphic Detail was opened. Reset on a page puts back that page's rows; Reset on the sheet puts back 1997 Mode and every page's (the original's rows and the rest of the graphics block to the original's default profile, as its Reset did, and the port's rows to their defaults; Renderer and Log kept). The Esc menu's pad has the same pages as pads of their own, with the rows a mission can take. Every row has its own line and nothing scrolls. A row that needs the game restarted says so after its name, `(restart)`: Renderer and Log, the only two. Every other row applies at once or, for what only a mission draws, in the next mission (1997 Mode and HD Textures; on the Esc menu's pad 1997 Mode applies on resuming).

**Quality.** The sheet's second row is a preset over the costly rows, as many games put an overall quality setting at the top of their graphics settings. Choosing **Original**, **Balanced**, **High** or **Ultra** sets the rows below as stepping each by hand would, at once; when they match none of the four it reads **Custom**, and a click from there goes to Original. Nothing of its own is saved (it is read back from the rows), so the sheet's Reset shows Balanced. Original is the original game's look in the modern renderer, Balanced a first start's defaults, High and Ultra steps up for a strong graphics card. The window and monitor rows, Field of View, VSync, Max FPS, 1997 Mode and the rows that are taste or start-up choices are not in it.

| Row | Original | Balanced (the defaults) | High | Ultra |
|---|---|---|---|---|
| Render Scale | 100% | 100% | 150% | 200% |
| Anti-Aliasing | Off | 4x | 4x | 4x |
| Shadow Detail | Low | Low | High | High |
| Terrain Detail | Low | Low | High | High |
| Draw Distance | Original | Far | Far | Far |
| Vegetation | Off | Low | High | High |
| Tyre Dust | Off | On | On | On |

**Resolution.** Graphic Detail's **Resolution** row steps through Desktop (the game's borderless fullscreen at the desktop's size, as it starts) and the common window sizes that fit the screen; a size is a centred window, applied at once with no restart, and is kept for the next start. Alt+Enter still toggles fullscreen. A `--windowed`, `--fullscreen` or `--resolution` on the command line decides that start. Exclusive fullscreen is not offered.

**Field of view.** Graphic Detail's **Field of View** row (Original, 80, 100, 110) sets how wide the main 3D views look, in degrees across a 4:3 view (the original's is 90, and a wider window shows more to the sides at any choice); it applies at once to the outside views and the cockpit's view (the 2D dash's gunsight moves with it, so it stays on the gun line). The binoculars, the mirror, the radar and the cut-scenes keep their own framing.

**Chase HUD.** Play Options' **Chase HUD Position**, **Chase HUD Top Part** and **Chase HUD Bottom Part** (the last three rows of the shell sheet's scrolling list, and on the in-mission Esc menu's Play Options) set where and how big the two rows of 2D instruments drawn over an outside view are: the top row is the radar, the weapon housing and the damage panel, the bottom row the compass, the speedometer, the tacho, the gear strip and the specials. **Original** hangs the top row from the top of the screen, as the original did; **Bottom** brings it down to the bottom edge with the other row, so the road ahead is clear: beside the bottom row when the window is wide enough for one band, else just above it, opened round the car when it would cover it, and on a narrow 4:3 window at full size stacked up the two sides. Each size steps through 1/4, 1/2 and 1/1 of the original's; a row shrinks about the middle of the screen and its own edge of it, so the panels keep their places in it and their gaps shrink with them. Both start as the original drew them: Original, 1/1 and 1/1. The 1997 look draws the instrument frame as the original laid it out — the top row at the top and both rows at 1/1, whatever the rows say — since that frame is the original's own picture; the choices are kept, so the modern look finds them again on the next F12. Only outside views: in the cockpit the dash belongs to the car and is drawn its usual size and place at any choice, and the CB handset stays as it is in either view. Under `[port]` in shell.cfg, `hud_position = "bottom"`, and `hud_top_row` and `hud_bottom_row` keep the denominators (4 or 2; 1/1 is not written). The network HUD's side columns keep clear of the top row, and its chat and CB rows stand above the instruments at the bottom.

**Tyre dust.** In the modern look cars raise dust from loose ground at their tyres: a little when rolling fast, more when the wheels spin, slide or brake, most on dirt and dry washes and none on asphalt or lots, in the ground's own colour. Graphic Detail's **Tyre Dust** row (on its World page, also in the in-mission Esc menu) turns it off, at once; the 1997 look has none either way, as the original.

**Cloud shadows.** In the modern look the clouds in the sky shade the ground, the roads, the plants and the cars under them: a soft, light dimming that drifts across the map with its cloud, sitting under the cloud you can see (with Volumetric clouds every player sees the same ones). Thin veils barely show; thick clouds take a share of the sunlight, never all of it. Graphic Detail's **Cloud Shadows** row (on its World page, also in the in-mission Esc menu) turns them off; the 1997 look has none either way.

**Brush impacts.** In the modern look the scattered plants answer the fighting: rounds into a plant throw leaves and shake it, cars lay the plants they drive through down and they rise again over 15 s, blasts lay them down outward, and fire can set leafy brush smouldering or burning for a few seconds, leaving it scorched. Drawing only, each player's own, online too. `brush_impacts=off` under `[port]` in shell.cfg (or the Developer panel's Settings) turns it off.

### Controls

Controls follow the original's keys, as set in Options > Control Configuration (which edits keys, the mouse
and a pad). Options > Mouse Options (also opened from Control Configuration and the in-mission Esc menu) holds the
mouse's settings: Mouse Camera (the F2 chase view), Mouse Sensitivity, Invert Y Axis, Cockpit Mouse Look, Camera
Return, View Zoom Reset, Mouse In Window, the bindings of the five mouse buttons (the two side buttons
included) and what the wheel does (View Zoom or Cycle Weapon). Chase Crosshair, an aiming mark in the F2 chase view
for keyboard, pad and mouse alike, is in Play Options (the last row of the shell sheet's scrolling list, and the in-mission Esc menu's
Play Options); in a network game it shows only if the host allows it.

**Keyboard Steering Assist** (Play Options, the last row; the in-mission Esc menu's Play Options too; on unless you turn
it off): a held steer key eases the wheels in quickly instead of the original's slow ramp (√(t/3) of full lock by the time
held, full lock after 3 s, which runs wide in sharp turns), keeps a short press inside the tyres' grip and to a sane
cornering force (so corrections do not squeal or twitch; a key held past 0.6 s gets the whole lock), and steers into a
slide by itself, so a car that has stepped out comes back in line with no key held. Off is the original's ramp. The
throttle keys are the original's either way, and a pad is unaffected.

**Smooth Terrain** (Play Options; on by default, off for the original's ground): smoother ground and straight cliffs, and the cars
drive on them. On, the modern look draws the smoothed terrain (a cliff or a bank that runs at a slant or round a curve has a straight or round
outline, no sawtooth, and a face as steep as the original's) and the cars drive and collide on it, cliffs and all, instead of the
original's stepped heightfield. What a car can climb is what it can climb on the original's ground: a wall it cannot climb there it
cannot climb here, and a ramp it climbs there it still climbs (where straightening a wall would change that, the ground about it is
the original's). Roads drive as they did (they are drawn within 4 cm of the original), and the rest of the ground a car drives on
within 35 cm (but within two samples of a wall, whose straightened rim and foot fill the samples' steps). Off, the modern look draws the
classic terrain, which hugs the stepped heightfield the cars drive on. It takes effect from the next mission start, in either look: on,
the 1997 look draws the same smoothed shape the cars drive on, with its own texture, light and roads (off, the original's height grid,
as always), and a network game plays and draws the host's choice (GAME
OPTIONS' SMOOTH TERRAIN, on by default too). A checkpoint or savestate keeps the ground it was made on, and draws it. The map editor
draws the terrain of Play Options' setting, and its playtest plays it. Turned off, it stays off: the settings keep the choice either
way (a settings file from before, which kept it only when on, comes up on).

**Auto Reverse.** Off by default (Play Options' Auto Reverse row, in the shell and the in-mission Esc menu): hold the
brake on a stopped car and it shifts into reverse and backs up; hold accelerate while backing up and it brakes, then
shifts to drive. A pad's triggers work the same. Off, reverse is the original's own key (X) and the brake only brakes.

| Action | Default |
|---|---|
| Drive | W/A/S/D or keypad 8/4/2/6 |
| Shift gears / reverse | `,` and `.` / X |
| Engine on or off / e-brake | I / Z |
| Fire / cycle weapon | Space / Enter |
| Hardpoints / specials | 1-5 / 6-8 |
| Pick targets | T, E, Q, Y |
| Radar / turret view in radar | R / F |
| Map / notepad | M / N |
| Glance, swing the chase camera | arrow keys |
| Zoom | PgUp / PgDn |
| Cockpit / chase / front / close / sides / front quarter / overhead | F1 / F2 / F3 / F6 / F7, F8 / F9 / F10 |
| Toggle in-car and last outside view | V (`--cockpit` starts in the car) |
| Look at target | Insert (keypad 0) |
| Rear-view mirror / outside instruments | `` ` `` / `[` |
| Pause / back to the menu | Pause / Ctrl+Q |
| Screenshot (to the user folder) | Ctrl+P |
| Self-destruct | Ctrl+Del or Ctrl+Alt+X |
| Put the car back on its wheels | U (can be turned off by a network host) |
| Standings (network games) | hold Tab (Control Configuration's Scores (online) row rebinds it) |
| CB radio (network games) | hold C |
| Game menu | Esc |
| 1997 look on or off | F12 |

Shift or Ctrl held cancels a command, as in the original. Port keys: C poetry (in network games, the CB radio's push-to-talk), Ctrl+F3 debug text, Ctrl+F7
Modern Physics, Ctrl+F5 debug fly camera (right mouse looks, WASD/QE fly, Shift for speed), Ctrl+F9 wins the trip
mission on the spot (debug), Ctrl+F2 or Ctrl+` the Developer panel when it is turned on (`developer=true` under `[port]` in shell.cfg; docs/dev-hooks.md). `dev_fps=true` under `[port]` (or the Developer panel's Settings) shows the frame rate in the window's top left corner while playing. `muzzle_reach` under `[port]` (0 to 200, 100 when absent; also the Developer panel's Settings) is how far the modern look's muzzle light reaches: at 100, at night, a shot's flash lights the ground, the cliffs and the cars ahead of the gun, further for a bigger gun, and only a trace by day; `0` is the small pool on the firing car it was before. `lamp_ramp=off` makes the modern look's head, brake and tail lamps switch in one frame, as the original's, instead of warming up and cooling down as 1976's bulbs did; `lamp_halo` (0 to 200, 65) is the glow and glare round a lit lamp in percent of its earlier strength.

**CB voice.** In network games the CB radio sends your voice while you hold the poetry key (C). Sending needs a
microphone, and the game does not open the audio input (so no system asks for microphone access) until you pick one:
CB Microphone, in Audio Control (front end or in a network game), starts on None; choose Default or a device and talk.
With None the key only says, once a session, to choose a microphone. Hearing the other players needs nothing. On macOS the
microphone works from the next start after you pick it (macOS asks for access then).

**Cheats.** The original's words, typed while holding Ctrl+Shift (single player): `getdown` stops the mission script
and sets everyone on you; get killed (or Ctrl+Del) and the mission counts as won 5 s later, the original's level
skip. `flflat`, `frflat`, `blflat` and `brflat` blow one of your tyres. `wiggleburger` turns a double-vision wobble
on or off. `freelance` and `thirdnostril` do nothing, in the original too. None of them marks you as a cheater.

**Game pads.** A pad is the original's joystick 1: the left stick steers, the right trigger accelerates and the
left brakes, the right stick swings the camera (and is a head look in the car), A and RB fire, B cycles, X and Y
target, the D-pad links, reverses and changes target. Start opens the game menu and, in a network game, holding Back (View) shows the standings; bind Start or Back to a
command on the Controller screen and they do only that command instead. The pad also drives every menu
(D-pad or left stick to move, A to click, B and Start to go back); A, B or Start skips a movie, and B or Start a
skippable cut-scene, as Esc does. Everything is rebindable on the Controller
screen (Control Configuration > Calibrate): click an input or its row, or push a stick, pull a trigger or pick one with
the D-pad and press A. A stick's top and bottom on the drawing are its up / down axis, its sides its left / right and its
middle its press, so for example the right stick's up / down can accelerate and brake while the left stick steers.

**Rumble.** A pad's rumble follows the game's own force-feedback effects (Play Options' Force Feedback row). Further down
Play Options' list the Rumble row steps Original (those effects only, the default), Enhanced (and short pulses for a nitrous kick, the handbrake,
gear changes, the starter, each kind of weapon's shot and a light engine growl) and Off; Rumble Strength sets 25 to 150 % on
every level. Both apply when a mission starts.

**Briefings while loading.** A mission's briefing plays while the mission loads (Play Options' Load During Briefing, the
last row of its list; on by default, in both looks): the loading card shows first, then the briefing, and a briefing
watched to its end goes straight into the mission. Skip it before the mission is ready and "PLEASE STAND BY . . ."
shows in the movie's corner until it is, then the mission starts by itself; a briefing that ends first waits on its last
frame the same way. Off, the mission loads behind the card first and the briefing plays after, as in the original.

**Joysticks.** A flight stick, wheel or any other USB device that is not a game pad is found too (it is joystick 1 when
there is no game pad). Out of the box the stick steers sideways and accelerates (forward) or brakes (back), the trigger
fires, buttons 2 to 10 cycle, target, brake, link, map, horn, view and reverse, and the hat looks. Calibrate opens the
Joystick Configuration screen: move an axis or press a button and its row appears and lights, click it to choose what
it does; any axis can be the throttle, the steering or the camera, Invert turns it round, and the dead zone is set there
(a throttle lever or twist is just another axis). See [docs/joystick.md](joystick.md).

Without `--mission` the game plays the intro and opening credits (Esc, Space, Enter or a click skips), then opens
the original front end; Play Options' Skip Intro Movies (off by default) leaves those two out at every start, and only those
(briefings, outros and cut-scenes still play), while `--skip-movies` leaves out every movie. Useful options (after `--` when run through Godot):
`--install DIR`, `--mission a01`, `--drive [car.vcf]`, `--melee`, `--1997`, `--cockpit`, `--windowed` (Godot's, before the `--`).
For unattended runs `--skip-cutscenes` skips a mission's skippable camera scenes as Esc would, and `--mute` turns the sound off.

