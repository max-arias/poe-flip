"""Builds the Vision assets from the fixtures (dev tool, run by hand; needs Pillow + numpy).

    python -I tools/build_atlas.py

Writes into src/PoeFlip.Vision/Assets:
  hdr_ratio.png, banner_available.png, banner_competing.png   grayscale match templates
  glyphs_table.txt, glyphs_market.txt                          labelled glyph bitmaps
                                                               (header: char width height top-relative-to-baseline)

Labels come from fixtures/expected.json: each row's glyph segments are paired with the
characters Faustus would print for the expected numbers. A count mismatch aborts.
"""
import json, os, sys
from PIL import Image
import numpy as np
from numpy.lib.stride_tricks import sliding_window_view as swv

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FX = os.path.join(ROOT, "fixtures")
OUT = os.path.join(ROOT, "src", "PoeFlip.Vision", "Assets")
REF = "15_arohongui_buy_with_chaos_with_order_card.png"
REF_ANCHOR = (476, 193)          # top-left of the "Ratio" header word in REF
HDR_W, HDR_H = 56, 23
TABLE_T, MARKET_T = 160, 150     # brightness thresholds on max(R, G)
ROWS = 6                         # most lines a list shows

MARKET_BY_EYE = {
    "04_tukohama_tattoo_buy_with_chaos.png": "1:78.33",
    "07_hinekora_buy_with_chaos_A.png": "1:23",
    "08_hinekora_sell_for_divine.png": "1:12",
    "09_gilded_ember_buy_with_chaos.png": "1:100",
}

# (file, market ratio text, anchor of the first list header, UI scale)
MARKET_OTHER_SCALE = ("17_divine_buy_with_chaos_larger_scale.png", "1:179.50", (452, 228), 1.085)

def rgb(p): return np.asarray(Image.open(p).convert("RGB")).astype(int)
def gray(a): return (a[..., 0] * 299 + a[..., 1] * 587 + a[..., 2] * 114) // 1000

def ncc(img, t):
    img = img.astype(np.float32); t = t.astype(np.float32)
    w = swv(img, t.shape)
    tm = t - t.mean(); wm = w.mean((2, 3), keepdims=True)
    return ((w - wm) * tm).sum((2, 3)) / (np.sqrt(((w - wm) ** 2).sum((2, 3))) * np.sqrt((tm ** 2).sum()) + 1e-6)

def peaks(r, thr):
    out = []; r = r.copy()
    while True:
        y, x = np.unravel_index(r.argmax(), r.shape)
        if r[y, x] < thr: return sorted(out, key=lambda p: p[1])
        out.append((int(x), int(y)))
        r[max(0, y - 8):y + 8, max(0, x - 20):x + 20] = -1

def segs(v):
    out = []; s = None
    for i, x in enumerate(list(v) + [0]):
        if x and s is None: s = i
        if not x and s is not None: out.append((s, i - 1)); s = None
    return out

def glyphs(mask):
    """Split a row band into tight glyph bitmaps, left to right. Returns [(x0, bitmap)]."""
    out = []
    for a, b in segs(mask.sum(0) > 0):
        g = mask[:, a:b + 1]
        ys = np.where(g.sum(1) > 0)[0]
        out.append((a, g[ys.min():ys.max() + 1]))
    return out

def fmt_ratio(x): return str(int(x)) if float(x).is_integer() else f"{x:.2f}"
def fmt_stock(n): return f"{n:,}".replace(",", ".")
def row_text(row):
    if isinstance(row, dict):
        return row["agg"] + fmt_ratio(row["ratio"][0]) + ":" + fmt_ratio(row["ratio"][1]), fmt_stock(row["stock"])
    return fmt_ratio(row[0]) + ":" + fmt_ratio(row[1]), fmt_stock(row[2])

STOCK_CENTRE = 133               # centre of the stock column, relative to anchor x

def line_glyphs(band, y0):
    """Glyphs of one text line as (x, top, bottom, bitmap), plus the baseline (bottom of the colon)."""
    gl = []; base = None
    for a, b in segs(band.sum(0) > 0):
        g = band[:, a:b + 1]; ys = np.where(g.sum(1) > 0)[0]
        bm = g[ys.min():ys.max() + 1]
        gl.append((a, y0 + ys.min(), y0 + ys.max(), bm))
        if base is None and bm.shape[1] <= 4 and bm.shape[0] >= 6 and (bm.sum(1) == 0).any():
            base = y0 + ys.max()
    return gl, base

def line_glyphs_scaled(band, y0, sc):
    gl = []; base = None
    for a, b in segs(band.sum(0) > 0):
        g = band[:, a:b + 1]; ys = np.where(g.sum(1) > 0)[0]
        bm = g[ys.min():ys.max() + 1]
        gl.append((a, y0 + ys.min(), y0 + ys.max(), bm))
        if base is None and bm.shape[1] <= 4 * sc and bm.shape[0] >= 6 * sc and (bm.sum(1) == 0).any():
            base = y0 + ys.max()
    return gl, base

def table_rows(im, ax, ay):
    """Rows found by horizontal projection below the header. Each row: (ratio glyphs, stock glyphs) as (top - baseline, bitmap)."""
    m = np.maximum(im[..., 0], im[..., 1]) > TABLE_T
    x0 = ax - 30; y0 = ay + 20
    strip = m[y0:y0 + 185, x0:ax + 200]
    merged = []
    for a, b in segs(strip.sum(1) > 0):
        if merged and a - merged[-1][1] < 4: merged[-1] = (merged[-1][0], b)
        else: merged.append((a, b))
    rows = []
    for a, b in merged:
        if b - a < 8: continue
        if rows and a - rows[-1][1] > 24: break
        rows.append((a, b))
        if len(rows) == ROWS: break
    out = []
    for a, b in rows:
        gl, base = line_glyphs(strip[a:b + 1], y0 + a)
        assert base is not None
        right = max(x + bm.shape[1] for x, _, _, bm in gl) - 30
        split = 2 * STOCK_CENTRE - right - 4
        out.append(([(t - base, bm) for x, t, _, bm in gl if x - 30 < split], [(t - base, bm) for x, t, _, bm in gl if x - 30 >= split]))
    return out

def market_glyphs(im, ax, ay, banner):
    m = np.maximum(im[..., 0], im[..., 1]) > MARKET_T
    y = ay - (70 if banner else 38)
    gl, base = line_glyphs(m[y:y + 24, ax + 30:ax + 150], y)
    assert base is not None
    return [(t - base, bm) for _, t, _, bm in gl]

def save_atlas(name, atlas):
    with open(os.path.join(OUT, name), "w", newline="\n") as f:
        for ch in sorted(atlas):
            for top, bm in atlas[ch]:
                f.write(f"{ch} {bm.shape[1]} {bm.shape[0]} {top}\n")
                for r in bm: f.write("".join("#" if v else "." for v in r) + "\n")
    print(name, {ch: len(v) for ch, v in sorted(atlas.items())})

def add(atlas, ch, glyph):
    top, bm = glyph
    v = atlas.setdefault(ch, [])
    if not any(t == top and b.shape == bm.shape and (b == bm).all() for t, b in v): v.append((int(top), bm))

def main():
    os.makedirs(OUT, exist_ok=True)
    ref = rgb(os.path.join(FX, REF)); g = gray(ref)
    ax, ay = REF_ANCHOR
    hdr = g[ay:ay + HDR_H, ax:ax + HDR_W]
    Image.fromarray(hdr.astype(np.uint8)).save(os.path.join(OUT, "hdr_ratio.png"))
    # banners sit above each list header; crop the dark title text box
    for name, y in (("banner_available.png", ay), ("banner_competing.png", ay + 233)):
        Image.fromarray(g[y - 32:y - 9, ax - 14:ax + 176].astype(np.uint8)).save(os.path.join(OUT, name))
    ban_a = g[ay - 32:ay - 9, ax - 14:ax + 176]

    exp = json.load(open(os.path.join(FX, "expected.json")))
    table, market = {}, {}
    for fn, e in exp.items():
        if fn.startswith("_"): continue
        im = rgb(os.path.join(FX, fn)); gi = gray(im)
        anchors = peaks(ncc(gi, hdr), 0.8)
        if not anchors: print("skip (no anchor, other scale):", fn); continue
        lists = [e["available"], e["competing"]] if len(anchors) == 2 else [e["available"] or e["competing"]]
        for (x, y), rows in zip(anchors, lists):
            got = table_rows(im, x, y)
            assert len(got) == len(rows), (fn, len(got), len(rows))
            for (rg, sg), row in zip(got, rows):
                rt, st = row_text(row)
                assert len(rg) == len(rt) and len(sg) == len(st), (fn, rt, len(rg), st, len(sg))
                for gl, ch in zip(rg + sg, rt + st): add(table, ch, gl)
        x, y = anchors[0]
        banner = ncc(gi[y - 36:y - 5, x - 18:x + 180], ban_a).max() > 0.6 or len(anchors) == 2 or bool(e["competing"]) and not e["available"]
        mr = e["market_ratio"]
        if isinstance(mr, list):
            mg = market_glyphs(im, x, y, banner); mt = fmt_ratio(mr[0]) + ":" + fmt_ratio(mr[1])
            if "want_amount_field" in e or len(mg) != len(mt):
                # typed amount can prefix the ratio with '<'; only take exact matches
                if len(mg) != len(mt): print("market skip:", fn, mt, len(mg)); continue
            for gl, ch in zip(mg, mt): add(market, ch, gl)
    # Market Ratio text of fixtures without expected.json entries, read by eye (adds 3 and 8).
    for fn, mt in MARKET_BY_EYE.items():
        im = rgb(os.path.join(FX, fn)); x, y = peaks(ncc(gray(im), hdr), 0.8)[0]
        mg = market_glyphs(im, x, y, True)
        assert len(mg) == len(mt), (fn, mt, len(mg))
        for gl, ch in zip(mg, mt): add(market, ch, gl)
    # The only Market Ratio '9' is in a capture taken at a larger UI scale: shrink it to the reference scale.
    fn, text, (x, y), sc = MARKET_OTHER_SCALE
    im = rgb(os.path.join(FX, fn)); m = np.maximum(im[..., 0], im[..., 1]) > MARKET_T
    my = y - round(70 * sc)
    gl, base = line_glyphs_scaled(m[my:my + round(24 * sc), x + round(30 * sc):x + round(150 * sc)], my, sc)
    assert len(gl) == len(text), (fn, len(gl))
    for (_, top, _, bm), ch in zip(gl, text):
        if ch in market: continue
        w, h = round(bm.shape[1] / sc), round(bm.shape[0] / sc)
        small = np.asarray(Image.fromarray((bm * 255).astype(np.uint8)).resize((w, h), Image.LANCZOS)) > 127
        add(market, ch, (round((top - base) / sc), small))
    save_atlas("glyphs_table.txt", table)
    save_atlas("glyphs_market.txt", market)

if __name__ == "__main__":
    main()
