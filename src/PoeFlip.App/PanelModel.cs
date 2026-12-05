using System.Globalization;
using PoeFlip.Core;

namespace PoeFlip.App;

public enum Tone { Normal, Dim, Good, Warn, Bad }

/// <summary>One row of the panel: a short bold label and wrapped text.</summary>
/// <param name="Big">Draw the text in the title font.</param>
public sealed record PanelLine(string Label, string Text, Tone Tone, bool Big = false);

/// <summary>A boxed big number with a small caption, drawn side by side with its siblings.</summary>
/// <param name="Sub">A small line under the value, e.g. "13 x 36c = 468c".</param>
public sealed record PanelTile(string Label, string Value, Tone Tone, string? Sub = null);

public enum LadderKind { Ask, Gap, Bid }

/// <summary>One ladder row. For <see cref="LadderKind.Gap"/> only <see cref="Price"/> is used (the suggested marks).</summary>
public sealed record LadderRow(LadderKind Kind, string Price, string Items, bool Aggregate);

/// <summary>Everything the renderer draws, as plain text. No interop here.</summary>
public sealed record PanelModel(
    string Title,
    string? BadgeText,
    uint BadgeColour,
    IReadOnlyList<PanelLine> Lines,
    IReadOnlyList<LadderRow> Ladder,
    string? BadgeNote = null,
    IReadOnlyList<PanelTile>? Tiles = null,
    int Width = 340)
{
    public const int SimpleWidth = 300;

    public const int LadderLevelsPerSide = 6;

    public const uint Green = 0xFF3FB950, Amber = 0xFFD29922, Red = 0xFFF85149, Grey = 0xFF8B949E;

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static PanelModel From(Book book, Analysis a, string? status = null, string? volumeNote = null)
    {
        string unit = UnitOf(book.Money);
        string Price(decimal p) => p.ToString("0.##", Inv) + unit;
        string Items(decimal n) => n.ToString("0.#", Inv);
        string Depth(Level? l) => l is null ? "none" : $"{Price(l.Price)}  ({Items(l.Items)} items)";

        var (badge, colour) = a.Verdict switch
        {
            Verdict.Go => ("GO", Green),
            Verdict.Marginal => ("MARGINAL", Amber),
            Verdict.Skip => ("SKIP", Red),
            _ => ("NO DATA", Grey),
        };
        if (a.MarginPct is { } m) badge += $"  {m.ToString("0.#", Inv)}%";

        var lines = new List<PanelLine>
        {
            new("Bid", Depth(a.BestBid), Tone.Normal),
            new("Ask", Depth(a.BestAsk), Tone.Normal),
        };
        if (a.SuggestedBuy is { } buy)
            lines.Add(new("BUY", a.Buy is null ? $"{Price(buy)} (no profit)" : $"{Price(buy)}: {a.Buy}", Tone.Good));
        if (a.SuggestedSell is { } sell)
            lines.Add(new("SELL", a.Sell is null ? $"{Price(sell)} (no profit)" : $"{Price(sell)}: {a.Sell}", Tone.Good));
        if (a.ProfitPerItem is { } profit)
            lines.Add(new("Profit", $"{Price(profit)} per item", profit > 0 ? Tone.Normal : Tone.Bad));
        if (a.ItemsPerHour is { } volume)
        {
            var text = $"{Items(volume)} items/h{volumeNote}";
            if (a.ProfitPerHour is { } perHour) text += $"; about {Price(perHour)}/h at a 10% share";
            lines.Add(new("Volume", text, volume <= 0 ? Tone.Bad : Tone.Normal));
        }
        else if (volumeNote is not null)
            lines.Add(new("Volume", volumeNote, Tone.Dim));
        foreach (var w in a.Warnings) lines.Add(new("!", w.Message, Tone.Warn));
        if (status is not null) lines.Add(new("", status, Tone.Dim));

        return new PanelModel(book.Item, badge, colour, lines, BuildLadder(a, Price, Items));
    }

    /// <summary>
    /// The short answer: yes or no, the price to bid and the price to ask. Only a clear go is a yes;
    /// a no says why in one line. Everything else lives in the detailed panel.
    /// </summary>
    public static PanelModel Simple(Book book, Analysis a)
    {
        string unit = UnitOf(book.Money);
        string Price(decimal p) => p.ToString("0.##", Inv) + unit;

        if (a.Verdict == Verdict.NoData)
            return new PanelModel(book.Item, "NO DATA", Grey, [new("", "Only one side of the book was read", Tone.Dim)], [], Width: SimpleWidth);

        bool yes = a.Verdict == Verdict.Go;
        var lines = new List<PanelLine>();
        List<PanelTile>? tiles = null;
        string? note = null;
        if (a.ProfitPerItem is { } profit && profit > 0 && a.SuggestedBuy is { } buy && a.SuggestedSell is { } sell)
        {
            // The amounts to type, with the sums done: "13 x 36c = 468c".
            string? buySub = a.Buy is { } b ? $"{b.WantAmount} \u00d7 {Price(buy)} = {b.HaveAmount}{unit}" : null;
            string? sellSub = a.Sell is { } s ? $"{s.HaveAmount} \u00d7 {Price(sell)} = {s.WantAmount}{unit}" : null;
            tiles = [new("BUY AT", Price(buy), yes ? Tone.Good : Tone.Dim, buySub), new("SELL AT", Price(sell), yes ? Tone.Warn : Tone.Dim, sellSub)];
            note = $"+{Price(profit)} each  ·  {a.MarginPct?.ToString("0.#", Inv)}%";
            if (a.Buy is { } b2 && a.Sell is { } s2)
                lines.Add(new("", $"Profit on {b2.WantAmount}: +{s2.WantAmount - b2.HaveAmount}{unit}", yes ? Tone.Good : Tone.Dim));
        }
        if (!yes)
        {
            var volume = a.Warnings.FirstOrDefault(w => w.Kind is WarningKind.NoTrades or WarningKind.SlowTrades);
            string why = a.ProfitPerItem <= 0 ? "No profit between the best bid and ask"
                       : a.Verdict == Verdict.Skip && volume is null ? $"Margin only {a.MarginPct?.ToString("0.#", Inv)}%"
                       : volume?.Message ?? $"Margin only {a.MarginPct?.ToString("0.#", Inv)}%";
            lines.Add(new("", why, Tone.Dim));
        }
        return new PanelModel(book.Item, yes ? "YES" : "NO", yes ? Green : Red, lines, [], note, tiles, SimpleWidth);
    }

    /// <summary>
    /// For items I already hold: what to sell them at, whatever the pair's verdict is. Two ways out:
    /// list just under the cheapest seller, or sell at once to the best buyer.
    /// </summary>
    /// <param name="bought">Price I paid per item; 0 if unknown.</param>
    public static PanelModel Exit(Book book, Analysis a, long held, decimal bought, IReadOnlyList<PanelLine> lines)
    {
        string unit = UnitOf(book.Money);
        string Price(decimal p) => p.ToString("0.##", Inv) + unit;
        string Gain(decimal p) => bought > 0 ? ((p - bought) / bought * 100m).ToString("+0.#;-0.#;0", Inv) + "%" : "";
        string Sum(decimal p) => $"{held} \u00d7 {Price(p)} = {Price(Math.Floor(held * p))}";

        decimal? list = a.SuggestedSell ?? a.BestAsk?.Price, now = a.BestBid?.Price;
        if (list <= now) list = null;       // no gap left: a buyer already pays as much as a listing would get
        var tiles = new List<PanelTile>();
        if (list is { } l) tiles.Add(new("LIST AT  " + Gain(l), Price(l), l >= bought ? Tone.Good : Tone.Warn, Sum(l)));
        if (now is { } n) tiles.Add(new((list is null ? "SELL NOW  " : "OR SELL NOW  ") + Gain(n), Price(n), n >= bought ? Tone.Normal : Tone.Warn, Sum(n)));
        decimal best = list ?? now ?? 0;
        bool gain = best >= bought;
        return new PanelModel(book.Item, gain ? "SELL" : "EXIT", gain ? Green : Red, lines, [],
            bought > 0 ? $"{held} bought at {Price(bought)}" : $"{held} held", tiles, SimpleWidth);
    }

    /// <summary>A small panel with just a message, for reads that did not produce a book.</summary>
    public static PanelModel Status(params string[] messages) =>
        new("PoE Flip", null, Grey, [.. messages.Select(t => new PanelLine("", t, Tone.Dim))], []);

    static List<LadderRow> BuildLadder(Analysis a, Func<decimal, string> price, Func<decimal, string> items)
    {
        // Real levels first, the summed "everything worse" line last; the cap leaves room for it.
        static List<Level> Capped(IReadOnlyList<Level> side)
        {
            var agg = side.FirstOrDefault(l => l.Aggregate);
            var real = side.Where(l => !l.Aggregate).Take(LadderLevelsPerSide - (agg is null ? 0 : 1)).ToList();
            if (agg is not null) real.Add(agg);
            return real;
        }

        LadderRow Row(LadderKind kind, Level l) => l.Aggregate
            ? new(kind, (kind == LadderKind.Ask ? "> " : "< ") + price(l.Price), items(l.Items) + "+ items", true)
            : new(kind, price(l.Price), items(l.Items) + " items", false);

        var rows = new List<LadderRow>();
        // Asks run highest first, ending at the best ask; the aggregate is the highest of all.
        rows.AddRange(Capped(a.Asks).AsEnumerable().Reverse().Select(l => Row(LadderKind.Ask, l)));
        if (a.SuggestedSell is { } sell && a.SuggestedBuy is { } buy)
            rows.Add(new(LadderKind.Gap, $"SELL {price(sell)}  |  BUY {price(buy)}", "", false));
        rows.AddRange(Capped(a.Bids).Select(l => Row(LadderKind.Bid, l)));
        return rows;
    }

    static string UnitOf(string money) => money switch
    {
        "Chaos Orb" => "c",
        "Divine Orb" => "d",
        _ => " " + money,
    };

    /// <summary>The panel as plain text, for the offline mode and logs.</summary>
    public IReadOnlyList<string> ToTextLines()
    {
        var text = new List<string> { Title };
        if (BadgeText is not null) text.Add(BadgeNote is null ? BadgeText : $"{BadgeText}  {BadgeNote}");
        foreach (var t in Tiles ?? []) text.Add(t.Sub is null ? $"{t.Label}: {t.Value}" : $"{t.Label}: {t.Value}  ({t.Sub})");
        foreach (var l in Lines) text.Add(l.Label.Length == 0 ? l.Text : $"{l.Label}: {l.Text}");
        foreach (var r in Ladder)
            text.Add(r.Kind switch
            {
                LadderKind.Gap => $"  ---- {r.Price} ----",
                LadderKind.Ask => $"  ask  {r.Price,-10} {r.Items}",
                _ => $"  bid  {r.Price,-10} {r.Items}",
            });
        return text;
    }
}
