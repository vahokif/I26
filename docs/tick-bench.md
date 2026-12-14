# The tick bench: the simulation's tick timed headless

`i76 tick-bench` runs a mission's simulation with no game around it and times every tick, or writes the StateHash after every
tick. It is the instrument for the sim's share of a frame (a tick lands on one frame in two at 20 Hz and 120 fps, and that
frame must hold the whole tick) and the check that a change meant to make the tick cheaper changes nothing the sim computes.

## Running it

`i76 [--install DIR] tick-bench SCENARIO [--rate HZ] [--minutes 5] [--split] [--warm] [--hashes FILE] [--ticks FILE] [--cpu MASK] [--slow-ms 1] [--alloc-types]`
(`tools/I76.Cli/TickBench.cs`; needs `I76_INSTALL` or `--install`).

| Scenario | What runs |
|---|---|
| `t01` ... any mission | the mission from its start, nobody at the wheel, as `i76 run` plays it; ticked on past the mission's end |
| `melee8` | M01 as a network melee of eight bots, the server's session (`MeleeHost`): eight computer cars fighting and respawning |
| `resim` | `melee8`, and every 5 ticks a client's re-simulation burst: 8 predicted ticks (`SimSession.PredictTick`) of one bot's car from a capture, put back after; the burst is timed apart from the tick |

- **Timing.** The whole of `SimSession.Tick`, from the `TickProbe` hook's outermost mark. The report gives the mean, median,
  p95, p99, p99.9 and worst tick, the counts over 1, 3 and 5 ms, and every slow tick (over `--slow-ms`) with what it held: the
  collections and their pause, the methods compiled on the tick's thread (`JitInfo`), the bytes, the cars and rounds.
  `--cpu MASK` pins the process to those logical processors at high priority (hex; 0, the default, leaves it).
- **Allocation** inside the tick only (`GC.GetAllocatedBytesForCurrentThread` at the tick's two marks), and its steady median
  after the first 10 s; the collections that began inside ticks. `--alloc-types` counts the runtime's allocation samples by
  type (on Windows the tick's thread only).
- **`--split`**: each section's own time and bytes a tick (`TickSection`: controls, the AI's order machines, the collision
  pass, the cars' physics substeps, the script, weapons and rounds, damage packets). The marks cost a little: compare split
  runs with split runs.
- **`--warm`** compiles the sim's code before the first tick (`SimWarm`, as the game's `JitWarm` does behind the loading card).
- **`--hashes FILE`** writes the StateHash after every tick and times nothing.

`TickProbe` is a static hook in the sim, null in the game, the server and the tests: each mark is then a load and a test, and
nothing the sim computes depends on it. The sim reads no clock; the bench's timer does.

## Checking that a change leaves the sim alone

Build the bench on the commit before the change (TickProbe.cs, TickBench.cs and SimWarm.cs copied in, with the two marks of
`SimSession.Tick`) and on the change, run the same scenarios with `--hashes` on both, and compare the files: every tick's
StateHash must be equal. For the work below: T01-T17 at 20 Hz, T01, T05 and T06 at 24 and 60 Hz, `melee8` and `resim` at 20, 24
and 60 Hz, 5 minutes each (29 runs, 240,956 ticks): every hash equal.

## What makes the tick cheaper

- **The object pass asks a grid** (`ObjectIndex`) for the objects near each car instead of walking every object of the map for
  every car every tick. `Near` gives the indices, in the list's order, of every object whose bounds meet the car's swept box: a
  superset of what the pass's own first tests let through (an object's XZ circle; a sign's part spheres and their pre-test
  reach), which it then runs as before, so its contacts are the same. Nothing in the loop moves an object's bounds (the
  responses come after it). The grid is built again whenever the list or a placement's bounds change
  (`StaticObject.BoundsChanged`: a collapse, a refresh after a node's death or a gate's slide, a restore). The ground query
  asks the same grid for the structures under a point.
- **The tick's garbage cut**: the cars' wheels from a span on the stack instead of the `Wheels` array a call, the corners
  likewise; the pass's polygon filters out of its loop (a lambda in it made a closure for every object); the weapons' aims in two
  loops instead of a LINQ chain; the next-target timers' keys into a kept list; the script's opcode handler takes its
  prototype names lowered once and no longer makes a closure for every opcode; `SignPlacement` is kept until the node list
  grows.
- **A respawn builds its car from the files the mission's load read** (`CarFiles`): a melee's respawn and regen pad and a
  co-op respawn built the car again inside the tick, reading and unpacking its files (and assembling its cockpit model to see
  which arms hold handguns) from the archive.

Measured on a Ryzen 9 9950X3D pinned to one core, 20 Hz, 5 minutes, three runs each (the medians of the runs):

| Scenario | median tick before | after | p99 before | after | steady garbage a tick before | after | gen0 collections in ticks |
|---|---|---|---|---|---|---|---|
| T01 | 0.144 ms | 0.032 ms | 0.375 ms | 0.073 ms | 194.0 kB | 2.7 kB | 25 -> 0-1 |
| T05 | 0.317 ms | 0.081 ms | 0.754 ms | 0.188 ms | 414.8 kB | 7.8 kB | 53 -> 1 |
| T06 | 0.203 ms | 0.094 ms | 0.532 ms | 0.241 ms | 210.7 kB | 16.3 kB | 27 -> 2-4 |
| melee8 | 0.246 ms | 0.207 ms | 0.647 ms | 0.613 ms | 46.2 kB | 17.4 kB | 11 -> 6-7 |

`TickBudgetTests` holds a settled tick's garbage to a budget (T01, T05, T06) and the grid's answers to the brute force's.

## Not done

- **The first run of a path is the JIT's**: the first tick (30-40 ms above) and the first shot, kill or path search of a
  mission. `--warm` takes most of it away, but the prepared code skips the runtime's profile-guided tier.
- **The rest of the garbage**: the event records the views take (shots, impacts, sounds), LINQ in the AI's target choice, the
  path search's nodes. The melee's AI (its target and avoidance scans) is its largest section.
