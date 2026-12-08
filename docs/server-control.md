# The dedicated server's control channel

i26-server's control channel lets another program on the same machine (a supervisor: a dashboard that starts one server
process per room, a recorder, a spectator page) read the game as it goes and ask for a few things, over the process's own
stdout and stdin. (A program elsewhere that only reads can use the spectator feed on the game's UDP port instead, which
carries the same JSON with the players' addresses cut to a prefix: docs/spectator-feed.md.) Nothing goes over the network and nothing changes for the players: no wire message, snapshot or
simulation rule is touched (protocol and savestate versions are unchanged).

The channel is off unless the server is started with `--control-status` or `--control-status-on-request`: a server run by
hand, or one a supervisor did not ask for, prints nothing new. Off, the server writes, keeps and accepts none of it.

## Turning it on

| How | What happens |
|---|---|
| (nothing), or `--no-control-status` | Never on: `control-status` is answered `@i26-control-status refused`, the commands below are the console's lines (chat) and the server is as without the channel. |
| `--control-status-on-request` | Off until a line `control-status` (exactly that; a leading `/` optional) on stdin turns it on in the game under way, answered `@i26-control-status on`; the reports follow it, the first `@i26-observe` whole. Sent again, it is answered the same and changes nothing. |
| `--control-status` | On from the start (as if the line were the first): what the host keeps for the reports starts with the first round. `control-status` is still answered `on`. |

The channel stays on until the server stops, through the rounds after. Turned on in a game under way
(`NetMeleeServer.StartObserving`, between two ticks), the reports read what the game holds then (the cars, their damage,
the scores, the clock, the damaged scenery, read whole from the world) and count from then on what only the host keeps for
them: a driver's `kills`, `deaths`, hits by zone, chassis hits, shots, distances and the other driving statistics, the
effects and contacts, the overlays' cues, `recentJoins` and `joinSequence` (0 for a player already there, as for a bot), the
console's (`feed`) and the co-op lobby chat's copies, and the CB. A supervisor that starts the server and sends
`control-status` at once, or passes `--control-status`, misses nothing of a round.

## Options

| Option | What it does |
|---|---|
| `--control-status` | The channel on from the start: the reports below, the commands, and what the host keeps for them (`ServerOptions.Observe`; `NetMeleeServer.ObserveCb`). |
| `--control-status-on-request` | The channel there, off until `control-status` on stdin (above). |
| `--no-control-status` | The channel refused (above; the default). Only one of the three. |
| `--observe-incremental` | `@i26-observe` lines leave out what the previous line carried (below, "Deltas"). |
| `--observe-scenery-changes` | Without `--observe-incremental`: the damaged scenery only when it changed. |
| `--no-vehicle-telemetry` | No cars, positions, loadouts or vitals in the reports, and no car in the session listing either (`ServerOptions.VehicleTelemetry`). |

## Lines on stdout

The log stays as it is; each report is one line of its own, a fixed prefix, a space and a JSON value. JSON property names
are camelCase (`System.Text.Json`'s web defaults); a field the server cannot fill is left null or out, never zero: a
reader takes an absent field as "unknown". The C# records that define them are public in `src/I76.Server`
(`Observation.cs`, `ObservationEffects.cs`, `SpectatorFeed.cs`, `Roster.cs`), so a .NET reader can deserialize into them.

### `@i26-control` — the roster, once a second

| Field | What it is |
|---|---|
| `at` | UTC time of the sample. |
| `round` | Rounds played before this one (0 the first; a map change is a new round). |
| `arena` | The arena (a co-op game's mission) as the server builds it. |
| `over` | The round is over (the standings, a co-op game's end). |
| `botTarget` | The bots the melee wants (`--bots-ai`, less those booted); null in co-op. |
| `remainingSeconds` | Seconds left of a melee's time limit; null without one. |
| `extensionAt`, `extensionMinutes` | The last `extend` in this round: when, and by how much (null and 0 without one). |
| `outcome` | A co-op game's `victory`, `failure` or `abandonment`; null while it is played, and in a melee. |
| `lobby` | A co-op lobby is open: `players` are its members, not seats. |
| `recentJoins` | The last 64 arrivals, oldest first: `sequence` (from 1), `name`, `ip`. A round change is not an arrival. |
| `players` | One per seat, then one per bot (below). |

A player: `name`, `car` (the car file; empty without telemetry), `vitals` (`DriverVitals`: speed, gun accuracy, damage by
zone, the loadout, components, axles, weapons with their shots and hits, armour and chassis, the driving statistics,
specials, build ratings; null without telemetry or when its reading failed), `alive` (null without telemetry or in a lobby),
`kills` and `deaths` (the drivers' own tally: a kill of another side's car; a death of the car; a dedicated server counts it from the round's start, for the chat's `/stats`), `bot` (a server bot),
`ready` (a lobby member's mark; true for a seat), `ip` (a seat's or lobby member's connection; the spectator feed has `addressPrefix` instead), `team`, `carSerial`,
`sortOrder` (a race's position, or a CTF flag carrier's: the latest pickup first, negative; null otherwise and in co-op)
and `joinSequence` (the connection's arrival number, 0 for a bot).

### `@i26-observe` — the game as a spectator sees it, ten times a second

Once a second while nobody is playing. An `Observation`: `at`, `round`, `arena`, `lobby`, `over`, `outcome`, `tick`,
`tickSeconds`, `tickMs` (the last tick's cost), `bytesSent`, `bytesReceived`, `resources` (the process's memory and CPU
time), and:

- `cars`: every vehicle in the world (`ObservedCar`): id and generation, name, kind (`human`, `bot`, `mission AI`), model key,
  car file, team, position (world units, double) and rotation (the three rows), speed, rpm, gear, wreck, kills, deaths,
  round trip, armour and chassis (and their maxima), parts, blown tyres, the weapon rack, the animation (wheels, rotor,
  lights, turrets, smoke, tyre marks, flames, lamps), motor sounds, the cockpit's gauges, specials, the event `overlay`
  (nitro and jammer time left, missile warnings and locks, the death, respawn and regeneration with a fall's or rollover's
  cause, an upright reset, a kill, a flag capture, the engine cranking), hit counts by zone, driving statistics, short
  launch segments of its own shots, and the race, team and flag card. Telemetry off: no cars.
- `models`: by model key, the car file's bytes (`config`, base64), its paint and whether it is the wreck.
- `effects` (shots, impacts, explosions with the dying car they came from, sounds) and `contacts` (who hit whom, how):
  the last six seconds, at most 256 each, each with a rising `id`.
- `ordnance` (the rounds and flames in flight, seven numbers each), `tracerLead`, `flightIds`, `finishedFlights`, `drops`
  (mines and slicks), `gates` (a gate's slide), `flagCarriers`.
- `scenery`: the damaged structures, by placement (`Placement.MapIndex`: the index among the mission's placements, the
  line objects' links after them) and what of each is gone (`whole`, `only:NODES`, `except:NODES`, `link`), a thrown one with
  its time and velocity. Null when nothing is damaged.
- `feed`: the in-game console as a seated player's HUD shows it (`HudFeed`'s lines, lifetimes and rate cap): joins, leaves,
  kills, chat, the server's notices, the end's line with both verdicts; a line only one driver sees carries `to`.
- `mission` (co-op): the objectives (a hidden one's text withheld), the outcome and the failure's text, the radio line and
  how far it has played, the lobby (its members and chat), the movie being watched, the mission's shared camera, and the
  screen between scenes.
- `playlistLoading` (a melee that carries on, between rounds), `vehicleTelemetryDisabled`.

#### Deltas (`--observe-incremental`)

stdout is an ordered pipe, so a line may leave out what the previous one already carried. Such a line has `delta`
(`effectsFrom`, `contactsFrom`: the first id the reader keeps from what it had); `models` has only the new keys, `effects`
and `contacts` only the new entries, `scenery` is absent when unchanged and `[]` when nothing is damaged any more. Every
5 s, and after a sample that failed, a whole one goes out. `ObservationPipe.Decode`, fed every line in order, gives the whole
samples back; a reader that missed or could not read a line waits for one without `delta`.

### `@i26-cb` — the CB, as everyone hears it

An array of the CB frames relayed since the last line: `id`, `at`, `slot`, `name`, `seq`, `opus` (the Opus packet, base64,
undecoded). Only the frames everyone may hear (a free-for-all's and co-op's; never a team's), after the host's mutes and
the rate limit.

## Commands on stdin

A line on stdin is still the console's (docs/multiplayer.md); with the channel on it also takes these, a leading `/`
optional. Before `control-status` each is logged as waiting for it, neither answered nor done. `ID` is 32 hexadecimal digits the supervisor chooses; the answer names it, so a reply can be matched to its
request. A command with a malformed `ID` is logged and not answered.

| Command | What it does | Answer |
|---|---|---|
| `playlist-map ID ARENA` | A new round on ARENA now: the drivers connected are carried into it as between rounds (seats, cars, teams; a custom map is offered first), the scores start again, a rotation goes on from it. | `@i26-reset ID ROUND` |
| `playlist-reset-at ID ARENA` | The same. | `@i26-reset ID ROUND` |
| `playlist-reset ID ARENA` | The same, only when ARENA is the arena being played: a restart. | `@i26-reset ID ROUND` |
| `custom-map ID ARENA` | The same, for a melee without rounds (`--once`): the new arena gets what was left of the time limit. | `@i26-reset ID ROUND` |
| `extend ID MINUTES` | 1–15 more minutes of a melee's time limit, said in the chat. The clients' HUD clock still counts to the limit they joined with. | `@i26-command ID ok`, or `@i26-command ID REASON` |

`ROUND` is the new round's number, or −1 when nothing was done: a join is under way (its accept or map offer names the
old arena), the arena could not be built, a restart named another arena, `custom-map` was asked of a melee that carries
on or whose time is up, or a co-op game has players seated (a co-op game changes its mission only in its lobby, or
empty). A round cut short checks its drivers' first inputs: the client restarts its input clock with the new accept, so an
input from the round before, with a tick the new round cannot have reached, is dropped rather than queued.

## Failures

Each report is a boundary of its own (`src/I76.Server/ReportChannel.cs`, shared with the spectator feed; the reports and commands are `tools/I76.Server/ControlChannel.cs`, the roster `src/I76.Server/Roster.cs`): the roster, the observation, the CB, and the
roster's optional readings (a race position, a driver's vitals). An exception thrown while one is collected, serialized or
written drops that sample (or that field: the driver stays, without it); the first is logged with its stack as
`Reporting error [NAME]; retrying on the next sample: ...`, then at most one line a minute per report. The next sample is
tried as usual, and after a lost observation the next one is whole. The boundary holds the reports only: the simulation,
the network, the joins and the commands are outside it, and their failures are the server's own. A seat's kind is read from
its actor (`ISeatActor`), never by casting it to a melee player.

## Tests

`tests/I76.Net.Tests`: `ObservationTests` (the console copy, cars, rounds and flights, scenery, effects, co-op mission
state, nothing kept without the option but a dedicated server's driver tally), `EventOverlayTests` (each overlay against the sim), `ControlChannelTests` (the
driver tally, the co-op outcome, the delta pipe, arrival numbers, the CB copy, map changes and the old round's inputs, the
co-op lobby's mission change, `extend`; a server that says nothing until `control-status` and then streams, a whole
observation first, and takes the commands only after it; `--no-control-status`'s refusal; `--control-status` from the start).
