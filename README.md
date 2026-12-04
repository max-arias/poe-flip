# poe-flip

A personal, read-only helper for flipping on Path of Exile 1's Currency Exchange (Faustus). It reads the trade lists off the screen when you press Alt, tells you whether the pair is worth flipping and at what prices, and helps you find pairs worth checking.

Windows 11, C# / .NET 11, raw Win32 + Direct2D. No Electron, no JavaScript.

## What it does and does not do

- **Reads only.** One screen capture per manual Alt press, local OCR, and public APIs. It never clicks, types or sends anything to the game, reads no memory and inspects no packets.
- The only thing it hands over is text on the clipboard (an item name), which you paste yourself.
- GGG's developer policy says of overlay apps: "Reading from the screen or clipboard may only be performed once per manual key press." (https://www.pathofexile.com/developer/docs/index, read 2026-12-04). That is why nothing polls the screen.

## Using it

Start `PoeFlip.App.exe` with the game running in windowed mode (English client). A small bar appears over the game while it is the foreground window.

### Alt check

Open a pair in Faustus so the Available / Competing Trades lists show, then hold Alt for a second. A panel appears next to the lists:

- **YES / NO**, the gain per item and the margin
- **BUY AT / SELL AT**: the prices to place your two orders at
- The panel's handle (top right): drag, toggle the detailed view (depth, amounts to type, hourly volume, warnings, the price ladder), close

A YES needs a margin of at least 12% and at least 10 items traded per hour.

### The bar

- **Grip**: drag the bar; its place is remembered.
- **Flips**: a list of candidates from the public hourly data, sorted by hourly traded price range. Click a row to copy the item name. The range is only a hint, not the real gap.
- **Survey**: a guided run through 25 items in a price band (see below).
- **Cross**: quit. Ctrl+Shift+F12 also quits.

### Survey

The live order book is the only real measurement of the buy/sell gap, so the survey makes collecting it quick:

1. Click **Survey**. A see-through card appears at the game's right edge and the first item name is on the clipboard.
2. In Faustus: click the item slot, Ctrl+V, pick the item, hold Alt.
3. The row fills in (YES/NO, buy, sell, gap) and the next name is copied. Repeat.
4. When all rows are done the card sorts the flips to the top, best first.

Any order works; an item not on the list gets its own row. The mouse passes through the card.

Picks are items priced 10–100c with at least 30 traded per hour, taking each category's busiest market in turn. Items checked in the last 2 hours are skipped.

## Options

| Option | Meaning |
|---|---|
| `--min <c>` `--max <c>` `--count <n>` | Survey price band in chaos and list size (default 10, 100, 25) |
| `--league <name>` | League for market data (default: the busiest non-permanent league) |
| `--delay-ms <n>` | Wait after Alt before capturing (default 1000) |
| `--title <text>` / `--class <name>` | Find the game window by title or window class |
| `--log <file>` / `--dump <png>` | Log each read / save the last capture (debugging) |

The survey band can also be set in `%LOCALAPPDATA%\poe-flip\settings.json`:

```json
{ "surveyMin": 10, "surveyMax": 100, "surveyCount": 25 }
```

Offline checks, no window: `--fixture <png> --out <png>` (panel for a screenshot), `--scan --out <png>` (flip list), `--survey --out <png>` (survey card).

## Data

Everything is kept in `%LOCALAPPDATA%\poe-flip`:

| File | Content |
|---|---|
| `cx-<hour>.json` | GGG's public hourly exchange digest, `https://web.poecdn.com/api/currency-exchange/<hour>` (one download per hour, deleted after a day) |
| `base_items.json` | Item id → name, from RePoE (`https://repoe-fork.github.io/base_items.min.json`) |
| `categories.json` | Item → category, from poe.ninja's exchange overview (refreshed daily) |
| `survey.jsonl` | Every Alt check, kept forever: prices, margin, verdict, plus the hourly volume, range and stock imbalance at that moment |
| `checks.json` | The last check per pair, for the Flips list (6 hours) |
| `state.json`, `settings.json` | Bar position; your settings |

The digest's fields are not documented by GGG. Volumes are taken at face value; the price range and stock figures are treated as hints.

## Build

Needs the .NET 11 SDK.

```powershell
dotnet build PoeFlip.slnx -c Release
```

```powershell
dotnet test PoeFlip.slnx -c Release
```

The exe is `src\PoeFlip.App\bin\Release\net11.0-windows10.0.19041.0\PoeFlip.App.exe`. Close it before rebuilding (it locks its DLLs).

## Layout

| Path | Content |
|---|---|
| `src/PoeFlip.Core` | Order book, flip analysis and verdict rules |
| `src/PoeFlip.Vision` | Finding and reading the trade lists in a capture (template match + glyph atlas) |
| `src/PoeFlip.WinOcr` | Item names via Windows OCR |
| `src/PoeFlip.Market` | Public market data, flip candidates, survey picks, check logs |
| `src/PoeFlip.App` | Overlay windows, rendering, the Alt loop |
| `tests/PoeFlip.Tests` | Tests; `fixtures/expected.json` is the ground truth for the reader |
| `tools/build_atlas.py` | Rebuilds the Vision assets from the fixtures |
