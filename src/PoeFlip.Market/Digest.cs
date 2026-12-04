using System.Text.Json;

namespace PoeFlip.Market;

/// <summary>One pair's trading in one hour, as GGG's public digest reports it. Ids are item metadata ids.</summary>
public sealed record MarketHour(string A, string B, long VolumeA, long VolumeB);

/// <summary>
/// GGG's hourly Currency Exchange digest: GET https://web.poecdn.com/api/currency-exchange/&lt;hour-unix-ts&gt;.
/// Public, no token. Only <c>volume_traded</c> is used: the ratio and stock fields are not documented.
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
            list.Add(new MarketHour(a, b, Of(a), Of(b)));
        }
        return leagues;
    }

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
