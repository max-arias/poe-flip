namespace PoeFlip.Core;

public static class Books
{
    /// <summary>Currencies an item is priced in. When both boxes hold one, the later entry is the item.</summary>
    static readonly string[] Money = ["Chaos Orb", "Divine Orb"];

    public static bool IsMoney(string name) => Array.IndexOf(Money, name) >= 0;

    /// <summary>
    /// Works out which box holds the item. Buying = I want the item and pay money; Selling = the reverse.
    /// </summary>
    public static OrderSide SideOf(string want, string have)
    {
        int w = Array.IndexOf(Money, want), h = Array.IndexOf(Money, have);
        if (w < 0 && h < 0) throw new NotSupportedException($"Neither '{want}' nor '{have}' is a paying currency.");
        if (w == h) throw new NotSupportedException("Both boxes hold the same currency.");
        // Chaos vs Divine: the Divine is the item being priced in chaos.
        bool buying = w < 0 || (h >= 0 && w > h);
        return buying ? OrderSide.Buying : OrderSide.Selling;
    }

    /// <summary>
    /// Normalises a view to price per item in the paying currency, depth in items.
    /// Available Trades are the other side (instantly fillable); Competing Trades are my side.
    /// Sellers' stock is in items; buyers' stock is in the paying currency.
    /// </summary>
    public static Book FromView(RawView view)
    {
        var side = SideOf(view.Want, view.Have);
        var buying = side == OrderSide.Buying;
        var (sellers, buyers) = buying ? (view.Available, view.Competing) : (view.Competing, view.Available);

        decimal Price(Ratio r) => buying ? r.Have / r.Want : r.Want / r.Have;

        List<Level> Levels(TradeList list, bool stockIsItems, bool ascending)
        {
            Level Make(Ratio r, long stock, bool aggregate)
            {
                var price = Price(r);
                return new Level(price, stockIsItems ? stock : stock / price, stock, aggregate);
            }
            var rows = list.Rows.Select(r => Make(r.Ratio, r.Stock, false));
            var levels = (ascending ? rows.OrderBy(l => l.Price) : rows.OrderByDescending(l => l.Price)).ToList();
            if (list.Aggregate is { } a) levels.Add(Make(a.Ratio, a.Stock, true));
            return levels;
        }

        return new Book(
            Item: buying ? view.Want : view.Have,
            Money: buying ? view.Have : view.Want,
            Asks: Levels(sellers, stockIsItems: true, ascending: true),
            Bids: Levels(buyers, stockIsItems: false, ascending: false));
    }

    /// <summary>
    /// Combines two looks at the same pair (e.g. the buying and the selling view). Each side is taken
    /// from <paramref name="newer"/> when it has that side, otherwise from <paramref name="older"/>.
    /// </summary>
    public static Book Merge(Book older, Book newer)
    {
        if (older.Item != newer.Item || older.Money != newer.Money)
            throw new ArgumentException("Books are for different pairs.");
        return newer with
        {
            Asks = newer.Asks.Count > 0 ? newer.Asks : older.Asks,
            Bids = newer.Bids.Count > 0 ? newer.Bids : older.Bids,
        };
    }
}
