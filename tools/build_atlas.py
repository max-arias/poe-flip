"""Builds the Vision assets from the fixtures (dev tool, run by hand; needs Pillow + numpy).

    python -I tools/build_atlas.py

Writes into src/PoeFlip.Vision/Assets:
  hdr_ratio.png, banner_available.png, banner_competing.png   grayscale match templates
  glyphs_table.txt, glyphs_market.txt                          labelled glyph bitmaps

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
TABLE_T, MARKET_T = 160, 130     # brightness thresholds
ROW0, PITCH, ROWS = 27, 27.6, 6  # first row offset below anchor, row pitch, max rows
SPLIT = 96                       # ratio | stock column boundary, relative to anchor x

MARKET_BY_EYE = {
    "04_tukohama_tattoo_buy_with_chaos.png": "1:78.33",
    "07_hinekora_buy_with_chaos_A.png": "1:23",
    "08_hinekora_sell_for_divine.png": "1:12",
    "09_gilded_ember_buy_with_chaos.png": "1:100",
}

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

def table_rows(im, ax, ay):
    m = np.maximum(im[..., 0], im[..., 1]) > TABLE_T
    rows = []
    for k in range(ROWS):
        y = ay + ROW0 + int(round(PITCH * k)) - 3
        band = m[y:y + 23, ax - 30:ax + 200]
        if band.sum() == 0: break
        rows.append((glyphs(band[:, :SPLIT + 30]), glyphs(band[:, SPLIT + 30:])))
    return rows

def market_glyphs(im, ax, ay, banner):
    m = im.min(2) > MARKET_T
    y = ay - (70 if banner else 38)
    return glyphs(m[y:y + 24, ax + 30:ax + 150])

def save_atlas(name, atlas):
    with open(os.path.join(OUT, name), "w", newline="\n") as f:
        for ch in sorted(atlas):
            for bm in atlas[ch]:
                f.write(f"{ch} {bm.shape[1]} {bm.shape[0]}\n")
                for r in bm: f.write("".join("#" if v else "." for v in r) + "\n")
    print(name, {ch: len(v) for ch, v in sorted(atlas.items())})

def add(atlas, ch, bm):
    v = atlas.setdefault(ch, [])
    if not any(b.shape == bm.shape and (b == bm).all() for b in v): v.append(bm)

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
                for (_, bm), ch in zip(rg + sg, rt + st): add(table, ch, bm)
        x, y = anchors[0]
        banner = ncc(gi[y - 36:y - 5, x - 18:x + 180], ban_a).max() > 0.6 or len(anchors) == 2 or bool(e["competing"]) and not e["available"]
        mr = e["market_ratio"]
        if isinstance(mr, list):
            mg = market_glyphs(im, x, y, banner); mt = fmt_ratio(mr[0]) + ":" + fmt_ratio(mr[1])
            if "want_amount_field" in e or len(mg) != len(mt):
                # typed amount can prefix the ratio with '<'; only take exact matches
                if len(mg) != len(mt): print("market skip:", fn, mt, len(mg)); continue
            for (_, bm), ch in zip(mg, mt): add(market, ch, bm)
    # Market Ratio text of fixtures without expected.json entries, read by eye (adds 3 and 8).
    for fn, mt in MARKET_BY_EYE.items():
        im = rgb(os.path.join(FX, fn)); x, y = peaks(ncc(gray(im), hdr), 0.8)[0]
        mg = market_glyphs(im, x, y, True)
        assert len(mg) == len(mt), (fn, mt, len(mg))
        for (_, bm), ch in zip(mg, mt): add(market, ch, bm)
    save_atlas("glyphs_table.txt", table)
    save_atlas("glyphs_market.txt", market)

main()
