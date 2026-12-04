namespace PoeFlip.Market;

/// <summary>One item's recent trading against chaos or divine.</summary>
/// <param name="HoursTraded">How many of the hours held saw a trade.</param>
/// <param name="Price">Volume-weighted traded price of one item, in the money.</param>
/// <param name="RangePct">Median over the hours of (highest - lowest traded price) / lowest, in percent.</param>
/// <param name="Imbalance">Median of (value of the items on offer / money offered for them); 0 if unknown. Above 1 = more sellers' stock than buyers' money.</param>
public sealed record PairStats(string Name, string Money, int HoursTraded, decimal ItemsPerHour, decimal MoneyPerHour, decimal Price, decimal RangePct, decimal Imbalance = 0);

/// <summary>What an Alt check in Faustus said about a pair.</summary>
public sealed record LiveCheck(bool Yes, decimal MarginPct, DateTime At);

public sealed record Candidate(string Name, string Money, decimal Price, decimal ItemsPerHour, decimal ChaosPerHour, decimal RangePct, decimal Score, LiveCheck? Live);

public sealed record ScanSettings
{
    /// <summary>
    /// Lowest price in the pair's own money (chaos or divine). The digest's ratios are whole numbers, so
    /// below this the traded range is rounding, not spread.
    /// </summary>
    public decimal MinPrice { get; init; } = 10m;
    /// <summary>Dearer items than this, in chaos, are left out: one item ties up too much.</summary>
    public decimal MaxPriceChaos { get; init; } = 3000m;
    public int MinHoursTraded { get; init; } = 2;
    public decimal MinItemsPerHour { get; init; } = 10m;
    public decimal MinRangePct { get; init; } = 8m;
    /// <summary>Wider ranges than this come from odd trades (an item sold for 1c), not from a spread: left out.</summary>
    public decimal MaxRangePct { get; init; } = 60m;
    public int Top { get; init; } = 12;
    /// <summary>Recent rejected items still listed (after the candidates), so the result stays visible.</summary>
    public int RejectedShown { get; init; } = 4;
    public TimeSpan LiveFor { get; init; } = TimeSpan.FromMinutes(30);
}

/// <summary>
/// Proposes items worth an Alt check, widest hourly traded range first. The range stands in for the spread
/// (it also contains price drift). A recent live check overrules the guess.
/// </summary>
public static class FlipScanner
{
    public static List<Candidate> Rank(IEnumerable<PairStats> pairs, decimal chaosPerDivine, ScanSettings? settings = null,
        Func<string, string, LiveCheck?>? liveCheck = null, DateTime now = default)
    {
        var s = settings ?? new ScanSettings();
        var open = new List<Candidate>();
        var rejected = new List<Candidate>();
        foreach (var p in pairs)
        {
            decimal rate = p.Money == "Divine Orb" ? chaosPerDivine : 1m;
            if (rate <= 0 || p.Price < s.MinPrice || p.Price * rate > s.MaxPriceChaos || p.HoursTraded < s.MinHoursTraded
                || p.ItemsPerHour < s.MinItemsPerHour || p.RangePct < s.MinRangePct || p.RangePct > s.MaxRangePct) continue;
            var live = liveCheck?.Invoke(p.Name, p.Money);
            if (live is not null && now - live.At > s.LiveFor) live = null;
            decimal chaos = p.MoneyPerHour * rate;
            var c = new Candidate(p.Name, p.Money, p.Price, p.ItemsPerHour, chaos, p.RangePct, p.RangePct, live);
            (live is { Yes: false } ? rejected : open).Add(c);
        }
        // Confirmed flips first, then the guesses by range (busier market first on a tie); what was just rejected goes last.
        var ranked = open.OrderByDescending(c => c.Live is not null).ThenByDescending(c => c.Live?.MarginPct ?? 0)
                         .ThenByDescending(c => c.Score).ThenByDescending(c => c.ChaosPerHour).Take(s.Top).ToList();
        ranked.AddRange(rejected.OrderByDescending(c => c.Live!.At).Take(s.RejectedShown));
        return ranked;
    }
}
