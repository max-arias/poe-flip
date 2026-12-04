namespace PoeFlip.Core;

/// <summary>A ratio exactly as Faustus prints it: <c>I Want : I Have</c>, in the order of the two boxes.</summary>
public readonly record struct Ratio(decimal Want, decimal Have);

/// <summary>One order line. Stock is counted in whatever that order's owner is giving.</summary>
public sealed record TradeRow(Ratio Ratio, long Stock);

/// <summary>The last line of a list: every order worse than the line above it, summed. Marker is '&lt;' or '&gt;'.</summary>
public sealed record AggregateRow(char Marker, Ratio Ratio, long Stock);

public sealed record TradeList(IReadOnlyList<TradeRow> Rows, AggregateRow? Aggregate)
{
    public static readonly TradeList Empty = new([], null);
    public bool IsEmpty => Rows.Count == 0 && Aggregate is null;
}

public enum OrderSide { Buying, Selling }

/// <summary>One of my own orders, as shown on its card under the exchange.</summary>
public sealed record OrderCard(OrderSide Side, long Filled, long LeftAmount, long RightAmount, Ratio YourRatio, Ratio? CheapestCompeting);

/// <summary>Everything read from one look at the Faustus window, before any interpretation.</summary>
public sealed record RawView(
    string Want,
    string Have,
    Ratio? MarketRatio,
    TradeList Available,
    TradeList Competing,
    long? WantAmount = null,
    OrderCard? Card = null);

/// <summary>A price level normalised to price per item in the paying currency, with depth in items.</summary>
/// <param name="Price">Paying currency per one item.</param>
/// <param name="Items">Depth in items (buyers' currency stock divided by their price).</param>
/// <param name="RawStock">Stock as printed.</param>
/// <param name="Aggregate">True for the summed "everything worse" line; Price is then only a bound.</param>
public sealed record Level(decimal Price, decimal Items, long RawStock, bool Aggregate);

/// <summary>Order book for one item against one paying currency. Asks ascending, bids descending, aggregates last.</summary>
public sealed record Book(string Item, string Money, IReadOnlyList<Level> Asks, IReadOnlyList<Level> Bids);
