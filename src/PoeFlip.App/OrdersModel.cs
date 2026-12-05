using System.Globalization;
using PoeFlip.Market;

namespace PoeFlip.App;

public sealed record OrderRow(string Id, string Name, string FullName, string State, Tone StateTone, string Qty, string Buy, string Sell, string Age, string Next, bool Stale = false);

/// <summary>My open flips as plain text, ready to draw.</summary>
public sealed record OrdersModel(string Title, IReadOnlyList<OrderRow> Rows, IReadOnlyList<string> Notes)
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <param name="itemsPerHour">Recent traded volume of a flip's pair, if known; decides when waiting counts as stale.</param>
    public static OrdersModel From(IReadOnlyList<Flip> flips, DateTime now, Func<Flip, decimal?>? itemsPerHour = null)
    {
        string P(decimal p, string money) => p <= 0 ? "?" : p.ToString(p >= 100 ? "0" : "0.#", Inv) + (money == "Divine Orb" ? "d" : "c");
        static string Age(TimeSpan t) => t.TotalMinutes < 90 ? $"{Math.Max(0, (int)t.TotalMinutes)}m" : t.TotalHours < 48 ? $"{(int)t.TotalHours}h" : $"{(int)t.TotalDays}d";

        var rows = flips.Select(f =>
        {
            var (state, tone, qty, next, since) = f.State switch
            {
                FlipState.Buying => (f.Missing ? "filled?" : f.Standing is "outbid" or "gap closed" ? f.Standing : "buying", f.Missing || f.Standing is "outbid" or "gap closed" ? Tone.Warn : Tone.Normal, $"{f.Filled}/{f.Qty}", "bought", f.TrackedAt),
                FlipState.Holding => ("to list", Tone.Warn, f.Qty.ToString(Inv), "listed", f.BoughtAt ?? f.TrackedAt),
                _ => (f.Missing ? "sold?" : f.Standing == "undercut" ? "undercut" : "selling", f.Missing || f.Standing == "undercut" ? Tone.Warn : Tone.Good, $"{f.Sold}/{f.Qty}", "sold", f.ListedAt ?? f.TrackedAt),
            };
            return new OrderRow(f.Id, f.Item.Length > 22 ? f.Item[..21] + "\u2026" : f.Item, f.Item, state, tone, qty,
                P(f.BuyPrice, f.Money), P(f.SellPrice ?? f.SellTarget, f.Money), Age(now - since), next, f.IsStale(itemsPerHour?.Invoke(f), now));
        }).ToList();
        string[] notes = rows.Count == 0
            ? ["No flips tracked. Use + on the Alt panel, or Alt-check a pair after placing an order."]
            : ["Name: copy it. Button: mark that step done. \u2715: that order was cancelled.",
               .. rows.Any(r => r.Stale) ? (string[])["Amber age: waiting longer than the item's volume suggests."] : []];
        return new OrdersModel($"My flips ({rows.Count})", rows, notes);
    }

    public IEnumerable<string> ToTextLines() =>
        [Title, .. Rows.Select(r => $"{r.FullName,-32} {r.State,-8} {r.Qty,7} buy {r.Buy,6} sell {r.Sell,6} {r.Age,4}  [{r.Next}]"), .. Notes];
}
