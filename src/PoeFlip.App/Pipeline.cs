using PoeFlip.Core;
using PoeFlip.Market;
using PoeFlip.Vision;

namespace PoeFlip.App;

/// <summary>What one read turned into: the panel, plus short facts for the log.</summary>
/// <param name="Panel">The short answer.</param>
/// <param name="Details">The full panel: depth, amounts to type, volume, warnings, ladder.</param>
public sealed record PipelineResult(PanelModel Panel, PanelModel Details, string Verdict, float Confidence, int Lists, Check? Check = null)
{
    /// <summary>The same result with a line put first on both panels.</summary>
    public PipelineResult WithLine(PanelLine line) =>
        this with { Panel = Panel with { Lines = [line, .. Panel.Lines] }, Details = Details with { Lines = [line, .. Details.Lines] } };

    public PipelineResult(PanelModel status, float confidence, int lists) : this(status, status, "-", confidence, lists) { }
}

/// <summary>The facts of one live look, for the survey card and the log.</summary>
/// <param name="Qty">Items the suggested buy order is for.</param>
public sealed record Check(string Item, string Money, decimal Buy, decimal Sell, decimal MarginPct, bool Yes, decimal? ProfitPerHour, long Qty = 1);

/// <summary>Read -> book -> analysis -> panel. Keeps the last book so the two views of a pair can be merged.</summary>
public sealed class Pipeline
{
    // Exact matches score 1; correct reads at other UI scales score about 0.6 and up.
    public const float MinConfidence = 0.55f;
    static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(60);
    static readonly string[] Money = ["Chaos Orb", "Divine Orb"];

    volatile AnalysisSettings _settings;
    /// <summary>Changed from the settings window; the next read uses it.</summary>
    public AnalysisSettings Settings { get => _settings; set => _settings = value; }
    Book? _last;
    DateTime _lastAt;

    readonly MarketFeed? _feed;
    readonly LiveChecks? _checks;
    readonly SurveyLog? _log;
    readonly FlipBook? _flips;

    public Pipeline(AnalysisSettings? settings = null, MarketFeed? feed = null, LiveChecks? checks = null, SurveyLog? log = null, FlipBook? flips = null) =>
        (_settings, _feed, _checks, _log, _flips) = (settings ?? new AnalysisSettings(), feed, checks, log, flips);

    /// <summary>Snaps OCR text to a money name, else to the name of something that trades on the exchange.</summary>
    string ResolveName(string text) =>
        ItemNames.Closest(text, Money)
        ?? (_feed?.Current is { } market ? ItemNames.Closest(text, market.Names) : null)
        ?? text.Trim();

    /// <param name="cards">My order cards found in the same capture, if any were looked for.</param>
    public PipelineResult Process(ScreenRead read, DateTime now, IReadOnlyList<CardRead>? cards = null)
    {
        if (read.Lists.Count == 0)
            return new(PanelModel.Status("No trade lists found"), read.Confidence, 0);
        if (read.Confidence < MinConfidence)
            return new(PanelModel.Status($"Unreadable (confidence {read.Confidence:0.00})"), read.Confidence, read.Lists.Count);

        Book book;
        try { book = Books.FromView(read.ToRawView(ResolveName)); }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or FormatException or InvalidOperationException)
        {
            return new(PanelModel.Status(e.Message), read.Confidence, read.Lists.Count);
        }

        string? status = null;
        if (_last is { } old && old.Item == book.Item && old.Money == book.Money
            && now - _lastAt < MergeWindow && (book.Asks.Count == 0 || book.Bids.Count == 0))
        {
            // Keep the older timestamp: the carried-over side must not live on forever.
            book = Books.Merge(old, book);
            status = "Merged with the earlier look at this pair";
        }
        else
            _lastAt = now;
        _last = book;

        // Volume is at least an hour old by the time GGG publishes it; the note says how old.
        _feed?.EnsureFresh(now);
        var market = _feed?.Current;
        var volume = market?.Volume(book.Item, book.Money, now);
        string? note = volume is not null ? $" (avg of {volume.Hours} h, {Age(volume.AgeMinutes)} old)"
                     : _feed is null ? null
                     : market is null ? (_feed.Error is { } error ? "unavailable: " + error : "loading")
                     : "unknown for this item";

        // My own orders are in these lists like anyone else's. Take them out, so the advice is about the
        // market without me (otherwise it says to outbid myself), and learn from them how the flip stands.
        var (clean, flip, started) = Mine(book, cards ?? [], now);
        var analysis = Analyser.Analyse(clean, _settings, itemsPerHour: volume?.ItemsPerHour);
        if (started is { State: FlipState.Buying } && analysis.SuggestedSell is { } target)
            _flips!.Update(flip = flip! with { SellTarget = target });
        // Remembered for the flip list: what this pair looked like live.
        Check? check = null;
        if (analysis.MarginPct is { } margin)
        {
            bool yes = analysis.Verdict == Verdict.Go;
            _checks?.Record(book.Item, book.Money, yes, margin, now);
            check = new Check(book.Item, book.Money, analysis.SuggestedBuy!.Value, analysis.SuggestedSell!.Value, margin, yes, analysis.ProfitPerHour,
                analysis.Buy?.WantAmount ?? 1);
            if (_log is not null)
            {
                var stats = market?.Pairs().FirstOrDefault(p => p.Name == book.Item && p.Money == book.Money);
                _log.Append(new SurveyEntry(now, book.Item, book.Money, _feed?.CategoryOf.GetValueOrDefault(book.Item) ?? "Other",
                    check.Buy, check.Sell, margin, analysis.Verdict.ToString(), volume?.ItemsPerHour, stats?.RangePct,
                    stats is { Imbalance: > 0 } ? Math.Round(stats.Imbalance, 2) : null, analysis.ProfitPerHour));
            }
        }
        if (flip is not null)
        {
            // Remembered so that a later cancel can say why.
            flip = flip with { Standing = StandingOf(flip, analysis) };
            _flips!.Update(flip);
        }
        if (flip is { State: FlipState.Holding } && (analysis.SuggestedSell ?? analysis.BestAsk?.Price) is { } sellNow)
            _flips!.Update(flip = flip with { PlannedSell = flip.PlannedSell ?? flip.SellTarget, SellTarget = sellNow });
        var mine = flip is null ? [] : FlipLines(flip, analysis, book.Money, started is not null, volume?.ItemsPerHour, now);
        var simple = PanelModel.Simple(book, analysis);
        // Items I already hold need a way out whatever the verdict on a new flip is: all of them once bought,
        // or the part that has filled when buying more no longer pays.
        long held = flip switch
        {
            { State: FlipState.Holding } => flip.Qty,
            { State: FlipState.Buying, Filled: > 0 } when analysis.Verdict != Verdict.Go => flip.Filled,
            _ => 0,
        };
        if (held > 0) simple = PanelModel.Exit(clean, analysis, held, flip!.BuyPrice, []);
        var details = PanelModel.From(book, analysis, status, note);
        return new(simple with { Lines = [.. mine, .. simple.Lines] }, details with { Lines = [.. mine, .. details.Lines] },
            analysis.Verdict.ToString(), read.Confidence, read.Lists.Count, check);
    }

    /// <summary>
    /// Finds my order in the book: from the open flip of this pair, or from a card that matches a list line
    /// (which starts a flip). Returns the book without it, the flip as it stands now, and the flip if it was just started.
    /// </summary>
    (Book Clean, Flip? Flip, Flip? Started) Mine(Book book, IReadOnlyList<CardRead> cards, DateTime now)
    {
        if (_flips is null) return (book, null, null);
        var flip = _flips.For(book.Item, book.Money);
        Flip? started = null;

        var match = cards.Select(c => Books.MatchCard(book, c.Wanted, c.Offered)).FirstOrDefault(m => m is not null);
        if (match is { } m)
        {
            if (m.Side == OrderSide.Buying && (flip is null || flip.State == FlipState.Buying))
            {
                // A card is the truth about the amount and the price; a flip tracked by hand may be off.
                started = flip is null ? _flips.Track(book.Item, book.Money, m.Items, m.Price, m.Price, now) : null;
                flip = (started ?? flip!) with { Qty = m.Items, BuyPrice = m.Price, Missing = false };
            }
            else if (m.Side == OrderSide.Selling && flip is null)
                flip = started = _flips.Track(book.Item, book.Money, m.Items, 0, m.Price, now, FlipState.Selling);
            else if (m.Side == OrderSide.Selling && flip!.State != FlipState.Selling)
                flip = flip with { State = FlipState.Selling, Filled = flip.Qty, BoughtAt = flip.BoughtAt ?? now, ListedAt = now, SellPrice = m.Price, Missing = false };
            else if (m.Side == OrderSide.Selling)
                flip = flip! with { SellPrice = m.Price, Missing = false };
        }
        if (flip is null) return (book, null, null);

        var clean = book;
        // A side that was not read says nothing about my order.
        if (flip.State == FlipState.Buying && book.Bids.Count > 0)
        {
            long left = flip.Qty - flip.Filled;
            clean = Books.WithoutOwn(book, OrderSide.Buying, flip.BuyPrice, left, out var level);
            // Fewer items at my price than I still want: the rest has been bought.
            flip = level is { } items
                ? flip with { Missing = false, Filled = Math.Max(flip.Filled, flip.Qty - (long)Math.Ceiling(items)) }
                : flip with { Missing = true };
        }
        else if (flip.State == FlipState.Selling && book.Asks.Count > 0)
        {
            long left = flip.Qty - flip.Sold;
            clean = Books.WithoutOwn(book, OrderSide.Selling, flip.SellPrice ?? flip.SellTarget, left, out var level);
            flip = level is { } items
                ? flip with { Missing = false, Sold = Math.Max(flip.Sold, flip.Qty - (long)Math.Ceiling(items)) }
                : flip with { Missing = true };
        }
        _flips.Update(flip);
        return (clean, flip, started);
    }

    /// <summary>What the panel says about my flip of the pair on screen, against the market without my order.</summary>
    /// <summary>How my order stands against the market without it.</summary>
    string StandingOf(Flip f, Analysis a)
    {
        if (f.State == FlipState.Holding) return "";
        if (f.Missing) return "gone";
        if (f.State == FlipState.Selling)
            return a.BestAsk is { } ask && ask.Price < (f.SellPrice ?? f.SellTarget) ? "undercut" : "best";
        if (a.BestBid is { } bid && bid.Price > f.BuyPrice) return "outbid";
        var sell = a.SuggestedSell ?? a.BestAsk?.Price;
        return sell is { } s && f.BuyPrice > 0 && (s - f.BuyPrice) / f.BuyPrice * 100m < _settings.GoMarginPct ? "gap closed" : "best";
    }

    static List<PanelLine> FlipLines(Flip f, Analysis a, string money, bool justStarted, decimal? itemsPerHour, DateTime now)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string unit = money == "Chaos Orb" ? "c" : money == "Divine Orb" ? "d" : " " + money;
        string P(decimal p) => p.ToString("0.##", inv) + unit;
        string Gain(decimal sell) => f.BuyPrice > 0 ? $" ({((sell - f.BuyPrice) / f.BuyPrice * 100m).ToString("+0;-0;0", inv)}%)" : "";
        var lines = new List<PanelLine>();
        switch (f.State)
        {
            case FlipState.Buying:
                lines.Add(new("Mine", $"{(justStarted ? "Now tracking: buying" : "Buying")} {f.Qty} at {P(f.BuyPrice)}" + (f.Filled > 0 ? $", {f.Filled} bought" : ""), Tone.Good));
                if (f.Missing) lines.Add(new("!", "No buy order at your price in the list: filled, cancelled or priced differently? See Orders.", Tone.Warn));
                else if (a.BestBid is { } other && other.Price > f.BuyPrice) lines.Add(new("!", $"Outbid: another buyer is at {P(other.Price)}", Tone.Warn));
                else lines.Add(new("", "You are the best buyer", Tone.Dim));
                if (a.BestAsk is { } ask)
                    lines.Add(f.Standing == "gap closed"
                        ? new("!", $"The gap has closed: selling now would bring {P(a.SuggestedSell ?? ask.Price)}{Gain(a.SuggestedSell ?? ask.Price)}; the plan was {P(f.SellTarget)}", Tone.Warn)
                        : new("", $"Sell plan {P(f.SellTarget)}; under the cheapest seller now: {P(a.SuggestedSell ?? ask.Price)}{Gain(a.SuggestedSell ?? ask.Price)}", Tone.Normal));
                break;
            case FlipState.Holding:
                lines.Add(new("Mine", $"Bought {f.Qty} at {P(f.BuyPrice)}, not listed yet", Tone.Good));
                if (a.SuggestedSell is { } sell) lines.Add(new("", $"List them at {P(sell)}{Gain(sell)}; the plan was {P(f.PlannedSell ?? f.SellTarget)}", Tone.Normal));
                break;
            case FlipState.Selling:
                decimal mine = f.SellPrice ?? f.SellTarget;
                lines.Add(new("Mine", $"{(justStarted ? "Now tracking: selling" : "Selling")} {f.Qty} at {P(mine)}{Gain(mine)}" + (f.Sold > 0 ? $", {f.Sold} sold" : ""), Tone.Good));
                if (f.Missing) lines.Add(new("!", "No sell order at your price in the list: sold, cancelled or priced differently? See Orders.", Tone.Warn));
                else if (a.BestAsk is { } other && other.Price < mine) lines.Add(new("!", $"Undercut: another seller is at {P(other.Price)}", Tone.Warn));
                else lines.Add(new("", "You are the cheapest seller", Tone.Dim));
                break;
        }
        if (f.IsStale(itemsPerHour, now))
        {
            static string Span(TimeSpan t) => t.TotalMinutes < 90 ? $"{(int)t.TotalMinutes} min" : $"{t.TotalHours.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} h";
            string advice = f.State switch
            {
                FlipState.Holding => "list them or stop tracking",
                _ when f.Standing is "outbid" or "undercut" => "move your price or cancel",
                _ when f.Standing == "gap closed" => "consider cancelling",
                _ => "you have the best price, so the market is slow: wait or cancel",
            };
            lines.Add(new("!", $"Waiting {Span(now - f.Since)}, longer than expected ({Span(f.StaleAfter(itemsPerHour))}): {advice}", Tone.Warn));
        }
        return lines;
    }

    static string Age(int minutes) => minutes < 90 ? $"{minutes} min" : $"{minutes / 60} h";
}
