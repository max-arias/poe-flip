using System.Globalization;
using PoeFlip.Market;

namespace PoeFlip.App;

public sealed record FlipRow(string Name, string FullName, string Price, string Range, string PerHour, string Live, Tone LiveTone, bool Dim, bool Copied);

/// <summary>The flip list as plain text, ready to draw.</summary>
public sealed record FlipListModel(string Title, IReadOnlyList<FlipRow> Rows, IReadOnlyList<string> Notes)
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static FlipListModel Message(string text) => new("Flips to check", [], [text]);

    public static FlipListModel From(MarketData market, LiveChecks checks, string? copied, DateTime now)
    {
        var rows = new List<FlipRow>();
        foreach (var c in FlipScanner.Rank(market.Pairs(), market.ChaosPerDivine, liveCheck: checks.Get, now: now))
        {
            string unit = c.Money == "Divine Orb" ? "d" : "c";
            string live = "";
            var tone = Tone.Dim;
            if (c.Live is { } l)
            {
                int age = Math.Max(0, (int)(now - l.At).TotalMinutes);
                live = $"{(l.Yes ? "YES" : "NO")} {l.MarginPct.ToString("0.#", Inv)}% {age}m";
                tone = l.Yes ? Tone.Good : Tone.Bad;
            }
            rows.Add(new FlipRow(
                c.Name.Length > 26 ? c.Name[..25] + "…" : c.Name, c.Name,
                c.Price.ToString(c.Price >= 100 ? "0" : "0.#", Inv) + unit,
                c.RangePct.ToString("0", Inv) + "%",
                c.ItemsPerHour.ToString("0", Inv),
                live, tone, Dim: c.Live is { Yes: false }, Copied: c.Name == copied));
        }
        int old = Math.Max(0, (int)(now - market.NewestEnd).TotalMinutes);
        string[] notes = rows.Count == 0
            ? ["Nothing passes the filters right now."]
            : ["Click a row to copy its name, paste it into Faustus, press Alt.",
               $"{market.League}, last {market.Hours} h, {old} min old. Range is a guess at the spread."];
        return new FlipListModel("Flips to check", rows, notes);
    }

    public IEnumerable<string> ToTextLines() =>
        [Title, .. Rows.Select(r => $"{r.FullName,-36} {r.Price,8} {r.Range,6} {r.PerHour,7}/h  {r.Live}"), .. Notes];
}
