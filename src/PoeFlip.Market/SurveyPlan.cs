namespace PoeFlip.Market;

public sealed record SurveySettings
{
    /// <summary>Price band of one item, in chaos.</summary>
    public decimal Min { get; init; } = 10m;
    public decimal Max { get; init; } = 100m;
    public int Count { get; init; } = 25;
    /// <summary>Slower markets are not worth a check.</summary>
    public decimal MinItemsPerHour { get; init; } = 30m;
    public int MinHoursTraded { get; init; } = 2;
}

public sealed record SurveyPick(string Name, string Category, decimal Price, decimal ItemsPerHour, decimal ChaosPerHour, decimal RangePct, decimal Imbalance);

/// <summary>
/// Chooses what to check live. Busy markets alone are a poor guide (the busiest ones have tight gaps),
/// so the picks go round the categories, taking each category's busiest unchecked market in turn.
/// </summary>
public static class SurveyPlan
{
    public static List<SurveyPick> Pick(IEnumerable<PairStats> pairs, Func<string, string> categoryOf, Func<string, bool> recentlyChecked, SurveySettings? settings = null)
    {
        var s = settings ?? new SurveySettings();
        var queues = pairs
            .Where(p => p.Money == "Chaos Orb" && p.Price >= s.Min && p.Price <= s.Max && p.HoursTraded >= s.MinHoursTraded
                        && p.ItemsPerHour >= s.MinItemsPerHour && !recentlyChecked(p.Name))
            .Select(p => new SurveyPick(p.Name, categoryOf(p.Name), p.Price, p.ItemsPerHour, p.MoneyPerHour, p.RangePct, p.Imbalance))
            .GroupBy(p => p.Category)
            .Select(g => new Queue<SurveyPick>(g.OrderByDescending(p => p.ChaosPerHour).ThenByDescending(p => p.Imbalance)))
            .OrderByDescending(q => q.Peek().ChaosPerHour)
            .ToList();
        var picks = new List<SurveyPick>();
        while (picks.Count < s.Count && queues.Any(q => q.Count > 0))
            foreach (var q in queues)
                if (picks.Count < s.Count && q.TryDequeue(out var pick)) picks.Add(pick);
        return picks;
    }
}
