# Build: PoE 1 Currency Exchange flipping tool (Faustus overlay + market scanner)

You're helping me build a personal tool for flipping items on Path of Exile 1's Currency Exchange (the order book run by the NPC Faustus). I'm a senior/staff frontend engineer (TypeScript, React, tooling), so assume I'm comfortable with code. Keep explanations short and the architecture clean.

This folder is the context kit from an earlier research session:
- `fixtures/`: 16 real screenshots of the Faustus window, plus `fixtures/expected.json` with hand-transcribed ground truth for the most useful ones. **Use these as OCR/parser tests from day one.**
- `prior-work/rank.py` + `candidates.csv`: a first scanner that pulls poe.ninja data and ranks items (useful as a reference, but its method has known flaws, listed below).
- `prior-work/faustus-guide.html`: an explainer page I made about reading the window (open it in a browser, it loads `buy.png`/`sell.png` beside it). The domain rules below summarise it.
- Original chat: https://claude.ai/code/session_01W4SjmMQVwivHZ5L1HvjhP9 · Guide artifact: https://claude.ai/artifact/NCxMM1vEX7dUqkwxwQMCuJ (both may be private to me; everything important is in this file).

## What I want

### Mode 1: Live overlay on the Faustus window
- A transparent, always-on-top, click-through overlay that I place over the Currency Exchange window.
- In game, hovering "Market Ratio" shows the **Available Trades** list, and holding **Alt** also shows **Competing Trades**. When I press/hold Alt, the tool **captures that screen region, OCRs both lists, the two item boxes (I Want / I Have) and the amount fields**, and parses them.
- I can swap the boxes in-game (Ctrl+click) to see the other side, and the tool should handle either orientation. Optionally it merges both views of the same pair into one book.
- Output, drawn on the overlay next to the window:
  - best buyer (highest bid) and cheapest seller (lowest ask), as price per item in the paying currency, with the depth behind each (in **items**, converting chaos stock to items)
  - suggested buy price and sell price (step inside the spread, configurable step, default 0.5–1c), profit per item, margin %
  - **the exact numbers to type**: Buy = `I Want N / I Have X chaos`, Sell = `I Want Y chaos / I Have N`
  - a verdict (go ≥ 12% margin, marginal 8–12%, skip < 8%; thresholds configurable) and warnings: thin top of book (1–4 items), someone already sitting inside the spread (e.g. bid 24.5 vs ask 25), lowball lines ignored, item trend falling hard
  - a small merged order-book ladder (sellers above, buyers below, the gap highlighted, my suggested orders marked)
- If my own order card is visible, parse it too: my ratio vs the "cheapest competing" ratio, and warn if I'm overbidding (fixture 15: I bid 27.92c when the next buyer was 23c).

### Mode 2: Candidate scanner
- List the top ~10 items worth opening in Faustus right now, ranked by likely spread × how much actually trades (**chaos-side volume**, recent/hourly if possible), with filters (category, price range e.g. 5–600c, min units/day) and trend.
- Categories in 3.30 (league id `Covens`): Currency, Fragment, Runegraft, AllflameEmber, Tattoo, Omen, DivinationCard, Artifact, Oil, DeliriumOrb, Astrolabe, Fossil, Resonator, Essence. **Scarabs no longer exist in 3.30** (the endpoint returns empty). DjinnCoin is also empty.
- Each Mode 2 row should make it one click (or one hotkey) to "check this live" in Mode 1, and later remember what the live check showed, so the ranking learns which items really have spreads.

## Domain rules (critical; I got these wrong at first)

1. **A ratio always reads `I Want : I Have`**, in the order of the two boxes. Buying an item with chaos shows `1 : 68` (1 item for 68c). Selling it shows `50 : 1` (50c for 1 item). Cheap items show the other way round: `1 : 1.32` with I Want = chaos means 1 chaos per 1.32 items, i.e. 0.758c each. Normalise everything to **price per item in the paying currency**.
2. **Available Trades** = orders on the *other side* that I can fill instantly. **Competing Trades** = orders on *my side*, waiting in line with me. In the buying view Available = sellers and Competing = buyers. In the selling view it's flipped. **Available on one side = Competing on the other.**
3. **Stock is counted in whatever that order's owner is giving.** Sellers' stock is in items. Buyers' stock is in chaos (or divines), so divide by price to get items (3,000c at 50c = 60 items).
4. The **last line** with `<` or `>` adds up every order worse than the line above it.
5. **Market Ratio (top) is NOT the best price.** It's the marginal price to fill the amount typed in the field (fixture 15: 9 typed = 4@68 + 2@69 + 3@70 → shows 1:70 while the best ask is 68). With nothing typed it is effectively the best price.
6. **Number format:** stock uses `.` as the **thousands separator** (`3.000`, `43.886`, `9.424`). Ratios use `.` as a **decimal point** (`27.50`, `1.32`, `33.33`). Parse by column.
7. **Edge cases:** "No Stock" with only a Competing list (fixture 11), and a single list with **no section title** when one side is empty (fixture 10, which is Available).
8. **Lowball lines** (`1 : 2`, `1 : 3` for a 50c item) are noise. Ignore lines more than ~50% away from the top of their side.
9. From the in-game ⓘ panel (fixture 14): orders fill at your ratio or better; you never get more than "I Want" but may pay less than "I Have"; **closing an order (X) does NOT refund the gold fee**; a dimmed ratio means the order won't match now and will wait (that's what a flip order should be); 10 order slots (`1/10`); items can be collected only when the order is completed or closed.
10. **Gold fee** shows under the ratio before placing. Observed: buying 36,000 Jeweller's (for 1,000c) = 360,000 gold, and buying 9 tattoos (for 630c) = 450 gold. The formula is unknown (it seems to depend on what you *want*). OCR the shown fee if possible, otherwise let me enter it. Don't invent a formula.
11. Divine ≈ 177c at the time of the research (read it live from poe.ninja `core.rates`).

## Lessons from the research (don't repeat these mistakes)
- **poe.ninja daily rates can't show the spread.** My first ranking compared chaos price vs divine-pair price × div rate and called gaps "arbitrage". In-game checks showed it wasn't: the divine side was thin, a few impatient div buyers had overpaid, and there's also a **systematic ~12% median gap** across all items. The gap is at best a *hint* of a wide chaos spread (Tainted Exalted: −45% gap, real spread 36c/64c). Sometimes it's pure noise (Gilded Ember: −41% gap, chaos spread only 97/100).
- Real spread data only comes from the live Faustus window (Mode 1) or from **GGG's official Currency Exchange API**. As far as I know, it gives hourly per-pair data (traded volume and the high/low ratios for each hour). It's about 1–2h stale and needs a registered OAuth app (`service:cxapi` scope). Check the official API docs and plan for me to register an app. This is probably the best source for Mode 2.
- Instant buy-in-one-currency, sell-in-the-other arbitrage almost never exists. The repeatable play is **market making**: a bid just above the best buyer and an ask just below the cheapest seller, with patient fills. Rank for that.
- Vendor-recipe arbitrage (Jeweller's → Fusing → Scouring) worked on paper but was too tedious and gold-heavy. **Out of scope.**

## Verified data sources
- `GET https://poe.ninja/poe1/api/economy/leagues` → `[{"id":"Covens",...}]` (first entry = current league)
- `GET https://poe.ninja/poe1/api/economy/exchange/current/overview?league=Covens&type={Type}` → `core.rates.divine` (div per chaos, e.g. 0.005655), `lines[]`: `id`, `primaryValue` (chaos), `volumePrimaryValue` (chaos/day), `maxVolumeCurrency`, `maxVolumeRate`, `sparkline` (7 daily % points). Updates about every 15 min, HTTP-cached about 5 min.
- `GET https://poe.ninja/poe1/api/economy/exchange/current/details?league=Covens&type={Type}&id={itemId}` → `pairs[]` per paying currency (`chaos`, `divine`) with `rate` (paying currency per item), `volumePrimaryValue`, and about 20 days of daily `history`. Some pairs have no `rate`, so handle that.
- For "volume in the last hour" from poe.ninja: snapshot the overview every 15 min and diff it (an approximation). Prefer the GGG hourly API if I set it up.
- Be polite: cache responses and throttle (about 4 req/s worked fine for 279 detail calls).

## Constraints (hard)
- **Read-only.** Screen capture + OCR + public APIs only. **No input automation** (no clicking or typing into the game), **no memory reading, no packet inspection, no ExileCore-style injection.** GGG bans for those. A passive overlay with a hotkey is the same category as accepted tools like Awakened PoE Trade. Still, check GGG's current third-party tool policy and tell me if anything I asked for crosses a line.
- The Alt key listener must be **passive**: it must not swallow Alt, because the game needs it to show Competing Trades. Capture a moment after Alt goes down, or debounce until the tooltip is visible.
- Must not hurt game performance: capture a region only, on demand.

## Tech suggestions (push back if you have better ideas)
- Desktop overlay: Electron or Tauri (TS/React UI), transparent, click-through, always on top, global passive key hook (e.g. uiohook-napi in Electron), region capture.
- OCR: the font is Fontin-like on a textured background. Try Windows.Media.Ocr / Tesseract with preprocessing (crop per column, upscale, threshold), restrict the character set for number columns (`0-9 . : < >`), and validate every parsed list against `expected.json`. Locate the panel by template-matching the "Available Trades" / "Competing Trades" headers. Use relative offsets, and handle different resolutions/UI scale with a one-time calibration step.
- A prior-art reference worth skimming: "PoE Flip" in github.com/Danielb1606/DansWorkshop (released Nov 2026). It reads Faustus from the screen and suggests orders.
- Core logic (parse → normalise → analyse) as a pure, UI-free TS module with unit tests against the fixtures. The overlay and scanner are thin shells around it.

## How to start
1. Ask me first: OS and how I run PoE (Windows native? Linux/Proton?), screen resolution/UI scale, and whether I'll register a GGG OAuth app for Mode 2.
2. Propose the architecture and a milestone plan in a few bullets, then start with **the parser + analysis core and fixture tests** (no UI) until fixtures 05, 12, 13, 15 and 16 parse exactly.
3. Then Mode 1 overlay, then Mode 2 scanner.
