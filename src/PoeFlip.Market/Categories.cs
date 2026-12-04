using System.Text.Json;

namespace PoeFlip.Market;

/// <summary>
/// Item name -> category, from poe.ninja's exchange overview (one request per type, kept on disk for a day).
/// GET https://poe.ninja/poe1/api/economy/exchange/current/overview?league=&lt;league&gt;&amp;type=&lt;type&gt;
/// </summary>
public static class Categories
{
    // Types that returned items on 2026-12-04. A type poe.ninja does not know answers with an empty body.
    static readonly string[] Types = ["Currency", "Fragment", "Fossil", "Essence", "Tattoo", "Omen", "DivinationCard", "Oil",
        "Scarab", "DeliriumOrb", "Resonator", "Artifact", "Runegraft", "AllflameEmber"];
    static readonly TimeSpan MaxAge = TimeSpan.FromDays(1);

    public static async Task<IReadOnlyDictionary<string, string>> Load(HttpClient http, string cacheDir, string league, DateTime now)
    {
        var path = Path.Combine(cacheDir, "categories.json");
        if (File.Exists(path) && now - File.GetLastWriteTimeUtc(path) < MaxAge && Read(await File.ReadAllBytesAsync(path), league) is { } cached)
            return cached;

        var map = new Dictionary<string, string>();
        foreach (var type in Types)
        {
            var url = $"https://poe.ninja/poe1/api/economy/exchange/current/overview?league={Uri.EscapeDataString(league)}&type={type}";
            using var response = await http.GetAsync(url);
            if (!response.IsSuccessStatusCode) continue;
            foreach (var (name, category) in ParseOverview(await response.Content.ReadAsByteArrayAsync(), type)) map[name] = category;
        }
        if (map.Count == 0) return map;

        using var stream = File.Create(path);
        using var w = new Utf8JsonWriter(stream);
        w.WriteStartObject();
        w.WriteString("league", league);
        w.WriteStartObject("items");
        foreach (var (name, category) in map) w.WriteString(name, category);
        w.WriteEndObject();
        w.WriteEndObject();
        return map;
    }

    /// <summary>The names in one overview. The Currency type is split by poe.ninja's own category (Catalysts, ...).</summary>
    public static IEnumerable<(string Name, string Category)> ParseOverview(byte[] json, string type)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) yield break;
        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("name", out var n) || n.GetString() is not { Length: > 0 } name) continue;
            string category = type == "Currency" && item.TryGetProperty("category", out var c) && c.GetString() is { Length: > 0 } sub ? sub : type;
            yield return (name, category);
        }
    }

    static Dictionary<string, string>? Read(byte[] json, string league)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.GetProperty("league").GetString() != league) return null;
            return doc.RootElement.GetProperty("items").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "Other");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { return null; }
    }
}
