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
                    if (names.TryGetValue(id, out var name)) _idOf[name] = id;
                Add(m.A, m.B, m.VolumeA);
                Add(m.B, m.A, m.VolumeB);
            }
    }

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
