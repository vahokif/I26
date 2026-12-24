# Hidden weapons and vehicles, and Nitro's WEAPON RESTRICTIONS

What the game data holds that the shells never offer, the community's old unlock, how the Nitro Pack's
WEAPON RESTRICTIONS checklist worked, and what I26 does with all of it. Read from the shipped front-end DLLs and the Nitro executable, and checked against the data of both installs; the hidden vehicles were driven in I26.

## 1. Where the shells' lists come from

- **Weapons.** The parts catalogue is built by the engine: one entry
  per `.gdf` in the database, typed by the GDFC class (`I76.Sim.Trip.PartsDatabase`). The melee CONFIGURE CHASSIS
  pickers are that catalogue filtered by a **hard-coded list of file-name prefixes** in the shell, compared with
  `_strnicmp` on the entry's file stem (`+0x3b`):
  - the original front end's weapons (types 6, 7, 9, 10, 11) drop `gh45`, `gtktank`, `gtptank`, `tthowitz`
    always, and `gchades`, `tchades`, `gscherub`, `tscherub`, `ggchem`, `gs4get`, `gsball`, `tsball`, `tm125mg`,
    `tm125lmg`, `gfpyro`, `tfpyro` unless the variant's name begins `natk`. Droppers drop `gcal*`, `gsmo*`,
    `gceracer`.
  - the Nitro front end: the same shape with a shorter list. Always out: `gh45`, `gtktank`, `gtptank`,
    `tthowitz`; out unless `natk`: `gchades`, `tchades`, `gscherub`, `tscherub`, `tm125mg`, `tm125lmg`, `gfpyro`,
    `tfpyro`. Droppers drop only `gceracer`. Nitro's own weapons (`ggchem`, `gs4get`, `gsball`, `tsball`,
    `gcaltrop`) are offered.
  - The trip garage has no filter: its inventory is what salvage gives, and the salvage tier tables
    (the same 39 names in both games) are the only gate. They hold
    HADES, Cherub, Pyro-Tomic (and their turrets), EZ Kill and Car-E-Racer at the top tiers (the trip's last
    missions); never the handgun, the tank cannons, the howitzer, or any Nitro-only weapon.
- **Vehicles.** The base game's MAKE / MODEL list is a **hard-coded table** in the original front end (23 models:
  `I76.Game.Shell.MeleeData`). Nitro's comes from a **data file**, `nitcar.def` (37 rows, the shell writes its
  built-in table there on first run; `I76.Formats.Shell.CarTable`). Any other car is reachable only
  through the Phaedra Rattler's variant-name secrets, applied when the variant is saved:

  | variant name | base (the original front end) | Nitro (the Nitro front end) |
  |---|---|---|
  | `knat…` / `natk…` | `vstank.vdf`, `tank1.vtf`, tank tracks, all 8 armour/chassis 1500 (`knat`) or 6000 (`natk`) | the same |
  | `retpocileh…` | `vuchuey.vdf` (a file that ships nowhere), `huey2.vtf`, front 3000 | `vuhuey.vdf`, `huey2.vtf`, front 3000 |
  | `hotair…` | — | `vuballon.vdf`, `balloon1.vtf`, front 3000 |
  | `thetruthishere…` | — | `vxufo.vdf`, `ufo1.vtf`, front 3000 |

  A `natk` variant also opens the second half of the weapon ban list above (the "super tank" of the cheat sites).

## 2. What is in the data and not offered

### Weapons (GDFC display name, class / tier)

| file | name | class/tier | base | Nitro | state |
|---|---|---|---|---|---|
| `gchades` / `tchades` | HADES Cannon / Turret | 2/6, 2/106 | natk | natk | **complete**: model, muzzle flash, `whades.wav`, plates `3hades_can_on`/`3hades_trt_on`, trip salvage tier 7 |
| `gscherub` / `tscherub` | Cherub Msl / Trt | 4/3, 4/103 | natk | natk | **complete** (the mail truck's missile in T17) |
| `gfpyro` / `tfpyro` | Pyro-Tomic / Pyro-Turret | 5/3, 5/103 | natk | natk | **complete** |
| `gceracer` | Car-E-Racer | 6/6 | never | never | **complete** (dropper; trip salvage tier 7) |
| `gtktank` / `gtptank` | Tank Cannon / Police Tank Cannon | 2/15 | never | never | works (the tank's gun), but its cockpit plate is `3empty_on`: the dash reads EMPTY |
| `tthowitz` | Howitzer | 3/103 | never | never | **complete**: the emplacement's gun (`vxhowit1`, `gthowtzg.pak`), `whowitz.wav`, a shell (`xmslb1.xdf`) that lands and bursts; plate EMPTY. On a car's turret mount its shield sits over the roof |
| `tm125mg` / `tm125lmg` | 12.5mm MG / Light m/g "with gunner" | 2/107, 2/108 | (absent) | natk | **complete**: the sandbag emplacements' guns (`vxsndbg1/2`): a gunner figure standing at a gun on a pole (`G1AT*.geo`, `gm125g.pak`), drawn as part of the gun and turning with it (no animation of its own: the Nitro Pack has no gunner code), `wmmgun.wav` / `wlmgun.wav`, bullets; plate EMPTY. The all-weapon shell's "dudes on sticks" |
| `gh45` | 45 Caliber Handgun | 1/0 | never | never | the on-foot pistol (class 1, part type 9), placeholder fields (`mmgun.bmp`, `mmflash.geo`): not a car weapon, left out |

### Vehicles (models with `.vcf`s that no list offers)

| stem | model | base | Nitro | state |
|---|---|---|---|---|
| `vstank` | Tank (Army, Police) | hidden | hidden | **complete** (the `knat` body; drives on its tracks) |
| `vuchuey` | UH-1B Huey (3 variants) | hidden | hidden | **complete**, flies (class 9) |
| `vugcobr` | AH-1 Cobra (2) | hidden | hidden | **complete**, flies |
| `vxktrac` | Tractor "Farmer John" | hidden | hidden | **complete**, drives, unarmed |
| `vxmilk` | Moth tanker truck (3) | hidden | offered | **complete**; base's Milk Truck variant names `gsball.gdf`, which only Nitro has, and is built without it |
| `vsvan` | Skeeter's Van (2) | hidden | offered | **complete** |
| `vubalon` | Hot-air balloon | — | hidden | **complete** (`hotair`), flies, unarmed |
| `vxufo` | UFO "Martian" | — | hidden | **complete** (`thetruthishere`), flies, unarmed |
| `vuphant` | F4D Phantom II | — | hidden | **complete**: flies (helicopter class 9); stock unarmed (no HLOC), but I26 adds four hardpoints so a garage variant can be armed: a side-style gun under each wing (ids 0 left, 1 right) a belly dropper (id 2) and a belly turret mount hanging upside down under the fuselage (id 3, style 1) (`VehiclePatches`, deviations.md). A variant with guns on them loads unarmed in the original |
| `vdillo` | Armadillo | hidden | hidden | **complete** as a joke car: the scenery critter, legs as wheels (`wdilo_1a.wdf`), 337 kg, about a metre long, no hardpoints and no cockpit model. Drives; unarmed |
| `vxhowit`, `vxsndbg`, `*turr` | Howitzer, sandbag MGs, pole turrets | hidden | hidden | stationary emplacements (class 8, no wheels or engine): left out |
| `vppt*`, `vppa`, `vgoonf`, `vcgcourf`, `vstankf`, `vhelif`, `t*`/`s*`/`p*` | trip, scenario and mission cars | — | — | variants of the models above, not models: left out |

Each "complete" vehicle was driven in I26 (`--drive X.vcf` on M01 and N01): models, paint, engine loops and the
flying classes all work. The Armadillo has no interior model, so I26 starts it in the chase
view and F1 / V (cockpit, binoculars) fall back to the chase view; its legs spin as wheels.

## 3. The old "file swap"

The trick the tester remembers was an **"all weapon" `NITSHELL.DLL`**: a patched Nitro shell, dropped over the
original, that listed the banned weapons in CONFIGURE CHASSIS. Lightfoot's *Unofficial Nitro Patch IV* (pre-release
1 February 2018) shipped it and pulled it the day before release: *"Looks like there may be a compatibility issue
with the all weapon NITSHELL.DLL and on-line games. I've updated the patch and removed it from the manifest. Please
restore your original NITSHELL.DLL if you're having problems."* (forums.interstate76.com, topic 1442, 27 Feb 2018;
the archived Patch IV zip has no shell, Patch III's `Nitshell.dll` differs from GOG's only by a 10-byte stack fix). No copy of the patched DLL was found. Since the only filter is the prefix list
(section 1), that is all it can have changed; the weapons themselves were always in `nitro.zfs`.

## 4. Nitro's WEAPON RESTRICTIONS

### The checklist (the Nitro front end)

- **Button**: host form hotspot 5 (31..193, 310..326, not on the join forms). Case 5 of the form
  handler opens a modal: bank 30 sprite 43 (573x430, "WEAPONS RESTRICTIONS / SELECT WEAPONS NOT
  ALLOWED IN GAME", the labels printed on the art) at (34, 25); hotspots `{2: 39..387, 66..382}` the boxes,
  `{8: 400..471, 400..416}` DONE, `{3: 479..550, 400..416}` CANCEL. Edits go to a copy; DONE copies it
  back and rebuilds the list, CANCEL drops it.
- **Rows**: 43 entries of 0x38 bytes: `{group, class, tier, checked, column, row, name[32]}`.
  A box is drawn at popup + (`columnX[column]`, `rowY[row]`): columns = 39, 64, 93, 321, 346, 375
  (header, STD, TRT on each half), rows = 66, 98, 114 … (16 apart, with gaps at 178→210 and 274→290).
  A check is the form font's `x` at (x+1, y−2). The rows: All Weapons (class −1); per group a header
  (tier −1: All Slug Throwers 2, All Arc Launchers 3, All Missile Launchers 4, All Flame Throwers 5, All Droppers 6)
  and one row per offered weapon and turret, keyed by the GDF **(class, tier)**. Ball O'Flame sits under
  flamethrowers but is class 4 (a missile).
- **Clicks**: a box toggles. A header carries its state to the rows after it in its group; a row
  unchecked under a checked header clears the header; any row unchecked clears All Weapons. All Weapons itself does
  not tick the others.
- **The list**: All Weapons checked → count −1. Else, in table order, a checked header adds
  `(class, −1)` and skips the rest of that class; a checked row adds `(class, tier)`. The block (0x198 bytes:
  `strict = 1`, count, up to 50 pairs) is kept in a global.

### How it reaches the game

The host publishes the block as its anet **player data key 3** (key 1 its car, 2 the game,
4 its car's CRC, 5 the session) and hands it to the engine (the engine stores the count and the pairs). A joiner reads key 3 with key 5, shows it on
the join form's session panel ("No Restrictions", "All Weapons", or the names, four rows that scroll), passes it to its own engine, and is copied into the launch block.

### How the Nitro Pack enforces it

The car check parses a `.vcf` with its own chunk table. With the
strict flag set (always, from the host's block) it marks:

| bits | check | handler |
|---|---|---|
| 0..6 | a weapon on hardpoint *n* whose `.gdf` (class, tier) matches a restriction (tier −1 matches the class; count −1 matches every weapon) | WEPN |
| 0x80..0x200 | the same special twice | SPEC |
| 0x400, 0x800 | armour + chassis not exactly the body class's budget, or a zone under 1/32 of it | VCFC |
| 0x1000 | tank tracks or balloon/critter wheels on a car not made for them | VCFC |
| 0x2000 | `gtktank`, `gtptank` or `tthowitz` | WEPN |
| 0x4000 | a second turret | WEPN |
| 0x8000 | a dropper off a dropper mount, a gun on one, a turret off a turret mount | WEPN |

It also folds every `.gdf`, the `.vdf`, `.vtf`, wheels and `compnent.cdf` it read into a CRC. The check runs twice:

1. **On the joiner's own machine, before it joins**: a refusal closes the connection and shows
   the host's restriction list (when only weapon bits are set) or the "illegal vehicle" notice
   (bank 30 sprite 33). The host runs it on its own car too.
2. **On every machine when a player's car arrives**: the car's `.vcf` comes as player data key 0
   and is written to `NVCL\nvclN.vcf`; the receiver checks it against its own restriction list and its own files
   and compares the CRC with the one the player published (key 4). Either failing prints "*** %s has tried to join
   with a hacked vehicle!" and calls `dpDestroyPlayer`. The `-hacks` or `-old` command-line switch
   turns this check off.

### Why hidden weapons slipped through

- **The checklist cannot name them.** Its rows are the stock pickers' (class, tier) pairs; HADES (2/6, 2/106),
  Cherub (4/3, 4/103), Pyro-Tomic (5/3, 5/103), the gunner MGs (2/107, 2/108) and Car-E-Racer (6/6) have none.
  A host who ticked every row still let them in. Only a group header (whole class) or All Weapons covered them; the
  handgun (class 1) only All Weapons.
- **Every check runs on a player's machine, against that machine's files.** The pre-join check is in the joiner's
  own shell and engine; the arrival check is in each peer's engine (a peer's kick needs the host's anet rights to
  stick) and is off for a host started with `-hacks`/`-old`. A patched shell or exe skips them, and the CRC only
  catches data that differs between machines. There is no authoritative check anywhere; that, not the checklist,
  is how "all weapons restricted" games could still see them.
- The tank cannons and the howitzer were always refused online (0x2000), restricted or not; the `natk`/`knat`
  bodies too (their armour is off the class budget).

## 5. What I26 does

- **WEAPON RESTRICTIONS** on the host form (both games: the base game's host form is the Nitro one, drawn by the port). On the Nitro Pack: the original's popup and rows, read from the install's
  the Nitro front end at run time (`RestrictionTable`; no table is copied into the repository), with the original's click
  rules and list (`RestrictionChecklist`). The port adds boxes in the art's empty lines for the complete hidden weapons,
  named from their `.gdf` in the form's font (`HiddenContent.ChecklistRows`): Cherub and Pyro-Tomic (STD, TRT) under
  missiles and flamethrowers, HADES (STD, TRT), the Tank Cannon (both tank guns share its class and tier), the
  Car-E-Racer and the Howitzer (TRT, under arc launchers' group) at the foot of the right half. That fills the art's empty
  lines: the gunner MGs have no box of their own (All Slug Throwers and All Weapons cover them). A group's box ticks them with its own. The list is the original's: All
  Weapons, `(class, −1)`, or `(class, tier)` pairs (`WeaponRestrictions`), kept for the shell's run.
- **Enforced by the server**, the only authority: every joiner's car (an install car asked by name, the car standing in
  for one the server lacks, or a player's own variant after the garage check) is checked against the restrictions
  before the seat is given, by the GDF (class, tier) of the server's own files. A restricted weapon **refuses the join**
  with the weapons named ("Restricted weapons: HADES Cannon"), shown as "Could not join: …" on the joiner's form; nothing
  is stripped. `i26-server --restrict all|slugs|mortars|missiles|flames|droppers|handhelds|<hand-held>|<gdf>|<class>:<tier>|specials|<special>,...` and
  `--host-listen --restrict` do the same without the form.
- **The base game's checklist** (the port's; the original base game has no WEAPON RESTRICTIONS): the same pop-up, drawn by the
  port after the Nitro art (as it is on the Nitro Pack outside its 1997 look), its rows made from the install's own weapons
  (`RestrictionChecklist.FromInstall`): every `.gdf` of the five classes the pickers offer, the complete hidden ones too, one
  line per weapon with its gun's box under STD and its turret's under TRT (a turret is its gun's file with `t` for `g`; the
  Howitzer, which has no gun, a line of its own), named by the `.gdf`, grouped by class under the Nitro table's headers and set
  out on its grid as the Nitro table is: missiles, flamethrowers and droppers down the left half, slug throwers and arc-fire
  launchers down the right (the arc-fire header a few rows lower, as HADES and the Tank Cannon lengthen the slug throwers),
  NO WEAPONS IN GAME on the right's last row. The list it makes, the server's check and the session popup's names are the
  Nitro Pack's.
- **Specials** (the port's; the original's list holds weapons only, docs/deviations.md): the checklist's second page,
  SPECIALS (a button left of DONE; WEAPONS turns back), is the same art with its checklist and "WEAPONS" taken off and
  "SPECIALS" lettered in, a box for each special the garage offers by the garage's name (Radar Jammer, NitrousOxide, Blower,
  X-Aust Brake, Structo Bmpr, Curb Feelers, Mud Flaps, Heated Seats, Cup Holders; the Nitro Pack's Dashboard Mary and Tire
  Covers) and NO SPECIALS IN GAME (`SpecialChecklist`). A joiner's car with a restricted special is refused as one with a
  restricted weapon ("Restricted specials: Radar Jammer"); a bot's loses it (the slot left empty). On the command line a
  special is `jammer`, `nitro`, `blower`, `exhaust`, `bumper`, `curb`, `mudflaps`, `seats`, `cupholders`, `mary`,
  `covers`, the restored cut ones `fuzz`, `pipe`, `hubs` (§6.8), and `specials` is all of them (docs/multiplayer.md). All Weapons does not cover them. The list travels in
  the session answer too (protocol 25, at its end).
- **Joiners** see the restrictions on the join form's game popup ("Restricted: …", by the checklist's names, the specials by the garage's), and JOIN
  checks their car first and says what it must lose, without connecting; the server checks anyway. The list travels in
  the session answer (protocol 12, appended after the locked flag).
- **Hidden Weapons & Cars** (Play Options' first line and a row on both host forms, Off by default): the PARTS CATALOG's cut specials join the specials (§6.8); the complete hidden weapons join the CONFIGURE
  CHASSIS pickers (where the all-weapon shell put them) and the complete hidden models join MAKE / MODEL after the list's
  own (no art of their own; the A.I. drivers never pick them), the Armadillo among them (no weapon lists to fill, no cockpit). In a network game the host's setting decides
  (`i26-server --hidden`; a host form sends its own): with it off the server refuses a car of a model the list does not
  offer, or with a hidden weapon, saying so and what to change ("the Tank is a hidden car and this game has Hidden Weapons
  & Cars off (the host's setting when it started the game): pick a stock car, or the host turns Hidden Wpns & Cars on in
  the host form and hosts again"). An internet game's listing carries the setting (docs/multiplayer.md, the user bytes). The
  incomplete ones (handgun, emplacements, mission cars) are refused either way.
- **The PARTS CATALOG's cut items** the port makes (§6: the Craterizer) come with the same setting, hidden in both games' pickers.
- **Fixed on the way**: I26 used the base game's ban list on Nitro too, hiding Nitro's Chemical Mortar, 4Get-U-Not,
  Ball O'Flame and Caltrops from every car not named `natk`; and the Nitro secrets `hotair` and `thetruthishere` were
  missing. Both now follow the Nitro front end.

Not reproduced: the original's other strict-mode checks (armour budget, double turret, mounts, duplicate specials) are
covered by the server's own garage check of a player's variant (`CarConfigCheck`). The `natk`/`knat`/`retpocileh`/`hotair`/`thetruthishere` bodies, which the original kept off line by their armour, are accepted when the host allows hidden content (a deviation: testers wanted tank and helicopter games), and refused saying so when not; the flag the original raises on an empty
("null") mount under All Weapons (a stale class) is not kept.

## 6. The PARTS CATALOG's cut items (the port's)

The garage's PARTS CATALOG (shell background 4) lists parts whose number reads "Call !": planned and never shipped. Some left
traces in the data (a dash plate, a blueprint drawing, a round kind with code and no weapon, the hand weapons' pictures); none
has a definition, and some left only a name. The port makes eleven of them (eight weapons, three specials): inventions or completions on what survives, not the
original (docs/deviations.md). All of them are offered only with **Hidden Weapons & Cars** (Play Options; in a network game the
host's), like the complete hidden weapons (§5): hidden by both games' stock pickers, offered with the setting, refused by a
server whose host has it off, never picked by the A.I. (no stock car carries them; the debug car skips them) and never given
by salvage.

| item | kind | file | class / tier | made from | its section |
|---|---|---|---|---|---|
| Sawed-Off Shotgun, Ingram 11, M79 Grenade Launcher, Molotov Slingshot | hand-helds (the Hand slot) | built in code (`HandWeapons`) | 1/1 .. 1/4 | the cockpit's .45 | §6.3 |
| Smoke Screen | dropper | `gsmoke.gdf` | 6/1 | the Oil Slick | §6.4 |
| Devolver, Devolver Turret | slug thrower | `gcdevolv.gdf`, `tcdevolv.gdf` | 2/9, 2/109 | the 30mm Cannon | §6.5 |
| Unhappiness Delivery System, its turret | flamethrower | `gfuds.gdf`, `tfuds.gdf` | 5/4, 5/104 | the Napalm Hose | §6.5 |
| Craterizer | dropper | `gcrater.gdf` | 6/7 | the Landmines | §6.6 |
| "Fuzz-Buster" Device, Dobbs Pipe, Spiked Hubs | specials | types 12, 13, 14 (`PartsDatabase`) | — | made in code | §6.8 |

### 6.1 The made definitions

The car weapons' `.gdf` files are made in memory (`I76.Formats.Bwd2.CutWeapons`: one table of file name to builder, its parts
`Smoke`, `Guns` and `Craterizer`), each from a shipped donor of the same kind with the port's numbers written over it. The asset
system serves them under their own names (`AssetVfs`; made the first time they are asked for, and only where the install has
the donor; a file of the name on disk or in the archive comes first), so the parts database, the garage, the pickers, the
restrictions, the server's check, the savestate, the armoury and every client read them as they read the shipped ones. Nothing
is written to an install. `HiddenContent.IsRestored` is the one test for all six files. Each keeps its own round: the Smoke
Screen's cloud is the port's kind 0x20, the Craterizer's bomb the original's unused kind 0x13, the guns fire their donors' (the
Unhappiness Delivery System's puddles are fire drops, kind 0x11). No two of them, and none of them and a shipped weapon, share
a (class, tier).

### 6.2 WEAPON RESTRICTIONS

The art has no line left for them (§5), so:

- **The made car weapons** are on a page of their own, MORE, between the weapons and the specials (the page button steps
  WEAPONS → MORE → SPECIALS), on both games: the same blank art as SPECIALS with "WEAPONS" lettered back (or the drawn pop-up),
  each class under its group's header (`RestrictionChecklist.RestoredRows`): the Devolver (STD, TRT) under slug throwers and the
  Unhappiness Delivery System (STD, TRT) under flamethrowers down the left half, the Smoke Screen and the Craterizer, a box and
  a line each, under droppers down the right. The boxes are one list with the weapons page's, so a header on either page covers
  both, and the server's check is the usual (class, tier) one. The weapons page is as before.
- **The hand-helds** are a group on the SPECIALS page: HAND-HELDS (All Hand-helds, class 1) and a box for each, clicked as a
  group of the weapons page. All Weapons covers them; the .45 is the driver's own and never restricted.
- **On the command line** (`i26-server --restrict`, `--host-listen --restrict`): the files (`gsmoke`, `gcdevolv`, `tcdevolv`,
  `gfuds`, `tfuds`, `gcrater`), the hand-helds (`handhelds`, `sawedoff`, `ingram`, `m79`, `molotov`), or `class:tier`
  (`6:1`, `2:9`, `1:-1` ...); the groups (`droppers` ...) and `all` cover them as they cover the stock weapons.

### 6.3 The hand-held weapons

The PARTS CATALOG lists four hand-held weapons as "Call !": the **Sawed-Off Shotgun**, the **Ingram 11**, the **M79 Grenade
Launcher** and the **Molotov Slingshot**. The game's only hand weapon is the cockpit's .45: glancing out of a side window raises
that arm, and the fire key then fires it at the car abeam (the hardpoints answer only while both arms are down). The engine has a
hand-weapon part type and mount, the blueprint bank 0x3a holds a picture of each of the five (the .45 too, four damage states each,
never drawn), and the manual's garage page has a "Hand" slot, which the CONFIGURE CHASSIS form prints as ".45 CAL" with no picker.
None of the four has a definition, an arm strip or a sound.

What I26 does, with **Hidden Weapons & Cars** on (Play Options; in a network game the host's):

- **The Hand slot.** The 2D CONFIGURE CHASSIS form's Hand row takes the form's arrow and opens a picker (the .45 and the four);
  the pick's picture from bank 0x3a goes on the blueprint by the driver's seat. The 3D garage has a HAND row and page. The trip's
  garage keeps ".45 CAL" (no salvage gives a hand-held).
- **In the variant.** The slot is saved in the variant's `.vcf` as a chunk of the port's own, `HAND` (13 bytes, the weapon's key:
  `hsawoff`, `hingram`, `hm79`, `hmolotov`), before the closing `EXIT`s; a car with the .45 has none, so every stock car and every
  variant saved without a hand-held is the original's file byte for byte. A network game's car carries it to the server and to
  every client with the rest of its file.
- **The weapons** (docs/deviations.md "Cut weapons: hand-helds"): built in code as the .45 is (class 1, the arm's channel as the tier),
  on both arms, unlimited ammunition, aimed by the raised arm's side arc. The Sawed-Off fires a nine-pellet cone once a second,
  the Ingram ten light rounds a second, the M79 lobs a 40 mm grenade (the HE Mortar's round) every two seconds, and the Molotov
  lobs a bottle that bursts into a patch of fire (the Fire-Dropper's drops) where it lands. Sounds are the install's, pitched: the
  30mm cannon's, the .30 cal's, the HE Mortar's, the Fire-Dropper's whoosh with a crunch for the glass.
- **The arms.** The cockpit draws each hand-held in the .45's place in the install's own arm strips (made at load; docs/deviations.md
  "Cut weapons: hand-helds' art").
- **The server checks it.** A joiner's car with a hand-held is refused while the host's Hidden Weapons & Cars is off ("a hidden
  weapon (Molotov Slingshot) and this game has Hidden Weapons & Cars off ..."), and a key no hand-held has is refused always.
- **WEAPON RESTRICTIONS.** The hand-helds are class 1 with their kind as the tier (1 Sawed-Off, 2 Ingram, 3 M79, 4 Molotov; the
  1997 plate table keeps class 1's tiers for hand weapons, and `gh45.gdf` is 1/0), a group on the SPECIALS page (§6.2). A
  restricted one refuses the join ("Restricted weapons: Ingram 11").
- **Network clients** get the driver's handguns as the server does (the car's file decides them on every machine), so the
  glance and the fire key work online with the .45 or a hand-held, the server's shots authoritative.

### 6.4 Smoke Screen (`gsmoke.gdf`)

What survives: the SMOKE SCREEN dash plate (`smokescrn_on` / `smokescrn_off` beside the other droppers' plates, every build),
the blueprint's cloud (shell bank 0x39, `drp02`), the shells' dropper ban `gsmo*`, and the 1997 engine's plate table, which keeps
dropper tier 1 for SMOKE SCREEN. No definition, round, effect or sound.

| | the port's |
|---|---|
| definition | dropper, class 6 tier 1, made from the Oil Slick's `goilslck.gdf`: weight 55, 200 HP, blueprint `drp02`, plates `3smokescrn_on` / `3smokescrn_off`, 10 charges, one cloud a second while held (bursts of one), no damage, no impacts |
| the cloud | a round of the port's ordnance kind 0x20 (`Combat.SmokeKind`), laid under the dropper (the car's back) on the ground cars drive on; a sphere centred 1.5 m over that ground, its radius 2.45 m growing to 7 m in 2 s and thinning to nothing over the last 3 s of its 10 s life; it drifts 1.2 m/s along the one wind the port has (the modern look's breeze; the sim has no wind of its own), up and down the ground under it (`Combat.Smoke.cs`) |
| what it hides | a line from a shooter to a target that passes through a cloud, or starts or ends in one (`Combat.Obscured`). Then a heat-seeker (kind 3) neither picks nor keeps that car (it may pick it again once past the smoke, as it re-acquires any car in its cone); a radar missile (kind 8) lets it go for good, as it lets a jammer go; the 4Get-U-Not's lock-on does not build (in flight it keeps its target, as through a jam); the radar's target list (T, E, Q, prev) skips the car and a selected target is dropped (the scope still shows the dot); an A.I. radar (cars, helicopters, emplacements) holds no target through it, so its turrets fall off; the A.I.'s fire decision fires no guided missile through it and decides the rest at a quarter of its skill and half its accuracy. Mission scripts' sight tests are not touched. All of it is the sim's, the same on every machine; what is drawn never counts |
| online, savestates | the cloud is a round: the snapshot carries it (its age rides in the distance it travelled, which grows at the drift's speed), the savestate stores it; neither format needed a change for it. A client's own drop is drawn at once and handed to the server's, as a slick is |
| sound | `doil.wav` (the oil dropper's hiss) once a cloud |
| look | modern: the damage smoke's billows (its modern shader, pale grey) through the smoke layer, which caps a column's opacity and thins puffs by the cockpit camera; 1997: the damage smoke's sprites (`xwp1`, some `xsg1`), point-sampled at its 0.6 alpha, a few metres wide, puffed per tick across the cloud, faded out 2 to 6 m from the camera so a car in it still sees out (`SmokeScreens`) |

### 6.5 Devolver and Unhappiness Delivery System

Only their names survive. I26 builds them as new weapons in the game's spirit, each with a turret twin, as the catalogue's
footnote promises for flamethrowers and slug throwers.

| file | name | class / tier | donor | damage | rate, burst, delay | ammo | weight | garage art | plate |
|---|---|---|---|---|---|---|---|---|---|
| `gcdevolv` / `tcdevolv` | Devolver / Devolver Turret | 2/9, 2/109 | `gcheavy` / `tcheavy` (30mm), model and muzzles ×1.2 | 130 (ballistic) | 4/s, 6, 3 s | 180 | 175 | the 30mm's (`slg06`) | DEVOLVER, DEVOLVER TRT |
| `gfuds` / `tfuds` | Unhappiness DS / Unhappiness Trt | 5/4, 5/104 | `gfheavy` / `tfheavy` (Napalm Hose), OGEO from `gfirdrop` | 50 a point (fire) | 20/s | 550 | 110 | the Pyro-Tomic's (`flm04`) | U.D.S., U.D.S. TURRET |

Tier 9 for the Devolver: 7 and 8 would put its turret on the Nitro Pack's gunner MGs (2/107, 2/108), and from 10 the 1997 rule
makes a gun a turret. The Unhappiness Delivery System's 4 is free in both games.

- **Devolver.** A revolver cannon: six heavy shells 0.25 s apart (the burst runs on once started, so a tap empties the
  cylinder), then 3 s to reload it; each shell hits as a cannon's (130, between the 25mm's 60 and the 30mm's 150). A fluted
  drum of blued steel is drawn round the gun's breech (`CarNode.AddDrum`), its shot is the 30mm's sample pitched down and the
  cylinder clunks home (the gear lever's sound) when the reload ends. Its plate shows the rounds left in the cylinder only
  through the counter (the plate system has one picture a weapon); `Combat.CylinderRounds` is the count.
- **Unhappiness Delivery System.** Sticky napalm: the heavy stream (the Napalm Hose's frames and sounds, tinted crimson in both
  looks, its hiss pitched down) with at most 12 cross-sections (`Combat.UdsLinks`; the others reach 19). A car the stream (or a
  puddle) touches burns (`Combat.Burns`): 4 s from the last touch at twice the weapon's damage a second on the fire channel,
  at the touch's place on the car, the shooter's difficulty factor in it and the shooter credited; another touch restarts the
  time and keeps the higher rate (burns do not stack). The damage is dealt in whole points as it falls due, so 4 s burn 400 at
  any tick rate. While the stream is out it lays a burning puddle under its end every 0.4 s (within 2.5 m of the ground): a
  fire drop (kind 0x11) with the weapon's ordnance and the Fire-Dropper's ground-fire model, burning 3 s, 5 a tick on what
  stands in it, and setting it burning. A burning car shows the wreck fire's flames, embers and light (modern) or the
  original's xflht1 bursts over its body (1997).
- **Network.** The burning cars go to the clients in the snapshot's tail (protocol 31: car and time left, for the views; the
  damage is the server's); the puddles are rounds (a client takes a round of the Unhappiness Delivery System for a puddle).
  The burns and each stream's puddle clock are in the savestate (format 24).
- **Plates** (`RestoredPlates`; the Craterizer's are lettered by `DymoLettering`, §6.6): lettered at run time in the shipped plates' own Dymo lettering: the EMPTY plate's tape with its
  word taken off, each letter cut from a shipped plate whose words are known, lit and unlit from the lit and unlit plates; the
  V, which no plate has, drawn in the U's stroke and colour.

### 6.6 The Craterizer (`gcrater.gdf`, dropper, class 6 tier 7)

A timed bomb that blows a crater in the ground (the owner's design; the base game's catalogue lists it under DROPPERS, the
Nitro Pack's catalogue drops it). Made from the Landmines (`glandmin.gdf`: their dropper geometry and drop sound), on both
installs and with the 1997 CD's shorter definition (grown to the 1998 struct for the plates).

| | |
|---|---|
| garage | DROPPERS: "Craterizer", 120 kg (the Landmines' 60), 300 HP, 4 bombs, one every 2 s (3 s after each); blueprint the catalogue's seventh dropper drawing (bank 0x39 `drp07`, two linked capsules with blast lines), which no shipped part uses. The port's garage has no prices |
| plate | `craterizer_on`/`_off`, lettered at run time from the shipped plates' Dymo glyphs, lit and unlit, at any sheet scale (`DymoLettering`; no plate of its own in the data) |
| the bomb | round kind 0x13 (the original's unused settling round, start speed 5): dropped behind, it falls, bounces and settles as a mine does but sets nothing off; two linked canisters with a red lamp that blinks faster as its 4 s fuse runs out |
| the blast | 900 at its centre on the explosive channel (×the shooter's difficulty factor offline), less by (1 − d/20 m)² with the distance d to a car's or a structure's collider; each car (not a helicopter) is thrown away and up (up to 11 and 7 m/s) and spun by the side it was caught on. A car's death explosion (`xcarx1.xdf`) drawn bigger, and its sound (`vexplode.wav`). Other bombs within 10 m, and a bomb a round hits or another blast reaches, go off 0.15 s later |
| the crater | 5.5 m to the lip, 1.5 m deep, a 0.35 m rim falling to the ground at 8.25 m: a stamp every ground query of the simulation adds on top of the finished surface (§6.7). None on a drive-on surface (a ramp, a bridge or road deck) or where a drive-on piece's or a building's outline comes within 8.25 m: there the blast leaves its scorch alone. A charred scorch lies over the bowl |

### 6.7 Craters

The ground the simulation stands on (`TerrainGround`: the original's bilinear heightfield, or Smooth Terrain's drawn ground)
keeps a list of crater stamps (`Terrain.Craters`), added after the surface in `Height`, `Normal`, `Query`, `BareHeight` and
`BareNormal`, so the cars, the AI's probes, the rounds, the wall sweep and the physics all meet them; the roads' heights (the
AI's road network, built at the start) leave them out. A crater (a few metres) is smaller than a height sample (5 m), so the
samples are never edited. The profile is a bowl `0.5·s·(3 − s²)` of the way from the floor to the rim's top (s the distance
over the radius, squared), level at the lip, then the rim falling smoothly to nothing; overlapping stamps add up, held between
−2.4 m and +0.5 m. At most 24 are kept a mission; a new one past that takes the oldest one's place. Plain float arithmetic and a
square root: the same bits on every machine. The stamps are in savestates (format 25) and every network client stamps the
server's from the blast's event (docs/multiplayer.md).

Redrawn when one is made or lost (`CraterView`): the terrain chunks under it in both looks (`TerrainNode.RefreshCraters`, off
the main thread: the 1997 grid's cells under the crater drawn as a finer grid on the cell's own triangles, lowered and lit by
the crater's slope; the modern look's levels of detail with the craters on their points, their shading and their morph
targets, never on the drawn ground's shared pages), what reads the drawn ground (`DrawnHeights`, `Drawn1997`: the drop shadows,
the skid marks laid again, the slicks), the plants (none grow in a bowl; those already there are blown out, those on the rim
stand on it) and the modern physics' heightfield (refilled, but at its 5 m cells the crater is only the dip of the samples
inside it). The first crater of a mission costs a few tens of milliseconds on the main thread (its first use), the next a few.

### 6.8 The cut specials: Fuzz-Buster, Dobbs Pipe, Spiked Hubs

The garage's PARTS CATALOG (shell background 4) lists three specials at "Call !", none of which shipped: the **"Fuzz-Buster"
Device**, the **Dobbs Pipe** and **Spiked Hubs** (the Nitro Pack's catalogue drops the last two). Nothing of them is in the data but
the Spiked Hubs' dash plate (`spiked_on` / `spiked_off` in the specials sheet, between Structo Bmpr and Curb Feelers, which the
engine's plate table skips) and no engine code acts on them. I26 builds them behind **Hidden Weapons & Cars**, as special types
of its own after the Nitro Pack's eleven, the same on both games: 12 Fuzz-Buster, 13 Dobbs Pipe, 14 Spiked Hubs
(`PartsDatabase.FuzzBuster` ...).

- **Offered** in both CONFIGURE CHASSIS forms with the setting on, after the install's own specials (the original's form, whose
  SPECIALS pop-up has nine or eleven rows, then lists them on the weapons' scrolling list); never in the trip, whose garage is salvage.
  The 3D garage's notes say what each does. No blueprint art exists for them (nor for Nitro's two). Every special weighs nothing, as in the original.
- **Checked by the server**: a car carrying one is refused with the host's setting off ("hidden specials (Spiked Hubs) and this
  game has Hidden Weapons & Cars off ..."), by the garage check of a player's variant and by the rules for every seat's car
  (`HiddenContent.Check`, `CarConfigCheck`); the joiner's form says so before it connects.
- **Restricted** like the others: rows on the SPECIALS page (after the install's own, down the right half), `i26-server --restrict
  fuzz,pipe,hubs`.
- **The A.I.** never picks them: the stock cars and the opponents carry none.
- **Dash plates**: the Spiked Hubs' is the shipped one. The Fuzz-Buster's ("FUZZ-BUSTER") and the Dobbs Pipe's ("DOBBS PIPE") are
  lettered at run time from the specials sheet the install has (or a pack's upscale of it) in the shipped plates' own Dymo letters:
  a blank tape from BLOWER's plate, each letter's ink cut from a shipped plate (the Z, which none has, is the S mirrored), lit and
  unlit (`PlateLettering`). Nothing is stored.

#### Fuzz-Buster

A radar detector, from the sim's own lock state, deterministic and per car (`Combat.Fuzz`, rebuilt every tick for each car with a
working one): the strongest threat and its bearing, nearest first among equals:

| level | what | the driver |
|---|---|---|
| 3 | a radar-guided round (the radar missile, kind 8, and the Nitro Pack's 4Get-U-Not, 0x14) flying at the car | six beeps a second, the plate flashing 8 times a second |
| 2 | a live car within its radar's 600 m whose radar target the car is and that carries a radar missile or is a police car (its horn is the siren), or a 4Get-U-Not locking on | two beeps a second, the plate flashing 3 times a second |
| 1 | any other car whose radar target the car is | a chirp as it starts, the plate lit |

A jam that drops a radar missile's target silences it, as it does the missile. The radar marks the bearing in red inside its rim,
and shows police cars and radar-armed cars past its range circle, out to 1.25 times the range (750 m, or 125 m on the short range), on
the rim at their bearing: a display only, the radar's contacts and targets stay the original's. The beep is made in code (a 70 ms
two-tone chirp). A network client gets its own car's warning from the server in its own-car block (protocol 32); the UI is the
local driver's alone. A per-frame output, not in a savestate.

#### Dobbs Pipe

A joke, as the Cup Holders: no effect on the game. With it fitted (and whole), the cockpit view shows a briar pipe in the driver's
mouth (`DobbsPipe`): our own model, made in code (a straight billiard: a turned bowl, one straight stem from the bit in the teeth, centred just below the eye, foreshortened up from the view's bottom edge to the bowl, a lit
coal; not the SubGenius artwork), the bowl low in the view and a little right of its centre (the pipe tilted from the centred bit, so its stem
leaves the view right of the 3D dash's gear readout), hanging from the cockpit eye so it turns with every glance and
the free look, on the interior's layer (the mirror leaves it out), drawn shrunk toward the eye (the same picture from it) so that it
lies nearer than the arm raised to the right window, whose frames are a card in the cabin. A faint wisp rises from the bowl: a few slow puffs of the
original's white damage-smoke sprite (`xwp1`), drawing only. The 2D dash (F1's other cockpit mode), the binoculars, the chase and hood views, a script's camera and the
weapon camera do not show it (`OwnCar.PipeShown`). The modern look's bowl is smooth varnished briar with a grain made in code; the
1997 look's is eight-faceted, flat colours with the light baked in.

#### Spiked Hubs

Ben-Hur's chariot: a fluted steel spike stands out from every hub (`SpikedHubs`, made in code, a child of each wheel, so it turns and
steers with it; a flat-coloured face's material in each look), shown while the special is whole. In the car-against-car contact
(`DamageModel.CarContact`), when the other car has working spikes and the contact is a **sideswipe** (`Specials.SideswipeSpeed`: on
the attacker's flank, past half its track, within 0.85 m of a wheel's centre along the car; the cars passing along the attacker's
length at 3 m/s or more, and faster than they close sideways):

- the victim's tyre nearest the contact loses 1.5 hit points a metre a second of that speed (a quarter left blows it, as any tyre),
- its side takes 1 a metre a second as an impact packet (the chassis, no kill roll, as a ram),
- the spikes lose a hit point (10 on an A.I.'s car; the player's parts have four times theirs), and do nothing once worn out.

No rand() is drawn: every machine finds the same damage. A head-on ram, a nudge under 3 m/s, the nose or the tail do nothing extra.
The spikes' wear is the special's own hit points, saved with the car.

## 7. The Christmas extras (the port's)

Santa's sleigh as a car, two weapons, the Present Dropper and the Snowball Cannon (with a turret), and a special, Reindeer Dust, for fun and hidden: with them put away no
list or form names them, and nothing else changes.

**When they are unlocked** (`Christmas.Unlocked`; the game's side is `ChristmasUnlock`):

- by the machine's local date, 20 December to 6 January;
- any other day, by typing `HOHOHO` on the main menu: bells and a note answer, and it lasts until the game is closed;
- on a dedicated server, any day with `i26-server --hohoho`;
- forced for tests and captures: `I76_CHRISTMAS=1` / `0` (the game and `i26-server`), or the game's `--christmas` / `--no-christmas`.

Only the menus and a host's setup look at the date; the simulation is told nothing but which car and weapons are in it.

**Single player** (instant melee) has them by the unlock alone. **A network game** has them only when its host's **Hidden Weapons & Cars** is on as well
(`ServerOptions.ChristmasOut` = `AllowHidden` and `ChristmasUnlocked`; `i26-server --hidden`, which prints a line when `--hohoho` is given without it). Else the server refuses the
sleigh and any car with one of the weapons or the special, bots get none, and no list shows them. A joiner's own date or password never counts in it:

- the session answer says so (after Smooth Terrain: 0 not said, 1 no, 2 yes) and the join accept's last byte (protocol 36): the join form lists them for a highlighted game that has them, and a client's Reconfigure goes by the game it is in; the host form lists them as its own HIDDEN WPNS & CARS row stands;
- each new round asks the host's unlock again (`ServerOptions.AskChristmas`); a player whose car a round no longer has gets the default one;
- after a host migration the game keeps the rule it was started with, whatever the new host's date.

The A.I. is never given them unasked; a host's bot can be (`--bot-car`, the bots' cars pop-up).

**The files** (`I76.Formats.Festive`) are made in memory like the cut weapons' (§6.1) and served by `AssetVfs`, the same bytes on every machine. The weapons and the paint are listed among the
install's names (the parts database reads them there), the car's own files open by name only. The models are drawn by code (`Christmas.Art`, `MadeMesh`: flat-coloured `.geo` meshes, the same in both looks), the sounds synthesised (`Christmas.Sounds`).

| | file | class / tier | made from | what differs |
|---|---|---|---|---|
| Santa's Sleigh | `vsleigh1.vcf`, `vsleigh2.vcf`, `vsleigh.vdf`, `sleigh1.vtf` | — | the Dover Stag pickup | the body, its mounts' places, the horn (sleigh bells) |
| Present Dropper | `gpresent.gdf` | 6/8 | the Landmines | nothing but the looks: 240 damage, 25 presents, one a second |
| Snowball Cannon, Snowball Turret | `gsnowbal.gdf`, `tsnowbal.gdf` | 3/5, 3/105 | the HE Mortar | 20 damage (ballistic, no splash), two a second, 80 balls at 70 m/s falling at 1 g from a level muzzle: some 38 m on the level (the A.I. aims for 36) |

- **The sleigh** drives as the Stag does: its mass, drag, engine, wheels and collision box (5.4 m by 1.9 m by 2.0 m). The wheels are simulated and not drawn (`AssembledModel.Runners`); it stands on its runners.
  The box covers sleigh and reindeer: the model is made to fill it, the box's tall middle part (the Stag's cab) moved back over the sleigh, its low front part the team's. Only antlers, the top of the load and Santa's hat stand over it.
  The driver's view is the sleigh from its seat with the Stag's dash panel and gauges, read from the install as for any car, moved to it, and the team ahead. The reindeer are nodes of their own (`CarNode.Team`): they trot and gallop with the speed,
  and the leader's nose glows (in the modern look it lights what is near). The body has its zones' three damage states and a burnt shell; a wreck has no driver, load or team.
- **A present** is a mine (kind 0xf) in one of six wrappings, picked by the round's network number; it goes off as a mine does, with a burst of coloured paper (`ChristmasFx`).
- **A snowball** is a mortar round (kind 4). A car it hits has no grip for 0.7 s (`Combat.SnowSlip`), by the oil slick's own rule and timer.
- **Reindeer Dust** (special type 15, `PartsDatabase.ReindeerDust`; plate DEER DUST) fits any car and comes on the sleigh. Its key (6, 7 or 8, by its slot) switches it on and off, as often as the
  driver likes: no charge, fuel or time limit, since a flying car is an easy target over open ground and drops from the air when it dies. While it is on (`VehicleFlags.Weightless`) gravity leaves the car alone and
  `VehicleStep.Fly` moves it in place of the road's forces: throttle and brake along the nose, by the car's own engine; steering turns it, 1.25 rad/s at full lock, banked; the **handbrake climbs, and with the brake sinks** (11 m/s); hands off, it holds
  its height and comes to a stop slowly. Every control is one the keyboard and a pad have already. It lifts off by itself to 1.6 m, keeps that much over the ground here and just ahead (so it rides up a hillside), and goes no
  higher than 60 m over it. A knock's spin dies away and the car comes level from any attitude. The ground does it no harm; a structure or another car met in the air hurts as on the road. Off, it falls from where it is, the fall counted from there
  (35 m kills, as ever). It adds no state: the flag is among the flags the snapshots, the prediction and its hash, the savestate and a host migration carry already, height and attitude are the car's own. Modern Physics hands the car over while it flies. The A.I. and
  the bots leave it off. The view trails gold sparks (`ChristmasFx.Dust`) and the reindeer gallop.
- **Falling snow** (`Snowfall`, drawing only): wherever a map's ground is snow, single player's missions and community maps too, by each player's own date or password: in a network game too, whatever its host has on, as it is the picture's alone. The map says so itself:
  WDEF's ground texture is named for its kind (`tp181sw6`: `sw` snow, `sr` snow on rock; `tt08...` is the 8-bit data's snow; `Christmas.IsSnowGround`). Of the shipped maps: I'76's M14 (Jorczak's Peak); the Nitro Pack's
  N05, N24, N40, N64 and P18 (snow) and N02, N14, N31, N44, N46 and P10 (snow on rock). The flakes stand in a box of falling air that repeats through the world, placed by the shader from the eye's place in the
  world, so a car drives through them, a fast one sees them streak, and the floating origin's shifts change nothing; none in the cab, nor within ten metres under a structure's roof. The modern look has 16000 (5000 with Tyre
  Dust, the particles' setting, off), lit by the mission's light and at night by the lamps; the 1997 look 2600 at most, each a hard square of one or two of the original's pixels.
- **Not covered:** a respray changes nothing on the sleigh (it has no textures); the restrictions' checklist has no box for the weapons (All Droppers, All Arc-Fire Launchers and All Weapons cover them, No Specials the special, and `--restrict gpresent,gsnowbal,tsnowbal,dust` names them); the campaign and co-op never offer them.
