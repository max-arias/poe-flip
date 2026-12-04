namespace PoeFlip.Market;

/// <summary>How much of an item changed hands recently.</summary>
/// <param name="ItemsPerHour">Average items traded per hour over <paramref name="Hours"/>.</param>
/// <param name="AgeMinutes">Minutes since the end of the newest hour counted.</param>
public sealed record PairVolume(decimal ItemsPerHour, int Hours, int AgeMinutes);

/// <summary>Recent trading of one league, keyed by display names.</summary>
public sealed class MarketData
{
    readonly Dictionary<(string Item, string Money), long> _items = [];
    readonly Dictionary<string, string> _idOf = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<(string Item, string Money), List<(long Items, long Money, decimal Low, decimal High, decimal ItemStock, decimal MoneyStock)>> _traded = [];
    readonly Dictionary<string, string> _nameOf = [];
    readonly int _hours;
    readonly DateTime _newestEnd;

    public string League { get; }
    /// <summary>Names of everything that traded, for snapping OCR text.</summary>
    public IReadOnlyCollection<string> Names => _idOf.Keys;
    public DateTime NewestEnd => _newestEnd;

    /// <param name="hours">One list of markets per hour fetched.</param>
    /// <param name="names">Item id -> display name.</param>
    public MarketData(string league, IReadOnlyList<List<MarketHour>> hours, IReadOnlyDictionary<string, string> names, DateTime newestEnd)
    {
        (League, _hours, _newestEnd) = (league, hours.Count, newestEnd);
        foreach (var hour in hours)
            foreach (var m in hour)
            {
                foreach (var id in (string[])[m.A, m.B])
                    if (names.TryGetValue(id, out var name)) (_idOf[name], _nameOf[id]) = (id, name);
                Track(m);
                Add(m.A, m.B, m.VolumeA);
                Add(m.B, m.A, m.VolumeB);
            }
    }

    /// <summary>Keeps the hour for the scanner, seen as an item priced in chaos or divine.</summary>
    void Track(MarketHour m)
    {
        if (m.Low is not { } low || m.High is not { } high || m.VolumeA <= 0 || m.VolumeB <= 0) return;
        static bool IsMoney(string id) => id is Digest.Chaos or Digest.Divine;
        // Divine against chaos: divine is the item. Otherwise the non-money side is the item.
        bool aIsItem = IsMoney(m.B) && (!IsMoney(m.A) || m.A == Digest.Divine);
        bool bIsItem = !aIsItem && IsMoney(m.A) && (!IsMoney(m.B) || m.B == Digest.Divine);
        if (!aIsItem && !bIsItem) return;
        var key = aIsItem ? (m.A, m.B) : (m.B, m.A);
        if (!_traded.TryGetValue(key, out var list)) _traded[key] = list = [];
        list.Add(aIsItem ? (m.VolumeA, m.VolumeB, low, high, m.StockA, m.StockB) : (m.VolumeB, m.VolumeA, 1 / high, 1 / low, m.StockB, m.StockA));
    }

    public int Hours => _hours;

    /// <summary>Chaos per divine at the volume-weighted traded price; 0 if that market did not trade.</summary>
    public decimal ChaosPerDivine =>
        _traded.TryGetValue((Digest.Divine, Digest.Chaos), out var d) && d.Sum(h => h.Items) > 0
            ? (decimal)d.Sum(h => h.Money) / d.Sum(h => h.Items) : 0;

    /// <summary>Every item priced in chaos or divine, summarised over the hours held.</summary>
    public IEnumerable<PairStats> Pairs()
    {
        foreach (var ((item, money), hours) in _traded)
        {
            if (!_nameOf.TryGetValue(item, out var name) || !_nameOf.TryGetValue(money, out var moneyName)) continue;
            long items = hours.Sum(h => h.Items), paid = hours.Sum(h => h.Money);
            var ranges = hours.Select(h => (h.High - h.Low) / h.Low * 100m).Order().ToList();
            // Value of the items on offer over the money offered for them, hour by hour.
            var skew = hours.Where(h => h.MoneyStock > 0).Select(h => h.ItemStock * h.Money / h.Items / h.MoneyStock).Order().ToList();
            yield return new PairStats(name, moneyName, hours.Count, (decimal)items / _hours, (decimal)paid / _hours, (decimal)paid / items, Median(ranges), Median(skew));
        }
    }

    static decimal Median(List<decimal> sorted) =>
        sorted.Count == 0 ? 0 : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2] : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;

    void Add(string item, string money, long volume) =>
        _items[(item, money)] = _items.GetValueOrDefault((item, money)) + volume;

    /// <summary>
    /// Trading of <paramref name="item"/> against <paramref name="money"/>. Null when either name is not
    /// known to the exchange data; zero when the names are known but the pair did not trade.
    /// </summary>
    public PairVolume? Volume(string item, string money, DateTime now)
    {
        if (_hours == 0 || !_idOf.TryGetValue(item, out var i) || !_idOf.TryGetValue(money, out var m)) return null;
        var perHour = Math.Round((decimal)_items.GetValueOrDefault((i, m)) / _hours, 1);
        return new PairVolume(perHour, _hours, Math.Max(0, (int)(now - _newestEnd).TotalMinutes));
    }
}
