using System.Text.Json;
using PoeFlip.Core;

namespace PoeFlip.Tests;

/// <summary>Access to fixtures/ and the hand-transcribed ground truth in expected.json.</summary>
static class Fixtures
{
    public static readonly string Dir = FindDir();
    static readonly JsonDocument Expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(Dir, "expected.json")));

    /// <summary>Names the resolver may choose from: the fixtures' items plus near misses.</summary>
    public static readonly string[] KnownNames =
    [
        "Chaos Orb", "Divine Orb", "Exalted Orb", "Tainted Exalted Orb", "Tainted Chaos Orb", "Orb of Scouring",
        "Tattoo of the Hinekora Warrior", "Tattoo of the Hinekora Deathwarden", "Tattoo of the Hinekora Storyteller",
        "Tattoo of the Arohongui Warmonger", "Tattoo of the Arohongui Scout", "Tattoo of the Arohongui Warrior",
        "Tattoo of the Tukohama Warmonger", "Allflame Ember of the Gilded", "Allflame Ember of the Ethereal",
    ];

    public static string Png(string prefix) => Directory.GetFiles(Dir, prefix + "_*.png").Single();

    public static JsonElement Entry(string prefix) =>
        Expected.RootElement.EnumerateObject().Single(p => p.Name.StartsWith(prefix + "_")).Value;

    public static RawView View(string prefix)
    {
        var e = Entry(prefix);
        var mr = e.GetProperty("market_ratio");
        return new RawView(
            e.GetProperty("want").GetString()!, e.GetProperty("have").GetString()!,
            mr.ValueKind == JsonValueKind.Array ? RatioOf(mr) : null,
            ListOf(e.GetProperty("available")), ListOf(e.GetProperty("competing")));
    }

    static Ratio RatioOf(JsonElement a) => new(a[0].GetDecimal(), a[1].GetDecimal());

    static TradeList ListOf(JsonElement list)
    {
        var rows = new List<TradeRow>();
        AggregateRow? aggregate = null;
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Array)
                rows.Add(new TradeRow(new Ratio(item[0].GetDecimal(), item[1].GetDecimal()), item[2].GetInt64()));
            else
                aggregate = new AggregateRow(item.GetProperty("agg").GetString()![0], RatioOf(item.GetProperty("ratio")), item.GetProperty("stock").GetInt64());
        }
        return new TradeList(rows, aggregate);
    }

    public static void AssertSame(RawView expected, RawView actual)
    {
        Assert.Equal(expected.Want, actual.Want);
        Assert.Equal(expected.Have, actual.Have);
        Assert.Equal(expected.MarketRatio, actual.MarketRatio);
        AssertSame(expected.Available, actual.Available);
        AssertSame(expected.Competing, actual.Competing);
    }

    static void AssertSame(TradeList expected, TradeList actual)
    {
        Assert.Equal(expected.Rows, actual.Rows);
        Assert.Equal(expected.Aggregate, actual.Aggregate);
    }

    static string FindDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "fixtures", "expected.json")))
                return Path.Combine(d.FullName, "fixtures");
        throw new DirectoryNotFoundException("fixtures/expected.json not found above the test binaries.");
    }
}
