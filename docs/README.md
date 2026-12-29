# Documentation index

Start with [architecture.md](architecture.md) for how the code is laid out, then
[deviations.md](deviations.md) for every place where this game deliberately differs from the
original. Working on the code: see [../AGENTS.md](../AGENTS.md) and [../CONTRIBUTING.md](../CONTRIBUTING.md);
the rules of the project are in [../CHARTER.md](../CHARTER.md).

## Overview

| Doc | What it is |
|---|---|
| [architecture.md](architecture.md) | Projects, coordinates, time, randomness. |
| [deviations.md](deviations.md) | Intentional differences from the original, with the option that switches each. |
| [dev-hooks.md](dev-hooks.md) | Every `I76_*` environment variable: capture, test and debug hooks. |
| [tick-bench.md](tick-bench.md) | `i76 tick-bench`: the simulation's tick timed headless, and the StateHash check that a speed change leaves the sim alone. |
| [map-editor.md](map-editor.md) | The in-game map editor: terrain brushes, undo, playtest, saving to `addon\`. |
| [map-format-writing.md](map-format-writing.md) | Writing missions and terrain back in the original formats. |
| [mission-scripts.md](mission-scripts.md) | Mission scripts as YAML source: the bytecode, the source form, the names sidecar, the CLI. |

## Behaviour notes

| Doc | What it is |
|---|---|
| [frame-rate.md](frame-rate.md) | The original's frame-coupled rules and the Simulation Rate setting. |
| [modern-physics.md](modern-physics.md) | The optional Modern Physics driving model. |
| [jumps.md](jumps.md) | For players: a car off a ramp, in the air and landing; T05's canyon jump worked through. |
| [multiplayer.md](multiplayer.md) | The network melee: protocol, snapshots, prediction. |
| [spectator-feed.md](spectator-feed.md) | The spectator feed on a game's own UDP port (off unless `--spectator-feed` / shell.cfg `[port] spectator_feed`): who can read it, the cookie handshake, the wire format for readers in any language, the hole punch, `SpectatorFeedClient`. |
| [server-control.md](server-control.md) | i26-server's control channel (off unless `--control-status` or `--control-status-on-request`): the roster, observation and CB reports on stdout, and the commands on stdin, for a supervising program. |
| [savestate.md](savestate.md) | Snapshots of the whole simulation: what they hold, versioning, the completeness guard, restoring. |
| [modern-vegetation.md](modern-vegetation.md) | The modern look's procedural plants: species and their L-systems, placement, drawing, cost. |
| [cloud-shadows.md](cloud-shadows.md) | The modern look's shadows from the sky's own clouds: the projection, the light it takes, what it costs. |
| [compatibility-renderer.md](compatibility-renderer.md) | Running on OpenGL when there is no Vulkan or D3D12: what is lacking and what the game does. |
| [hd-textures.md](hd-textures.md) | Making the HD texture packs (world, cars, cockpit, menus) yourself from your own install: the quick route, the full recipe, the models and their licences, fixing a lettered texture. |
