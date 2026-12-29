#!/usr/bin/env python3
"""Letter an HD texture pack's lettering again from a font (the modern look's "font redraws"), CPU only, in place.

The 1997 art paints its lettering in a few texels (the speedometer's figures, the damage panel's maker's plate, the Piranha's
licence plate and badge); upscaled by a model it comes out soft and blobby. This step takes such a texture as the pack holds it
(tools/upscale-textures.py's output: BC7 .dds or .png), takes the painted letters off (filled from round them, cut out of the
key, or a colour) and sets the same words again from a free font at the pack's resolution, then writes the texture back in the
pack's format, mipmaps made again. The game loads the pack as before: no runtime cost, and the 1997 look, which never draws the
pack, is untouched.

    python3 tools/text-redraws.py SRC_DIR [--pack DIR] [--only GLOB] [--list] [--restore] [--self-check]

The HD menu art's pages (--menu: the shell's records as user://tex-menu holds them, shellbg<N>.webp, specs in
tools/text-redraws/menu/) are lettered the same way, from SRC_DIR as `i76 --install DIR bg SRC_DIR` writes the records (bg<NN>.ppm), and
written back as WebP; their base is kept in tex-menu/.text-base/ alike.

SRC_DIR is the folder `i76 export-textures` wrote (the originals at their own size, and bottom-up.txt, the textures' stored row
order); --pack the pack folder (default: the game's tex-world-4x). One spec a texture family in tools/text-redraws/*.json
(below); each texture it lists is redrawn from its base: the pack's file as the model left it, copied the first time into
PACK/.text-base/ (a sub-folder the game does not look in), so a run can be repeated after a spec changes and --restore puts the
model's files back. pack.json gets a "text_redraws" list (texture, spec, fonts) and ATTRIBUTION.txt a line per font used.
Needs Python 3.10+, numpy, Pillow, and etcpak for .dds (pip install numpy pillow etcpak).

A spec (coordinates in the original's texels, upright, so the same spec serves a 2x, 3x, 4x or 8x pack):
(or, for lettering that runs across textures meeting edge to edge, "panels": {"xb11ftl1": [0, 0], "xb11mdl1": [128, 0], ...} and
"size": [128, 64] in place of "textures": the coordinates are then the whole band's, each texture's top-left at its [x, y], so
a word split by a seam is one run at one size and baseline)
    {"textures": ["zsy_"], "note": "...",
     "ops": [
       {"op": "erase", "rect": [x0, y0, x1, y1], "where": {"lum_below": 60}, "grow": 0.6, "fill": "inpaint"},
       {"op": "text", "text": "MR.DAMAGE", "font": "LeagueGothic", "cap": 7, "center": [203, 54.5], "width": 33,
        "colour": [18, 18, 14], "rotate": 0, "skew": 0, "tracking": 0, "stroke": {"width": 0.5, "colour": [0, 0, 0]},
        "shadow": {"dx": 0.3, "dy": 0.3, "colour": [0, 0, 0], "opacity": 0.5}, "gradient": [[255, 255, 255], [150, 150, 150]],
        "alpha": "keep"}]}
erase: the texels of rect (all, or those of the original matching "where": lum_below / lum_above on the original's brightness,
opaque / keyed on its alpha), grown by "grow" texels, with the pack's texels within "halo": {"within": texels, "lum_below" or
"lum_above"} of them that still look like ink (the upscale's soft edge), made opaque with "opaque": true, filled
("texture": [dx, dy] gives an inpainted hole the grain of the surface that far away: paper, paint): "inpaint" (smoothly from the texels round them), "key" (cut out of
the colour key: alpha 0, its colour "under" when given, else its neighbours'; a car panel shows a keyed texel's colour, the
cockpit's opaque faces draw the key black; "under": "original" the colour the original keeps under its key round there), or an [r, g, b].
smooth: the rect's texels made again from the original's (those matching "where": a dithered light without its letters), each
original texel spread over its pack texels and blurred by a Gaussian of "sigma" texels within the rect (texels not matching
take the blur from round them; with "only": true they keep the pack's): a light the 1997 art shades with a few dithered levels
comes out a smooth fade, where a model makes the dither a mottle; a frame drawn in a few greys comes out smooth, where a model
makes its stair-stepped bevel a white zigzag.
marks: the original's texels of rect matching "where" (a distressed word's cracks: "keyed": true, which a car's panel shows in the
key's black) drawn over the ops before in "colour", each spread over its pack texels and blurred by "sigma" texels, cut at "level"
(default a half; lower keeps a lone texel's mark): the original's marks in their places and sizes, with a smooth outline.
text: the string at cap height "cap" (the font's H), its cap band's middle at "center", squeezed or stretched to "width" texels
(optional), turned "rotate" degrees anticlockwise, slanted "skew" (x shift per unit of height), letters spaced "tracking" caps
apart, trailing "hang" characters (".") hanging outside the centred, squeezed run; the font is a name from tools/text-redraws/fonts/fonts.json (optional "variation": {"Weight": 700}). "alpha": "keep"
(the texture's own key untouched: lettering on an opaque face), "set" (opaque where the lettering covers half a texel or more:
lettering cut into the key, as dial figures over the world) or "cover" (opaque wherever it covers, over "under": a keyed face the
game draws in the key's colour, as the 3D dash's dials). "mirror": true reflects the lettering about its centre (the car's other side,
textured mirrored). "ink": {"opacity": 0.8, "feather": 1.2} draws the run as ink on paper instead: fill and stroke as one
coverage, feathered over "feather" pack pixels and multiplied into the surface at "opacity" (tools/menu-maps.py's ink maps). "quad": [[x, y] x 4] sets the run's box (first letter to last, cap line to baseline) on those four
corners, top-left, top-right, bottom-right, bottom-left, in place of center/width/rotate/skew: a 4-point warp, for
lettering on a bent panel. "box": [x0, y0, x1, y1] sets the run's ink (the fill's extent, ascenders and an apostrophe
included) on that box, the painted letters' own box read off the original, so the lettering is the original's size and in its
place; "fit": "ink" does the same for a "quad". "cap" then only sets the size the font is drawn at (about the box's height).
"embolden": texels added to each side of the letters' strokes (the stroke goes round the thickened letters), where the face's
boldest weight is thinner than the painted letters.
lines: straight strokes and arcs drawn anti-aliased (a dial's graduations: ticks and the scale's line, which a model upscale
leaves wobbly): "segments" [[x0, y0, x1, y1], ...] (or [x0, y0, x1, y1, width, [r, g, b]]) with "width" (texels) and
"colour", ends square ("cap": "butt", as a painted tick's) or "round"; "arcs" [{"center", "radii": [rx, ry], "from", "to"
(degrees clockwise from up), "width", "colour" or "colours": [[angle, [r, g, b]], ...]}]. "alpha" as for text (keep, set,
cover with "under"). Strokes in one op are one layer (where they overlap the most covering one's colour); ops lay over
each other in order, so a line's ticks go in an op after it.
"where": {"ring": {"center", "radii", "inner", "outer", "from", "to"}} limits an erase (or a smooth) to the texels whose
centres lie between "inner" and "outer" texels of an ellipse along the ray from its centre, within the sweep: a dial's
graduation ring without the figures or the bezel beside it.

Fixes that are not lettering (specs with "kind": "fix", in tools/text-redraws/fixes/, recorded in pack.json's "fixes"):
bands: straight anti-aliased bands (a barn door's cross braces, which a model leaves wavy) over a panel: "panels": [{"rect":
[x0, y0, x1, y1], "brace": "light" or "dark", "arms": [[x0, y0, x1, y1, width], ...], "rects": [[x0, y0, x1, y1], ...]}],
"sigma" (a Gaussian softening, pack texels; 0 none). Per panel the pack's old bands are filled from the panel round them
("inpaint": "telea" OpenCV's, the reference build's, needs opencv-python-headless; "own" this tool's), the bands' shape drawn with
exact area coverage, in the original's band colour (its band texels, nearest-filled and enlarged, levelled to the pack's).
"fit": true fits the arms and rects to the original first (scipy's Powell, as they were found; the specs hold the result).
border-recolour: a colour slip along the texture's edge (a 16-bit original's green or blue border): each texel of the "band"
(original texels round the edge) whose chroma (max - min of R, G, B) is over max("min", the interior's "percentile" + "over")
takes the texel mirrored inward across the band's inner edge.
from-original: the original's texels of "rect" enlarged without a model in place of the pack's (a pump's counter window,
which a model fills with made-up glyphs): Lanczos along "smooth" ("y" or "x"), nearest across, blurred "blur" original
texels, feathered in over "feather" texels from "inset" texels inside the rect.
"rows": "stored" gives a spec's coordinates in the texture's stored row order (bottom up where bottom-up.txt says), as the
.dds holds it. "keep_blocks": true re-encodes only the BC7 blocks the ops touched (the rest of the top level kept byte for
byte) and makes the chain from the top level as it then decodes.
"""
import argparse, fnmatch, glob, json, math, os, shutil, struct, sys, time
import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
import dds_mips
from menu_lettering import PAGE_OPS
SPECS = os.path.join(HERE, "text-redraws")
FONTS = os.path.join(SPECS, "fonts")
SS = 4          # supersampling of the lettering (each pack texel is SS x SS samples)
BASE = ".text-base"

def user_pack():
    if sys.platform == "win32": return os.path.join(os.environ.get("APPDATA", ""), "I26", "tex-world-4x")
    if sys.platform == "darwin": return os.path.expanduser("~/Library/Application Support/I26/tex-world-4x")
    return os.path.join(os.environ.get("XDG_DATA_HOME", os.path.expanduser("~/.local/share")), "I26", "tex-world-4x")

# ---- fonts ----

def font_table(fonts_dir=FONTS):
    with open(os.path.join(fonts_dir, "fonts.json"), encoding="utf-8") as f: return json.load(f)

# a face fonts.json marks "system" is not shipped (Arial, the shell's own face: the game also takes it from the machine);
# its file is looked for in I26_ARIAL_DIR when set (as menu_lettering.py), then the system's font folders, Windows' first, then the
# Microsoft core fonts' places elsewhere
SYSTEM_FONT_DIRS = ([os.environ["I26_ARIAL_DIR"]] if os.environ.get("I26_ARIAL_DIR") else []) + [
                    os.path.join(os.environ.get("WINDIR", r"C:\Windows"), "Fonts"), "/usr/share/fonts/truetype/msttcorefonts",
                    "/usr/share/fonts/msttcore", "/usr/share/fonts/corefonts", os.path.expanduser("~/Library/Fonts"),
                    "/Library/Fonts", "/System/Library/Fonts/Supplemental"]

# the free faces are not in the repository: fonts.json pins each one's download ("url", "sha256"), fetched once into this folder
FONT_CACHE = os.environ.get("I26_FONTS_DIR") or os.path.join(os.path.expanduser("~/.cache"), "i26", "fonts")

def _sha256(path):
    import hashlib
    h = hashlib.sha256()
    with open(path, "rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""): h.update(b)
    return h.hexdigest()

def fetch_font(t, cache=None):
    """A free face's file in the font cache (I26_FONTS_DIR, default ~/.cache/i26/fonts): downloaded from fonts.json's "url" the
    first time, refused unless its SHA-256 is the pinned one. None (with a message) when it cannot be had."""
    cache = cache or FONT_CACHE
    p = os.path.join(cache, t["file"])
    if not os.path.exists(p):
        if not t.get("url"): return None
        import urllib.request
        os.makedirs(os.path.dirname(p), exist_ok=True)
        try:
            print(f"font {t['file']}: downloading {t['url']}", file=sys.stderr)
            urllib.request.urlretrieve(t["url"], p + ".part")
        except OSError as e:
            print(f"font {t['file']}: not downloaded ({e}); put the file there by hand: {p}", file=sys.stderr); return None
        os.replace(p + ".part", p)
    if t.get("sha256") and _sha256(p) != t["sha256"]:
        print(f"{p}: SHA-256 is not the one tools/text-redraws/fonts/fonts.json pins: delete it to download it again", file=sys.stderr)
        return None
    return p

def font_path(t, fonts_dir=FONTS):
    """The face's file: a copy in fonts_dir if there is one, else the font cache's (fetch_font); for a "system" face the first
    system font folder that has it. None if none."""
    if not t.get("system"):
        local = os.path.join(fonts_dir, t["file"])
        return local if os.path.exists(local) else fetch_font(t)
    for d in SYSTEM_FONT_DIRS:
        for f in (t["file"], t["file"].lower(), t["file"].upper()):
            if os.path.exists(os.path.join(d, f)): return os.path.join(d, f)
    return None

def face_file(name):
    """A face of fonts.json by name: its file (font_path), or None."""
    return font_path(font_table()[name])

def load_font(name, px, variation=None, fonts_dir=FONTS, table=None):
    t = (table or font_table(fonts_dir))[name]
    path = font_path(t, fonts_dir)
    if path is None: raise SystemExit(f"{name}: {t['file']} is not installed" + (f" (a system face, not shipped: {t.get('source', '')})" if t.get("system") else f" (not downloaded into {FONT_CACHE})"))
    f = ImageFont.truetype(path, max(1, int(round(px))))
    if variation:
        axes = f.get_variation_axes()
        names = [a["name"].decode() if isinstance(a["name"], bytes) else a["name"] for a in axes]
        f.set_variation_by_axes([float(variation.get(n, a["default"])) for n, a in zip(names, axes)])
    return f

def cap_ratio(name, variation=None, fonts_dir=FONTS, table=None):
    f = load_font(name, 400, variation, fonts_dir, table); b = f.getbbox("H", anchor="ls")
    return (b[3] - b[1]) / 400.0

# ---- the lettering's coverage ----

def text_layers(op, W, H, s, fonts_dir=FONTS, table=None):
    """The op's fill, stroke and shadow coverage (float 0..1, H x W at the pack's resolution, s pack pixels a texel) and the
    fill's vertical position in its cap band (0 at the cap line, 1 at the baseline) for a gradient."""
    cap = float(op["cap"]); var = op.get("variation"); name = op["font"]
    px = cap * s * SS / cap_ratio(name, var, fonts_dir, table)
    f = load_font(name, px, var, fonts_dir, table)
    capb = f.getbbox("H", anchor="ls"); cap_px = capb[3] - capb[1]
    text = op["text"]; track = float(op.get("tracking", 0)) * cap_px
    adv = [f.getlength(c) for c in text]
    run = sum(adv) + track * (len(text) - 1)
    stroke = op.get("stroke"); sw = int(round(float(stroke["width"]) * s * SS)) if stroke else 0
    # "embolden": the letters' strokes thickened by that many texels a side (a face's boldest weight thinner than the painting's)
    eb = int(round(float(op.get("embolden", 0)) * s * SS)); sw = sw + eb if stroke else 0
    pad = int(px) + sw + 4
    Wm, Hm = int(run) + 2 * pad, int(px * 2) + 2 * pad
    base_y = pad + int(px * 1.2)
    fill = Image.new("L", (Wm, Hm), 0); df = ImageDraw.Draw(fill)
    strk = Image.new("L", (Wm, Hm), 0) if sw else None; ds = ImageDraw.Draw(strk) if sw else None
    x = pad
    for c, a in zip(text, adv):
        df.text((x, base_y), c, font=f, fill=255, anchor="ls", stroke_width=eb, stroke_fill=255)
        if ds: ds.text((x, base_y), c, font=f, fill=255, anchor="ls", stroke_width=sw, stroke_fill=255)
        x += a + track
    # the mask's reference: the run's middle, the cap band's middle (optical: the cap height, not the em box; trailing
    # "hang" characters, a full stop, left out of the run that is centred and squeezed to "width", so they hang)
    n = len(text.rstrip(op["hang"])) if op.get("hang") else len(text)
    core = sum(adv[:n]) + track * (n - 1)
    rx, ry = pad + core / 2.0, base_y - cap_px / 2.0
    fx = (float(op["width"]) * s * SS / core) if op.get("width") else 1.0
    ang = math.radians(float(op.get("rotate", 0))); skew = float(op.get("skew", 0))
    cx, cy = (float(v) * s for v in op.get("center", (0, 0)))
    # output sample (u, v) at SS x the pack's resolution -> mask point: undo the rotation, the skew and the squeeze
    ca, sa = math.cos(ang), math.sin(ang)
    k = 1.0 / SS
    # d = (u*k - cx, v*k - cy) in pack px; unrotate (anticlockwise on screen = clockwise in y-down coords)
    # x' = ca*dx - sa*dy ; y' = sa*dx + ca*dy   (inverse of a rotation by -ang in y-down space)
    a11, a12, a21, a22 = ca * k, -sa * k, sa * k, ca * k
    b1, b2 = -(ca * cx - sa * cy), -(sa * cx + ca * cy)
    # mask: mx = rx + (x' + skew*y') * SS / fx ; my = ry + y' * SS
    m = SS / fx
    A = (a11 * m + skew * a21 * m, a12 * m + skew * a22 * m, rx + (b1 + skew * b2) * m,
         a21 * SS, a22 * SS, ry + b2 * SS)
    if op.get("mirror"):
        # the lettering seen in a mirror (a texture laid on the car's other side mirrored): reflect about the centre's x
        X = 2 * cx * SS
        A = (-A[0], A[1], A[2] + A[0] * X, -A[3], A[4], A[5] + A[3] * X)
    Pc = tuple(A) + (0.0, 0.0)          # output sample -> mask point, as a projective map (affine so far)
    quad = op.get("quad")
    if op.get("box"):
        x0, y0, x1, y1 = (float(v) for v in op["box"]); quad = [[x0, y0], [x1, y0], [x1, y1], [x0, y1]]
    if quad:
        # a 4-point warp: the run's box (cap line to baseline, first letter to last) onto the quad's corners (TL, TR, BR,
        # BL, the original's texels), for lettering on a bent or tilted panel; with "box", or "fit": "ink", the run's own
        # ink (the fill's extent: ascenders, descenders, an apostrophe) goes on the corners, the painted letters' extent
        if op.get("box") or op.get("fit") == "ink":
            l, t_, r, b = fill.getbbox()
            src = [(l, t_), (r, t_), (r, b), (l, b)]
        else:
            src = [(pad, base_y - cap_px), (pad + run, base_y - cap_px), (pad + run, base_y), (pad, base_y)]
        dst = [(float(x) * s * SS, float(y) * s * SS) for x, y in quad]
        Pc = perspective(dst, src)
    def proj(P, ox=0.0, oy=0.0):
        """P with the output shifted by (ox, oy) pack px (u -> u - ox), normalised."""
        a, b, c, d, e, f, g, h = P; ox *= SS; oy *= SS
        n = 1 - g * ox - h * oy
        return tuple(v / n for v in (a, b, c - a * ox - b * oy, d, e, f - d * ox - e * oy, g, h))
    def warp(img, P):
        big = img.transform((W * SS, H * SS), Image.PERSPECTIVE, P, resample=Image.BILINEAR, fillcolor=0)
        return np.asarray(big.resize((W, H), Image.BOX), np.float32) / 255.0
    cov = warp(fill, Pc)
    st = warp(strk, Pc) if strk else None
    sh = None
    if op.get("shadow"):
        d = op["shadow"]
        sh = warp(strk or fill, proj(Pc, float(d.get("dx", 0)) * s, float(d.get("dy", 0)) * s))
    # the gradient's parameter: each pack pixel's mask y, 0 at the cap line, 1 at the baseline
    vv, uu = np.mgrid[0:H, 0:W].astype(np.float32)
    uu = (uu + 0.5) * SS; vv = (vv + 0.5) * SS
    my = (Pc[3] * uu + Pc[4] * vv + Pc[5]) / (Pc[6] * uu + Pc[7] * vv + 1)
    t = np.clip((my - (base_y - cap_px)) / cap_px, 0, 1)
    return cov, st, sh, t

def perspective(frm, to):
    """The 8 coefficients of the projective map taking the 4 points frm to the 4 points to (PIL's PERSPECTIVE order)."""
    M, r = [], []
    for (u, v), (x, y) in zip(frm, to):
        M.append([u, v, 1, 0, 0, 0, -u * x, -v * x]); r.append(x)
        M.append([0, 0, 0, u, v, 1, -u * y, -v * y]); r.append(y)
    return tuple(np.linalg.solve(np.array(M, np.float64), np.array(r, np.float64)))

# ---- lines (a dial's graduations) ----

def ring_angle(dx, dy):
    """The angle of (dx, dy) about a dial's centre in degrees, 0 up, clockwise on screen (y down), 0..360."""
    return np.degrees(np.arctan2(dx, -dy)) % 360

def in_sweep(a, a0, a1):
    """a (degrees) within the clockwise sweep from a0 to a1."""
    return ((a - a0) % 360) <= ((a1 - a0) % 360 if (a1 - a0) % 360 else 360)

def ring_mask(ring, x0, y0, x1, y1):
    """The texels of x0..x1, y0..y1 (the original's) whose centres lie in a dial's ring: "center", "radii" [rx, ry] (an ellipse,
    the scale's line), "inner" / "outer" texels from it along the ray from the centre, the sweep "from" .. "to" (degrees,
    clockwise from up)."""
    cx, cy = (float(v) for v in ring["center"]); rx, ry = (float(v) for v in ring["radii"])
    yy, xx = np.mgrid[y0:y1, x0:x1].astype(np.float64); dx, dy = xx + 0.5 - cx, yy + 0.5 - cy
    rho = np.hypot(dx / rx, dy / ry); dist = np.hypot(dx, dy)
    d = dist - dist / np.maximum(rho, 1e-9)          # signed distance from the ellipse along the ray
    m = (d >= float(ring.get("inner", -1))) & (d <= float(ring.get("outer", 1)))
    if "from" in ring: m &= in_sweep(ring_angle(dx, dy), float(ring["from"]), float(ring["to"]))
    return m

def arc_segments(arc):
    """An elliptical arc (a dial's scale line) as short segments: [x0, y0, x1, y1, width, colour], each coloured from "colours"
    ([[angle, [r, g, b]], ...], interpolated by angle along the sweep) or "colour"."""
    cx, cy = (float(v) for v in arc["center"]); rx, ry = (float(v) for v in arc["radii"])
    a0 = float(arc["from"]); a1 = a0 + ((float(arc["to"]) - a0) % 360 or 360)
    n = max(8, int(math.ceil((a1 - a0) / float(arc.get("step", 1.0)))))
    stops = arc.get("colours"); out = []
    if stops:
        sa = np.array([a0 + ((float(a) - a0) % 360) for a, _ in stops]); order = np.argsort(sa)
        sa = sa[order]; sc = np.array([stops[i][1] for i in order], np.float32)
    for i in range(n):
        t0, t1 = a0 + (a1 - a0) * i / n, a0 + (a1 - a0) * (i + 1) / n
        p0 = (cx + rx * math.sin(math.radians(t0)), cy - ry * math.cos(math.radians(t0)))
        p1 = (cx + rx * math.sin(math.radians(t1)), cy - ry * math.cos(math.radians(t1)))
        if stops: col = [float(np.interp((t0 + t1) / 2, sa, sc[:, k])) for k in range(3)]
        else: col = arc.get("colour", [255, 255, 255])
        out.append([p0[0], p0[1], p1[0], p1[1], float(arc["width"]), col, "round"])
    return out

def lines_layer(op, W, H, s):
    """A "lines" op's coverage (H x W, 0..1, anti-aliased: SS x SS samples a pack texel) and colour (H x W x 3): its "segments"
    ([x0, y0, x1, y1] in the original's texels, or [x0, y0, x1, y1, width, colour]), "width" and "colour" for those that do
    not say, ends cut square ("cap": "butt", a painted tick's) or "round"; and its "arcs" (arc_segments). Where strokes
    overlap the most covering one's colour wins."""
    segs = []
    for g in op.get("segments", []):
        w = float(g[4]) if len(g) > 4 else float(op["width"]); c = g[5] if len(g) > 5 else op.get("colour", [255, 255, 255])
        segs.append([float(v) for v in g[:4]] + [w, c, op.get("cap", "butt")])
    for arc in op.get("arcs", []): segs += arc_segments(arc)
    cov = np.zeros((H, W), np.float32); col = np.zeros((H, W, 3), np.float32)
    for x0, y0, x1, y1, w, c, cap in segs:
        x0, y0, x1, y1, hw = x0 * s, y0 * s, x1 * s, y1 * s, w * s / 2
        pad = hw + 2
        bx0, by0 = max(0, int(math.floor(min(x0, x1) - pad))), max(0, int(math.floor(min(y0, y1) - pad)))
        bx1, by1 = min(W, int(math.ceil(max(x0, x1) + pad))), min(H, int(math.ceil(max(y0, y1) + pad)))
        if bx1 <= bx0 or by1 <= by0: continue
        v, u = np.mgrid[by0 * SS:by1 * SS, bx0 * SS:bx1 * SS].astype(np.float64)
        u = (u + 0.5) / SS; v = (v + 0.5) / SS                     # sample centres in pack pixels
        L = math.hypot(x1 - x0, y1 - y0); ux, uy = ((x1 - x0) / L, (y1 - y0) / L) if L > 0 else (1.0, 0.0)
        t = (u - x0) * ux + (v - y0) * uy; p = -(u - x0) * uy + (v - y0) * ux
        if cap == "round": sd = np.hypot(np.clip(t, 0, L) - t, p) - hw
        else: sd = np.maximum(np.abs(p) - hw, np.abs(t - L / 2) - L / 2)
        c1 = np.clip(0.5 - sd * SS, 0, 1)
        c1 = c1.reshape(by1 - by0, SS, bx1 - bx0, SS).mean(axis=(1, 3)).astype(np.float32)
        sub = cov[by0:by1, bx0:bx1]; win = c1 > sub
        col[by0:by1, bx0:bx1][win] = np.asarray(c, np.float32)
        cov[by0:by1, bx0:bx1] = np.maximum(sub, c1)
    return cov, col

# ---- erasing ----

def grow_mask(m, r):
    """Dilate a boolean mask by r pixels (a disc)."""
    if r <= 0: return m
    out = m.copy(); ri = int(math.ceil(r))
    for dy in range(-ri, ri + 1):
        for dx in range(-ri, ri + 1):
            if dx * dx + dy * dy > r * r + 1e-6: continue
            sh = np.zeros_like(m)
            ys = slice(max(0, dy), m.shape[0] + min(0, dy)); yd = slice(max(0, -dy), m.shape[0] + min(0, -dy))
            xs = slice(max(0, dx), m.shape[1] + min(0, dx)); xd = slice(max(0, -dx), m.shape[1] + min(0, -dx))
            sh[ys, xs] = m[yd, xd]; out |= sh
    return out

def relax_passes(s):
    """The inpaint's relaxing passes at a pack scale s: 24 at 4x, growing with the square of the scale so the smoothing reaches
    as far in the original's texels at 8x (a Jacobi pass spreads about one texel; its reach grows as the root of the passes)."""
    return max(24, int(round(24 * (s / 4) ** 2)))

def inpaint(rgb, hole, iters=None):
    """Fill the hole's texels smoothly from round it (repeated averaging of the known 4-neighbours, then relaxed)."""
    rgb = rgb.astype(np.float32).copy(); known = ~hole
    if not hole.any() or not known.any(): return rgb
    # onion peel: each pass fills the hole's rim from its known neighbours
    k = known.copy()
    while not k.all():
        pad = np.pad(rgb, ((1, 1), (1, 1), (0, 0)), mode="edge"); kp = np.pad(k, 1, mode="edge")
        acc = np.zeros_like(rgb); cnt = np.zeros(k.shape, np.float32)
        for dy, dx in ((-1, 0), (1, 0), (0, -1), (0, 1), (-1, -1), (-1, 1), (1, -1), (1, 1)):
            s = pad[1 + dy:1 + dy + k.shape[0], 1 + dx:1 + dx + k.shape[1]]; sm = kp[1 + dy:1 + dy + k.shape[0], 1 + dx:1 + dx + k.shape[1]]
            acc += s * sm[..., None]; cnt += sm
        rim = (~k) & (cnt > 0)
        if not rim.any(): break
        rgb[rim] = acc[rim] / cnt[rim][..., None]; k |= rim
    # relax inside the hole (a few Jacobi passes) so the peel's streaks smooth out
    for _ in range(iters if iters is not None else 24):
        pad = np.pad(rgb, ((1, 1), (1, 1), (0, 0)), mode="edge")
        avg = (pad[:-2, 1:-1] + pad[2:, 1:-1] + pad[1:-1, :-2] + pad[1:-1, 2:]) / 4
        rgb[hole] = avg[hole]
    return rgb

def gauss2(a, sigma):
    """a (H x W x C float) blurred by a Gaussian of sigma texels, mirrored at its own border (nothing from outside it)."""
    r = max(1, int(math.ceil(3 * sigma))); x = np.arange(-r, r + 1, dtype=np.float32)
    g = np.exp(-x * x / (2 * sigma * sigma)); g /= g.sum()
    for ax in (0, 1):
        n = a.shape[ax]; pad = [(0, 0)] * a.ndim; pad[ax] = (r, r)
        p = np.pad(a, pad, mode="symmetric" if r >= n else "reflect")
        a = sum(g[i] * np.take(p, np.arange(i, i + n), axis=ax) for i in range(2 * r + 1))
    return a

def where_mask(orig, rect, where):
    """The original's texels in rect matching `where` (all of rect for none), as a boolean mask at the original's size."""
    h, w = orig.shape[:2]
    m = np.zeros((h, w), bool)
    x0, y0, x1, y1 = (int(round(v)) for v in rect)
    x0, y0, x1, y1 = max(0, x0), max(0, y0), min(w, x1), min(h, y1)
    if x1 <= x0 or y1 <= y0: return m
    sub = np.ones((y1 - y0, x1 - x0), bool)
    if where:
        o = orig[y0:y1, x0:x1].astype(np.float32); lum = o[..., :3].mean(axis=2); a = o[..., 3]
        if "lum_below" in where: sub &= lum < float(where["lum_below"])
        if "lum_above" in where: sub &= lum > float(where["lum_above"])
        if where.get("opaque"): sub &= a > 0
        if where.get("keyed"): sub &= a == 0
        if "ring" in where: sub &= ring_mask(where["ring"], x0, y0, x1, y1)
    m[y0:y1, x0:x1] = sub
    return m

# ---- fixes: bands, border-recolour, from-original ----

def band_cover(params, nar, nrect, W, H, scale, ss=8):
    """Area coverage (H*scale x W*scale) of the union of nar thick segments (x0, y0, x1, y1, width) and nrect rects (x0, y0,
    x1, y1), in a W x H panel's texels, ss x ss samples a pack texel."""
    k = scale * ss; im = Image.new("L", (W * k, H * k), 0); d = ImageDraw.Draw(im)
    p = list(params)
    for i in range(nar):
        x0, y0, x1, y1, w = p[i * 5:i * 5 + 5]
        dx, dy = x1 - x0, y1 - y0; L = max(np.hypot(dx, dy), 1e-6); nx, ny = -dy / L * w / 2, dx / L * w / 2
        d.polygon([((x0 + nx) * k, (y0 + ny) * k), ((x1 + nx) * k, (y1 + ny) * k), ((x1 - nx) * k, (y1 - ny) * k), ((x0 - nx) * k, (y0 - ny) * k)], fill=255)
    for j in range(nrect):
        x0, y0, x1, y1 = p[nar * 5 + j * 4:nar * 5 + j * 4 + 4]
        d.rectangle([x0 * k, y0 * k, x1 * k - 1, y1 * k - 1], fill=255)
    a = np.asarray(im, np.float32) / 255
    return a.reshape(H * scale, ss, W * scale, ss).mean((1, 3))

def band_axis(rgb, light):
    """Each texel's place between the panel's colour (0) and the band's (1): the panel the darker or lighter colour by luma."""
    lum = rgb.mean(-1); lo, hi = np.percentile(lum, 35), np.percentile(lum, 75)
    dark_c = np.median(rgb[lum <= lo], 0); light_c = np.median(rgb[lum >= hi], 0)
    P, B = (dark_c, light_c) if light else (light_c, dark_c)
    v = B - P; f = np.clip(((rgb - P) * v).sum(-1) / (v * v).sum(), 0, 1)
    return f, P, B

def resize_linear(a, w, h):
    """An (h0, w0, c) float32 picture to w x h, bilinear with pixel centres at half-texels and edges repeated (OpenCV's INTER_LINEAR)."""
    h0, w0 = a.shape[:2]
    def coords(n, n0):
        x = np.maximum((np.arange(n, dtype=np.float32) + np.float32(0.5)) * np.float32(n0 / n) - np.float32(0.5), np.float32(0))
        i = np.minimum(np.floor(x).astype(int), n0 - 1); f = x - i; j = np.minimum(i + 1, n0 - 1)
        return i, j, f.astype(np.float32)
    yi, yj, fy = coords(h, h0); xi, xj, fx = coords(w, w0)
    top = a[yi][:, xi] * (1 - fx)[None, :, None] + a[yi][:, xj] * fx[None, :, None]
    bot = a[yj][:, xi] * (1 - fx)[None, :, None] + a[yj][:, xj] * fx[None, :, None]
    return (top * (1 - fy)[:, None, None] + bot * fy[:, None, None]).astype(np.float32)

def bands(rgb, orig, op, s):
    """The bands op over rgb (float32, the pack's) in place; orig the original's RGBA. Returns the texels it drew over."""
    from scipy import ndimage
    telea = op.get("inpaint", "own") == "telea"
    if telea:
        try: import cv2
        except ImportError: raise SystemExit('a "bands" fix with "inpaint": "telea" needs OpenCV: pip install opencv-python-headless')
    K = int(round(s)); sigma = float(op.get("sigma", 0)); o = orig[..., :3].astype(np.float32)
    pack = np.clip(rgb + 0.5, 0, 255).astype(np.uint8); touched = np.zeros(rgb.shape[:2], bool)
    for pn in op["panels"]:
        x0, y0, x1, y1 = pn["rect"]; W, H = x1 - x0, y1 - y0; light = pn.get("brace", "light") == "light"
        f, _, _ = band_axis(o[y0:y1, x0:x1], light)
        arms = [[ax0 - x0, ay0 - y0, ax1 - x0, ay1 - y0, w] for ax0, ay0, ax1, ay1, w in pn.get("arms", [])]
        rects = [[rx0 - x0, ry0 - y0, rx1 - x0, ry1 - y0] for rx0, ry0, rx1, ry1 in pn.get("rects", [])]
        p = np.array(sum(arms, []) + sum(rects, []), np.float64); nar, nre = len(arms), len(rects)
        if op.get("fit"):
            from scipy import optimize
            cost = lambda q: float(((band_cover(q, nar, nre, W, H, 1) - f) ** 2).sum())
            p = optimize.minimize(cost, p, method="Powell", options={"xtol": 0.01, "ftol": 1e-4, "maxfev": 6000}).x
        cov = band_cover(p, nar, nre, W, H, K, ss=4)
        rgb4 = pack[y0 * K:y1 * K, x0 * K:x1 * K, :3].astype(np.float32)
        f4, _, _ = band_axis(rgb4, light)
        # the pack's panel with its old bands out: those texels (and a margin) filled from the panel's own; the texels round
        # the panel unknown too, so the frame cannot bleed in
        M = 12; Y0, X0 = y0 * K - M, x0 * K - M; Y1, X1 = y1 * K + M, x1 * K + M
        big = pack[max(Y0, 0):Y1, max(X0, 0):X1, :3].copy(); oy, ox = y0 * K - max(Y0, 0), x0 * K - max(X0, 0)
        mask = np.ones(big.shape[:2], np.uint8)
        inner = ndimage.binary_dilation((f4 > 0.15) | (cov > 0.02), structure=np.ones((7, 7), bool)).astype(np.uint8)
        mask[oy:oy + H * K, ox:ox + W * K] = inner
        if telea: under = cv2.inpaint(np.ascontiguousarray(big[..., ::-1]), mask, 5, cv2.INPAINT_TELEA)[..., ::-1]
        else: under = inpaint(big, mask > 0, relax_passes(s))
        under = under[oy:oy + H * K, ox:ox + W * K].astype(np.float32)
        # the band's colour: the original's band texels, nearest-filled, enlarged, levelled to the pack's band colour
        src = o[y0:y1, x0:x1]; core = f > 0.8
        if core.sum() == 0: core = f > 0.5
        idx = ndimage.distance_transform_edt(~core, return_indices=True)[1]
        fill = src[idx[0], idx[1]]
        col4 = cv2.resize(fill, (W * K, H * K), interpolation=cv2.INTER_LINEAR) if telea else resize_linear(fill, W * K, H * K)
        sel4 = f4 > 0.85
        if sel4.sum() > 20: col4 += np.median(rgb4[sel4], 0) - np.median(col4[sel4], 0)
        c = cov if sigma == 0 else (cv2.GaussianBlur(cov, (0, 0), sigma) if telea else gauss2(cov[..., None], sigma)[..., 0])
        c = c[..., None]
        rgb[y0 * K:y1 * K, x0 * K:x1 * K] = under * (1 - c) + col4 * c
        touched[y0 * K:y1 * K, x0 * K:x1 * K] = True
    return touched

def border_recolour(rgb, op, s):
    """The border-recolour op over rgb (float32) in place; returns the texels it recoloured."""
    top = np.clip(rgb + 0.5, 0, 255).astype(int)
    h, w = top.shape[:2]; band = int(op.get("band", 3)) * int(round(s))
    chroma = top.max(axis=2) - top.min(axis=2)
    inner = chroma[band:h - band, band:w - band]
    thr = max(int(op.get("min", 12)), int(np.percentile(inner, float(op.get("percentile", 99.5)))) + int(op.get("over", 3)))
    ys, xs = np.mgrid[0:h, 0:w]
    dist = np.minimum(np.minimum(xs, w - 1 - xs), np.minimum(ys, h - 1 - ys))
    bad = (dist < band) & (chroma > thr)
    y, x = np.nonzero(bad)
    # mirrored across the band's inner edge, each way the texel is in the band (a corner both ways)
    tx = np.where(x < band, 2 * band - 1 - x, np.where(w - 1 - x < band, w - 1 - (2 * band - 1 - (w - 1 - x)), x))
    ty = np.where(y < band, 2 * band - 1 - y, np.where(h - 1 - y < band, h - 1 - (2 * band - 1 - (h - 1 - y)), y))
    rgb[y, x] = top[ty, tx].astype(np.float32)
    return bad

def from_original(rgb, orig, op, s):
    """The from-original op over rgb (float32) in place; returns the texels it changed."""
    K = int(round(s)); x0, y0, x1, y1 = (int(v) for v in op["rect"])
    H, W = rgb.shape[:2]
    reg = Image.fromarray(np.ascontiguousarray(orig[y0:y1, x0:x1, :3]))
    if op.get("smooth", "y") == "y": reg = reg.resize((x1 - x0, (y1 - y0) * K), Image.LANCZOS)
    else: reg = reg.resize(((x1 - x0) * K, y1 - y0), Image.LANCZOS)
    reg = reg.resize(((x1 - x0) * K, (y1 - y0) * K), Image.NEAREST)
    if op.get("blur", 0): reg = reg.filter(ImageFilter.GaussianBlur(float(op["blur"]) * s))
    reg = np.array(reg).astype(np.float32)
    inset = int(round(float(op.get("inset", 0.5)) * s))
    m = np.zeros((H, W), np.float32); m[y0 * K + inset:y1 * K - inset, x0 * K + inset:x1 * K - inset] = 1
    m = np.array(Image.fromarray((m * 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(float(op.get("feather", 0.375)) * s)))[..., None] / 255.0
    full = rgb.copy(); full[y0 * K:y1 * K, x0 * K:x1 * K] = reg
    rgb[...] = full * m + rgb * (1 - m)
    return m[..., 0] > 0

def apply_ops(px, orig, ops, fonts_dir=FONTS, table=None, touched=None, ctx=None):
    """px: the pack's texture (H x W x 4 uint8, upright); orig: the original (h x w x 4). Returns the redrawn RGBA. touched:
    a boolean H x W array the fixes mark the texels they changed in (for "keep_blocks"). ctx: the HD menu art's build
    (tools/menu-pack.py: the export and the pack folders), for the page ops of tools/menu_lettering.py (retype, reset,
    key-marks, title), which work on a whole page's colour and keep its alpha."""
    H, W = px.shape[:2]; s = W / orig.shape[1]
    rgb = px[..., :3].astype(np.float32); alpha = px[..., 3].copy()
    grain = []          # (hole, [dx, dy]) of the run's erasures that take a surface's grain
    pending = None      # consecutive inpaint erasures fill as one hole, so none fills from another's letters
    rebleed = np.zeros(alpha.shape, bool)   # texels newly cut into the key with no colour given: coloured from round them at the end
    for i, op in enumerate(ops):
        kind = op["op"]
        if kind == "erase":
            m = where_mask(orig, op["rect"], op.get("where"))
            big = np.repeat(np.repeat(m, int(round(s)), axis=0), int(round(s)), axis=1)[:H, :W]
            x0, y0, x1, y1 = (v * s for v in op["rect"])
            clip = np.zeros_like(big); clip[int(y0):int(math.ceil(y1)), int(x0):int(math.ceil(x1))] = True
            hole = grow_mask(big, float(op.get("grow", 0)) * s) & (clip if op.get("clip", True) else True)
            if op.get("halo"):
                # the upscale's soft edge round the painted letters: the pack's texels near the hole that still look like ink
                hl = op["halo"]; near = grow_mask(hole, float(hl.get("within", 1)) * s) & ~hole
                lum = rgb.mean(axis=2)
                ink = np.ones_like(near)
                if "lum_below" in hl: ink &= lum < float(hl["lum_below"])
                if "lum_above" in hl: ink &= lum > float(hl["lum_above"])
                hole = hole | (near & ink)
            if op.get("opaque"): alpha[hole] = 255           # keyed texels in the hole become part of the face
            fill = op.get("fill", "inpaint")
            if fill == "inpaint":
                pending = hole if pending is None else pending | hole
                if op.get("texture"): grain.append((hole, op["texture"]))
                nxt = ops[i + 1] if i + 1 < len(ops) else None
                if not (nxt and nxt["op"] == "erase" and nxt.get("fill", "inpaint") == "inpaint"):
                    rgb = inpaint(rgb, pending, relax_passes(s)); pending = None
                    # the inpaint is smooth: give each hole the grain of the surface beside it (the pack's own detail,
                    # its high frequencies, from the texels "texture": [dx, dy] texels away)
                    if grain:
                        blur = np.asarray(Image.fromarray(np.clip(rgb + 0.5, 0, 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(0.4 * s)), np.float32)
                        hp = rgb - blur
                        for h, (gx, gy) in grain:
                            dx, dy = int(round(float(gx) * s)), int(round(float(gy) * s))
                            sh = np.roll(np.roll(hp, -dy, axis=0), -dx, axis=1)
                            rgb[h] += sh[h]
                        grain = []
            elif fill == "key":
                alpha[hole] = 0
                if op.get("under") == "original":
                    # the colour the original keeps under its key (what the 1997 look shows round its letters), its keyed texels'
                    # spread over the opaque ones, each texel over its pack texels: no pale ghost of the model's chrome bled there
                    k = int(round(s)); o = bleed(orig[..., :3], (orig[..., 3] == 0).astype(np.uint8), passes=max(orig.shape[:2]))
                    o = np.repeat(np.repeat(o, k, axis=0), k, axis=1)[:H, :W]
                    rgb[hole] = o[hole]; rebleed &= ~hole
                elif "under" in op: rgb[hole] = op["under"]; rebleed &= ~hole
                else: rebleed |= hole
            else:
                rgb[hole] = fill
        elif kind == "text":
            cov, st, sh, t = text_layers(op, W, H, s, fonts_dir, table)
            mode = op.get("alpha", "keep")
            allc = np.maximum(cov, st) if st is not None else cov
            if sh is not None: allc = np.maximum(allc, sh * float(op["shadow"].get("opacity", 0.6)))
            rebleed &= ~(allc > 0.02)          # the lettering's own edge colour stays
            if mode == "cover":
                under = np.array(op.get("under", [0, 0, 0]), np.float32)
                newly = (alpha == 0) & (allc > 0.02)
                rgb[newly] = under; alpha[newly] = 255
            def comp(c, colour, opacity=1.0):
                nonlocal rgb
                a = (c * opacity)[..., None]
                rgb = rgb * (1 - a) + np.asarray(colour, np.float32) * a
            if op.get("ink"):
                # ink on paper: fill and stroke as one coverage, feathered, multiplied into the surface at the ink's opacity
                ik = op["ink"]; a = np.maximum(cov, st) if st is not None else cov
                fe = float(ik.get("feather", 0))
                if fe > 0: a = np.asarray(Image.fromarray(np.clip(a * 255 + 0.5, 0, 255).astype(np.uint8)).filter(ImageFilter.GaussianBlur(fe / 2.0)), np.float32) / 255.0
                a = (a * float(ik.get("opacity", 1.0)))[..., None]
                rgb = rgb * (1 - a * (1 - np.asarray(op.get("colour", [0, 0, 0]), np.float32) / 255.0))
            else:
                if sh is not None: comp(sh, op["shadow"].get("colour", [0, 0, 0]), float(op["shadow"].get("opacity", 0.6)))
                if st is not None: comp(st, op["stroke"].get("colour", [0, 0, 0]))
            if op.get("ink"): pass
            elif op.get("gradient"):
                g0, g1 = (np.asarray(c, np.float32) for c in op["gradient"])
                col = g0 * (1 - t[..., None]) + g1 * t[..., None]
                a = cov[..., None]; rgb = rgb * (1 - a) + col * a
            else:
                comp(cov, op.get("colour", [0, 0, 0]))
            if mode == "set":
                on = allc >= 0.5
                alpha[on] = 255
                # a texel the lettering half covers stays in the key: its colour is the lettering's, for the filter
            elif mode not in ("keep", "cover"):
                raise ValueError(f"alpha {mode!r}: keep, set or cover")
        elif kind == "smooth":
            x0, y0, x1, y1 = (int(round(v * s)) for v in op["rect"])
            m = where_mask(orig, op["rect"], op.get("where"))
            k = int(round(s))
            o = np.repeat(np.repeat(orig[..., :3].astype(np.float32), k, axis=0), k, axis=1)[y0:y1, x0:x1]
            w = np.repeat(np.repeat(m, k, axis=0), k, axis=1)[y0:y1, x0:x1].astype(np.float32)
            sig = float(op.get("sigma", 1.2)) * s
            num = gauss2(o * w[..., None], sig); den = gauss2(w[..., None], sig)
            sm = num / np.maximum(den, 1e-6)
            if op.get("only"): sub = rgb[y0:y1, x0:x1]; sub[w > 0] = sm[w > 0]
            else: rgb[y0:y1, x0:x1] = sm
        elif kind == "marks":
            # the original's small painted marks (a distressed word's cracks, keyed texels a car's panel shows black) over what
            # the ops drew before: each matching texel spread over its pack texels, blurred by "sigma" texels and cut at "level", so
            # the marks keep the original's places and sizes with a smooth outline instead of the model's blotches
            m = where_mask(orig, op["rect"], op.get("where")).astype(np.float32)
            k = int(round(s)); big = np.repeat(np.repeat(m, k, axis=0), k, axis=1)[:H, :W]
            sig = float(op.get("sigma", 0.5)) * s
            soft = gauss2(big[..., None], sig)[..., 0]
            edge = max(0.5, 0.35 * s)              # the cut's width in pack texels, about a third of an original texel
            lv = float(op.get("level", 0.5))     # the cut: under half keeps a lone texel's mark (its blur peaks under half)
            a = np.clip((soft - lv) * (sig / edge) * 2.5 + 0.5, 0, 1)[..., None]
            rgb = rgb * (1 - a) + np.asarray(op.get("colour", [0, 0, 0]), np.float32) * a
        elif kind == "lines":
            cov, col = lines_layer(op, W, H, s)
            mode = op.get("alpha", "keep")
            rebleed &= ~(cov > 0.02)
            if mode == "cover":
                newly = (alpha == 0) & (cov > 0.02)
                rgb[newly] = np.array(op.get("under", [0, 0, 0]), np.float32); alpha[newly] = 255
            a = cov[..., None]; rgb = rgb * (1 - a) + col * a
            if mode == "set": alpha[cov >= 0.5] = 255
            elif mode not in ("keep", "cover"): raise ValueError(f"alpha {mode!r}: keep, set or cover")
        elif kind in ("bands", "border-recolour", "from-original"):
            t = (bands(rgb, orig, op, s) if kind == "bands" else border_recolour(rgb, op, s) if kind == "border-recolour"
                 else from_original(rgb, orig, op, s))
            if touched is not None: touched |= t
        elif kind in PAGE_OPS:
            if pending is not None: rgb = inpaint(rgb, pending, relax_passes(s)); pending = None
            page = np.clip(rgb + 0.5, 0, 255).astype(np.uint8)
            rgb = PAGE_OPS[kind](page, np.ascontiguousarray(orig[..., :3]), op, ctx or {}).astype(np.float32)
        else:
            raise ValueError(f"op {kind!r}: erase, text, smooth, marks, lines, bands, border-recolour, from-original, " + ", ".join(PAGE_OPS))
    # the key's colour stays as the pack has it (a car's panel, which does not honour the key, shows it); only texels newly
    # cut into the key without a colour take their neighbours' (the mipmaps and filtering see no seam)
    if rebleed.any(): rgb = bleed(rgb, (~rebleed).astype(np.uint8))
    return np.dstack([np.clip(rgb + 0.5, 0, 255).astype(np.uint8), alpha.astype(np.uint8)])

def bleed(rgb, alpha, passes=64):
    """The keyed texels take their opaque neighbours' colour (as tools/upscale-textures.py leaves them), for the mipmaps."""
    rgb = rgb.astype(np.float32); m = alpha > 0
    for _ in range(passes):
        if m.all() or not m.any(): break
        pad = np.pad(rgb, ((1, 1), (1, 1), (0, 0)), mode="edge"); mp = np.pad(m, 1, mode="edge")
        acc = np.zeros_like(rgb); cnt = np.zeros(m.shape, np.float32)
        for dy in (-1, 0, 1):
            for dx in (-1, 0, 1):
                sl = pad[1 + dy:1 + dy + rgb.shape[0], 1 + dx:1 + dx + rgb.shape[1]]
                sm = mp[1 + dy:1 + dy + m.shape[0], 1 + dx:1 + dx + m.shape[1]]
                acc += sl * sm[..., None]; cnt += sm
        fill = (~m) & (cnt > 0)
        rgb[fill] = acc[fill] / cnt[fill][..., None]; m = m | fill
    return rgb

# ---- pack files ----

def write_dds(path, rgba, etcpak):
    """BC7 (sRGB, DX10 header) with its full mip chain, box-filtered in linear light with colour not weighted by alpha:
    tools/upscale-textures.py's format (dds_mips)."""
    dds_mips.write_dds(path, rgba, etcpak)

def read_pack_file(path):
    im = Image.open(path); im.load()
    return np.array(im.convert("RGBA"))

def pack_file(pack, stem):
    for e in (".dds", ".png", ".webp"):
        p = os.path.join(pack, stem + e)
        if os.path.exists(p): return p
    return None

def panel_ops(ops, origin, size):
    """A "panels" spec's ops for one of its textures: the spec's coordinates are the whole band's, the texture's top-left at
    `origin` in them; every point moved into the texture's own, an erase's or a smooth's rect clipped to the texture (left out
    when nothing of it is on it). Lettering past the texture's edge is drawn on the next one, from the same run."""
    dx, dy = (float(v) for v in origin); w, h = size; out = []
    for op in ops:
        op = dict(op)
        if "rect" in op:
            x0, y0, x1, y1 = (float(v) for v in op["rect"])
            x0, y0, x1, y1 = max(0.0, x0 - dx), max(0.0, y0 - dy), min(float(w), x1 - dx), min(float(h), y1 - dy)
            if x1 <= x0 or y1 <= y0: continue
            op["rect"] = [x0, y0, x1, y1]
        if "center" in op: op["center"] = [float(op["center"][0]) - dx, float(op["center"][1]) - dy]
        if "box" in op: op["box"] = [float(op["box"][0]) - dx, float(op["box"][1]) - dy, float(op["box"][2]) - dx, float(op["box"][3]) - dy]
        if "quad" in op: op["quad"] = [[float(x) - dx, float(y) - dy] for x, y in op["quad"]]
        out.append(op)
    return out

def load_specs(specs_dir=SPECS, only="*"):
    """(spec file, texture, spec) for every texture of the specs matching `only`. A spec with "panels": {"texture": [x, y], ...}
    (and "size": [w, h], the textures' size in original texels) letters one band across several textures that meet edge to edge
    (the bus's side: VALDES SCHOOL DISTRICT over three panels), so one run sets the words at one size on one baseline across the
    seams: its coordinates are the band's, each texture's top-left at its [x, y]."""
    out = []
    for p in sorted(glob.glob(os.path.join(specs_dir, "*.json"))):
        with open(p, encoding="utf-8") as f: spec = json.load(f)
        panels = spec.get("panels")
        for t in (list(panels) if panels else spec["textures"]):
            if not any(fnmatch.fnmatch(t.lower(), g.strip().lower()) for g in only.split(",") if g.strip()): continue
            one = dict(spec, ops=panel_ops(spec["ops"], panels[t], spec["size"])) if panels else spec
            out.append((os.path.basename(p), t.lower(), one))
    return out

def redraw(src, pack, name, stem, spec, etcpak, table, fonts_dir=FONTS, bottom_up=frozenset()):
    cur = pack_file(pack, stem)
    if cur is None: return f"{stem}: not in the pack, skipped"
    base_dir = os.path.join(pack, BASE); os.makedirs(base_dir, exist_ok=True)
    base = os.path.join(base_dir, os.path.basename(cur))
    if not os.path.exists(base): shutil.copy2(cur, base)          # the model's file, kept the first time
    px = read_pack_file(base)
    flip = stem in bottom_up and base.endswith(".dds")
    if flip: px = px[::-1]
    orig = np.array(Image.open(original_file(src, stem)).convert("RGBA"))
    stored = spec.get("rows") == "stored" and stem in bottom_up      # the spec's rows as the .dds stores them
    if stored: px, orig = px[::-1], orig[::-1]
    touched = np.zeros(px.shape[:2], bool)
    out = apply_ops(px, orig, spec["ops"], fonts_dir, table, touched)
    if stored: out, touched = out[::-1], touched[::-1]
    if spec.get("keep_blocks") and base.endswith(".dds") and etcpak is not None:
        with open(base, "rb") as f: data = f.read()
        dds_mips.write_dds_keeping(cur + ".part", data, out[::-1] if flip else out, touched[::-1] if flip else touched, etcpak)
        os.replace(cur + ".part", cur); return f"{stem}: {name}"
    if base.endswith(".webp"):
        # the HD menu art's format: lossy WebP at quality 95, opaque
        Image.fromarray(out[..., :3], "RGB").save(cur + ".part", "WEBP", quality=95, method=6); os.replace(cur + ".part", cur)
    elif base.endswith(".dds") and etcpak is not None and out.shape[0] % 4 == 0 and out.shape[1] % 4 == 0:
        write_dds(cur + ".part", out[::-1] if flip else out, etcpak); os.replace(cur + ".part", cur)
    else:
        Image.fromarray(out, "RGBA").save(cur + ".part.png"); os.replace(cur + ".part.png", os.path.splitext(cur)[0] + ".png")
    return f"{stem}: {name}"

def original_file(src, stem):
    """The original of a texture (SRC/<stem>.png, as `i76 export-textures` writes it) or of a shell record (shellbg<N>: SRC/bg<NN>.ppm,
    as `i76 bg SRC` writes it)."""
    p = os.path.join(src, stem + ".png")
    if not os.path.exists(p) and stem.startswith("shellbg") and stem[7:].isdigit(): p = os.path.join(src, f"bg{int(stem[7:]):02d}.ppm")
    return p

def fonts_of(spec):
    return sorted({op["font"] for op in spec["ops"] if op["op"] == "text"})

def note_pack(pack, done, table):
    """pack.json's text_redraws and fonts, ATTRIBUTION.txt's font lines (earlier runs' lines replaced)."""
    pj = os.path.join(pack, "pack.json")
    info = {}
    if os.path.exists(pj):
        with open(pj, encoding="utf-8") as f: info = json.load(f)
    prev = {r["texture"]: r for r in info.get("text_redraws", [])}
    fixes = {r["texture"]: r for r in info.get("fixes", [])}
    for stem, name, spec in done:
        if spec.get("kind") == "fix": fixes[stem] = {"texture": stem, "spec": "tools/text-redraws/fixes/" + name, "note": spec.get("note", "")}
        else: prev[stem] = {"texture": stem, "spec": "tools/text-redraws/" + name, "fonts": fonts_of(spec)}
    info["text_redraws"] = [prev[k] for k in sorted(prev)]
    if fixes: info["fixes"] = [fixes[k] for k in sorted(fixes)]
    used = sorted({f for r in info["text_redraws"] for f in r["fonts"]})
    info["text_fonts"] = [{"font": table[f].get("name", f), "by": table[f]["by"], "license": table[f]["license"], "source": table[f]["source"]} for f in used]
    lines = [f"lettering redrawn in {table[f].get('name', f)} by {table[f]['by']}, {table[f]['license']}, {table[f]['source']}" for f in used]
    if lines:
        info["attribution"] = " | ".join([a for a in info.get("attribution", "").split(" | ") if a and not a.startswith("lettering redrawn in ")] + lines)
    with open(pj + ".part", "w", encoding="utf-8") as f: json.dump(info, f, indent=2)
    os.replace(pj + ".part", pj)
    at = os.path.join(pack, "ATTRIBUTION.txt")
    old = open(at, encoding="utf-8").read().splitlines() if os.path.exists(at) else []
    with open(at, "w", encoding="utf-8") as f: f.write("\n".join([l for l in old if l and not l.startswith("lettering redrawn in ")] + lines) + "\n")

def restore(pack, only):
    base_dir = os.path.join(pack, BASE); n = 0
    if not os.path.isdir(base_dir): return 0
    for fn in os.listdir(base_dir):
        if any(fnmatch.fnmatch(os.path.splitext(fn)[0], g.strip().lower()) for g in only.split(",") if g.strip()):
            shutil.copy2(os.path.join(base_dir, fn), os.path.join(pack, fn)); os.remove(os.path.join(base_dir, fn)); n += 1
    pj = os.path.join(pack, "pack.json")
    if os.path.exists(pj):
        with open(pj, encoding="utf-8") as f: info = json.load(f)
        for key in ("text_redraws", "fixes"):
            if key in info: info[key] = [r for r in info[key] if not any(fnmatch.fnmatch(r["texture"], g.strip().lower()) for g in only.split(",") if g.strip())]
        with open(pj, "w", encoding="utf-8") as f: json.dump(info, f, indent=2)
    return n

def menu_maps(src, pack, out_dir, specs):
    """The map screen draws its map from the HD menu art (maps/<stem>), not from the world pack: each map's upscale (the
    world pack's file, as the model left it) redrawn and written there as a PNG, upright."""
    bu = set()
    p = os.path.join(src, "bottom-up.txt")
    if os.path.exists(p):
        with open(p) as f: bu = {l.strip().lower() for l in f if l.strip()}
    os.makedirs(os.path.join(out_dir, "maps"), exist_ok=True); table = font_table()
    for name, stem, spec in specs:
        base = os.path.join(pack, BASE, stem + ".dds")
        cur = base if os.path.exists(base) else pack_file(pack, stem)
        if cur is None: print(f"{stem}: not in the pack, skipped"); continue
        px = read_pack_file(cur)
        if stem in bu and cur.endswith(".dds"): px = px[::-1]
        orig = np.array(Image.open(os.path.join(src, stem + ".png")).convert("RGBA"))
        out = apply_ops(px, orig, spec["ops"], table=table)
        dst = os.path.join(out_dir, "maps", stem + ".png")
        Image.fromarray(out, "RGBA").save(dst + ".part.png"); os.replace(dst + ".part.png", dst)
        print(f"{stem}: {dst}")

# ---- self-check ----

def self_check(fonts_dir=FONTS):
    """A made-up plate: grey with a dark 'X' painted at 1 texel strokes; erase it, letter 'AB' in each font, check that the
    old ink went, the new ink landed in the box, and the key modes behave."""
    table = font_table(fonts_dir); ok = True
    orig = np.full((16, 32, 4), 180, np.uint8); orig[..., 3] = 255
    for i in range(8): orig[4 + i, 4 + i, :3] = 20; orig[4 + i, 11 - i, :3] = 20
    s = 4; px = np.repeat(np.repeat(orig, s, 0), s, 1)
    for name in table:
        if font_path(table[name], fonts_dir) is None: print(f"{name}: not installed, skipped"); continue
        op = [{"op": "erase", "rect": [2, 2, 14, 14], "where": {"lum_below": 60}, "grow": 0.5},
              {"op": "text", "text": "AB", "font": name, "cap": 6, "center": [22, 8], "colour": [10, 10, 10]}]
        if "[" in table[name]["file"]: op[1]["variation"] = {"Weight": 700}     # a variable face at its bold, as the specs set them
        out = apply_ops(px, orig, op, fonts_dir, table).astype(int)
        left = out[8:56, 8:56, :3].mean(axis=2)
        right = out[20:44, 64:116, :3].mean(axis=2)
        e1 = left.min() > 150                        # the painted X is gone
        e2 = (right < 60).mean() > 0.08              # the new letters are there
        e3 = (out[:, :60, :3].mean(axis=2) < 60).sum() == 0   # and nowhere else
        print(f"  {name}: erased {e1}, lettered {e2} ({(right < 60).mean():.2f}), contained {e3}")
        ok &= e1 and e2 and e3
    # keyed lettering: a key face with a white '1', redrawn as cover over black
    key = np.zeros((16, 16, 4), np.uint8); key[3:12, 7, :] = 255
    px = np.repeat(np.repeat(key, s, 0), s, 1)
    out = apply_ops(px, key, [{"op": "erase", "rect": [0, 0, 16, 16], "where": {"opaque": True}, "grow": 0.5, "fill": "key"},
                              {"op": "text", "text": "7", "font": sorted(table)[0], "cap": 8, "center": [8, 8], "colour": [255, 255, 255], "alpha": "cover"}], fonts_dir, table)
    c1 = out[..., 3].max() == 255 and (out[..., 3] == 0).mean() > 0.5
    lit = out[out[..., 3] == 255][:, :3].mean(axis=1)
    c2 = lit.max() > 200 and lit.min() < 40
    print(f"  cover: key kept {c1}, anti-aliased over black {c2}")
    ok &= c1 and c2
    # rotation keeps the centre
    plain = np.full((32, 32, 4), 200, np.uint8); plain[..., 3] = 255
    out = apply_ops(np.repeat(np.repeat(plain, s, 0), s, 1), plain, [{"op": "text", "text": "I", "font": "Anton", "cap": 10, "center": [16, 16], "rotate": 90, "colour": [0, 0, 0]}], fonts_dir, table)
    ys, xs = np.where(out[..., :3].mean(axis=2) < 100)
    c3 = abs(xs.mean() / s - 16) < 0.7 and abs(ys.mean() / s - 16) < 0.7 and (xs.max() - xs.min()) > (ys.max() - ys.min())
    print(f"  rotate 90: centred and lying {c3}")
    ok &= c3
    print("self-check:", "PASS" if ok else "FAIL")
    return ok

def fixes_check():
    """The three fixes on made-up pictures: a wavy brace drawn straight, a green border recoloured, a counter window taken
    from the original."""
    ok = True; s = 4
    # a red panel crossed by a light band four texels wide, the pack's band wavy
    orig = np.zeros((24, 14, 4), np.uint8); orig[..., :3] = (130, 36, 32); orig[..., 3] = 255
    yy, xx = np.mgrid[0:24, 0:14]; on = np.abs((xx + 0.5) - (1 + (yy + 0.5) * 12 / 24)) < 2
    orig[on, :3] = (213, 160, 156)
    px = np.repeat(np.repeat(orig, s, 0), s, 1).copy()
    for y in range(px.shape[0]): px[y] = np.roll(px[y], int(round(3 * np.sin(y / 6))), axis=0)
    rgb = px[..., :3].astype(np.float32)
    bands(rgb, orig, {"panels": [{"rect": [0, 0, 14, 24], "brace": "light", "arms": [[1, 0, 13, 24, 4]]}]}, s)
    ys = np.arange(8, 88); xs = np.round((1 + (ys + 0.5) / s * 12 / 24) * s).astype(int)
    line = rgb[ys, xs].mean(axis=1); off = rgb[ys, np.where(xs >= 28, xs - 4 * s, xs + 4 * s)].mean(axis=1)
    c1 = line.min() > 150 and off.max() < 110
    print(f"  bands: the band straight and light {c1} (its line's darkest {line.min():.0f}, beside it at most {off.max():.0f})")
    # a grey picture with a green rim two pack texels wide
    g = np.full((32, 32, 3), 100, np.float32); g += np.random.default_rng(1).normal(0, 2, g.shape).astype(np.float32); g[:2] = (60, 160, 60)
    bad = border_recolour(g, {"band": 1}, s)
    c2 = bad[:2].all() and not bad[8:24, 8:24].any() and (g.max(axis=2) - g.min(axis=2))[:2].max() < 20
    print(f"  border-recolour: the rim grey again {c2}")
    # a counter window: the original's dark digits taken in place of the pack's made-up glyphs, feathered
    o = np.full((16, 16, 4), 200, np.uint8); o[6:10, 6:10, :3] = 20
    r = np.full((64, 64, 3), 200, np.float32)
    from_original(r, o, {"rect": [4, 4, 12, 12], "blur": 0, "feather": 0.25, "inset": 0.25}, s)
    c3 = r[28:36, 28:36].mean() < 40 and r[0:8, 0:8].mean() == 200
    print(f"  from-original: the window the original's {c3}")
    ok &= c1 and c2 and c3
    print("fixes self-check:", "PASS" if ok else "FAIL")
    return ok

def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("src", nargs="?", help="the folder `i76 export-textures` wrote (the originals and bottom-up.txt)")
    ap.add_argument("--pack", default=None, help="the pack folder (default: the game's tex-world-4x)")
    ap.add_argument("--specs", default=SPECS, help="the folder of spec .json files (default tools/text-redraws; the fixes: tools/text-redraws/fixes)")
    ap.add_argument("--only", default="*", help="globs of texture names to redraw (comma-separated)")
    ap.add_argument("--list", action="store_true", help="list the specs' textures and quit")
    ap.add_argument("--restore", action="store_true", help="put the model's files back (from PACK/.text-base) and quit")
    ap.add_argument("--self-check", action="store_true", help="redraw made-up textures and check the result")
    ap.add_argument("--menu-maps", metavar="DIR", help="the mission maps instead (specs in tools/text-redraws/maps/): the pack's upscale of each"
                    " map redrawn and written as DIR/maps/<map>.png, where the map screen (M) looks for an HD map (DIR: the HD menu art's"
                    " folder, user://tex-menu, or I76_TEX_DIR); the world pack is not changed")
    ap.add_argument("--menu", action="store_true", help="the HD menu art's pages instead (specs in tools/text-redraws/menu/, SRC_DIR the folder"
                    " `i76 --install DIR bg SRC_DIR` writes the shell's records to, --pack default the game's tex-menu)")
    args = ap.parse_args()
    if args.self_check: sys.exit(0 if self_check() and fixes_check() else 1)
    if args.menu:
        if args.specs == SPECS: args.specs = os.path.join(SPECS, "menu")
        if not args.pack: args.pack = os.path.join(os.path.dirname(user_pack()), "tex-menu")
    pack = args.pack or user_pack()
    if args.restore: print(f"{restore(pack, args.only)} textures restored in {pack}"); return
    if args.menu_maps:
        if not args.src: ap.error("the folder `i76 export-textures` wrote is needed")
        menu_maps(args.src, pack, args.menu_maps, load_specs(os.path.join(SPECS, "maps"), args.only)); return
    specs = load_specs(args.specs, args.only)
    if args.list:
        for name, stem, spec in specs: print(f"{stem}\t{name}\t{', '.join(fonts_of(spec))}")
        return
    if not args.src: ap.error("the folder `i76 export-textures` wrote is needed")
    try: import etcpak
    except ImportError: etcpak = None; print("etcpak not installed (pip install etcpak): .dds textures are written as .png")
    bu = set()
    p = os.path.join(args.src, "bottom-up.txt")
    if os.path.exists(p):
        with open(p) as f: bu = {l.strip().lower() for l in f if l.strip()}
    table = font_table(); done = []; t0 = time.time()
    for name, stem, spec in specs:
        msg = redraw(args.src, pack, name, stem, spec, etcpak, table, bottom_up=bu)
        print(msg)
        if not msg.endswith("skipped"): done.append((stem, name, spec))
    note_pack(pack, done, table)
    print(f"{len(done)} redrawn in {time.time() - t0:.1f} s, in {pack}")

if __name__ == "__main__":
    main()
