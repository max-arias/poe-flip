# poe-flip

A personal, read-only helper for flipping on Path of Exile 1's Currency Exchange (Faustus). It reads the trade lists off the screen when you press Alt, tells you whether the pair is worth flipping and at what prices, and helps you find pairs worth checking.

Windows 11, C# / .NET 11, raw Win32 + Direct2D. No Electron, no JavaScript.

## What it does and does not do

- **Reads only.** One screen capture per manual Alt press, local OCR, and public APIs. It never clicks, types or sends anything to the game, reads no memory and inspects no packets.
- The only thing it hands over is text on the clipboard (an item name), which you paste yourself.
- GGG's developer policy says of overlay apps: "Reading from the screen or clipboard may only be performed once per manual key press." (https://www.pathofexile.com/developer/docs/index, read 2026-12-04). That is why nothing polls the screen.

## Using it

Start `PoeFlip.App.exe` with the game running in windowed mode (English client). A small bar appears over the game while it is the foreground window, and a gold ⇄ icon sits in the notification area (by the clock, possibly under the ^ arrow) for as long as the app runs. Starting it a second time does nothing.

### Tray icon

Click the icon (left or right) for its menu:

- **Settings…**: a window for the budget, the survey band and size, the league and the capture delay. Saved to `settings.json`; the next Alt press uses the new values (a new league applies after a restart).
- **Check for updates**: asks GitHub for the latest release of `max-arias/poe-flip` (`https://api.github.com/repos/max-arias/poe-flip/releases/latest`, one request) and shows a notification; click it to open the release page. Nothing is downloaded or installed. The same check runs once at startup and only speaks up when there is a newer version.
- **Open data folder**: `%LOCALAPPDATA%\poe-flip` in Explorer.
- **Exit**: quit.

### Alt check

Open a pair in Faustus so the Available / Competing Trades lists show, then hold Alt for a second. A panel appears next to the lists:

- **YES / NO**, the gain per item and the margin
- **BUY AT / SELL AT**: the prices to place your two orders at, each with the amount and the sum done ("13 × 37c = 481c"), and the profit on that amount. The amount is what your budget buys (500c by default), but never more than a tenth of two hours of the pair's volume, so the order has a chance to fill.
- **If you already hold the item** (a tracked flip that is bought, or partly bought when buying more no longer pays), the panel shows the way out instead, whatever the verdict: **LIST AT** (just under the cheapest seller) and **SELL NOW** (to the best buyer), each with the gain against what you paid and the total.
- The panel's handle (top right): drag, toggle the detailed view (depth, amounts to type, hourly volume, warnings, the price ladder), **+** to track the flip, close

A YES needs a margin of at least 12% and at least 10 items traded per hour.

### The bar

- **Grip**: drag the bar; its place is remembered.
- **Flips**: a list of candidates from the public hourly data, sorted by hourly traded price range. Click a row to copy the item name. The range is only a hint, not the real gap.
- **Survey**: a guided run through 25 items in a price band (see below).
- **Orders**: the flips you are running (see below).
- **Cross**: quit. The tray icon's Exit and Ctrl+Shift+F12 also quit.

### Survey

The live order book is the only real measurement of the buy/sell gap, so the survey makes collecting it quick:

1. Click **Survey**. A see-through card appears at the game's right edge and the first item name is on the clipboard.
2. In Faustus: click the item slot, Ctrl+V, pick the item, hold Alt.
3. The row fills in (YES/NO, buy, sell, gap) and the next name is copied. Repeat.
4. When all rows are done the card sorts the flips to the top, best first.

Any order works; an item not on the list gets its own row. The mouse passes through the card.

Picks are items priced 10–100c with at least 30 traded per hour, taking each category's busiest market in turn. Items checked in the last 2 hours are skipped.

### Tracking flips

A flip is remembered from the buy order to the sale: item, quantity, buy price and the price to sell at.

- **Start one** with **+** on the Alt panel, which stores the panel's buy and sell prices. Or just place the order and Alt-check the pair again: when one of your order cards is fully visible and matches a line of the lists, the flip starts by itself with the card's real amount and price. A buy card with only its offered amount visible also counts when that amount is exactly a buyer's line. A partly filled order no longer matches its card, so use **+** before or right after placing it.
- **Orders** on the bar lists the open flips. Click a name to copy it, the green button to mark the step done (bought → listed → sold), the cross when you cancelled that order.
- **On an Alt check of a tracked pair** your own order is taken out of the lists first, so the advice never tells you to outbid yourself. The panel then says where you stand: best buyer or outbid, how many have filled as far as the lists show, and what to sell at now against the plan. While you hold the items the sell target follows the market on every check; the first plan is kept for comparison.
- If your order is no longer in the lists, the panel and the Orders list ask whether it filled or was cancelled. The tool never decides that for you.
- **Stale orders**: an order that has waited much longer than the pair's hourly volume would need (three times as long, between 30 minutes and 6 hours; 2 hours when the volume is unknown) gets an amber age in the Orders list and a line on the Alt panel saying whether to move the price, wait or cancel.
- **The cross means "that order was cancelled"**: a buy with nothing bought ends the flip; a partly filled buy carries on with the items bought; a cancelled sell goes back to "to list" with what is not sold. Each cancel is kept in the flip's history with how long it waited and why (never filled, outbid, undercut, gap closed).
- Finished flips go to `flips.jsonl` with real prices, times and that history.

Limits: order cards carry no item name, so a card is only tied to the pair on screen, and only when its amounts are not hidden by the trade lists. Fills are noticed only when you Alt-check that pair. The count badges on the cards are not read.

## Options

| Option | Meaning |
|---|---|
| `--min <c>` `--max <c>` `--count <n>` | Survey price band in chaos and list size (default 10, 100, 25) |
| `--budget <c>` | Money for one buy order; sets the suggested amount (default 500) |
| `--league <name>` | League for market data (default: the busiest non-permanent league) |
| `--delay-ms <n>` | Wait after Alt before capturing (default 1000) |
| `--title <text>` / `--class <name>` | Find the game window by title or window class |
| `--log <file>` / `--dump <png>` | Log each read / save the last capture (debugging) |

The tray's Settings window writes `%LOCALAPPDATA%\poe-flip\settings.json`; it can also be edited by hand. Command-line options win over it at startup.

```json
{ "budget": 500, "surveyMin": 10, "surveyMax": 100, "surveyCount": 25, "delayMs": 1000, "league": "Standard" }
```

Leave out `league` for the busiest non-permanent league.

Offline checks, no window: `--fixture <png> --out <png>` (panel for a screenshot; add `--held 20@16` to see the exit advice for 20 items bought at 16c), `--scan --out <png>` (flip list), `--survey --out <png>` (survey card), `--orders --out <png>` (orders list with sample flips).

## Data

Everything is kept in `%LOCALAPPDATA%\poe-flip`:

| File | Content |
|---|---|
| `cx-<hour>.json` | GGG's public hourly exchange digest, `https://web.poecdn.com/api/currency-exchange/<hour>` (one download per hour, deleted after a day) |
| `base_items.json` | Item id → name, from RePoE (`https://repoe-fork.github.io/base_items.min.json`) |
| `categories.json` | Item → category, from poe.ninja's exchange overview (refreshed daily) |
| `survey.jsonl` | Every Alt check, kept forever: prices, margin, verdict, plus the hourly volume, range and stock imbalance at that moment |
| `checks.json` | The last check per pair, for the Flips list (6 hours) |
| `flips.json`, `flips.jsonl` | Open flips; finished and cancelled flips, kept forever |
| `cards\` | The last 30 Alt captures, kept to study order-card states not handled yet |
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
