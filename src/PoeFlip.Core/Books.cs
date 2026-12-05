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

    static bool SamePrice(decimal a, decimal b) => Math.Abs(a - b) <= 0.006m + b * 0.0005m;

    /// <summary>
    /// The book without one of my own orders, which the lists show like anyone else's.
    /// <paramref name="levelItems"/> is how many items stood at my price before the removal (null: nothing at that
    /// price, so my order is no longer listed). Less than <paramref name="ownItems"/> means part of it has filled.
    /// </summary>
    public static Book WithoutOwn(Book book, OrderSide side, decimal price, decimal ownItems, out decimal? levelItems)
    {
        var levels = side == OrderSide.Buying ? book.Bids : book.Asks;
        var mine = levels.FirstOrDefault(l => !l.Aggregate && SamePrice(l.Price, price));
        levelItems = mine?.Items;
        if (mine is null) return book;
        decimal left = mine.Items - ownItems;
        var kept = new List<Level>();
        foreach (var l in levels)
        {
            if (!ReferenceEquals(l, mine)) kept.Add(l);
            else if (left >= 0.5m) kept.Add(l with { Items = left, RawStock = (long)Math.Round(l.RawStock * left / l.Items) });
        }
        return side == OrderSide.Buying ? book with { Bids = kept } : book with { Asks = kept };
    }

    /// <summary>
    /// Ties one of my order cards (wanted ⇄ offered, no item name on it) to the pair on screen: it is an order
    /// for this pair when a list line has exactly its price and its offered amount. Null otherwise.
    /// </summary>
    public static (OrderSide Side, long Items, decimal Price)? MatchCard(Book book, long wanted, long offered)
    {
        if (offered <= 0) return null;
        if (wanted <= 0)
        {
            // Only the offered amount could be read (the other is under the trade lists). Accept it as a buy
            // order when it is exactly a bid's stock and buys a whole number of items at that bid's price.
            if (offered < 50) return null;
            foreach (var l in book.Bids)
                if (!l.Aggregate && l.RawStock == offered && Math.Abs(offered / l.Price - Math.Round(offered / l.Price)) < 0.01m)
                    return (OrderSide.Buying, (long)Math.Round(offered / l.Price), l.Price);
            return null;
        }
        // Buying: I offer money for items, and my money is a bid's stock.
        decimal bid = (decimal)offered / wanted;
        if (book.Bids.Any(l => !l.Aggregate && l.RawStock == offered && SamePrice(l.Price, bid))) return (OrderSide.Buying, wanted, bid);
        // Selling: I offer items for money, and my items are an ask's stock.
        decimal ask = (decimal)wanted / offered;
        if (book.Asks.Any(l => !l.Aggregate && l.RawStock == offered && SamePrice(l.Price, ask))) return (OrderSide.Selling, offered, ask);
        return null;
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
