using static System.FormattableString;

namespace PoeFlip.Core;

public sealed record AnalysisSettings
{
    /// <summary>How far inside the spread to place orders, in the paying currency.</summary>
    public decimal Step { get; init; } = 1m;
    /// <summary>Below this price a fixed step is too coarse; the step becomes a fraction of the price.</summary>
    public decimal SmallPriceBelow { get; init; } = 10m;
    public decimal SmallPriceStepFraction { get; init; } = 0.02m;
    public decimal GoMarginPct { get; init; } = 12m;
    public decimal MarginalMarginPct { get; init; } = 8m;
    /// <summary>Lines further than this fraction from the top of their side are noise.</summary>
    public decimal LowballFraction { get; init; } = 0.5m;
    /// <summary>A top level with this many items or fewer is thin.</summary>
    public decimal ThinItems { get; init; } = 4m;
    /// <summary>Paying currency to commit to the buy order; sets the quantities to type.</summary>
    public decimal Budget { get; init; } = 500m;
    /// <summary>7-day trend at or below this is "falling hard".</summary>
    public decimal FallingTrendPct { get; init; } = -25m;
    /// <summary>Fewer items traded per hour than this is too slow to call a go.</summary>
    public decimal MinItemsPerHour { get; init; } = 10m;
    /// <summary>Share of the hourly volume assumed to pass through my orders, for the profit-per-hour estimate.</summary>
    public decimal CaptureShare { get; init; } = 0.1m;
    /// <summary>The suggested quantity is at most what my share of the volume would fill in this many hours.</summary>
    public decimal HoursToFill { get; init; } = 2m;
}

public enum Verdict { Go, Marginal, Skip, NoData }

public enum WarningKind { ThinAsk, ThinBid, InsideSpread, LowballsIgnored, FallingTrend, Overbidding, Underasking, NoTrades, SlowTrades }

public sealed record Warning(WarningKind Kind, string Message);

/// <summary>The exact amounts to type into the two boxes.</summary>
public sealed record OrderEntry(long WantAmount, string Want, long HaveAmount, string Have)
{
    public override string ToString() => $"I Want {WantAmount} {Want} / I Have {HaveAmount} {Have}";
}

public sealed record Analysis(
    Level? BestBid,
    Level? BestAsk,
    decimal? SuggestedBuy,
    decimal? SuggestedSell,
    decimal? ProfitPerItem,
    decimal? MarginPct,
    Verdict Verdict,
    OrderEntry? Buy,
    OrderEntry? Sell,
    IReadOnlyList<Level> Asks,
    IReadOnlyList<Level> Bids,
    IReadOnlyList<Warning> Warnings,
    decimal? ItemsPerHour = null,
    decimal? ProfitPerHour = null);

public static class Analyser
{
    /// <summary>
    /// Market-making read of a book: bid just above the best buyer, ask just below the cheapest seller.
    /// The Market Ratio shown in game is never used: it is the marginal price for the typed amount.
    /// </summary>
    /// <param name="trendPct">Optional 7-day price change of the item, in percent.</param>
    /// <param name="itemsPerHour">Optional recent traded volume of the pair, in items per hour. A wide spread nobody trades through is not a flip.</param>
    public static Analysis Analyse(Book book, AnalysisSettings? settings = null, decimal? trendPct = null, OrderCard? card = null, decimal? itemsPerHour = null)
    {
        var s = settings ?? new AnalysisSettings();
        var warnings = new List<Warning>();

        var asks = DropLowballs(book.Asks, s, out var askNoise);
        var bids = DropLowballs(book.Bids, s, out var bidNoise);
        if (askNoise + bidNoise > 0)
            warnings.Add(new(WarningKind.LowballsIgnored, Invariant($"{askNoise + bidNoise} lowball line(s) ignored")));

        var bestAsk = asks.FirstOrDefault(l => !l.Aggregate);
        var bestBid = bids.FirstOrDefault(l => !l.Aggregate);

        if (trendPct is { } t && t <= s.FallingTrendPct)
            warnings.Add(new(WarningKind.FallingTrend, Invariant($"7-day trend {t:0.#}%")));
        if (card is not null && CheckCard(card, s.Step) is { } cardWarning) warnings.Add(cardWarning);

        if (bestAsk is null || bestBid is null)
            return new Analysis(bestBid, bestAsk, null, null, null, null, Verdict.NoData, null, null, asks, bids, warnings, itemsPerHour);

        if (bestAsk.Items <= s.ThinItems)
            warnings.Add(new(WarningKind.ThinAsk, Invariant($"Only {bestAsk.Items:0.#} item(s) at the best ask {bestAsk.Price:0.##}")));
        if (bestBid.Items <= s.ThinItems)
            warnings.Add(new(WarningKind.ThinBid, Invariant($"Only {bestBid.Items:0.#} item(s) wanted at the best bid {bestBid.Price:0.##}")));

        var step = StepFor(bestBid.Price, s);
        var buy = Math.Round(bestBid.Price + step, 2);
        var sell = Math.Round(bestAsk.Price - step, 2);
        var profit = sell - buy;
        var margin = Math.Round(profit / buy * 100m, 1);

        var verdict = margin >= s.GoMarginPct ? Verdict.Go : margin >= s.MarginalMarginPct ? Verdict.Marginal : Verdict.Skip;

        if (itemsPerHour is { } volume && verdict != Verdict.Skip)
        {
            if (volume <= 0)
            {
                verdict = Verdict.Skip;
                warnings.Add(new(WarningKind.NoTrades, "No trades in the last hours: the spread is not being crossed"));
            }
            else if (volume < s.MinItemsPerHour)
            {
                verdict = Verdict.Marginal;
                warnings.Add(new(WarningKind.SlowTrades, Invariant($"Slow: {volume:0.#} item(s) traded per hour")));
            }
        }
        decimal? perHour = itemsPerHour is { } v && profit > 0 ? Math.Round(profit * v * s.CaptureShare, 1) : null;

        if (verdict != Verdict.Go && SpreadBehindTop(asks, bids, s) is { } behind)
            warnings.Add(new(WarningKind.InsideSpread,
                Invariant($"Someone is already inside the spread (bid {bestBid.Price:0.##} vs ask {bestAsk.Price:0.##}); behind them it is {behind.Bid:0.##} / {behind.Ask:0.##}")));

        OrderEntry? buyEntry = null, sellEntry = null;
        if (profit > 0)
        {
            // Never more than the budget buys, and never more than the market is likely to fill in a couple of hours.
            decimal budget = s.Budget;
            if (itemsPerHour is { } rate && rate > 0)
                budget = Math.Min(budget, Math.Max(1, Math.Ceiling(rate * s.CaptureShare * s.HoursToFill)) * buy);
            var (items, _) = Amounts(buy, budget);
            buyEntry = Entry(buy, items, book, buying: true);
            sellEntry = Entry(sell, items, book, buying: false);
        }

        return new Analysis(bestBid, bestAsk, buy, sell, profit, margin, verdict, buyEntry, sellEntry, asks, bids, warnings, itemsPerHour, perHour);
    }

    /// <summary>Warns when my own order is priced well past the next order on my side.</summary>
    public static Warning? CheckCard(OrderCard card, decimal step)
    {
        if (card.CheapestCompeting is not { } other) return null;
        // Cards print "price : 1". The other form (cheap items) is not compared.
        if (card.YourRatio.Have != 1 || other.Have != 1) return null;
        decimal mine = card.YourRatio.Want, theirs = other.Want;
        return card.Side switch
        {
            OrderSide.Buying when mine > theirs + step =>
                new(WarningKind.Overbidding, Invariant($"Your bid {mine:0.##} is {mine - theirs:0.##} above the next buyer ({theirs:0.##})")),
            OrderSide.Selling when mine < theirs - step =>
                new(WarningKind.Underasking, Invariant($"Your ask {mine:0.##} is {theirs - mine:0.##} below the next seller ({theirs:0.##})")),
            _ => null,
        };
    }

    static decimal StepFor(decimal price, AnalysisSettings s) =>
        price >= s.SmallPriceBelow ? s.Step : price * s.SmallPriceStepFraction;

    static List<Level> DropLowballs(IReadOnlyList<Level> side, AnalysisSettings s, out int dropped)
    {
        dropped = 0;
        var top = side.FirstOrDefault(l => !l.Aggregate);
        if (top is null) return [.. side];
        var kept = new List<Level>();
        foreach (var level in side)
        {
            if (Math.Abs(level.Price - top.Price) > top.Price * s.LowballFraction)
            {
                if (!level.Aggregate) dropped++;
                continue;
            }
            kept.Add(level);
        }
        return kept;
    }

    /// <summary>If skipping one top order on either side would leave a go-worthy spread, returns that spread.</summary>
    static (decimal Bid, decimal Ask)? SpreadBehindTop(List<Level> asks, List<Level> bids, AnalysisSettings s)
    {
        var a = asks.Where(l => !l.Aggregate).Take(2).ToList();
        var b = bids.Where(l => !l.Aggregate).Take(2).ToList();
        (decimal Bid, decimal Ask)? best = null;
        void Try(decimal bid, decimal ask)
        {
            if ((ask - bid) / bid * 100m >= s.GoMarginPct && (best is null || ask - bid > best.Value.Ask - best.Value.Bid))
                best = (bid, ask);
        }
        if (b.Count > 1) Try(b[1].Price, a[0].Price);
        if (a.Count > 1) Try(b[0].Price, a[1].Price);
        return best;
    }

    /// <summary>
    /// Whole amounts that express <paramref name="price"/> exactly, sized to the budget.
    /// Prices of 1 or more are kept to two decimals as currency per item; cheaper items are
    /// expressed the way the game does, as items per one currency to two decimals.
    /// </summary>
    public static (long Items, long Money) Amounts(decimal price, decimal budget)
    {
        if (price >= 1m)
        {
            var (p, q) = Fraction(Math.Round(price, 2));          // price = p/q, items must be a multiple of q
            var lots = Math.Max(1, (long)Math.Floor(budget / price / q));
            return (lots * q, lots * p);
        }
        else
        {
            var (p, q) = Fraction(Math.Round(1m / price, 2));     // items per currency = p/q
            var lots = Math.Max(1, (long)Math.Floor(budget / q));
            return (lots * p, lots * q);
        }
    }

    static OrderEntry Entry(decimal price, long items, Book book, bool buying)
    {
        var (unitItems, unitMoney) = Amounts(price, 0m);            // smallest exact lot at this price
        var lots = Math.Max(1, items / unitItems);
        long n = lots * unitItems, money = lots * unitMoney;
        return buying ? new OrderEntry(n, book.Item, money, book.Money) : new OrderEntry(money, book.Money, n, book.Item);
    }

    static (long P, long Q) Fraction(decimal value)
    {
        long p = (long)(value * 100m), q = 100;
        long a = p, b = q;
        while (b != 0) (a, b) = (b, a % b);
        return (p / a, q / a);
    }
}
