using System.Text.Json;

namespace PoeFlip.Market;

/// <summary>One pair's trading in one hour, as GGG's public digest reports it. Ids are item metadata ids.</summary>
/// <param name="Low">Lowest traded price of one A, in B, from the hour's lowest/highest ratio; null if absent.</param>
/// <param name="High">Highest traded price of one A, in B.</param>
/// <param name="StockA">Amount of A on offer in this market (mean of the hour's lowest and highest stock); 0 if absent.</param>
public sealed record MarketHour(string A, string B, long VolumeA, long VolumeB, decimal? Low = null, decimal? High = null, decimal StockA = 0, decimal StockB = 0);

/// <summary>
/// GGG's hourly Currency Exchange digest: GET https://web.poecdn.com/api/currency-exchange/&lt;hour-unix-ts&gt;.
/// Public, no token. The fields are not documented. <c>volume_traded</c> is taken at face value; the lowest/highest
/// ratio pair is read as the hour's traded price range (it matched a live book), and only as a rough guide.
/// </summary>
public static class Digest
{
    public const string Chaos = "Metadata/Items/Currency/CurrencyRerollRare";
    public const string Divine = "Metadata/Items/Currency/CurrencyModValues";

    /// <summary>The markets of each league in one digest.</summary>
    public static Dictionary<string, List<MarketHour>> Parse(ReadOnlySpan<byte> json)
    {
        var leagues = new Dictionary<string, List<MarketHour>>();
        var reader = new Utf8JsonReader(json);
        using var doc = JsonDocument.ParseValue(ref reader);
        foreach (var m in doc.RootElement.GetProperty("markets").EnumerateArray())
        {
            var pair = m.GetProperty("market_pair");
            string a = pair[0].GetString()!, b = pair[1].GetString()!;
            var volume = m.GetProperty("volume_traded");
            long Of(string id) => volume.TryGetProperty(id, out var v) ? v.GetInt64() : 0;
            var league = m.GetProperty("league").GetString()!;
            if (!leagues.TryGetValue(league, out var list)) leagues[league] = list = [];
            decimal? p1 = PriceOf(m, "lowest_ratio", a, b), p2 = PriceOf(m, "highest_ratio", a, b);
            bool both = p1 is not null && p2 is not null;
            list.Add(new MarketHour(a, b, Of(a), Of(b), both ? Math.Min(p1!.Value, p2!.Value) : null, both ? Math.Max(p1!.Value, p2!.Value) : null,
                Stock(m, a), Stock(m, b)));
        }
        return leagues;
    }

    /// <summary>Mean of lowest_stock and highest_stock for one side. Undocumented; read as the amount on offer.</summary>
    static decimal Stock(JsonElement market, string id)
    {
        decimal sum = 0;
        foreach (var field in (string[])["lowest_stock", "highest_stock"])
            if (market.TryGetProperty(field, out var s) && s.ValueKind == JsonValueKind.Object && s.TryGetProperty(id, out var v) && v.TryGetDecimal(out var d))
                sum += d;
        return sum / 2;
    }

    /// <summary>A ratio object {a: x, b: y} means x of A trade for y of B: one A costs y / x of B.</summary>
    static decimal? PriceOf(JsonElement market, string field, string a, string b) =>
        market.TryGetProperty(field, out var r) && r.ValueKind == JsonValueKind.Object
        && r.TryGetProperty(a, out var x) && r.TryGetProperty(b, out var y)
        && x.TryGetDecimal(out var dx) && y.TryGetDecimal(out var dy) && dx > 0 && dy > 0
            ? dy / dx : null;

    /// <summary>Display name of every item id, from the RePoE base-items export (id -> { "name": ... }).</summary>
    public static Dictionary<string, string> ParseNames(ReadOnlySpan<byte> json)
    {
        var names = new Dictionary<string, string>();
        var reader = new Utf8JsonReader(json);
        using var doc = JsonDocument.ParseValue(ref reader);
        foreach (var item in doc.RootElement.EnumerateObject())
            if (item.Value.TryGetProperty("name", out var n) && n.GetString() is { Length: > 0 } name)
                names[item.Name] = name;
        return names;
    }
}
