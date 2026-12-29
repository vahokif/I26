# Making the HD texture packs yourself

The modern look can draw the world, car and cockpit textures at four times the original's size (the cockpit and the cars at
eight), and the menus' pictures at four, from packs in your user folder (Graphic Detail's **HD Textures** and **HD Menu Art**
rows; the folders and the order they are read in: `I76_TEX_DIR` in [dev-hooks.md](dev-hooks.md)). No pack ships with I26
and no game art is in this repository: a pack is made on your own machine, from your own install, by AI upscalers and the
scripts in `tools/`. This page says how, in two routes:

- **Quick**: one 4x pack of the world, cars and cockpit, one free model, three commands.
- **The full recipe**: the packs as the project's reference build of 2026.11.23 made them (4x, 8x and the menus; more
  models, two of them non-commercial), from recipes in `tools/hd-recipes/` and one runner, `tools/hd-pack.py`.

**What a pack is, and what you may do with it.** A pack is derived from the art of your own copy of the game, so it is for
your own use with that copy, not for redistribution. Nothing on this page points to a pack to download; every file named
below is one your own build makes. The models are not in the repository either: the tools download each from its author's
page and check it against the SHA-256 in `tools/hd-recipes/models.json`.

## What you need

1. **Interstate '76** (the GOG version, or any install folder with its files). The Nitro Pack only for the menu pack's
   Nitro pages.
2. **The .NET 8 SDK**, for the developer command line that exports the textures (`tools/I76.Cli`, called `i76` below; from
   the repository: `dotnet run --project tools/I76.Cli -- --install DIR COMMAND ...`).
3. **Python 3.10 or newer** and, for the quick route, `pip install torch spandrel numpy pillow etcpak`. On Windows pip's
   `torch` is the CPU-only build: for an NVIDIA card install it first from PyTorch's CUDA index,
   `pip install torch torchvision --index-url https://download.pytorch.org/whl/cu126`. On Linux pip's `torch` has the NVIDIA
   support already. The tools know `cuda` and `cpu` only (no AMD, Intel or Apple GPU).
4. **Disk space**: about 5 GB for the Python packages with the CUDA build of PyTorch (0.7 GB for the CPU build), 136 MB for
   the quick route's model, 40 MB for the export, about 1.4 GB for the 4x pack; the full recipe's 8x masters take about 5 GB
   more in its work folder, and the 8x pack 2.9 GB.
5. **An NVIDIA card** with 4 GB of video memory or more for a run of a couple of hours; without one everything runs on the
   CPU, overnight and then some.

How long the quick route takes, measured on a GTX 1080 Ti (capped at 180 W) and a 4-core CPU, for its 6,509 textures:

| Step | NVIDIA card | CPU only |
| --- | --- | --- |
| Export (`i76 export-textures`) | under a minute | under a minute |
| Upscale (`upscale-textures.py`) | about 1 h 40 min | 15 to 20 hours |
| Lettering (`text-redraws.py`, 113 textures, CPU either way) | about 5 min | about 5 min |

The upscale resumes where it stopped: press Ctrl+C at any time and run the same command again.

## Quick: a 4x pack in three commands

From the repository's folder (`DIR` is the Interstate '76 folder):

```sh
dotnet run --project tools/I76.Cli -- --install DIR export-textures i26-hd-work/export
python tools/upscale-textures.py i26-hd-work/export
python tools/text-redraws.py i26-hd-work/export
```

1. The export writes every texture of the install as an upright PNG (in `t01.act`'s palette: 6,563 of them) and
   `bottom-up.txt`, the textures the game stores bottom row first.
2. The upscale downloads the model **4xTextures_GTAV_rgt-s_dither** by Philip Hofmann (CC-BY-4.0, 136 MB) into
   `~/.cache/i26/models/` the first time, runs it over every texture, colour matches the output back to the original (the
   model shifts broad colours) and writes BC7 `.dds` files with their mipmaps, an `ATTRIBUTION.txt` and a `pack.json`, into
   the game's own folder: `%APPDATA%\I26\tex-world-4x` on Windows, `~/.local/share/I26/tex-world-4x` on Linux,
   `~/Library/Application Support/I26/tex-world-4x` on macOS (`--out DIR` elsewhere). `--only "pp11*,cb_1bd*"` does a few
   textures first, to see that everything works.
3. The lettering sets the smallest painted words again from free fonts (the speedometer's figures, licence plates,
   badges, signs; the specs in `tools/text-redraws/`). The fonts are downloaded at first use (below); the model's own files
   are kept in the pack's `.text-base/`, and `--restore` puts them back.

**Check that it worked.** Start the game in the modern look: Graphic Detail's World page has an **HD Textures** row (it
appears only when a pack is found). The log (`-- --log`) says `HD textures: .../tex-world-4x (N files ...)` at the start
and `HD textures: first 4x upscale served (...)` once a mission draws one. **HD Textures** Off, the 1997 look, or
renaming the folder switches the pack off; deleting the folder removes it.

## The full recipe

The quick route runs one model over everything. The reference build took more steps, each written down in the recipes
`tools/hd-recipes/world-4x.json`, `world-8x.json` and `menu.json` in the order they were run. Nothing in them was painted by
hand: every step is a command or a spec in this repository (coordinates, words and a font, never texels), and the models
are pinned by their SHA-256. What was chosen by eye is which textures a step covers: the name lists in
`tools/hd-recipes/lists/` and the specs.

```sh
python tools/hd-pack.py world-4x --install DIR --work i26-hd-work --out i26-hd-packs
python tools/hd-pack.py all --install DIR --work i26-hd-work --out i26-hd-packs     # the 4x, the 8x and the menu pack
python tools/hd-pack.py world-8x --install DIR --list-steps                          # what a recipe does
python tools/hd-pack.py world-4x --install DIR --dry-run                             # the commands, without running them
```

The runner exports the textures with `i76 export-textures` (or takes `--export DIR`, an export made earlier), downloads any
model it lacks into `--models-dir` (default `~/.cache/i26/models`) and refuses one whose hash differs, makes the 8x masters
on the graphics card (`--device cuda`, the default where torch has it; about 30 minutes on an RTX 5090; `--masters-from DIR`
takes masters made earlier), and writes each pack into its own folder under `--out` (never the game's own folder: copy
`tex-world-4x`, `tex-world-8x` and `tex-menu` into your user folder yourself), with `pack.json` (the recipe, its git
commit, the tools', models' and libraries' versions and the graphics card), `ATTRIBUTION.txt` and `FILES.sha256`. A second
run skips every step whose inputs (the tool, the step, the models, the lists and specs it names, the export) have not
changed.

To change one texture, edit its spec or list and rebuild it alone in a pack built before: `hd-pack.py world-4x --install
DIR --only hb_1bdf1` runs every step that names it, for it only. `python tools/hd-pack.py verify i26-hd-packs/tex-world-4x
--against EARLIER` compares a pack with an earlier build of your own (its folder or a zip of it), file by file (identical,
the same top level, or the decoded pictures' PSNR), by the step that last wrote each.

**What the full recipe needs on top of the quick route's**

- `pip install scipy opencv-python-headless scikit-image potracer resvg-py` (the cells, masks and cut steps, the barn
  doors' inpaint, the menu pack's line art and logo).
- Arial (`arial.ttf`, `arialbd.ttf`, `ariali.ttf`) for the menu pack's lettering: the pages' printed words are set again
  in the original's own face, as the reference build did. Arial is not free to share, so it is never in the repository or
  a pack: the tools take it from Windows' Fonts folder, the Microsoft core fonts on Linux, macOS's own fonts, or a folder
  `I26_ARIAL_DIR` names; without it the lettering step stops and says so.
- The models below. **Two are non-commercial** (CC-BY-NC-SA-4.0): their licences forbid commercial use, and a pack made
  with them is bound by that, for your personal, non-commercial use only (on top of being derived from the game's art,
  which already keeps it to your own use). `pack.json` and `ATTRIBUTION.txt` list every model a pack used.

| Model file | By | Licence | Used for |
| --- | --- | --- | --- |
| `4xTextures_GTAV_rgt-s_dither.pth` | Philip Hofmann | CC-BY-4.0 | everything in the quick route; the masters' first pass; the menu pack's base |
| `2xHDCube_Compact.pth` | Venomalia | CC-BY-4.0 | the masters' second pass (and the seams' and the 8x cockpit's) |
| `4x-UltraSharpV2.safetensors` | Kim2091 | CC-BY-NC-SA-4.0, **non-commercial** | the dash panels, gear strip, compass, mirror |
| `4xHDcube3_500k.pth` | Venomalia | CC-BY-NC-SA-4.0, **non-commercial** | the radar, damage panel, weapon panels, hands, gas pumps |
| `4xHDCube4Compact.pth` | Venomalia | HDcube licence (no rights claimed in outputs) | the notepads |
| `4xHDcube-Alpha.pth` | Venomalia | HDcube licence | the alpha step (dials, needles, reticle) |
| `RealESRGAN_x4plus_anime_6B.pth` | Xintao Wang et al. | BSD-3-Clause | the fire photo inside the mission select page's logo (menu pack) |

Where each comes from is in `tools/hd-recipes/models.json` (the HDcube ones from Venomalia's GitHub releases, UltraSharpV2
from Hugging Face).

**The 4x world pack** (`world-4x`, `--list-steps` for the whole list): the export; the **8x masters** (every texture up to
640 texels through 4xTextures_GTAV, then 2xHDCube_Compact, kept as PNGs, not colour matched); the **base** (each master
colour matched to the original and brought down to 4x); the **cockpit by family** (each family of the cockpit's art through
the model it suits, and the keyed shapes' outlines through the alpha step); **seams** (`i76 tex-seams`: where two textures
meet in the game, a hood against its fender, road pieces, the horizon, each of the 115 in `lists/seams.txt` is upscaled
with its neighbour's texels round it, so the two agree at the edge); **cut-outs** (`i76 key-edge`: the road signs' and
other cut-out scenery's alpha recut by a smooth outline of the original's key, `lists/cutouts.txt`); the **gas pumps**
(their own model, the counter windows the original's texels enlarged); the **damage panel's sprite sheets** a cell at a
time (`i76 cat vpit_1.elt` says where the cells are); the **steering wheel's and arms' frames** recut by their outline;
the **lettering** and the **fixes** (`text-redraws.py`: the specs in `tools/text-redraws/` and `tools/text-redraws/fixes/`);
the cars' **painted two-tone edges and small lamps** (`--paint-masks`, kept by `masks-cars.json`, and `--paint-cut`).

**The 8x pack of the cockpit and the cars** (`world-8x`; `tex-world-8x/`, read over the 4x; 2,579 textures, about 0.5 GB
more video memory): the same masters, the cars (`tools/hd-8x-cars.txt`, from `i76 car-table survey` plus the lit brake
lamps the survey does not reach) and the cockpit's families at 8x, then the cells, frames, lettering and painted edges at
8x. The mission maps (`zmap*`) stay at 4x. About 15 minutes on a GTX 1080 Ti for the model part and half an hour of
packing on 8 cores.

**Reproducibility.** A rebuild is not identical to the byte: the models' output differs in the last bit between graphics
cards and library versions, and BC7 and lossy WebP encode that again. `verify` shows how close a build is (pictures at
45 dB or more against the earlier one count as the same). Lettering specs added since the reference build letter more, so
a rebuild differs on those textures by design.

## The HD menu art (`tex-menu`)

The menus' own pictures at 4x (the pages and forms, the Esc pads, the pop-ups and blueprint sprites, the loading cards and
the mission maps) are a separate pack, `tex-menu/`, made by `tools/menu-pack.py` from the recipe `tools/hd-recipes/menu.json`
(`hd-pack.py menu` runs it with the same options):

```sh
python tools/hd-pack.py menu --install DIR --work i26-hd-work --out i26-hd-packs
# or by hand:
python tools/menu-pack.py export --install DIR i26-hd-work/menu-export
python tools/menu-pack.py build i26-hd-work/menu-export --out i26-hd-work/menu --world-export i26-hd-work/export
```

The export runs `i76 --install DIR menu-export OUT` (the shell's background records, the sprite banks, the Esc pads, the
loading cards, and font record 69's glyph boxes with the install's own Lee face for the circled key marks); the mission
maps also need the world export. Copy the result's `tex-menu` folder into the user folder (`%APPDATA%\I26\tex-menu`).
About 15 minutes with a graphics card.

The steps (`menu-pack.py list-steps`): **base** (the model over every picture, colour matched), **logo-photo**,
**small-text** (the forms' small print from the original by bicubic 4x and an unsharp mask instead of the model's),
**lineart** (the blueprint sprites' 1-texel lines traced into smooth strokes), **lettering** (the pages' and pads' printed
words set again in Arial: `tools/text-redraws/menu/retype/`, and page 16's in `tools/text-redraws/menu/`, where the
controls' names are left off because the game sets them), **rules** (`menu-rules.py`: the forms' ruled lines),
**flat-art** (`flat-art.py`: the title logo as vector art), **fixes** (`tools/text-redraws/menu/fixes/`), **maps**
(`menu-maps.py`) and **finish**. A misspelt or misplaced word is a run in that page's spec; edit it and rebuild that page
alone with `--only shellbg4.webp`. `menu-pack.py verify DIR --against EARLIER` compares a build with an earlier one.

**The Nitro Pack's pages** (`nitro/`): Nitro renumbered and redrew some of the shell database. The recipe's `"nitro"`
section makes the folder the game reads Nitro's own art from:

```sh
python tools/menu-pack.py export --nitro --install NITRO_DIR i26-hd-work/nitro-export
python tools/menu-pack.py build --nitro i26-hd-work/nitro-export --base-export i26-hd-work/menu-export --base-pack i26-hd-work/menu/tex-menu --out i26-hd-work/nitro
```

A Nitro sprite whose picture is one of the base game's is the base pack's finished file under its Nitro name; the rest goes
through the same steps. Copy the result's `tex-menu/nitro` into the menu pack's folder. Control Configuration's page has
no action names in the pack (the game sets them over it); on Nitro, whose page prints RANDOM where the base game's prints
POEM, the game sets Random there.

## Fixing a lettered texture

Each redrawn texture is a spec in `tools/text-redraws/` (coordinates in the original's texels, the words, a free font),
so every pack made from the source letters the same way. `tools/find-lettered-textures.py` finds the lettered textures and
says which the upscale left soft or wrong; `tools/draft-text-redraws.py` drafts their specs in batches, and you read the
words and approve each one on a contact sheet. It writes only into a batch folder, never into a pack.

1. **Queue**: `draft-text-redraws.py queue --survey SURVEY.tsv --classes CLASSES.tsv --out QUEUE.tsv` (SURVEY.tsv from
   `find-lettered-textures.py SRC --out SURVEY.tsv --pack PACK`; CLASSES.tsv your verdict on each hit, SOFT or WRONG, with
   the words as you read them).
2. **Gather**: `draft-text-redraws.py gather QUEUE.tsv SRC --pack PACK --batch BATCH` writes, per texture, the original
   enlarged with its letter rows boxed and numbered beside the pack's.
3. **Read the words** into `BATCH/words.json` (`{"sl155x_1": {"rows": {"0": "SPEED", "1": "LIMIT"}}}`). A row you cannot
   read with confidence stays `"keep"` (the upscale's); never guess a word.
4. **Fit**: `draft-text-redraws.py fit BATCH` chooses each row's face, weight and box against the painted letters, renders
   the spec over a copy of the pack's file and measures it on the original's grid (PASS, or FLAG with the reasons).
5. **Review**: `draft-text-redraws.py sheet BATCH` writes `BATCH/index.html`: the original, the pack and the redraw per
   card. Approve, reject or keep each, and save `decisions.json`.
6. **Accept**: `draft-text-redraws.py accept BATCH decisions.json` copies the approved specs into `tools/text-redraws/`;
   `text-redraws.py SRC --pack PACK --only STEM` letters a pack you have with them, and `python -m unittest
   tools/test_text_redraws.py` checks them.

**The fonts.** The free faces (SIL Open Font License, one Apache 2.0) are not in the repository: `tools/text-redraws/fonts/fonts.json`
pins each one's download (a URL at one commit of its source, and the file's SHA-256). The tools fetch a face the first time
they need it into `I26_FONTS_DIR` (default `~/.cache/i26/fonts`) and check its hash; put the files there yourself to work
offline. A new face follows `tools/text-redraws/fonts/README.md`.

## Notes

- `upscale-textures.py --from OLD_PACK --out NEW_DIR` repacks a pack of 4x PNGs made earlier into the game's `.dds` without
  running a model, colour matching it to your export on the way. `--scale 2` or `3` writes a smaller `tex-world-2x/` or
  `-3x/`.
- On a second machine, copy the pack folders over (made from your install, for your use), or make them again there.
- The tools' tests, no game art and no model needed: `python -m unittest discover -s tools -p "test_*.py"` (with the full
  recipe's packages; the tests that letter download the free fonts, or skip without them). `upscale-textures.py
  --self-check` and `text-redraws.py --self-check` test the colour match and the lettering on made-up pictures.
