# The widescreen menu pack (`tex-menu-wide`)

An optional pack for windows wider than 4:3: the **sides** of the HD menu pack's pages, so a page fills a 16:9 window (and,
with its ultrawide layer, a 21:9 one) instead of sitting between black bars. It holds no page: the game puts the 4:3 pack's own
page in the middle, untouched, and the strips beside it when it loads the page, so the hotspots, the words and everything the
game draws on a page stay exactly where they were (the sides are decoration only). Graphic Detail's Display page has a **Menu
Width** row (Wide, the default with the pack, or 4:3) when the pack is installed; the 1997 look never uses it. Without the pack
the menus are as before. None is shipped: like the menu pack it is derived from the game's art, so you make it from your own.

## Its layout

`tex-menu-wide/wide.json` lists the layers (`16x9`: 3414x1920, 427 texels added on each side of the 2560x1920 page; `21x9`:
4588x1920, 587 more on each side of the 16:9 page) and, per record (`pages`, and the Nitro Pack's own under `nitro`, by its
numbers), each layer's strip file, `16x9/shellbg<N>.webp` (the left side and the right side side by side, 1920 tall), or
`"pad": true` for a page whose edges are one colour (the main menu's logo on black, the credits, YOU ARE UNCONSCIOUS, Tad's card
on its brown: each row's outer four columns repeated out, no file), and the 4:3 page's edges as a fingerprint (the mean colour
of the outer four columns in sixteen bands). A window takes the narrowest layer that fills it (16:10 and 16:9 the 16:9 layer,
21:9 and wider the 21:9), and the sides are used only over the page they were made for: a page of another 4:3 menu pack whose
edges differ by more than 8 levels is shown at 4:3. Strips rather than whole wide pages: the 16:9 layer is about 7 MB where its
pages whole would be about 70, and the middle of a wide page can never be anything but the 4:3 pack's.

The Esc menu's pads, the loading cards and the network host form (the port draws that form itself, on no menu pack page) are not
widened.

## How it is made

`tools/menu-wide.py` builds it from your 4:3 menu pack (a `tex-menu` folder, or a zip holding one) by the recipe
`tools/hd-recipes/menu-wide.json`, which says per page which of four ways (`class`):

- `model`: an image model draws the sides. The 4:3 page is put on a canvas of the model's own output ratio (Gemini 3 Pro Image's
  2K "16:9" is 2752x1536, 1.7917:1, not 16:9), the new parts a placeholder (`mirror`: the edge mirrored and blurred; `telea`: the
  edge's colours carried outward with no structure), and sent with a prompt that says plainly what the finished picture is and
  what is cut at each edge (for the forms: the same sheet of paper, wider, no lines, no boxes, no text; for the illustrated
  pages the objects cut by the edge named). The model's picture (the **master**) is then aligned back onto the page (a template
  match, then an ECC affine: sub-pixel), warped once into the layer's frame, and joined by the seam treatment S4: a local optical
  flow between the model's drawing of the page and the page at each join, faded out across the side; the side taken to the
  art's own size and up again through the 4:3 pack's upscaler (4xTextures_GTAV_rgt-s_dither, the same tiles), so it has the
  pack's grain; then a Poisson membrane that makes the side meet the page's edge exactly, its low frequencies spreading far,
  its fine detail a few texels. The join is the page's own edge: not one texel of the page is redrawn. The 21:9 layer is made
  the same way from each page's finished 16:9 page (the model given the whole 16:9 page as the middle; its 21:9 canvas is
  2.357:1, so the page is made a little smaller with thin bands above and below to fill too, cropped after).
- `borrow`: the page is printed on the same art as another at its edges (the forms are one paper scan; Joe's pads one counter),
  checked by pixels; it takes that page's sides, the membrane fitted again to its own edge (or the very same file when the two
  edges agree within 1.5 levels), so the sides do not change as you go from form to form.
- `pad`: as above. `skip`: no wide version (record 17, a 408x406 picture at the frame's top left, which no screen shows).

Ten pages are drawn by the model (two layers each, so 20 calls), thirty borrow, five are padded and one is skipped.

**The masters.** The model calls cannot be repeated byte for byte: the models take no seed and change under the same name, so
asking again gives another picture. The recipe keeps everything else: per page the class, the model id as called, the canvas
and the prompt exactly as sent, and the seam, upscaler, membrane and fingerprint settings. It also records, per model page, the
master the defaults were checked with (its SHA-256 and the affine that aligns it); a master of your own has another hash and is
aligned afresh. Your masters stay in a folder of your own (`--masters`), so a rebuild reuses them and makes the same pack.

```
pip install numpy pillow opencv-python-headless scipy requests torch spandrel   # torch: a CUDA build for an NVIDIA card
export GEMINI_API_KEY=...                                                       # your own key
python tools/menu-wide.py build --pack43 PATH/tex-menu --masters MASTERS --out OUT --generate
python tools/menu-wide.py verify OUT --pack43 PATH/tex-menu
```

`--generate` asks the model for each master `MASTERS` lacks (one call each, about $0.14 an image at the time of writing) and
keeps it there; without it a missing master stops the build. The upscaler's model file is downloaded once into `--models-dir`
(default `~/.cache/i26/models`) and checked against the recipe's SHA-256. `--pack43` again names the Nitro pages' folder when
they are not inside the first. `verify` composes every wide page as the game does and checks the 4:3 page pixel-identical in
its middle. `menu-wide.py list` prints each page's class and pick. `menu-wide.py regenerate shellbg5 --pack43 ... --masters
MASTERS --variants 3` asks the model again with the recorded prompt and canvas and writes the new variants beside the masters;
it changes nothing else: point the page's `master` at the one you like, drop its `affine` and `master_sha256`, and build. The
pack's `pack.json` names the 4:3 pack it was made over, and `ATTRIBUTION.txt` the models (the sides carry Google's SynthID
watermark). Like the menu pack it is derived from Interstate '76 art: for your own use with your own copy, not for
redistribution.

**Install.** Copy `OUT/tex-menu-wide` into the I26 user folder beside `tex-menu` (or zip it as `i76-hd-menus-wide.zip` and put
the zip there; the game reads it in place). It needs the 4:3 menu pack it was made over; on its own it does nothing.
Uninstall: delete it.
