using System.Text.Json;

namespace PoeFlip.Market;

/// <summary>One live look at a pair, with what the hourly data said about it at the time.</summary>
public sealed record SurveyEntry(DateTime At, string Item, string Money, string Category, decimal Buy, decimal Sell, decimal MarginPct,
    string Verdict, decimal? ItemsPerHour, decimal? RangePct, decimal? Imbalance, decimal? ProfitPerHour);

/// <summary>Every Alt check, appended as one JSON line and never trimmed: the data later rankings learn from.</summary>
public sealed class SurveyLog(string path)
{
    readonly Lock _lock = new();
    Dictionary<string, DateTime>? _last;

    public void Append(SurveyEntry e)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("at", e.At); w.WriteString("item", e.Item); w.WriteString("money", e.Money); w.WriteString("category", e.Category);
            w.WriteNumber("buy", e.Buy); w.WriteNumber("sell", e.Sell); w.WriteNumber("margin", e.MarginPct); w.WriteString("verdict", e.Verdict);
            void Opt(string name, decimal? v) { if (v is { } x) w.WriteNumber(name, x); else w.WriteNull(name); }
            Opt("itemsPerHour", e.ItemsPerHour); Opt("rangePct", e.RangePct); Opt("imbalance", e.Imbalance); Opt("profitPerHour", e.ProfitPerHour);
            w.WriteEndObject();
        }
        lock (_lock)
        {
            Load()[e.Item] = e.At;
            try { File.AppendAllText(path, System.Text.Encoding.UTF8.GetString(buffer.ToArray()) + "\n"); } catch (IOException) { }
        }
    }

    /// <summary>When the item was last checked, if ever.</summary>
    public DateTime? LastChecked(string item)
    {
        lock (_lock) return Load().TryGetValue(item, out var at) ? at : null;
    }

    Dictionary<string, DateTime> Load()
    {
        if (_last is not null) return _last;
        _last = [];
        try
        {
            if (File.Exists(path))
                foreach (var line in File.ReadLines(path))
                {
                    if (line.Length == 0) continue;
                    using var doc = JsonDocument.Parse(line);
                    _last[doc.RootElement.GetProperty("item").GetString()!] = doc.RootElement.GetProperty("at").GetDateTime();
                }
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { }
        return _last;
    }
}
