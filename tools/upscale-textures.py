#!/usr/bin/env python3
"""Upscale the game's textures on your own machine into the folder I26 reads them from (user://tex-world-4x/; Graphic Detail's
HD Textures row switches them; a --scale 8 pack of the cockpit and the cars, user://tex-world-8x/, is read over the 4x, and a
--scale 2 or 3 pack is tex-world-2x/-3x: docs/dev-hooks.md, I76_TEX_DIR).

    1. Export the install's textures as PNGs (the developer command line, .NET 8 SDK):
           dotnet run --project tools/I76.Cli -- --install DIR export-textures SRC_DIR
    2. Run the model over them (a one-off; hours on a CPU, minutes on a GPU):
           python3 tools/upscale-textures.py SRC_DIR [--out DIR] [--model FILE] [--device cuda|cpu] [--only GLOB]
    Or repack a pack made earlier (4x PNGs) into the game's fast format without running the model again:
           python3 tools/upscale-textures.py SRC_DIR --from OLD_PACK_DIR --out NEW_DIR

Needs Python 3.10+ with numpy and Pillow, torch and spandrel to run the model, and etcpak for the .dds the game loads fastest
(pip install torch spandrel numpy pillow etcpak; on Windows pip's torch is CPU only: for an NVIDIA card first
pip install torch torchvision --index-url https://download.pytorch.org/whl/cu126). docs/hd-textures.md walks through it. The model is 4xTextures_GTAV_rgt-s_dither by Philip Hofmann (Phhofm),
CC-BY-4.0, downloaded once into ~/.cache/i26/models/. Nothing of the game is in this script: it reads what you exported and
writes textures beside a pack.json.

What it writes: world and car textures at --scale times the original's size (4, the model's own, by default), the
cockpit's own art (z*) at the model's 4x, which is drawn near full screen; the cockpit's lettering and frames that are pixel art (--pixel: the weapon and special
labels, the ammunition digits, the mirror's frame) not through the model but smoothed in their own colours (pixel_scale), as
the model recolours thin strokes and leaves stair steps. The model's output (or the --from pack's) is colour matched back to
the original before it is written: the model shifts broad colour and brightness (darker reds, lighter dashboards), so its
blurred picture is brought to the original's blurred picture in Oklab and the model's fine detail kept (--no-colour-match
skips it; the --pixel art keeps its own colours and is not touched). Each as a BC7 .dds with its mipmaps, keyed (alpha 0 or 255) and with colour bled under the key,
in the texture's stored row order (SRC_DIR/bottom-up.txt), so the game sends it to the GPU as it is; a PNG where etcpak is
missing or the size is not a multiple of 4. The output folder is the game's own (Windows %APPDATA%/I26/tex-world-Nx, Linux
~/.local/share/I26/tex-world-Nx, macOS ~/Library/Application Support/I26/tex-world-Nx) unless --out says otherwise; a texture already
there is skipped, so a stopped run resumes. Only the modern look draws these; Graphic Detail's HD Textures row switches them off.

The cockpit by family (--families): the cockpit's art suits different models, so --families runs each family of z* textures
through its own colour model (the table COCKPIT below, or --family-table FILE.json with the same rows) and, for the art
drawn as a keyed shape, the alpha step:
           python3 tools/upscale-textures.py SRC_DIR --families --models-dir DIR [--from 8X_MASTERS] --only "z*" --max-size 640
The family models are not downloaded: put them in --models-dir (default ~/.cache/i26/models); a missing one stops the run and
names its source. A family without a colour model of its own takes the run's colour (--from, else --model). --families
overrides --pixel for the textures it lists. The alpha step (--alpha for every texture, or a family's alpha column): the
game's keyed textures have a binary alpha, so a keyed shape's outline (dial ticks and numerals, needles, the reticle) is
otherwise the alpha enlarged bilinear and cut at one half, stair-stepped whatever the colour model; with it the alpha goes
through 4xHDcube-Alpha (by Venomalia, made for alpha: grey in all three channels, reflect-padded and tiled like the
colour), and the model's output, the three channels averaged, is cut at one half at the written size. Colour is bled
under the new key as always. Models run on tiles (--tile, 128 px by default, the context padded 16 px) and in half
precision on a GPU where the model allows it; --gpu-share F idles F times each tile's time after it, for a GPU shared
with other work. pack.json and ATTRIBUTION.txt name every model used. Lettering painted a few texels high stays soft from any
model: tools/text-redraws.py sets it again from fonts in the finished pack (its --help says how).

Seams (--neighbours FILE): each texture is upscaled on its own, so where two meet in the game (a hood against its fender, a
road texture against the next one down the road, the horizon's panels) or a texture repeats against itself (the ground,
the sky, a wall), the model saw a mirror of the texture at its border instead of what is drawn there, and the two upscales
can disagree at the edge (a line, a colour step). Make the adjacency file from the install, then give it to the run:
           i76 --install DIR tex-seams adjacency.json
           python3 tools/upscale-textures.py SRC_DIR --neighbours adjacency.json [--context 32] [--only "a,b,c"] ...
Every texture that meets a neighbour along one of its borders, or repeats, is then upscaled inside a canvas --context
source texels wider on every side (default 32, past the model's reach): the neighbours' facing texels where the file says
a border meets one (scaled to the texture's density along the edge, turned the way the two meet), its own picture wrapped
along the axes it repeats, mirrored elsewhere as before. The second model (--then), the colour match and the resize to
--scale keep 16 of those texels, and the canvas is cropped to the texture last, so the result is the texture's own size
and place. A seam inside a texture (two UV islands meeting away from its border) is the model's to keep and is not
changed. --then MODEL runs a second model over the run's own colour model's output: the reference build's world and car
textures are 4xTextures_GTAV then 2xHDCube_Compact.pth (--then 2xHDCube_Compact.pth, from --models-dir), the 8x
brought down to --scale. tools/test_upscale_context.py tests the padding, the crop and the plan.

Sprite sheets (--cells LAYOUT): the cockpit stamps its live panels from sheets of sprites packed edge to edge (the damage panel's
lights, five states of each part, a texel apart or none). A model run over the whole sheet reaches across each cell's border:
the front armour's chevron, which touches its cell's top, came out with its point spilling into the cell above and the next
state's point showing under it. With the install's cockpit layout (`i76 --install DIR cat vpit_1.elt > vpit_1.elt`) every sheet it names
is upscaled whole and then each cell again on its own and put back at its place:
           python3 tools/upscale-textures.py SRC_DIR --families --cells vpit_1.elt --only "zsye,zsye320" ...
A cell on its own is set in the picture that surrounds it in the game: the panel's art (the layout's dst texture, from SRC_DIR)
round the anchor the cell is stamped at, CELL_CONTEXT texels each way, the cell's keyed texels showing it as the stamp does.
Mirrored at its own border instead (the first cut), a chevron touching its cell's top met its own reflection and the model
drew a shadow line over its arms and a crossed point; the thin side and bottom bars met theirs and came out mottled at their
ends. A cell no anchor is found for is set in its own border's colour. Two things remained on the dash after that: the sheet
packs a part's states edge to edge and the apex outline of each front armour chevron falls in the cell above, so every state
carried a dark line under its chevron (a texel of the outline colour in the original, a blob at 8x); and the model's olive round
a bracket differed from the panel's by a few levels, a lighter rectangle the cell's size. So a neighbour's art packed into a
cell's border (a run that differs from the panel under it, lies wholly in the outermost row or column, touches nothing else of
the cell's and goes on across the border) shows the panel instead, and every texel of a cell that the stamp leaves looking like
the panel (the panel's own colour under it, keyed, or such a neighbour's art) is the panel's own upscale from the pack (--out,
then --panels, then the user folder's pack of the scale): the lit shape is all the stamp changes. The damage sheet's art sits a
row above each label (the chevron's point, the plates' top edges), and the original draws its cells a row up (drawn_rect,
ROWS_UP): those rectangles are the cells cut, the whole chevron with its point in one tile.

Cut-out edges (--recut FIELDS): a keyed texture's alpha enlarged by any model follows the original's stair steps and the
model's lumps, and the model blurs the art's outermost texels into the colour bled round it (a light fringe on a dark-edged
road sign). --recut gives the pack's keyed textures a smooth outline of the original's key (KeyEdge.Field) as their alpha,
so every path that reads the alpha agrees with it:
           i76 --install DIR key-edge FIELDS 4 NAME...       (the outline as a field at 4 texels a pixel, stored row order)
           python3 tools/upscale-textures.py SRC_DIR --recut FIELDS [--out PACK] [--only ...]
Each texture of --out with a field is rewritten in place: its alpha the field cut at half, the band within --recut-edge
original texels of the cut (default 0.9) faded to the original's own colours smoothly enlarged (pixel_scale), and the colour
bled under the new key. The file it replaces is moved to PACK/.recut-prev/ first (kept once: a second run keeps the first's).

Painted edges and small details (--paint-masks, --paint-cut): a model follows a hard painted edge between two flat paints (a
cruiser's white door on its black body) as a wobble a texel or two wide, and turns a lamp or a badge a few texels across into a
blob with a dark rim. --paint-masks writes, for each texture, the two-tone mask (the lighter of the two commonest flat colours'
regions, small holes filled) as MASKS/STEM.pgm and the small saturated details (up to --detail-size texels each) as
MASKS/STEM.detail.pgm, in the stored row order; `i76 key-edge FIELDS N --masks MASKS STEM STEM.detail ...` makes their smooth
outlines as it does a key's; --paint-cut FIELDS then rewrites each texture of --out: along the two-tone outline, the band within
--recut-edge original texels of it takes each side's own colour (bled from that side's interior), so the painted edge is the
smooth outline and the model's wobble is gone; inside a detail's outline the original's texels smoothly enlarged (pixel_scale)
take the model's place, with the same band outside it. The files replaced are kept in PACK/.recut-prev/ as --recut keeps them:
           python3 tools/upscale-textures.py SRC_DIR --paint-masks MASKS [--only ...]
           i76 --install DIR key-edge FIELDS 8 --masks MASKS STEM...
           python3 tools/upscale-textures.py SRC_DIR --paint-cut FIELDS --out PACK --scale 8 [--only ...]
"""
import argparse, fnmatch, json, os, sys, time, struct, urllib.request
from shutil import which as shutil_which
import numpy as np
from PIL import Image
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import dds_mips

MODEL = "4xTextures_GTAV_rgt-s_dither"
MODEL_URL = f"https://github.com/Phhofm/models/releases/download/{MODEL}/{MODEL}.pth"
ATTRIBUTION = f"{MODEL} by Philip Hofmann (Phhofm), CC-BY-4.0, https://openmodeldb.info/models/4x-Textures-GTAV-rgt-s-dither"
PAD = 16   # reflect padding, against ringing at the edges
ALPHA_MODEL = "4xHDcube-Alpha.pth"
# model file -> (name, author, licence, source); NC = non-commercial: such a pack is for your own use
MODELS = {
    MODEL + ".pth": (MODEL, "Philip Hofmann (Phhofm)", "CC-BY-4.0", "https://openmodeldb.info/models/4x-Textures-GTAV-rgt-s-dither"),
    "4xHDcube3_500k.pth": ("4xHDcube3_500k", "Venomalia", "CC-BY-NC-SA-4.0 (non-commercial)", "https://github.com/Venomalia/HDcube/releases/download/3.0/4xHDcube3_500k.pth"),
    "4x-UltraSharpV2.safetensors": ("4x-UltraSharpV2", "Kim2091", "CC-BY-NC-SA-4.0 (non-commercial)", "https://huggingface.co/Kim2091/UltraSharpV2/resolve/main/4x-UltraSharpV2.safetensors"),
    "4xHDCube4Compact.pth": ("4xHDcube4Compact", "Venomalia", "HDcube licence (the author claims no rights in outputs)", "https://github.com/Venomalia/HDcube/releases/download/4.0/4xHDcube4Compact.zip"),
    "2xHDCube_Compact.pth": ("2xHDCube_Compact", "Venomalia", "CC-BY-4.0", "https://github.com/Venomalia/HDcube/releases/download/Compact/2xHDCube_Compact.pth"),
    ALPHA_MODEL: ("4xHDcube-Alpha", "Venomalia", "HDcube licence (the author claims no rights in outputs)", "https://github.com/Venomalia/HDcube/releases/download/4.0/4xHDcube4Compact.zip (Alpha folder)"),
}
# The cockpit's families: (family, name globs, colour model file or None = the run's colour (--from, else --model), alpha step)
COCKPIT = [
    ("radar", "zradf*,zradb*,zradmask", "4xHDcube3_500k.pth", False),
    ("panels", "zdash*", "4x-UltraSharpV2.safetensors", False),
    ("gauges", "zspeedo*,ztach*", None, True),
    ("needles", "zneedle*", None, True),
    ("gear", "zgear*", "4x-UltraSharpV2.safetensors", False),
    ("compass", "zcm_*,zcme*", "4x-UltraSharpV2.safetensors", False),
    ("damage", "zsy_*,zsye*", "4xHDcube3_500k.pth", False),
    ("weapons", "zwpe*,zbk_*,zbks_*,zdde*,zdse*,zdue*,zsle*,zrge*,ztge*,zbar_*", "4xHDcube3_500k.pth", False),
    ("mirror", "zmiri*,zmiro*", "4x-UltraSharpV2.safetensors", False),
    ("notepad", "znpd*,zhpd*,zcbh*", "4xHDCube4Compact.pth", False),
    ("hands", "zswls*,zhl45*,zhr45*,zsl45*,zsr45*", "4xHDcube3_500k.pth", False),
    ("misc", "zretc*,ztarg*,zteam,zbinc", None, True),
    ("pumps", "fg_1pmf1,fg_1pml1,fg_1pmr1,fg_1pmt1,fs_1pmf1,fp_1pmf1,fn_1pmf1", "4xHDcube3_500k.pth", False),   # the gas pumps (not the cockpit's)
]

def user_dir(scale=2):
    if sys.platform == "win32": return os.path.join(os.environ.get("APPDATA", ""), "I26", f"tex-world-{scale}x")
    if sys.platform == "darwin": return os.path.expanduser(f"~/Library/Application Support/I26/tex-world-{scale}x")
    return os.path.join(os.environ.get("XDG_DATA_HOME", os.path.expanduser("~/.local/share")), "I26", f"tex-world-{scale}x")

PINS = os.path.join(os.path.dirname(os.path.abspath(__file__)), "hd-recipes", "models.json")
_checked = {}

def check_model(path, name=None):
    """A model file named in tools/hd-recipes/models.json must have the SHA-256 written there (a pack.json names the model by
    its file, so another file of the same name would be credited wrongly): exits naming both hashes otherwise. Each file is
    hashed once a run; a file not listed is not checked."""
    import hashlib
    name = name or os.path.basename(path)
    if path in _checked or not os.path.exists(PINS): return
    with open(PINS, encoding="utf-8") as f: pin = json.load(f)["models"].get(name)
    if pin:
        h = hashlib.sha256()
        with open(path, "rb") as f:
            for b in iter(lambda: f.read(1 << 22), b""): h.update(b)
        if h.hexdigest() != pin["sha256"]:
            sys.exit(f"\nmodel {path}: SHA-256 {h.hexdigest()}, but tools/hd-recipes/models.json pins {pin['sha256']} for {name}"
                     f" ({pin['url']}): download it again")
    _checked[path] = True

def model_file(path):
    if path: return path
    cache = os.path.join(os.path.expanduser("~/.cache"), "i26", "models")
    os.makedirs(cache, exist_ok=True)
    p = os.path.join(cache, MODEL + ".pth")
    if not os.path.exists(p):
        print(f"downloading {MODEL_URL}")
        urllib.request.urlretrieve(MODEL_URL, p + ".part"); check_model(p + ".part", MODEL + ".pth"); os.replace(p + ".part", p)
    return p

def bleed(rgb, alpha, passes=8):
    """Give transparent (colour-keyed) texels the colour of their opaque neighbours, so the model and the mipmaps never see the key.
    Each pass gives the keyed texels next to a coloured one the mean of their coloured 8-neighbours (the edge repeated past the
    border); only those texels are summed, in the same order as a whole-picture pass, so the result is the same to the bit and an
    8x picture's 64 passes take a second, not half a minute."""
    rgb = rgb.astype(np.float32); m = alpha > 0
    H, W = m.shape
    offs = ((-1, -1), (-1, 0), (-1, 1), (0, -1), (0, 0), (0, 1), (1, -1), (1, 0), (1, 1))
    for _ in range(passes):
        if m.all() or not m.any(): break
        mp = np.pad(m, 1, mode="edge"); near = np.zeros_like(m)
        for dy, dx in offs: near |= mp[1 + dy:1 + dy + H, 1 + dx:1 + dx + W]
        ys, xs = np.nonzero(near & ~m)
        if len(ys) == 0: break
        acc = np.zeros((len(ys), 3), np.float32); cnt = np.zeros(len(ys), np.float32)
        for dy, dx in offs:
            ny, nx = np.clip(ys + dy, 0, H - 1), np.clip(xs + dx, 0, W - 1)
            k = m[ny, nx]
            acc += rgb[ny, nx] * k[:, None]; cnt += k
        rgb[ys, xs] = acc / cnt[:, None]; m[ys, xs] = True
    return rgb

def bleed_slow(rgb, alpha, passes=8):
    """The whole-picture form of bleed (the reference its test compares with)."""
    rgb = rgb.astype(np.float32); m = alpha > 0
    for _ in range(passes):
        if m.all() or not m.any(): break
        pad = np.pad(rgb, ((1, 1), (1, 1), (0, 0)), mode="edge"); mp = np.pad(m, 1, mode="edge")
        acc = np.zeros_like(rgb); cnt = np.zeros(m.shape, np.float32)
        for dy in (-1, 0, 1):
            for dx in (-1, 0, 1):
                sh = pad[1 + dy:1 + dy + rgb.shape[0], 1 + dx:1 + dx + rgb.shape[1]]
                sm = mp[1 + dy:1 + dy + m.shape[0], 1 + dx:1 + dx + m.shape[1]]
                acc += sh * sm[..., None]; cnt += sm
        fill = (~m) & (cnt > 0)
        rgb[fill] = acc[fill] / cnt[fill][..., None]; m = m | fill
    return rgb

CONTEXT = 32    # --context: source texels of neighbour (or wrapped) picture round a texture the model sees, cropped off after
CONTEXT_LATE = 16  # the context kept for the second model (--then), the colour match and the resize, cropped off last
NEIGHBOURS = {}    # --neighbours: stem -> its plan (neighbour_plan)
CELLS = {}         # --cells: sheet stem -> its sprite cells [(x, y, w, h), ...] in the original's texels, upright
PLACES = {}        # --cells: sheet stem -> {cell: (panel stem, x, y)}, where the cockpit stamps the cell (layout_places)
CELL_CONTEXT = 12  # the panel's texels round a cell the model sees (by_cells), cropped off after

ROWS_UP = {"zsye"}  # sheets whose cells' art sits a row above their labels, as the original draws them

def drawn_rect(sheet, x, y, w, h):
    """A cell's rectangle as the original draws it: the damage sheet's art sits a row above each label (the front chevron's point,
    the plates' top edges) and the label's last row is the next state's first, so each of its cells is a row up (a cell at the
    sheet's top row as labelled), and its anchor a row up with it; every other sheet as labelled. The cells are cut so, each
    with its whole art; a game that draws them as labelled shows the next state's first row under each, as it does the original's."""
    return (x, y - 1, w, h) if sheet in ROWS_UP and y > 0 else (x, y, w, h)

def layout_places(text):
    """Where a layout's sprite cells are stamped: by sheet, each cell to the dst texture and anchor of the label whose name
    is the cell's without its state suffix (`farm_off` at `farm`), or ends with it (the one `tire` cell at `rrtire`, `rltire`,
    ...: the first anchor named); the low-resolution set (`3farm_off`) likewise among the `3` anchors. A cell named twice
    takes its first name's anchor; a cell with no anchor is left out."""
    anchors, cells, cur, src = {}, {}, None, False
    for line in text.splitlines():
        f = line.split()
        if len(f) >= 2 and f[0] in ("src", "dst"):
            cur, src = os.path.splitext(f[1])[0].lower(), f[0] == "src"
        elif cur and len(f) >= 6 and f[0] == "label":
            try: x, y, w, h = (int(v) for v in f[2:6])
            except ValueError: continue
            name = f[1].lower()
            if not src: anchors.setdefault(name, (cur, x, y))
            elif w > 0 and h > 0: cells.setdefault(cur, {}).setdefault((x, y, w, h), name)
    places = {}
    for sheet, named in cells.items():
        for cell, name in named.items():
            base = name.rsplit("_", 1)[0] if "_" in name else name
            low = base.startswith("3")
            stem = base[1:] if low else base
            found = anchors.get(base)
            if found is None:
                for a, at in anchors.items():
                    if a.startswith("3") == low and a.endswith(stem): found = at; break
            if found is not None:
                drawn = drawn_rect(sheet, *cell)
                places.setdefault(sheet, {})[drawn] = (found[0], found[1], found[2] - (cell[1] - drawn[1]))
    return places

def layout_cells(text):
    """A cockpit layout's (.elt) sprite cells by sheet: each `src NAME.map` section's labels with a size (`label name x y w h`,
    w and h over 0; the dst sections' anchors have none), rows counted from the picture's top as shown, duplicates once; each
    as the game draws it (drawn_rect)."""
    cells, cur = {}, None
    for line in text.splitlines():
        f = line.split()
        if len(f) >= 2 and f[0] in ("src", "dst"):
            cur = os.path.splitext(f[1])[0].lower() if f[0] == "src" else None
        elif cur and len(f) >= 6 and f[0] == "label":
            try: x, y, w, h = (int(v) for v in f[2:6])
            except ValueError: continue
            r = drawn_rect(cur, x, y, w, h)
            if w > 0 and h > 0 and r not in cells.setdefault(cur, []): cells[cur].append(r)
    return cells

def cell_canvas(cell, around, m=CELL_CONTEXT):
    """A cell set in what surrounds it in the game, m texels each way: `around`, the panel's RGBA where the cell is stamped
    (its (h + 2m) x (w + 2m) texels round the place, or None: a flat fill of the cell's own border colour), the cell's opaque
    texels over it as the stamp leaves them, the keyed ones showing the panel through. Opaque throughout: the cell's own
    alpha is put back on the model's output (by_cells)."""
    h, w = cell.shape[:2]
    k = cell[..., 3] >= 128
    if around is None:
        edge = np.concatenate([cell[0], cell[-1], cell[:, 0], cell[:, -1]])
        edge = edge[edge[..., 3] >= 128]
        fill = np.median(edge[:, :3], axis=0) if len(edge) else np.zeros(3)
        around = np.empty((h + 2 * m, w + 2 * m, 4), np.uint8); around[..., :3] = np.clip(fill + 0.5, 0, 255).astype(np.uint8)
    canvas = around.copy()
    canvas[..., 3] = 255
    canvas[m:m + h, m:m + w][k] = cell[k]
    canvas[m:m + h, m:m + w, 3] = 255
    return canvas

def panel_around(panel, x, y, w, h, m=CELL_CONTEXT):
    """A panel's RGBA round the w x h place at (x, y), m texels each way; past the panel's edge, its edge texels again."""
    p = np.pad(panel, ((m, m), (m, m), (0, 0)), mode="edge")
    return p[y:y + h + 2 * m, x:x + w + 2 * m] if 0 <= y <= panel.shape[0] - h and 0 <= x <= panel.shape[1] - w else None

def by_cells(im, cells, model, around=None, m=CELL_CONTEXT):
    """A sprite sheet through `model` (upright RGBA -> RGBA at its scale) whole, then each cell again on its own and put back at
    its place: the cockpit draws a sheet's cells one at a time (a damage light's five states, packed edge to edge), and a model
    run over the whole sheet reaches across a cell's border, so a shape at a cell's edge took in its neighbour's (the next
    state's colour under the front armour's chevron) and lost what spilled over. On its own a cell is set in what the game
    shows round it: `around(cell)` gives the panel's texels round its place (panel_around), m each way, else its own border's
    colour (cell_canvas); its alpha is the original's at the scale, nearest. Texels in no cell keep the whole run's."""
    big = model(im)
    f = big.shape[1] // im.shape[1]
    h, w = im.shape[:2]
    for x, y, cw, ch in cells:
        x1, y1 = min(x + cw, w), min(y + ch, h)
        if x >= w or y >= h or x1 - x < 1 or y1 - y < 1: continue
        cell = np.ascontiguousarray(im[y:y1, x:x1])
        a = around((x, y, cw, ch)) if around else None
        if a is not None and a.shape[:2] != (y1 - y + 2 * m, x1 - x + 2 * m): a = a[:y1 - y + 2 * m, :x1 - x + 2 * m] if a.shape[0] >= y1 - y + 2 * m and a.shape[1] >= x1 - x + 2 * m else None
        alpha = np.repeat(np.repeat(np.where(cell[..., 3] >= 128, 255, 0).astype(np.uint8), f, 0), f, 1)
        if a is not None:
            # a neighbouring cell's art packed into this cell's border shows the panel instead, as the stamp would without it
            under = a[m:m + y1 - y, m:m + x1 - x]
            nb = neighbour_art(cell, under, im, x, y)
            if nb.any(): cell = cell.copy(); cell[nb] = under[nb]
        c = model(cell_canvas(cell, a, m))[m * f:(m + y1 - y) * f, m * f:(m + x1 - x) * f]
        c[..., 3] = alpha
        big[y * f:y1 * f, x * f:x1 * f] = c
    return big

def neighbour_art(cell, under, sheet, x, y):
    """The texels of a cell (upright RGBA, at (x, y) of `sheet`) that hold a neighbouring cell's art: the damage sheet packs a
    part's states edge to edge, and each front armour chevron's apex outline falls in the cell above it, so every state of that
    cell carries a dark line under its own chevron (a texel of the outline colour in the original; the model makes a blob of it
    at 8x). Such art is a run of texels that differ from the panel under the cell (`under`, the stamp's place), lies wholly in
    the cell's outermost row or column, touches nothing else of the cell's (8-connected) and goes on across the border into the
    sheet beyond. A boolean mask of the cell; nothing of a cell one row or column wide."""
    from scipy import ndimage
    h, w = cell.shape[:2]
    out = np.zeros((h, w), bool)
    fg = (cell[..., 3] >= 128) & (cell[..., :3] != under[..., :3]).any(axis=2)
    if not fg.any(): return out
    labels, n = ndimage.label(fg, structure=np.ones((3, 3), int))
    sh, sw = sheet.shape[:2]
    for k in range(1, n + 1):
        ys, xs = np.nonzero(labels == k)
        lines = []
        if h > 1: lines += [((ys == 0).all(), y - 1, xs + x), ((ys == h - 1).all(), y + h, xs + x)]
        if w > 1: lines += [((xs == 0).all(), ys + y, x - 1), ((xs == w - 1).all(), ys + y, x + w)]
        for on, by, bx in lines:
            if not on or not (0 <= np.min(by) and np.max(by) < sh and 0 <= np.min(bx) and np.max(bx) < sw): continue
            beyond, u = sheet[by, bx], under[ys, xs]
            if ((beyond[:, 3] >= 128) & (beyond[:, :3] != u[:, :3]).any(axis=1)).any(): out[ys, xs] = True; break
    return out

def cells_in_panel(px, im, cells, scale, around, panel_at, m=CELL_CONTEXT):
    """The finished sheet `px` (upright RGBA at `scale` times `im`) with each cell's texels that the stamp leaves looking like
    the panel taken from the panel's own upscale: where a cell's texel is the panel's under it at the original's scale (or keyed,
    or a neighbour's art, neighbour_art), the game shows the panel there, and the cell carries the panel's own picture at the
    scale (`panel_at(cell)`: the pack's panel texture, upright, and the place's x and y on it; None without one). The model's
    olive round a bracket differed from the panel's by a few levels, a lighter rectangle the cell's size on the dash; with the
    panel's own texels the lit shape is all the stamp changes. The alpha stays the cell's."""
    h, w = im.shape[:2]
    for x, y, cw, ch in cells:
        x1, y1 = min(x + cw, w), min(y + ch, h)
        if x >= w or y >= h or x1 - x < 1 or y1 - y < 1: continue
        at = panel_at((x, y, cw, ch)); a = around((x, y, cw, ch))
        if at is None or a is None or a.shape[0] < y1 - y + 2 * m or a.shape[1] < x1 - x + 2 * m: continue
        big, bx, by = at
        src = big[by * scale:(by + y1 - y) * scale, bx * scale:(bx + x1 - x) * scale]
        if src.shape[:2] != ((y1 - y) * scale, (x1 - x) * scale): continue
        cell = im[y:y1, x:x1]; under = a[m:m + y1 - y, m:m + x1 - x]
        same = (cell[..., 3] < 128) | (cell[..., :3] == under[..., :3]).all(axis=2) | neighbour_art(cell, under, im, x, y)
        if not same.any(): continue
        dst = px[y * scale:y1 * scale, x * scale:x1 * scale]
        k = panel_weight(same, scale)
        dst[..., :3] = (dst[..., :3] * (1 - k) + src[..., :3] * k + 0.5).astype(np.uint8)
    return px

def panel_weight(same, scale):
    """How much of the panel's own upscale each texel of a cell takes (0..1, at `scale` times the cell, one channel): all of it
    from five eighths of an original texel away from the nearest texel the stamp changes, none within a quarter of one, so the
    model's soft edge round a shape is kept (cut at the original's grid it came out in stair steps) and the panel's picture takes
    over a little further out; all of it where the cell changes nothing."""
    from scipy import ndimage
    mask = np.repeat(np.repeat(same, scale, 0), scale, 1)
    if mask.all(): return np.ones(mask.shape + (1,), np.float32)
    d = ndimage.distance_transform_edt(mask)
    return np.clip((d - scale / 4.0) / (3 * scale / 8.0), 0, 1).astype(np.float32)[..., None]

_panels_seen = {}
def upscaled_panel(panel, scale, out_dir):
    """A panel's upscale at `scale` (upright RGBA): from the pack being written (`out_dir`; a job's panel comes before its sheets),
    else --panels, else the user folder's pack of that scale; None without one. A .dds is read in its stored row order."""
    key = (panel, scale, out_dir)
    if key not in _panels_seen:
        found = None
        for d in (out_dir, OPTS.get("panels"), user_dir(scale)):
            for ext in (".dds", ".png") if d else ():
                p = os.path.join(d, panel + ext)
                if not os.path.exists(p): continue
                a = np.array(Image.open(p).convert("RGBA"))
                found = a[::-1] if ext == ".dds" and panel in OPTS.get("bottom_up", ()) else a
                break
            if found is not None: break
        _panels_seen[key] = found
    return _panels_seen[key]

def cell_panel_upscale(stem, cell, src, out_dir, scale):
    """The upscaled panel a sheet's cell is stamped on and the place's x and y on it (cells_in_panel), or None: no place, no
    upscale found, or one not `scale` times the original."""
    if (at := PLACES.get(stem, {}).get(cell)) is None: return None
    panel, x, y = at
    p, big = neighbour_rgba(src, panel), upscaled_panel(panel, scale, out_dir)
    if p is None or big is None or big.shape[:2] != (p.shape[0] * scale, p.shape[1] * scale): return None
    return big, x, y

def cell_surroundings(stem, cell, src, m=CELL_CONTEXT):
    """The panel's texels round the place a sheet's cell is stamped at (PLACES), from the originals in `src`; None without one."""
    if (at := PLACES.get(stem, {}).get(cell)) is None: return None
    panel, x, y = at
    p = neighbour_rgba(src, panel)
    return None if p is None else panel_around(p, x, y, cell[2], cell[3], m)

def side_of(uv0, uv1, bottom_up, eps=1e-3):
    """Which border of the upright picture an edge from uv0 to uv1 runs along, and where it starts and ends along that
    border (0..1: down a left or right side, across a top or bottom); None for an edge off the borders, or one that runs
    past the picture's corners (a face that repeats the texture: --neighbours wraps those). v = 0 is the first stored row:
    the bottom of the picture for a texture stored bottom up."""
    (u0, v0), (u1, v1) = uv0, uv1
    if not all(-eps <= c <= 1 + eps for c in (u0, v0, u1, v1)): return None
    def on(a, b, k): return abs(a - k) < eps and abs(b - k) < eps
    def y(v): return 1 - v if bottom_up else v
    if on(u0, u1, 0): return "left", y(v0), y(v1)
    if on(u0, u1, 1): return "right", y(v0), y(v1)
    if on(v0, v1, 0): return ("bottom" if bottom_up else "top"), u0, u1
    if on(v0, v1, 1): return ("top" if bottom_up else "bottom"), u0, u1
    return None

def neighbour_plan(adj, bottom_up=frozenset()):
    """From an `i76 tex-seams` file (parsed): each texture's context plan, {stem: {"wrap": (x, y), "sides": {side:
    [(s0, s1, neighbour, its side, t0, t1), ...]}}}. Wrap: the axes it repeats along (the tiles list: u is x, v is y).
    Sides: a seam that runs along a border of both textures, from s0 to s1 along this one's border and t0 to t1 along the
    neighbour's, taken both ways round; where several seams claim a stretch of border the first wins, a neighbour of the
    same model (the first four letters) and the most letters in common first: the intact panel's own neighbour."""
    plan = {}
    def entry(stem): return plan.setdefault(stem, {"wrap": (False, False), "sides": {}})
    for stem, t in adj.get("tiles", {}).items():
        e = entry(stem); e["wrap"] = (e["wrap"][0] or bool(t.get("u")), e["wrap"][1] or bool(t.get("v")))
    cands = []
    for sm in adj.get("seams", []):
        a, b = sm["a"], sm["b"]
        sa = side_of(sm["auv"][:2], sm["auv"][2:], a in bottom_up); sb = side_of(sm["buv"][:2], sm["buv"][2:], b in bottom_up)
        if sa is None or sb is None: continue
        if a == b and sa[0] == sb[0]: continue                                     # a border against itself
        cands.append((a, sa, b, sb)); cands.append((b, sb, a, sa))
    def rank(c):
        a, b = c[0], c[2]
        return (a, c[1][0], a[:4] != b[:4], -sum(1 for p, q in zip(a, b) if p == q), b, min(c[1][1], c[1][2]))
    for a, sa, b, sb in sorted(cands, key=rank):
        side, s0, s1 = sa
        lo, hi = min(s0, s1), max(s0, s1)
        if hi - lo < 1e-6: continue
        have = entry(a)["sides"].setdefault(side, [])
        if any(min(x[0], x[1]) < hi - 1e-6 and max(x[0], x[1]) > lo + 1e-6 for x in have): continue
        have.append((s0, s1, b, sb[0], sb[1], sb[2]))
    return {k: v for k, v in plan.items() if any(v["wrap"]) or v["sides"]}

def border_texel(side, t, depth, w, h):
    """Where (x, y, continuous, upright) a point `depth` texels in from `side` of a w x h picture lies, `t` (0..1) along it;
    a point on a line between two texels goes to the one nearer the border."""
    e = 1e-6
    if side == "left": return depth - e, t * h
    if side == "right": return w - depth + e, t * h
    if side == "top": return t * w, depth - e
    return t * w, h - depth + e

def context_canvas(im, plan, m, load):
    """The texture with m texels of context on every side (upright RGBA): wrapped along the axes it repeats, its
    neighbours' facing texels where the plan's sides say (each neighbour's texels taken nearest, scaled to this texture's
    density along the shared edge), mirrored elsewhere (as the model's own padding). load(stem) gives a neighbour's RGBA."""
    h, w = im.shape[:2]
    wx, wy = plan.get("wrap", (False, False)) if plan else (False, False)
    def mode(rep, n): return "wrap" if rep else ("reflect" if m < n else "symmetric")
    c = np.pad(im, ((0, 0), (m, m), (0, 0)), mode=mode(wx, w))
    c = np.pad(c, ((m, m), (0, 0), (0, 0)), mode=mode(wy, h))
    for side, runs in (plan or {}).get("sides", {}).items():
        along = h if side in ("left", "right") else w
        for s0, s1, nb, nside, t0, t1 in runs:
            o = load(nb)
            if o is None: continue
            nh, nw = o.shape[:2]
            k = abs(t1 - t0) * (nh if nside in ("left", "right") else nw) / max(abs(s1 - s0) * along, 1e-9)   # its texels per ours
            idx = np.arange(along); p = (idx + 0.5) / along
            sel = idx[(p >= min(s0, s1)) & (p <= max(s0, s1))]
            if sel.size == 0: continue
            tt = t0 + (p[sel] - s0) * (t1 - t0) / (s1 - s0)
            for d in range(1, m + 1):
                bx, by = border_texel(nside, tt, (d - 0.5) * k, nw, nh)
                px = o[np.clip(np.floor(by).astype(int), 0, nh - 1), np.clip(np.floor(bx).astype(int), 0, nw - 1)]
                if side == "left": c[m + sel, m - d] = px
                elif side == "right": c[m + sel, m + w - 1 + d] = px
                elif side == "top": c[m - d, m + sel] = px
                else: c[m + h - 1 + d, m + sel] = px
    return c

def trim(a, k):
    """a with k texels cut off every side."""
    return a[k:a.shape[0] - k, k:a.shape[1] - k] if k > 0 else a

TILE = 128      # --tile: model input tiles (each with PAD of context), so no pass is larger than TILE + 2 PAD; 0 the whole picture
THEN_TILE = None  # --then-tile: the second model's tiles (None: TILE)
GPU_SHARE = 0.0  # --gpu-share: idle this many times each tile's time after it
PRECISION = "auto"  # --precision: auto (half on a GPU where the model allows it) or fp32 (no half, no TF32)

def run_tiled(model, device, torch, x, tile=None):
    """float HxWx3 in 0..1 -> float at the model's scale, through the model tile by tile (reflect-padded, each tile with
    PAD texels of context on every side), in the precision the model was loaded in (load_model). tile: the tiles' size
    (default TILE; 0 the whole picture in one pass)."""
    s = model.scale; h, w = x.shape[:2]
    T = TILE if tile is None else tile
    if T <= 0: T = max(h, w)
    dtype = next(model.model.parameters()).dtype
    P = np.pad(x.astype(np.float32), ((PAD, PAD), (PAD, PAD), (0, 0)), mode="reflect")
    out = np.zeros((h * s, w * s, 3), np.float32)
    for y in range(0, h, T):
        for x0 in range(0, w, T):
            th, tw = min(T, h - y), min(T, w - x0)
            t = torch.from_numpy(np.ascontiguousarray(P[y:y + th + 2 * PAD, x0:x0 + tw + 2 * PAD])).permute(2, 0, 1)[None].to(device)
            t = t.to(dtype)
            t0 = time.time()
            with torch.no_grad(): Y = model(t)
            Y = Y[0].float().permute(1, 2, 0).clamp(0, 1).cpu().numpy()
            if GPU_SHARE > 0: time.sleep((time.time() - t0) * GPU_SHARE)
            out[y * s:(y + th) * s, x0 * s:(x0 + tw) * s] = Y[PAD * s:(PAD + th) * s, PAD * s:(PAD + tw) * s]
    return out

def upscale(model, device, torch, im):
    """RGBA in, RGBA at the model's scale out: colour through the model, alpha scaled on its own and cut at one half. With
    --tile 0 the whole picture goes through in one pass and the colour bled under the key goes in unrounded, as the first
    version of this tool ran it (the reference build's masters up to 512 texels)."""
    a = im[..., 3]; s = model.scale
    rgb = bleed(im[..., :3], a)
    y = run_tiled(model, device, torch, rgb / np.float32(255) if TILE <= 0 else np.clip(rgb + 0.5, 0, 255).astype(np.uint8) / 255.0)
    A = np.array(Image.fromarray(a).resize((a.shape[1] * s, a.shape[0] * s), Image.BILINEAR))
    return np.dstack([(y * 255 + 0.5).astype(np.uint8), np.where(A >= 128, 255, 0).astype(np.uint8)])

def load_model(spandrel, torch, path, device):
    """A spandrel model on the device, in half precision on a GPU where the model allows it; with --precision fp32 in full
    precision, TF32 off (a newer card's cuDNN uses it for float convolutions unless told not to)."""
    m = spandrel.ModelLoader().load_from_file(path).to(device).eval()
    if PRECISION == "fp32":
        torch.backends.cudnn.allow_tf32 = False; torch.backends.cuda.matmul.allow_tf32 = False
    elif device != "cpu" and m.supports_half: m = m.half()
    return m

def alpha_up(model, device, torch, a):
    """The alpha step: a texture's alpha (0..255) through the alpha model, grey in all three channels; the channels'
    mean, 0..1 at the model's scale (cut at one half where it is written, by finish)."""
    return run_tiled(model, device, torch, np.repeat(a[..., None].astype(np.float32) / 255.0, 3, -1)).mean(-1)

def pixel_scale(im, s=4):
    """Pixel art at s x in its own colours: a bicubic enlargement, then each texel takes the closest of the 3 x 3 original
    texels around it (alpha counted), so diagonals and corners come out rounded with no colour the art does not have."""
    h, w = im.shape[:2]
    sm = np.array(Image.fromarray(im, "RGBA").resize((w * s, h * s), Image.BICUBIC)).astype(np.int32)
    pad = np.pad(im, ((1, 1), (1, 1), (0, 0)), mode="edge").astype(np.int32)
    oy, ox = np.mgrid[0:h * s, 0:w * s] // s
    best = bd = None
    for dy in (0, -1, 1):
        for dx in (0, -1, 1):
            c = pad[oy + 1 + dy, ox + 1 + dx]
            d = ((c - sm) ** 2).sum(axis=2)
            if best is None: best, bd = c, d            # the texel's own colour first: it wins ties
            else:
                m = d < bd; best = np.where(m[..., None], c, best); bd = np.where(m, d, bd)
    return best.astype(np.uint8)

# Oklab (Bjorn Ottosson's), from and to sRGB 0..255
OK_M1 = np.array([[0.4122214708, 0.5363325363, 0.0514459929], [0.2119034982, 0.6806995451, 0.1073969566], [0.0883024619, 0.2817188376, 0.6299787005]])
OK_M2 = np.array([[0.2104542553, 0.7936177850, -0.0040720468], [1.9779984951, -2.4285922050, 0.4505937099], [0.0259040371, 0.7827717662, -0.8086757660]])

def to_oklab(rgb):
    c = rgb.astype(np.float64) / 255.0
    c = np.where(c <= 0.04045, c / 12.92, ((c + 0.055) / 1.055) ** 2.4)
    return np.cbrt(c @ OK_M1.T) @ OK_M2.T

def from_oklab(lab):
    c = np.clip(((lab @ np.linalg.inv(OK_M2).T) ** 3) @ np.linalg.inv(OK_M1).T, 0, 1)
    return np.where(c <= 0.0031308, c * 12.92, 1.055 * c ** (1 / 2.4) - 0.055) * 255

def gauss(a, sigma):
    """Separable Gaussian blur of an (h, w, c) array, edges repeated."""
    r = max(1, int(3 * sigma + 0.5)); k = np.exp(-np.arange(-r, r + 1) ** 2 / (2 * sigma * sigma)); k /= k.sum()
    for ax in (0, 1):
        pad = [(0, 0)] * a.ndim; pad[ax] = (r, r); p = np.pad(a, pad, mode="edge"); n = a.shape[ax]
        a = sum(k[i] * p.take(range(i, i + n), axis=ax) for i in range(2 * r + 1))
    return a

def colour_match(big, orig, sigma=1.5):
    """The upscale's broad colour put back to the original's: the upscale brought down to the original's grid (box) and the
    original, both blurred (sigma in original texels), their difference in Oklab enlarged (bicubic) and added to the upscale.
    The model's fine detail stays, the regional colour and brightness are the original's; alpha is kept. `orig` is the
    original's RGBA; returns `big` unchanged if it is not a whole multiple of the original's size."""
    oh, ow = orig.shape[:2]; H, W = big.shape[:2]; s = W // ow
    if s < 1 or (H, W) != (oh * s, ow * s): return big
    o = bleed(orig[..., :3], orig[..., 3])
    b = big[..., :3].astype(np.float32)
    if (big[..., 3] == 0).any(): b = bleed(b, big[..., 3])
    B = to_oklab(b)
    d = gauss(to_oklab(o), sigma) - gauss(B.reshape(oh, s, ow, s, 3).mean(axis=(1, 3)), sigma)
    D = np.stack([np.array(Image.fromarray(d[..., c].astype(np.float32), "F").resize((W, H), Image.BICUBIC)) for c in range(3)], -1)
    rgb = np.clip(from_oklab(B + D) + 0.5, 0, 255).astype(np.uint8)
    return np.dstack([rgb, big[..., 3]])

def alpha_ok(big, h, w, s):
    """finish() with an alpha step's output: a disc at twice the written size comes back as the disc, cut at one half."""
    yy, xx = np.mgrid[0:h * s * 2, 0:w * s * 2]; disc = (((yy - h * s) ** 2 + (xx - w * s) ** 2) < (h * s * 0.6) ** 2).astype(np.float32)
    px = finish(big, w, h, s, alpha=disc * 0.8)          # 0.8 > 0.5: the disc opaque, the rest keyed
    want = np.array(Image.fromarray(disc * 0.8, "F").resize((w * s, h * s), Image.BILINEAR)) >= 0.5
    return np.array_equal(px[..., 3] == 255, want) and set(np.unique(px[..., 3])) <= {0, 255} and px[..., :3][~want].sum() > 0

def bleed_same():
    rng = np.random.default_rng(3); rgb = rng.integers(0, 256, (61, 47, 3)).astype(np.uint8)
    a = np.zeros((61, 47), np.uint8); a[5:20, 3:30] = 255; a[40:, 30:] = 255; a[0, 0] = 255
    return np.array_equal(bleed(rgb, a, 64), bleed_slow(rgb, a, 64)) and np.array_equal(bleed(rgb, a, 3), bleed_slow(rgb, a, 3))

def self_check():
    """Colour match on a made-up texture: a model-like upscale with a colour cast and fine detail comes back to the original's
    colour, keeps its detail and its alpha."""
    rng = np.random.default_rng(76)
    h, w, s = 24, 32, 4
    orig = np.dstack([np.clip(gauss(rng.uniform(30, 220, (h, w, 3)), 2.0), 0, 255).astype(np.uint8), np.full((h, w), 255, np.uint8)])
    orig[:4, :6, 3] = 0; orig[:4, :6, :3] = 0                             # a keyed corner, black under the key as exported
    near = np.repeat(np.repeat(orig[..., :3].astype(np.float64), s, 0), s, 1)
    detail = rng.normal(0, 6, near.shape[:2])[..., None]
    cast = np.array([-25.0, 10.0, 18.0])
    big = np.dstack([np.clip(near + detail + cast, 0, 255).astype(np.uint8), np.repeat(np.repeat(orig[..., 3], s, 0), s, 1)])
    m = orig[..., 3] > 0
    def err(x):
        down = to_oklab(x[..., :3]).reshape(h, s, w, s, 3).mean(axis=(1, 3))
        return float(np.sqrt(((down - to_oklab(orig[..., :3])) ** 2).sum(-1))[m].mean() * 100)
    def hf(x):
        L = to_oklab(x[..., :3])[..., :1]; return L - gauss(L, s)
    out = colour_match(big, orig)
    rt = np.abs(from_oklab(to_oklab(orig[..., :3])) - orig[..., :3]).max()
    e0, e1 = err(big), err(out)
    keep = float(np.corrcoef(                                            # rows below the keyed corner
        hf(big)[24:-8, 8:-8].ravel(), hf(out)[24:-8, 8:-8].ravel())[0, 1])
    checks = [("Oklab round trip within half a level", rt < 0.5),
              (f"colour error {e0:.2f} -> {e1:.2f} (under a third)", e1 < e0 / 3),
              (f"fine detail kept (correlation {keep:.3f} > 0.95)", keep > 0.95),
              ("alpha unchanged", np.array_equal(out[..., 3], big[..., 3])),
              ("a size that is not a multiple is left alone", np.array_equal(colour_match(big[:-1], orig), big[:-1])),
              ("the alpha step's alpha is cut at one half at the written size, colour bled under it", alpha_ok(big, h, w, s)),
              ("bleed's rim-only passes equal the whole-picture passes to the bit", bleed_same())]
    for name, ok in checks: print(("ok   " if ok else "FAIL ") + name)
    return all(ok for _, ok in checks)

def matches(stem, globs):
    return any(fnmatch.fnmatch(stem, g.strip().lower()) for g in globs.split(",") if g.strip())

def finish(big, ow, oh, scale, alpha=None):
    """The model's RGBA (upright) at `scale` times the original (ow x oh): colour Lanczos, alpha box and cut at one half, then the
    colour bled under the key all the way (the mipmaps average it in). `alpha`: the alpha step's output (0..1, any size),
    taken to the written size bilinear and cut at one half in place of big's alpha."""
    w, h = ow * scale, oh * scale
    if big.shape[1] != w or big.shape[0] != h:
        rgb = np.array(Image.fromarray(big[..., :3]).resize((w, h), Image.LANCZOS))
        a = np.array(Image.fromarray(big[..., 3]).resize((w, h), Image.BOX))
    else:
        rgb, a = big[..., :3], big[..., 3]
    if alpha is not None:
        A = alpha if alpha.shape == (h, w) else np.array(Image.fromarray(alpha.astype(np.float32), "F").resize((w, h), Image.BILINEAR))
        a = np.where(A >= 0.5, 255, 0)
    a = np.where(a >= 128, 255, 0).astype(np.uint8)
    rgb = bleed(rgb, a, passes=16 * max(4, scale))   # 16 original texels at any scale (64 passes at 4x)
    if (a == 0).any() and (a > 0).any():
        left = (a == 0) & (rgb.sum(axis=2) == 0)
        if left.any(): rgb[left] = rgb[a > 0].mean(axis=0)
    return np.dstack([np.clip(rgb + 0.5, 0, 255).astype(np.uint8), a])

def write_dds(path, rgba, etcpak):
    """BC7 (sRGB, DX10 header) with its full mip chain, box-filtered in linear light with colour not weighted by alpha (dds_mips)."""
    dds_mips.write_dds(path, rgba, etcpak)

class Runner:
    """The models of a run, loaded when first needed (two kept at a time, the jobs sorted by family): run(im, file) is
    upscale() through that colour model (None: the run's own, --model), alpha(a) the alpha step."""
    def __init__(self, device, default, models_dir, alpha_file, then_file=None):
        import torch, spandrel
        self.torch, self.spandrel, self.device = torch, spandrel, device
        self.default, self.models_dir, self.alpha_file, self.loaded, self.used = default, models_dir, alpha_file, {}, []
        self.then_file = then_file
    def model(self, f):
        if f is None: f = self.default = model_file(self.default)       # the run's own model (downloaded once if needed)
        path = f if os.path.isabs(f) or f == self.default else os.path.join(self.models_dir, f)
        if path not in self.loaded:
            if not os.path.exists(path):
                src = MODELS.get(os.path.basename(path), (None, None, None, "its author's release"))[3]
                sys.exit(f"\nmodel {path} not found: download it from {src} into --models-dir")
            check_model(path)
            while len(self.loaded) >= 2: self.loaded.pop(next(iter(self.loaded)))
            if self.device != "cpu": self.torch.cuda.empty_cache()
            self.loaded[path] = load_model(self.spandrel, self.torch, path, self.device)
            if os.path.basename(path) not in self.used: self.used.append(os.path.basename(path))
        return self.loaded[path]
    def run(self, im, f=None):
        return upscale(self.model(f), self.device, self.torch, im)
    def then(self, big, truncate=False):
        """The second model (--then) over the first's RGBA: the colour bled under the key, through the model (in --then-tile
        tiles); the alpha nearest. truncate: the bled colour cut to whole levels down, not rounded (as the reference build's masters)."""
        m = self.model(self.then_file); k = m.scale
        rgb = bleed(big[..., :3], big[..., 3])
        rgb = rgb.clip(0, 255) if truncate else np.clip(rgb + 0.5, 0, 255)
        y = run_tiled(m, self.device, self.torch, rgb.astype(np.uint8) / 255.0, THEN_TILE)
        return np.dstack([(y * 255 + 0.5).astype(np.uint8), np.repeat(np.repeat(big[..., 3], k, 0), k, 1)])
    def alpha(self, a):
        return alpha_up(self.model(self.alpha_file), self.device, self.torch, a)

def one(job, run_model=None):
    """One texture into the pack; (name, whether it was written). job[11], when there: (colour model file or None, alpha
    step on, listed by --families); run_model: a Runner, or a function of the RGBA original (the run's model)."""
    n, src, out_dir, frm, max_size, scale, full, pixel, flip, dds, cm = job[:11]
    fam = job[11] if len(job) > 11 else None
    stem = n[:-4].lower()
    masters_out = OPTS["masters_out"]
    if masters_out:
        if os.path.exists(os.path.join(masters_out, stem + ".png")): return n, False
    elif any(os.path.exists(os.path.join(out_dir, stem + e)) for e in (".dds", ".png")): return n, False
    im = np.array(Image.open(os.path.join(src, n)).convert("RGBA"))
    oh, ow = im.shape[:2]
    pix = matches(stem, pixel) and not (fam and fam[2])
    if max(ow, oh) > max_size and not pix: return n, False
    run = run_model.run if isinstance(run_model, Runner) else (lambda im, f=None: run_model(im))
    full_scale = max(4, scale)                     # the cockpit's own art (--full): the model's 4x, or the --scale when larger
    fm = os.path.join(OPTS["family_masters"], stem + ".png") if OPTS["family_masters"] else None
    plan = NEIGHBOURS.get(stem)
    if plan and not pix and not masters_out and not (frm and not (fam and fam[0])) and isinstance(run_model, Runner) and CONTEXT > 0:
        big = with_context(im, plan, run_model, fam[0] if fam else None, cm, full_scale if matches(stem, full) else scale, src)
        a = im[..., 3]; alpha = None
        if fam and fam[1] and (a == 0).any() and (a > 0).any():
            c = context_canvas(im, plan, CONTEXT, lambda nb: neighbour_rgba(src, nb))[..., 3]
            al = run_model.alpha(c); alpha = trim(al, CONTEXT * (al.shape[1] // c.shape[1]))
        px = finish(big, ow, oh, big.shape[1] // ow, alpha)
        write_out(px, os.path.join(out_dir, stem), flip, dds)
        return n, True
    if pix:
        if masters_out: return n, False            # no model: nothing to keep
        big = pixel_scale(im, full_scale if matches(stem, full) else max(4, scale))
    elif fam and fam[0] and fm and os.path.exists(fm) and stem not in CELLS:
        big = np.array(Image.open(fm).convert("RGBA"))      # the family model's output kept by an earlier --masters-out run
    elif fam and fam[0]:
        def model(p):
            b = run(p, fam[0])
            if OPTS["x2_model"] and b.shape[1] < p.shape[1] * (full_scale if matches(stem, full) else scale):
                b = second_pass(run_model, b)
            return b
        big = by_cells(im, CELLS[stem], model, lambda c: cell_surroundings(stem, c, src)) if stem in CELLS else model(im)
    elif frm:
        p = os.path.join(frm, stem + ".png")
        if not os.path.exists(p): return n, False
        big = np.array(Image.open(p).convert("RGBA"))
    else:
        def model(p):
            b = run(p)
            return run_model.then(b) if isinstance(run_model, Runner) and run_model.then_file else b
        big = by_cells(im, CELLS[stem], model, lambda c: cell_surroundings(stem, c, src)) if stem in CELLS else model(im)
    a = im[..., 3]
    keyed = fam and fam[1] and not pix and (a == 0).any() and (a > 0).any()
    fa = os.path.join(OPTS["family_masters"], stem + ".alpha.png") if OPTS["family_masters"] else None
    if masters_out:
        # the model's work only (--masters-out): its colour (when the texture has a family model) and its alpha step, as PNGs
        if fam and fam[0]: Image.fromarray(big, "RGBA").save(os.path.join(masters_out, stem + ".part.png"))
        if keyed: Image.fromarray(np.clip(run_model.alpha(a) * 255 + 0.5, 0, 255).astype(np.uint8), "L").save(os.path.join(masters_out, stem + ".alpha.png"))
        if fam and fam[0]: os.replace(os.path.join(masters_out, stem + ".part.png"), os.path.join(masters_out, stem + ".png"))
        elif keyed: open(os.path.join(masters_out, stem + ".png"), "wb").close()   # done marker: the colour comes from --from
        return n, bool((fam and fam[0]) or keyed)
    if cm and not pix: big = colour_match(big, im)
    if not keyed: alpha = None
    elif fa and os.path.exists(fa): alpha = np.asarray(Image.open(fa), np.float32) / 255.0
    else: alpha = run_model.alpha(a)
    scale = min(full_scale if matches(stem, full) else scale, big.shape[1] // ow)
    px = finish(big, ow, oh, scale, alpha)
    if stem in CELLS: px = cells_in_panel(px, im, CELLS[stem], scale, lambda c: cell_surroundings(stem, c, src), lambda c: cell_panel_upscale(stem, c, src, out_dir, scale))
    write_out(px, os.path.join(out_dir, stem), flip, dds)
    return n, True

def master(job, runner):
    """--masters-out without --families: one texture's model output kept as an upright RGBA PNG, not colour matched, for a
    later --from: the run's model (--model), then --then's over it, the bled colour cut to whole levels down before the second
    model as the reference build's masters were made. (name, whether it was written)."""
    n, src, max_size = job[0], job[1], job[4]
    dst = os.path.join(OPTS["masters_out"], n[:-4].lower() + ".png")
    if os.path.exists(dst): return n, False
    im = np.array(Image.open(os.path.join(src, n)).convert("RGBA"))
    if max(im.shape[:2]) > max_size: return n, False
    big = runner.run(im)
    if runner.then_file: big = runner.then(big, truncate=True)
    Image.fromarray(big, "RGBA").save(dst + ".part.png"); os.replace(dst + ".part.png", dst)
    return n, True

def recut(px, field, orig, edge=0.9):
    """--recut: a keyed upscale (RGBA, any row order) given the outline of a field (uint8, the same order and size, 128 on the
    edge, reaching 2 original texels each way) as its alpha, 0 or 255; the band within `edge` original texels inside the cut
    faded to `orig` (the original's RGBA in the same order) enlarged by pixel_scale; the colour bled under the new key."""
    a = np.where(field >= 128, 255, 0).astype(np.uint8)
    s = px.shape[1] // orig.shape[1]
    rgb = bleed(px[..., :3], np.where(px[..., 3] >= 128, 255, 0), passes=16 * s)   # the new edge takes the old edge's colour
    if edge > 0:
        ps = pixel_scale(orig, s)
        ps = bleed(ps[..., :3], ps[..., 3], passes=16 * s)
        inside = (field.astype(np.float32) - 128) / 127 * 2
        w = (np.clip(1 - inside / edge, 0, 1) * (a > 0))[..., None]
        rgb = rgb * (1 - w) + ps * w
    rgb = bleed(rgb, a, passes=16 * s)
    return np.dstack([np.clip(rgb + 0.5, 0, 255).astype(np.uint8), a])

def recut_pack(src, fields, out, only, edge, bottom_up, etcpak):
    """--recut over a pack: each texture with a field in `fields` (STEM.pgm) and a .dds in `out` rewritten in place."""
    import shutil
    prev = os.path.join(out, ".recut-prev"); os.makedirs(prev, exist_ok=True); done = 0
    for fn in sorted(os.listdir(fields)):
        stem = fn[:-4].lower()
        if not fn.endswith(".pgm") or not any(fnmatch.fnmatch(stem, g) for g in only): continue
        dds, png = os.path.join(out, stem + ".dds"), os.path.join(src, stem + ".png")
        if not os.path.exists(dds) or not os.path.exists(png): continue
        field = np.array(Image.open(os.path.join(fields, fn)))
        px = np.array(Image.open(dds).convert("RGBA"))
        orig = np.array(Image.open(png).convert("RGBA"))
        if stem in bottom_up: orig = orig[::-1]                    # the field and the .dds are in the stored order
        if px.shape[:2] != field.shape or field.shape[1] % orig.shape[1]: print(f"{stem}: sizes differ, left"); continue
        if not os.path.exists(os.path.join(prev, stem + ".dds")): shutil.copy2(dds, os.path.join(prev, stem + ".dds"))
        write_dds(dds + ".part", recut(px, field, orig, edge), etcpak); os.replace(dds + ".part", dds); done += 1
    print(f"{done} recut in {out} (the files replaced in {prev})")

def flat_two_tone(orig, share=0.03, step=24):
    """The two commonest flat colours of an original (RGBA): texels whose 3 x 3 neighbourhood is one colour, binned `step` apart;
    the two largest bins (each at least `share` of the opaque texels and 64 texels, their lumas 0.25 apart) as (light, dark) RGB, else None."""
    rgb = orig[..., :3].astype(np.int32); op = orig[..., 3] >= 128
    pad = np.pad(rgb, ((1, 1), (1, 1), (0, 0)), mode="edge")
    flat = np.ones(op.shape, bool)
    for dy in (0, 1, 2):
        for dx in (0, 1, 2):
            flat &= (np.abs(pad[dy:dy + op.shape[0], dx:dx + op.shape[1]] - rgb).max(axis=2) <= 8)
    flat &= op
    if flat.sum() < 16: return None
    bins = {}
    for c in map(tuple, (rgb[flat] // step)): bins[c] = bins.get(c, 0) + 1
    least = max(64, share * op.sum())
    top = [(c, n) for c, n in sorted(bins.items(), key=lambda kv: -kv[1]) if n >= least]
    if len(top) < 2: return None
    def colour(c): return rgb[flat][(rgb[flat] // step == np.array(c)).all(axis=1)].mean(axis=0)
    def luma(c): return c @ np.array([0.299, 0.587, 0.114]) / 255
    first = colour(top[0][0])
    # the second tone: the largest bin a quarter of the luma range away from the first (a black body's shades are one tone)
    second = next((colour(c) for c, _ in top[1:] if abs(luma(colour(c)) - luma(first)) >= 0.25), None)
    if second is None: return None
    return (first, second) if luma(first) > luma(second) else (second, first)

def near_colour(rgb, col, tol=28): return np.abs(rgb.astype(np.int32) - np.asarray(col, np.int32)).max(axis=2) <= tol

def between_colours(rgb, a, b, tol=28):
    """Texels whose colour lies on the line from a to b (within tol): the painter's anti-aliased texels between two tones."""
    p = rgb.astype(np.float32) - np.asarray(a, np.float32); d = np.asarray(b, np.float32) - np.asarray(a, np.float32)
    t = np.clip((p @ d) / max(float(d @ d), 1e-6), 0, 1)
    return np.abs(p - t[..., None] * d).max(axis=2) <= tol

def paint_masks(orig, detail_size=40):
    """A texture's masks for --paint-cut: (two-tone, detail), each a bool picture or None. Two-tone: the lighter flat colour's
    region where it meets the darker one (holes under 100 texels filled, no piece under 24 texels), only if the texture has two
    flat tones (flat_two_tone). Detail: the solid saturated pieces of at most detail_size texels, no wider or taller than 10, with no other
    saturated texel within four texels (a lamp, a badge; not the pieces of a larger decal), each one texel larger all round."""
    from scipy import ndimage
    op = orig[..., 3] >= 128; rgb = orig[..., :3]
    two = None
    if (tones := flat_two_tone(orig)) is not None:
        light, dark = tones
        a = near_colour(rgb, light) & op
        holes = ~a & ndimage.binary_fill_holes(a | ~op) & op
        lab, n = ndimage.label(holes)
        if n:
            sizes = ndimage.sum(holes, lab, range(1, n + 1))
            a |= np.isin(lab, [i + 1 for i, sz in enumerate(sizes) if sz < 100])
        lab, n = ndimage.label(a)
        if n:
            sizes = ndimage.sum(a, lab, range(1, n + 1))
            a &= ~np.isin(lab, [i + 1 for i, sz in enumerate(sizes) if sz < 24])
        # kept only where the dark tone lies along it: the region's rim (two texels, past the painter's anti-aliased texel) meets the dark colour
        rim = ndimage.binary_dilation(a, iterations=2) & ~a
        if a.any() and (rim & near_colour(rgb, dark) & op).sum() >= 8: two = a
    hsv = np.array(Image.fromarray(np.ascontiguousarray(orig[..., :3]), "RGB").convert("HSV"))
    sat = (hsv[..., 1] > 128) & (hsv[..., 2] > 96) & op
    lab, n = ndimage.label(sat)
    det = None
    if n:
        sizes = ndimage.sum(sat, lab, range(1, n + 1)); objs = ndimage.find_objects(lab); keep = np.zeros_like(sat)
        for i, (sz, sl) in enumerate(zip(sizes, objs)):
            # a lamp or a badge: a few texels, no taller or wider than 10, solid (half its box at least) and on its own (no other
            # saturated texel within four texels of it): the pieces of a larger decal, a star's ring, stay the model's
            bh, bw = sl[0].stop - sl[0].start, sl[1].stop - sl[1].start
            if not 2 <= sz <= detail_size or max(bh, bw) > 10 or sz < 0.5 * bh * bw: continue
            piece = lab == i + 1
            if (ndimage.binary_dilation(piece, iterations=4) & sat & ~piece).any(): continue
            # and set off from its surround: the ring of texels one to three out is unsaturated (a grey body) or of another hue
            # (an amber lamp on green paint), not the same hue darker (a light's own streaks, a lit bar's)
            ring = ndimage.binary_dilation(piece, iterations=3) & ~ndimage.binary_dilation(piece) & op
            if ring.any() and hsv[..., 1][ring].mean() >= 80:
                dh = np.abs(hsv[..., 0][ring].astype(np.int32) - int(np.median(hsv[..., 0][piece]))); dh = np.minimum(dh, 256 - dh)
                if np.median(dh) < 28: continue
            keep |= piece
        if keep.any(): det = ndimage.binary_dilation(keep) & op
    return two, det

def largest_piece(m):
    """A mask's largest connected piece only."""
    from scipy import ndimage
    lab, k = ndimage.label(m)
    if k < 2: return m
    return lab == np.argmax(ndimage.sum(m, lab, range(1, k + 1))) + 1

def lamp_mask(orig, lr):
    """Lamps found by colour (upright RGBA): the pieces of texels redder than lr's "red_over" with green and blue under
    "green_under" / "blue_under" (opaque, at least "min_texels", starting above row "top_row_under" when given), each grown
    into what round it is keyed or dark (mean under "dark_under") within a texel round it and "rows_down" rows below (a dome
    lamp's lower half), one texel larger all round; None without one."""
    from scipy import ndimage
    a = orig.astype(int)
    red = (a[..., 0] > lr["red_over"]) & (a[..., 1] < lr["green_under"]) & (a[..., 2] < lr["blue_under"]) & (a[..., 3] > 0)
    lab, k = ndimage.label(red); keep = np.zeros_like(red)
    for i, (sl, z) in enumerate(zip(ndimage.find_objects(lab), ndimage.sum(red, lab, range(1, k + 1)))):
        if z < lr.get("min_texels", 1) or sl[0].start >= lr.get("top_row_under", 1 << 30): continue
        y0, y1, x0, x1 = sl[0].start, sl[0].stop, sl[1].start, sl[1].stop
        box = np.zeros_like(red); box[max(0, y0 - 1):y1 + lr.get("rows_down", 0), max(0, x0 - 1):x1 + 1] = True
        cand = (red | (a[..., 3] == 0) | (a[..., :3].mean(2) < lr.get("dark_under", 0))) & box
        l2, _ = ndimage.label(cand); ids = np.unique(l2[lab == i + 1]); keep |= np.isin(l2, ids[ids > 0])
    return ndimage.binary_dilation(keep) if keep.any() else None

def mask_wants(stem, rules):
    """What --mask-rules keeps of a texture's masks: (two-tone: False, True or "largest", detail kept, [lamp rules])."""
    two, det, lamps = False, False, []
    for r in rules:
        if not matches(stem, r["only"]): continue
        if r.get("two_tone"): two = r["two_tone"] if two in (False, True) else two
        det |= bool(r.get("detail")); lamps += [r["lamps"]] if r.get("lamps") else []
    return two, det, lamps

def paint_masks_out(src, out, only, bottom_up, detail_size, rules=None):
    """--paint-masks: each texture's masks as out/STEM.pgm (two-tone) and out/STEM.detail.pgm, in the stored row order. With
    --mask-rules only the masks its rules keep (mask_wants), the two-tone mask cut to its largest piece and lamps added where
    they say."""
    os.makedirs(out, exist_ok=True); n2 = nd = 0
    for fn in sorted(os.listdir(src)):
        stem = fn[:-4].lower()
        if not fn.endswith(".png") or not any(fnmatch.fnmatch(stem, g) for g in only): continue
        want = mask_wants(stem, rules) if rules is not None else (True, True, [])
        if not (want[0] or want[1] or want[2]): continue
        up = np.array(Image.open(os.path.join(src, fn)).convert("RGBA"))
        orig = up[::-1] if stem in bottom_up else up
        two, det = paint_masks(orig, detail_size)
        if not want[0]: two = None
        elif want[0] == "largest" and two is not None: two = largest_piece(two)
        if not want[1]: det = None
        for lr in want[2]:
            lamp = lamp_mask(up, lr)
            if lamp is None: continue
            if stem in bottom_up: lamp = lamp[::-1]
            det = lamp if det is None else det | lamp
        for m, name in ((two, stem), (det, stem + ".detail")):
            if m is None: continue
            with open(os.path.join(out, name + ".pgm"), "wb") as f:
                f.write(f"P5 {m.shape[1]} {m.shape[0]} 255\n".encode("ascii")); f.write(np.where(m, 255, 0).astype(np.uint8).tobytes())
            if name == stem: n2 += 1
            else: nd += 1
    print(f"{n2} two-tone masks and {nd} detail masks in {out}")

def paint_cut(px, field, s, edge=0.9, valid=None, keyed=None):
    """--paint-cut: along a painted edge's smooth outline (a field as recut takes: 128 on the edge, reaching 2 original texels
    each way; s the upscale's texels an original texel) the band within `edge` original texels of it takes each side's own
    colour, bled from that side's texels beyond the band, the two sides cut at the outline over one upscale texel; elsewhere
    the upscale is kept. `valid` (bool, the original's size): the band only where the original's texels are of the two flat
    tones on both sides (not where the region meets a decal or a chrome strip, whose edge stays the model's). `keyed` (bool,
    the original's size): the texture's keyed texels, which a car's opaque faces show (the original's are the key's colour, the
    pack's the colour bled under them); within the field's two texels outside the outline they take the dark side's own colour, from
    beyond the key, so a panel that ends at a keyed strip ends cleanly against it; keyed texels further out (a chequered band
    across the panel) keep the pack's colour."""
    inside = (field.astype(np.float32) - 128) / 127 * 2
    band = np.abs(inside) < edge
    if valid is not None: band &= np.repeat(np.repeat(valid, s, 0), s, 1)
    outer = inside <= -edge
    if keyed is not None:
        k = np.repeat(np.repeat(keyed, s, 0), s, 1)
        band |= k & (field > 0) & (inside < 0); outer &= ~k   # where the field reaches (it stops 2 texels out), not every keyed texel beyond
    if not band.any(): return px
    rgb = px[..., :3].astype(np.float32)
    a = bleed(rgb, np.where(inside >= edge, 255, 0), passes=int(edge * s) + 4)
    b = bleed(rgb, np.where(outer, 255, 0), passes=3 * s + 4)
    w = np.clip(inside * s + 0.5, 0, 1)[..., None]   # the field climbs 2 original texels = 2 s upscale texels each way
    out = np.where(band[..., None], a * w + b * (1 - w), rgb)
    return np.dstack([np.clip(out + 0.5, 0, 255).astype(np.uint8), px[..., 3]])

def restore_detail(px, field, orig, edge=0.9):
    """--paint-cut's details: inside a detail's smooth outline the original's texels smoothly enlarged (pixel_scale) take the
    upscale's place; the band within `edge` original texels outside it takes the upscale's own colour from beyond the band."""
    s = px.shape[1] // orig.shape[1]
    inside = (field.astype(np.float32) - 128) / 127 * 2
    region = inside >= 0; band = (inside < 0) & (inside > -edge)
    rgb = px[..., :3].astype(np.float32)
    ps = pixel_scale(orig, s)[..., :3].astype(np.float32)
    outer = bleed(rgb, np.where(inside <= -edge, 255, 0), passes=int(edge * s) + 4)
    out = np.where(region[..., None], ps, np.where(band[..., None], outer, rgb))
    return np.dstack([np.clip(out + 0.5, 0, 255).astype(np.uint8), px[..., 3]])

def paint_cut_pack(src, fields, out, only, edge, bottom_up, etcpak):
    """--paint-cut over a pack: each texture with a two-tone field (STEM.pgm) or a detail field (STEM.detail.pgm) in `fields`
    and a .dds in `out` rewritten in place; the file replaced kept in out/.recut-prev/ once."""
    import shutil
    prev = os.path.join(out, ".recut-prev"); os.makedirs(prev, exist_ok=True); done = 0
    stems = sorted({fn[:-4].replace(".detail", "").lower() for fn in os.listdir(fields) if fn.endswith(".pgm")})
    for stem in stems:
        if not any(fnmatch.fnmatch(stem, g) for g in only): continue
        dds, png = os.path.join(out, stem + ".dds"), os.path.join(src, stem + ".png")
        if not os.path.exists(dds) or not os.path.exists(png): continue
        px = np.array(Image.open(dds).convert("RGBA"))
        orig = np.array(Image.open(png).convert("RGBA"))
        if stem in bottom_up: orig = orig[::-1]
        changed = False
        for kind in ("", ".detail"):
            fp = os.path.join(fields, stem + kind + ".pgm")
            if not os.path.exists(fp): continue
            field = np.array(Image.open(fp))
            if px.shape[:2] != field.shape or px.shape[1] % orig.shape[1]: print(f"{stem}{kind}: sizes differ, left"); continue
            if kind == "":
                valid = None
                if (tones := flat_two_tone(orig)) is not None:
                    from scipy import ndimage
                    # a keyed texel counts as a tone: the region's edge along the key is the face's cut, straight in the game
                    both = between_colours(orig[..., :3], tones[0], tones[1]) | (orig[..., 3] < 128)   # the tones and the anti-aliased texels between
                    valid = ndimage.binary_erosion(both, iterations=2, border_value=1)   # the two texels round the edge are the tones
                px = paint_cut(px, field, px.shape[1] // orig.shape[1], edge, valid, orig[..., 3] < 128)
            else: px = restore_detail(px, field, orig, edge)
            changed = True
        if not changed: continue
        if not os.path.exists(os.path.join(prev, stem + ".dds")): shutil.copy2(dds, os.path.join(prev, stem + ".dds"))
        write_dds(dds + ".part", px, etcpak); os.replace(dds + ".part", dds); done += 1
    print(f"{done} painted edges and details recut in {out} (the files replaced in {prev})")

def write_out(px, out, flip, dds):
    """The finished RGBA (upright) as out.dds (BC7, in the stored row order) or out.png."""
    if dds and px.shape[0] % 4 == 0 and px.shape[1] % 4 == 0:
        import etcpak
        write_dds(out + ".part", px[::-1] if flip else px, etcpak); os.replace(out + ".part", out + ".dds")
    else:
        Image.fromarray(px, "RGBA").save(out + ".part.png"); os.replace(out + ".part.png", out + ".png")

_neighbours_seen = {}
def neighbour_rgba(src, stem):
    """A neighbour's original (upright RGBA) from the export, or None."""
    if stem not in _neighbours_seen:
        p = os.path.join(src, stem + ".png")
        _neighbours_seen[stem] = np.array(Image.open(p).convert("RGBA")) if os.path.exists(p) else None
    return _neighbours_seen[stem]

def with_context(im, plan, runner, colour, cm, scale, src):
    """--neighbours: the texture upscaled inside its context canvas (context_canvas, CONTEXT texels a side), so the model
    sees at each border the picture that meets it in the game, not a mirror of itself; then the second model (--then, for
    the run's own colour model), the colour match and the resize to `scale` with CONTEXT_LATE texels of context still on,
    cropped to the texture last. RGBA at `scale` times the original (finish cuts the alpha and bleeds)."""
    m = CONTEXT; late = min(CONTEXT_LATE, m)
    canvas = context_canvas(im, plan, m, lambda nb: neighbour_rgba(src, nb))
    big = runner.run(canvas, colour)
    f = big.shape[1] // canvas.shape[1]
    big, canvas = trim(big, (m - late) * f), trim(canvas, m - late)
    if runner.then_file and not colour: big = runner.then(big)
    if cm: big = colour_match(big, canvas)
    if big.shape[1] != canvas.shape[1] * scale:
        W, H = canvas.shape[1] * scale, canvas.shape[0] * scale
        big = np.dstack([np.array(Image.fromarray(big[..., :3]).resize((W, H), Image.LANCZOS)),
                         np.array(Image.fromarray(big[..., 3]).resize((W, H), Image.BOX))])
    return trim(big, late * scale)

# options of the run that one() reads (set by main, and in each worker of the process pool by its initializer)
OPTS = {"masters_out": None, "family_masters": None, "x2_model": None, "panels": None, "bottom_up": frozenset()}

def set_opts(opts):
    OPTS.update(opts)

def second_pass(run_model, big):
    """A family model's 4x taken to 8x through the --x2-model (2xHDCube_Compact: the masters' second pass), alpha enlarged on its own."""
    return run_model.run(big, OPTS["x2_model"])

def globs_of(spec):
    """--only / --skip: comma-separated globs, each of which may be @FILE (globs one a line, # comments)."""
    out = []
    for g in (g.strip() for g in spec.split(",")):
        if g.startswith("@"):
            with open(g[1:]) as f: out += [l.strip().lower() for l in f if l.strip() and not l.startswith("#")]
        elif g: out.append(g.lower())
    return out

def family_of(stem, table, alpha_all):
    """(colour model file or None, alpha step, listed) for a texture: its row of the family table, else the run's."""
    for name, globs, colour, alpha in table:
        if matches(stem, globs): return (colour, alpha or alpha_all, True), name
    return ((None, True, False), None) if alpha_all else (None, None)

def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("src", nargs="?", help="the folder `i76 export-textures` wrote")
    ap.add_argument("--out", default=None, help="where the upscales go (default: the game's tex-world-Nx folder, N the --scale)")
    ap.add_argument("--from", dest="frm", help="repack the 4x PNGs of a pack made earlier instead of running the model")
    ap.add_argument("--model", help="a spandrel-loadable model file (default: download " + MODEL + ")")
    ap.add_argument("--device", default=None, help="cuda or cpu (default: cuda when available)")
    ap.add_argument("--only", default="*", help="globs of texture names to do (comma-separated, or @FILE of globs one a line), e.g. 'pp11*' for one car")
    ap.add_argument("--skip", default="", help="globs of texture names to leave out (comma-separated or @FILE)")
    ap.add_argument("--covers", default=None, help="the pack holds only some textures and the game serves the rest from the next size down"
                    " (tex-world-4x): pack.json's partial and covers, the words the HD Textures row shows, e.g. 'cockpit & cars'")
    ap.add_argument("--x2-model", default=None, help="a 2x model file in --models-dir (2xHDCube_Compact.pth) taking a family model's 4x to an --scale 8 pack's 8x")
    ap.add_argument("--masters-out", default=None, help="run only the models (the families' colour models, --x2-model, the alpha step) and keep their"
                    " output in this folder as PNGs, for a later run's --family-masters: the GPU part of a build, apart from its CPU part")
    ap.add_argument("--from-models", default="", help="the model files that made the --from pack's PNGs, comma-separated (for pack.json and"
                    " ATTRIBUTION.txt: the 8x masters are 4xTextures_GTAV_rgt-s_dither.pth,2xHDCube_Compact.pth)")
    ap.add_argument("--family-masters", default=None, help="a --masters-out folder: the family textures' model output and alpha step read from it instead of running the models")
    ap.add_argument("--max-size", type=int, default=512, help="skip textures wider or taller than this (the ground sheets)")
    ap.add_argument("--scale", type=int, default=4, choices=(2, 3, 4, 8), help="the world and car textures' size over the original (default 4, the one the HD Textures row offers; 2 and 3 for a developer's comparison; 8 for a partial pack over the 4x, see --covers)")
    ap.add_argument("--full", default="z*", help="globs (comma-separated) of textures kept at the model's 4x (default z*: the cockpit's own art)")
    ap.add_argument("--pixel", default="zdue*,zdse*,znbe*,zmir*", help="globs of pixel art scaled 4x in its own colours instead of by the model, whatever"
                    " their size (default: the weapon and special labels, the ammunition digits, the mirror's frames)")
    ap.add_argument("--no-colour-match", dest="cm", action="store_false", help="write the model's colours as they come (default: its broad"
                    " colour matched back to the original's, its detail kept)")
    ap.add_argument("--self-check", action="store_true", help="test the colour match on a made-up texture and quit")
    ap.add_argument("--format", default="dds", choices=("dds", "png"), help="dds (BC7 with mipmaps, needs etcpak) or png")
    ap.add_argument("--families", action="store_true", help="the cockpit by family: each family of z* art through its own colour model"
                    " and, where the table says, the alpha step (the table COCKPIT in this script)")
    ap.add_argument("--family-table", help="a JSON file of [family, globs, colour model file or null, alpha step] rows to use instead (implies --families)")
    ap.add_argument("--models-dir", default=os.path.join(os.path.expanduser("~/.cache"), "i26", "models"),
                    help="where the family models and the alpha model are (default ~/.cache/i26/models; not downloaded)")
    ap.add_argument("--alpha", action="store_true", help="the alpha step for every keyed texture (default: only the families whose row says so)")
    ap.add_argument("--alpha-model", default=ALPHA_MODEL, help="the alpha model's file (default " + ALPHA_MODEL + " in --models-dir)")
    ap.add_argument("--tile", type=int, default=128, help="model input tile size in texels (default 128; each tile also gets 16 texels of context;"
                    " 0 the whole picture in one pass, its bled colour unrounded: the reference build's first pass, more video memory)")
    ap.add_argument("--then-tile", type=int, default=None, help="the second model's (--then) tile size (default --tile; the reference build's masters 256)")
    ap.add_argument("--precision", default="auto", choices=("auto", "fp32"), help="auto: half precision on a GPU where a model allows it;"
                    " fp32: full precision and no TF32 (the reference build's masters)")
    ap.add_argument("--neighbours", help="an `i76 tex-seams` file: each texture that meets another along a border, or repeats, is upscaled"
                    " inside a canvas of its neighbours' facing texels (or its own, wrapped), --context texels a side, cropped after")
    ap.add_argument("--cells", help="a cockpit layout (the install's vpit_1.elt): each sprite sheet it names is also upscaled a cell at a time, so"
                    " no cell takes in its neighbour's picture (the damage panel's lights, packed edge to edge)")
    ap.add_argument("--panels", default=None, help="--cells: a pack folder holding the panels' upscales at --scale, read when --out has none (default: the user folder's pack of that scale)")
    ap.add_argument("--context", type=int, default=32, help="the context (source texels a side) --neighbours gives the model (default 32)")
    ap.add_argument("--then", dest="then_model", help="a second model over the run's own colour model's output (the route the reference build's"
                    " world textures took: 4xTextures_GTAV then 2xHDCube_Compact.pth, the 8x brought down to --scale); a file in --models-dir")
    ap.add_argument("--recut", default=None, help="a folder of `i76 key-edge FIELDS 4` fields: the pack's keyed textures (in --out) take the game's"
                    " smooth outline as their alpha, their edge the original's colours; nothing is upscaled")
    ap.add_argument("--paint-masks", default=None, help="write each texture's painted two-tone mask (STEM.pgm) and small saturated details' mask"
                    " (STEM.detail.pgm) there, for `i76 key-edge FIELDS N --masks` and --paint-cut")
    ap.add_argument("--mask-rules", default=None, help="--paint-masks: a JSON file of rules saying which masks to keep (tools/hd-recipes/masks-cars.json:"
                    " the two-tone mask, its largest piece, the details, lamps found by colour); a texture no rule names gets none")
    ap.add_argument("--detail-size", type=int, default=40, help="--paint-masks: a saturated detail (a lamp, a badge) is at most this many texels (default 40)")
    ap.add_argument("--paint-cut", default=None, help="a folder of `i76 key-edge --masks` fields: the pack's painted two-tone edges (in --out) follow the"
                    " smooth outline, and its small details are the original's texels smoothly enlarged; each file replaced kept in .recut-prev/")
    ap.add_argument("--recut-edge", type=float, default=0.9, help="--recut's band, in original texels inside the cut, faded to the original's colours (default 0.9; 0 none)")
    ap.add_argument("--jobs", type=int, default=0, help="processes for the steps without a model (default one a core; fewer when memory is short: an 8x picture takes about 1 GB)")
    ap.add_argument("--gpu-share", type=float, default=0.0, help="after each tile idle this many times its time (for a GPU shared with other work)")
    args = ap.parse_args()
    global TILE, THEN_TILE, GPU_SHARE, CONTEXT, PRECISION
    TILE, GPU_SHARE, CONTEXT = (0 if args.tile <= 0 else max(16, args.tile)), max(0.0, args.gpu_share), max(0, args.context)
    THEN_TILE, PRECISION = (None if args.then_tile is None else 0 if args.then_tile <= 0 else max(16, args.then_tile)), args.precision
    if args.out is None: args.out = user_dir(args.scale)
    if args.x2_model and not os.path.isabs(args.x2_model): args.x2_model = os.path.join(args.models_dir, args.x2_model)
    if args.self_check: sys.exit(0 if self_check() else 1)
    if not args.src: ap.error("the folder `i76 export-textures` wrote is needed")
    table = []
    if args.family_table:
        with open(args.family_table) as f: table = [tuple(r) for r in json.load(f)]
    elif args.families: table = COCKPIT
    etcpak = None
    if args.format == "dds":
        try: import etcpak
        except ImportError: print("etcpak not installed (pip install etcpak): writing PNGs, which the game loads more slowly")
    bottom_up = set()
    if os.path.exists(os.path.join(args.src, "bottom-up.txt")):
        with open(os.path.join(args.src, "bottom-up.txt")) as f: bottom_up = {l.strip().lower() for l in f if l.strip()}
    elif etcpak: print("no bottom-up.txt in the export (an export from before it): writing PNGs"); etcpak = None
    if args.paint_masks:
        rules = None
        if args.mask_rules:
            with open(args.mask_rules, encoding="utf-8") as f: rules = json.load(f)["rules"]
        paint_masks_out(args.src, args.paint_masks, globs_of(args.only), bottom_up, args.detail_size, rules); return
    if args.paint_cut:
        if not etcpak: sys.exit("--paint-cut writes .dds: etcpak and bottom-up.txt are needed")
        paint_cut_pack(args.src, args.paint_cut, args.out, globs_of(args.only), args.recut_edge, bottom_up, etcpak); return
    if args.recut:
        if not etcpak: sys.exit("--recut writes .dds: etcpak and bottom-up.txt are needed")
        recut_pack(args.src, args.recut, args.out, globs_of(args.only), args.recut_edge, bottom_up, etcpak); return
    if args.neighbours:
        with open(args.neighbours) as f: NEIGHBOURS.update(neighbour_plan(json.load(f), frozenset(bottom_up)))
        print(f"--neighbours: {len(NEIGHBOURS)} textures get {CONTEXT} texels of context")
    if args.cells:
        with open(args.cells, encoding="latin-1") as f: text = f.read()
        CELLS.update(layout_cells(text)); PLACES.update(layout_places(text))
        print(f"--cells: {len(CELLS)} sprite sheets, {sum(map(len, CELLS.values()))} cells, {sum(map(len, PLACES.values()))} with a place on a panel")
    only, skip = globs_of(args.only), globs_of(args.skip) if args.skip else []
    names = sorted(n for n in os.listdir(args.src) if n.lower().endswith(".png") and any(fnmatch.fnmatch(n.lower()[:-4], g) or fnmatch.fnmatch(n.lower(), g) for g in only)
                   and not any(fnmatch.fnmatch(n.lower()[:-4], g) for g in skip))
    OPTS.update(masters_out=args.masters_out, family_masters=args.family_masters, x2_model=args.x2_model, panels=args.panels, bottom_up=frozenset(bottom_up))
    if args.masters_out: os.makedirs(args.masters_out, exist_ok=True)
    fams = {n: family_of(n[:-4].lower(), table, args.alpha) for n in names}
    order = {row[0]: i for i, row in enumerate(table)}
    names.sort(key=lambda n: (order.get(fams[n][1], len(order)), n))              # a family's textures together: its model loads once
    def kept(n):   # the family model's output (and the alpha step's) already in --family-masters, or a texture the run skips (over --max-size)
        d = args.family_masters
        if d and os.path.exists(os.path.join(d, n[:-4].lower() + ".png")) and n[:-4].lower() not in CELLS: return True
        with Image.open(os.path.join(args.src, n)) as im: return max(im.size) > args.max_size
    needs_model = bool(args.masters_out) or not args.frm or any(f and (f[0] or f[1]) and not kept(n) for n, (f, _) in fams.items()) or bool(NEIGHBOURS)
    runner = None
    if needs_model:
        try: import torch, spandrel
        except ImportError as e: sys.exit(f"{e.name} is not installed: pip install torch spandrel numpy pillow etcpak (docs/hd-textures.md)")
        device = args.device or ("cuda" if torch.cuda.is_available() else "cpu")
        if device == "cpu" and not args.device and shutil_which("nvidia-smi"):
            print(f"torch {torch.__version__} cannot use the NVIDIA card here, so the model runs on the CPU (hours, not minutes); for the card:\n"
                  "    pip install --force-reinstall torch torchvision --index-url https://download.pytorch.org/whl/cu126   (--device cpu hides this note)")
        runner = Runner(device, args.model, args.models_dir, args.alpha_model, args.then_model)
        print(f"models on {device}, " + (f"{TILE} px tiles" if TILE else "whole pictures") + (", fp32" if PRECISION == "fp32" else "") + (f", families: {', '.join(r[0] for r in table)}" if table else "") + (", alpha step on every keyed texture" if args.alpha else ""))
    os.makedirs(args.out, exist_ok=True)
    jobs = [(n, args.src, args.out, args.frm, args.max_size, args.scale, args.full, args.pixel, n[:-4].lower() in bottom_up, etcpak is not None, args.cm)
            + ((fams[n][0],) if fams[n][0] else ()) for n in names]
    done = skipped = 0; t0 = time.time()
    def tick(i, n, ok):
        nonlocal done, skipped
        if not ok: skipped += 1; return
        done += 1; el = time.time() - t0
        print(f"\r{i}/{len(names)} {n}  {el / done:.2f} s each, about {el / done * (len(names) - i) / 60:.0f} min left   ", end="", flush=True)
    if not needs_model:
        # no model: the pictures are independent, one process a core
        import multiprocessing
        with multiprocessing.Pool(args.jobs or None, initializer=set_opts, initargs=(dict(OPTS),)) as pool:   # the workers start without main's OPTS (spawn)
            for i, (n, ok) in enumerate(pool.imap_unordered(one, jobs, chunksize=8), 1): tick(i, n, ok)
    elif args.masters_out and not table:
        for i, j in enumerate(jobs, 1): tick(i, j[0], master(j, runner)[1])
    else:
        for i, j in enumerate(jobs, 1): tick(i, j[0], one(j, runner)[1])
    used = [MODEL + ".pth"] if not args.frm else [f for f in args.from_models.split(",") if f]
    if args.family_masters and os.path.exists(os.path.join(args.family_masters, "models.json")):
        with open(os.path.join(args.family_masters, "models.json")) as f: used += [m for m in json.load(f) if m not in used]
    used += [os.path.basename(m) for m in (runner.used if runner else []) if os.path.basename(m) not in used]
    if args.masters_out:
        # the models' output only: the list of models that made it, for the run that packs it (--family-masters)
        prev = []
        if os.path.exists(os.path.join(args.masters_out, "models.json")):
            with open(os.path.join(args.masters_out, "models.json")) as f: prev = json.load(f)
        with open(os.path.join(args.masters_out, "models.json"), "w") as f: json.dump(prev + [m for m in (runner.used if runner else []) if m not in prev], f)
        print(f"\n{done} kept, {skipped} skipped, in {args.masters_out}"); return
    models = [{"file": f, "model": MODELS.get(f, (f,))[0], "by": MODELS.get(f, (0, "?"))[1], "license": MODELS.get(f, (0, 0, "see its source"))[2],
               "source": MODELS.get(f, (0, 0, 0, "?"))[3]} for f in used]
    attribution = [f"{m['model']} by {m['by']}, {m['license']}, {m['source']}" for m in models]
    if args.frm and not args.from_models: attribution.insert(0, f"colour of the textures without a model of their own: the --from pack ({args.frm}) and its models")
    with open(os.path.join(args.out, "pack.json"), "w") as f:
        json.dump({"name": "Upscaled textures (own machine)", "version": "2", "date": time.strftime("%Y-%m-%d"),
                   "model": MODEL, "model_license": "; ".join(f"{m['model']}: {m['license']}" for m in models) or "CC-BY-4.0",
                   "attribution": " | ".join(attribution) or ATTRIBUTION, "models": models,
                   "families": [{"family": r[0], "globs": r[1], "colour": r[2] or ("--from" if args.frm else MODEL), "alpha_step": bool(r[3])} for r in table],
                   "alpha_step_all": args.alpha, "scale": args.scale, "full_scale": args.full, "pixel": args.pixel, "colour_match": args.cm,
                   "format": "dds-bc7" if etcpak else "png", **({"partial": True, "covers": args.covers} if args.covers else {})}, f, indent=2)
    with open(os.path.join(args.out, "ATTRIBUTION.txt"), "w") as f: f.write("\n".join(attribution or [ATTRIBUTION]) + "\n")
    print(f"\n{done} written, {skipped} skipped, in {args.out}")

if __name__ == "__main__":
    main()
