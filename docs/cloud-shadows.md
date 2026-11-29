# Modern look: shadows from the clouds

The modern look's sky draws the mission's own clouds: by default as a volumetric layer fixed in the world (Graphic
Detail's Clouds: Volumetric, `sky_volumetric.gdshaderinc`), or as the original's flat sheet on a dome over the eye
(Clouds: Flat, and the only kind on the Compatibility renderer). Nothing was under either: the ground, the roads and
every car in a mission were lit by the day's one light setting whatever hung overhead. Now the clouds cast. Each pixel
of the world follows the sun up to the clouds the sky is drawing and loses as much of the sun as the cloud there
stops, so a shade stands under the cloud that hangs over it and the two drift together. It is one texture fetch
from a map of the shade worked out around the eye (Volumetric) or one from the sky's sheet (Flat), no geometry, no
extra light and no shadow map, so it reaches the whole extended terrain and the horizon's ring
without a cascade to pop.

The shade is deliberately soft and light. A cloud layer 1.5 km up is lit around by a bright sky, a thin veil sends
nearly all of its light on down, and a real cloud's shade on a desert is a soft dimming with a penumbra of a few
hundred metres rather than a dark stain; the first version of this, at 0.65 of the sun with the flat sheet's sharp
edges, read as blotches.

| Where | What |
|---|---|
| `game/Shaders/cloud_shadow.gdshaderinc` | the maths: a point's own cloud on either sky, the sky's fill to put back, and the globals carrying both |
| `game/Shaders/cloud_layer.gdshaderinc` | the volumetric layer's placement (where its cover is read for a point, the wind's push, the curved floor's crossing), shared with the sky that draws it |
| `game/Scripts/World/CloudShadow.cs` | the policy: the layer's or the sheet's numbers off the mission's sky material, the wind's drift each frame, the strength by day and night, the softness, the sky's fill, the shine a cloud takes off a hull, the map origin, the look; and the projection again in C# for the tests |
| `game/Scripts/World/CloudShadowMap.cs`, `game/Shaders/cloud_shadow_map.gdshader` | the cloud-shadow map: the volumetric layer's shade worked out once a texel around the eye, in two viewports drawn by turns |
| `game/Scripts/Boot/MainClouds.cs` | hands the layer over when Graphic Detail's Clouds swaps the sky's shader (`ApplyClouds`), and the drift, the eye and the map's place every frame on the sky's own clock (`UpdateClouds`) |
| `game/Shaders/terrain_modern.gdshaderinc` | the ground and its lots (`terrain_lot.gdshader` shares it) |
| `game/Shaders/road.gdshader` | the roads, in its modern branch only |
| `game/Shaders/object.gdshaderinc` | cars and scenery, in the modern branch of its `fragment()`, taking the shine off painted metal with the shade |
| `game/Shaders/vegetation.gdshader` | the plants, their backlight with them |
| `game/Shaders/horizon_terrain.gdshaderinc` | the distant terrain and the chunks past the map, through its own `light()` |
| `game/project.godot` | `[shader_globals]` entries for the globals: a `global uniform` in a shader is not registered by itself, and a push to an unregistered name is dropped |
| `game/Scripts/Boot/Main.cs` | `ApplySkySteps` starts it with the sky, `ApplyGraphics` takes the menu setting, `Rebase` moves the origin, `SetMode1997Steps` turns it off |
| `game/Scripts/Shell/Overlays.cs` | the front end's Graphic Detail: Cloud Shadows (On/Off) |
| `game/Scripts/Ui/EscapeMenu.cs` | the same row on the pad inside a mission, which is its own copy of that list, and Reset's back to it |
| `game/Scripts/Shell/Shell.cs` | the setting on `ShellSettings`, and shell.cfg's `[port] cloud_shadows` behind it |
| `game/Scripts/Shell/Garage3D/GarageAssets.cs` | off in the 3D garage, and back with the mission's globals when it goes |

## Volumetric clouds: where the point's cloud is

The volumetric layer is fixed in the world: its floor is the map's average ground plus 1500 m, curving down with the
Earth's radius (a drop of d²/2R at d from the eye), 450 m deep; its cover is the flat sky's own cloud density laid over
the world (`cover_map`, a repeat every 5 km), pushed about by a coarse noise, sheared 200 m downwind from floor to roof,
and carried by a wind (about 129 m/s on each axis, the dome's own speed overhead) on the mission's sim clock, so every
player sees the same clouds in the same place (docs/deviations.md, Sky). The shade uses the same numbers, read off the
sky's material by `CloudShadow.SetLayer` when `MainClouds.ApplyClouds` swaps the volumetric shader in, and the same
placement: `cloud_layer.gdshaderinc` holds where a point's cover is read, and the sky's `cover_at_uv` and the shade
both call it.

For a point p (game frame, from the eye e) and the sun s (game frame, toward it):

```
h(t)  = e.y + p.y - floor - depth/2 + |p.xz + s.xz t|² / 2R + s.y t   // the way's height over the layer's curved middle
t     = -h(0) / h'(0), then one Newton step for the curve             // where the way up the sun meets the middle
w     = e.xz + p.xz + s.xz t - wind · cloud_time                      // there, in the cloud's own frame
shade = 1 - strength · haze(d) · block(w)                             // d: the eye to that crossing
```

and the block a way through the middle's point w casts:

```
w_k   = w + s.xz · (hf_k - 1/2) · depth / s.y, hf_k = 1/6, 1/2, 5/6     // three looks through the layer
uv_k  = (w_k + wind_dir · shear · hf_k + push) / cover_tile             // as the sky's cover_at_uv reads it
c_k   = smoothstep(0.03, 0.75, cover_map at uv_k)                       // the sky's cover there
τ     = mean_k(-ln(1 - 0.92 c_k)) · s.y^(slant_thin - 1)                // the way's optical depth
block = min(τ / -ln 0.08, 1)
```

`wind · cloud_time` is `i76_cloud_drift`, set with the eye (`i76_cloud_eye`) every frame in `UpdateClouds` from the
clock the sky's `cloud_time` is set from, so a shade cannot lag its cloud and moves at its speed. The push is the
sky's coarse noise taken once, at the layer's middle: it changes over kilometres and the way up the sun crosses the
layer in a few hundred metres.

**The cloud-shadow map.** The block depends on w and the sun alone: the cover moves with the wind as a whole, so in
the cloud's own frame it stands still, and every point under one way through the layer, whatever its height, gets the
same block. So it is worked out once a texel into a map (`cloud_shadow_map.gdshader`, a full-screen rectangle in a
float SubViewport: `CloudShadowMap.cs`) over a square of the cloud's frame around the eye, 2048 texels over 72 km
(35 m a texel), and the world's shaders take `block(w)` from it with one bilinear
fetch (`i76_cloud_map`, its place in `i76_cloud_map_box`). Because the map is in the cloud's frame it never lags the
wind and needs no redrawing as the clouds move; it is drawn again only when the eye's place in that frame has moved
6 km from the map's middle (the rest still reaches 30 km, past which the haze has taken all but 0.5% of a shade), or
when the sun or the layer changed. A redraw goes into the other of two viewports and is shown from the next frame,
and the map's middle is snapped to whole texels, so the texels fall where the last map's did and the shade does not
move. Past the map's edge there is no shade. `I76_CLOUD_MAP=0` reads the block directly in every shader instead (the
A/B: the two captures differ by at most 6/255), and the tests check the map's bilinear read against the direct one
(within 0.01 of the shade) and that a redrawn map reads the same. Flat clouds have no map; their sheet is one fetch
already.

How much a cloud takes is the layer's own: the sky gives each cloud the density that lets through, straight up,
1 − 0.92 of the flat sky's cover (`shape_density`), so the optical depth of the sun's way is the mean of −ln of that
over the three looks, thickened for a slanting sun as the sky thickens a slanting view (`slant_thin`, not 1/sin). What
the ground loses goes with that optical depth rather than with what the cloud stops: a veil scatters most of its light
on down, forward, and only a thick cloud sends much back up, so a wisp (cover 0.15, which the sky draws at 7%) takes
3% of what the thickest does and a veil (cover 0.3) 14%, while the thickest cloud straight up (8% let through,
τ = 2.53) is the whole of the strength. The cloud's lumps and fibres, which the sky adds over the cover, are left out:
they are finer than the shade's soft edge and at ground scale would crawl under a car.

The shade fades with distance as the sky fades its far clouds into the horizon's haze, `haze(d) = exp(-(d / 13 km)²)`
with d the distance from the eye to where the way crosses the layer's middle, and nothing past the 60 km the sky
draws to; the horizon's ring is shaded by the same rule. Where the way never reaches the layer's middle (a point above
it) there is no shade. As the sun drops toward the horizon the strength fades with `smoothstep(0.08, 0.3, sun.y)`, as
it always has: a low sun's shade lands many kilometres from its cloud, past where the sky shows it.

**Clock.** Every sky's clouds (the flat layer, the volumetric layer, the 1997 dome, the distance fog's sky colour) and
the flat shade run on `i76_cloud_time`, the mission's seconds (`MainClouds.UpdateClouds`), not the engine's `TIME`:
a paused mission's clouds and their shade stand still together.

**Softness.** The cover is read at a mip level whose texel is `i76_cloud_soft` metres (20 by default, the finest
allowed; `I76_CLOUD_SOFT`), the map holds it 35 m a texel, and the three looks are sheared about 130 m apart
downwind, so a cloud's edge still comes down on the ground over a band rather than a line. 250 washed the shade out
into a broad dimming no one noticed from a car. `tests/I76.Game.Tests/CloudShadowLayerTests.cs` measures the 5 to 95% width of an edge
through the C# copy, `CloudShadow.LayerShade`, which also holds the placement, the wind, the misses and the limits.

**Strength.** `i76_cloud_shadow` is the share of the sun the thickest cloud takes: 0.5 by day (`I76_CLOUD_SHADOW`),
0.4 of that by night. Because the shade goes with the optical depth, real skies come out well below that: on the four
test scenes the darkest 1% of a scene's shade is 18 to 24% darker than the sun beside it, against 28 to 37% for
the first version's 0.65 on the flat sheet (and 12 to 16% at 0.35, which was too faint to find).

## Flat clouds: the dome over the eye

Flat clouds (and the Compatibility renderer, which has only those) keep the dome projection: `i76_cloud_volumetric` is
off and the point is slid up the sun onto the flat sky's own sheet. The strength is the same, and the softness picks
the sheet's mip level the same way (a texel of the dome's texture is about 6 m at its crown).

`modern_sky` meets the eye's ray with a sphere of `radius` about a centre `drop` below the eye and takes the
intersection's XZ as the sheet's UV: `uv = (xz / radius + 0.5) * 4 + scroll`, in the game frame (the sky mirrors
Godot's Z to get it, and the shadow mirrors it back the same way, four tiles across the sheet). A cloud is a
long way up, so the ground under it is not in the direction the cloud is seen but a little the way the sun is.
The shadow is therefore the same intersection, taken from the ground up the sun instead of from the eye out —
the sheet is a sphere, not a ceiling, and it is the sky's sphere, over the eye:

```
o = p + (0, drop, 0)                                // from the sheet's centre, drop below the eye
c = o·o - radius²                                   // negative where there is a sheet overhead
k = -(o·sun) + sqrt((o·sun)² - c)                   // how far up the sun to the sheet above
uv = (((p + sun * k).xz + anchor.xz) / radius + 0.5) * 4 + TIME * scroll_per_second
```

Outside that sphere — further from the eye than `sqrt(radius² - drop²)`, 2615 m on the mission's numbers — there
is no sheet over the ground at all, and the point takes no shade: its sun comes from open sky, and the clouds
near it are behind the horizon rather than above it.

`sun` is the direction to the sun in Godot's frame, as `i76_light_dir` has it, and `TIME * scroll_per_second`
is the sky's own scroll, so a shadow is under its cloud and moves with it. The sheet's and the dome's numbers
are read off the modern sky's material by `CloudShadow.Configure` rather than written again here, and the
threshold between open sky and cloud is the sky's own: a texel's place on the line from the mission's measured
`sky_ref` to its `cloud_ref` (`SkyColours.Measure`), ramped as the sky ramps its cover, so the shade agrees with
what the flat sky shows instead of with a guess. The crossing
and its fade are also `CloudShadow.SheetHit` and `SheetShows`, which is where
`tests/I76.Game.Tests/CloudShadowSheetTests.cs` can reach them: which ground has a sheet over it, and how much
of that sheet the sky shows, are geometry rather than taste.

The maths used to be a plane at the crown's height instead:

```
k = (600 - p.y) / max(sun.y, 0.15)          // how far up the sun, and how far along the ground
uv = ((p.xz + sun.xz * k) / radius + 0.5) * 4 + TIME * scroll_per_second
```

That is right close under and wrong in two ways away from it, both of which showed up as clouds seeming to
render through distant mountains. A fixed height is a ceiling, so ground higher than 600 m gave a negative `k`
and sampled the sheet on the far side of the sun: a drifting shade crossed high ground backwards. And a plane
has no edge, so the whole map and the 3D horizon's ring were shaded, out to where the sky's clouds are *behind*
the mountains rather than over them — a peak 6 km out carried a shade no cloud in the visible sky accounted for.
The sun's own fade covered neither.

Three things follow. The pattern is anchored to the map, not to the eye: `Rebase` moves the Godot origin under a
long trip, and `i76_cloud_anchor` adds it back — at the UV end only, so a shadow does not slide sideways when it
does while the dome stays where the sky puts it, over the eye. The reach is the dome's: the sky ends 2615 m out,
and the shade is faded out over the last stretch by the same term the sky uses to fade its own clouds into the
horizon (`smoothstep(0, 0.12, elevation)` of the crossing), so the sheet's edge is a fade rather than a circle of
shaded ground with sun outside it, and a low sun — whose crossing runs a long way toward that rim — loses its
shade for the same reason the sky loses its clouds. And the cloud's own detail noise (the sky's erosion and
billow) is left out: at ground scale it would crawl under a moving car,
and one fetch at a mipmap level, which softens as the sheet's texels go sub-pixel, gives edges as soft as a
cloud 600 m up should.

## What it does to the light

Only the sun's direct light goes; the sky's fill stays, or a shade is a black hole. Both are carried by the
albedo, which the engine multiplies into the sun's diffuse lobe, into the ambient and into a metal's own
reflection tint, so the shaders cannot take the first without the second by multiplying there. So they scale the
albedo and add the fill back through `EMISSION`, which the engine adds to the pixel without the albedo:

```
float cloud = i76_cloud_shade(v_cloud_world);            // v_cloud_world: this shader's own world-position varying
EMISSION += i76_cloud_fill_back(cloud, METALLIC) * ALBEDO;   // the sky's fill, which the scale took
ALBEDO *= cloud;                                             // and the sun out with it
```

A `fragment()` is not given where it is — Godot has no world position among a spatial shader's fragment
built-ins — so each of these shaders passes its own `varying vec3` down from `vertex()`, which is also what
lets the plants hand down the swayed position and the horizon ring a position its `light()` could not ask for.

`i76_cloud_fill_back` is the sky's mean colour (`_builder.SkyAverage`, the sheet's own average) times the
environment's ambient energy, which is what the ambient of a sky-lit environment is; a metal is given none,
because the engine gives a metal no ambient at all (`ambient_light *= 1.0 - metallic`). Two things this buys: a
surface already in the sun's shadow map is not darkened twice — the direct term it loses is what the scale takes
and the fill puts back, so the two errors cancel under a bridge or a wing mirror; and a prelit face, whose
albedo is 0 and whose light is all `EMISSION` (the lamps, an illuminated sign), does not change, so a car's
headlamps do not go dim in a cloud's shade.

`horizon_terrain.gdshaderinc` lights itself in its own `light()` and would have its bounced term dimmed by an
albedo change, so it takes the shade where its sun visibility goes in instead, and its bounce fills against a
cloud exactly as it does against a slope.

A car's hull wants one thing more, and it is the reason a hill's shadow tells on a hull and a cloud's at first
did not. The paint is gloss (`CLEARCOAT` 1.0, `SPECULAR` 0.5), so most of what is looked at on a hull is a
reflection, and a reflection is not made of albedo; a shadow map attenuates the light before either lobe is lit,
which is why the hill wins. Godot gives a shader no per-pixel hold on one light's specular — its
`specular_amount` is per light, and a directional light has no projector to cast through — so the hull takes the
shade off its own shine instead:

```
float polish = i76_cloud_polish(cloud);
SPECULAR *= sqrt(polish);   // f0 is quadratic in SPECULAR where the paint has no metal in it
CLEARCOAT *= polish;
```

A share of the shine and not all of it, because the same `f0` that catches the sun catches the sky, and a cloud
overhead is not the sun going out. `i76_cloud_shine` is the share the thickest cloud takes; `I76_CLOUD_SHINE`
overrides it. Measured on a parked car under a map of forced overcast (`I76_CLOUD_SPAN` below, flat clouds, at
the first version's strength of 0.65), the default leaves it 7% less bright and `0.8` leaves it 15% less; past that the car's mirror goes with the sun's glint, and
the mirror is a large part of why a modern car looks painted at all. Only the painted host asks for this: the
terrain and the roads are rough enough to show a shade through the albedo alone, and dimming their mirror would
take the wet-looking sky off a road.

The share is taken on a curve, and the curve is for the view from the driver's seat:

```
float i76_cloud_polish(float shade) { return 1.0 - i76_cloud_shine * sqrt(1.0 - shade); }
```

Behind the wheel the car's own metal is in frame — bonnet, sight post, the offside fender, the mirror's edge — and
the pixels there are mostly the sky's reflection, which a cloud overhead leaves alone. A linear share therefore
let a light cloud take the light out of the desert outside about six times faster than it took the shine off that
metal. The square root leans the share towards the thin end of the sheet: the sun's glint is one direction and the
first wisp is already in it, where the ground integrates the whole dome. Measured from the cockpit at
the first version's 0.65 under the mission's real sky, the bonnet goes 5% and 6% darker instead of 2% and 3%, with the
ground outside at 12% either way; under a sheet thick enough to cover the map the same pair reads 12 to 19% off
the metal against 30% off the ground. And where the sheet is thickest the curve is the straight line — `sqrt(1)`
is 1 — so the overcast look above is what it was, pixel for pixel.

The strength (`i76_cloud_shadow`, how much of the sun a thick cloud takes), the fill and the shine are what the
shaders are given; the policy is all in C#, because the look flips without a sky being rebuilt. `0` in the
1997 look, which has no sun for a cloud to step in front of — its own shadows are the projected faces of
`drop_shadow_1997.gdshader` (docs/deviations.md). By night the strength is 0.4 of the day's, and the fill comes
down with the environment's ambient energy by itself. `I76_CLOUD_SHADOW` and `I76_CLOUD_FILL` override them, and
Graphic Detail's Cloud Shadows row goes through `CloudShadow.SetEnabled`, which is another way of putting the
strength to zero (dev-hooks.md).

## Whether at all

Graphic Detail carries one row for it. **Cloud Shadows** is On by default and takes the whole thing off — the shade,
the fill and the fetches — which is the same thing `I76_CLOUD_SHADOW=0` does and the row a player uses to compare.
It applies where it is stood on, is cancelled by Cancel, restored by Reset, and is held in shell.cfg for the next run
(`[port] cloud_shadows=off`). There is no speed row: the volumetric wind is matched to the original dome's speed
overhead and both skies keep the mission's own drift, which the shade follows.

## Cost

With Volumetric clouds a shaded pixel takes one bilinear fetch from the cloud-shadow map, a closed-form solve of
its way's crossing and one `exp` for the haze; with Flat clouds, one fetch from the sheet; with the row off, nothing.
A redraw of the map (2048² texels, each three cover fetches at a coarse mip and two of the coarse noise) took 0.35 to
0.45 ms of GPU, and happens once every 6 km of the eye's way through the cloud's frame (half a minute at the wind's
speed, standing still) or when the sun changes.

Measured with `tools/frame-profile.sh` on T01 at 1920x1080 (Forward+, volumetric clouds, an integrated GPU shared with
other work, medians of six runs), shadows on against off: 10.32 against 9.99 ms of GPU a frame looking over the plain,
15.48 against 15.18 ms looking down over the map, about 0.3 ms either way, all in the opaque pass. Reading the cover
in every shader instead (`I76_CLOUD_MAP=0`, the way it was before the map) cost 1.5 and 2.3 ms in the same views. A
1024² map is no cheaper to read.

## Seeing it

Nothing here is in the simulation, a snapshot or a save, so the look is checked on captures, as the other shader work
is; the geometry is checked by the tests. `I76_CLOUD_SHADOW=0` against the default is the A/B (in free-camera shots
shell.cfg's rows are not applied, so the variable is the switch). `I76_CLOUD_SHADOW=1 I76_CLOUD_SOFT=20` shows the
shade at full strength and sharp, which is the way to see that it sits under its cloud: a camera at the ground looking
up at the sun sees it behind cloud where the ground around is shaded. A series of frames a few seconds apart
(`I76_SHOT_EVERY`) shows the shade and its clouds moving together. If a shade reads grey, the fill is too low; if a
shaded ground reads milky or its edges glow, too high.

`I76_CLOUD_SPAN=0,0.05` reads the whole flat sheet as cloud and puts the map under an overcast to be examined at
leisure (Flat clouds only), and `I76_CLOUD_SHINE=0` takes the hull's share back out again for the pair. The two are
for captures; neither is a setting a player would want.
