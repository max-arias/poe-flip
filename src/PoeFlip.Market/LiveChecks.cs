using System.Text.Json;

namespace PoeFlip.Market;

/// <summary>Remembers the last Alt check of each pair, in a small JSON file. Safe to call from any thread.</summary>
public sealed class LiveChecks(string path)
{
    static readonly TimeSpan Keep = TimeSpan.FromHours(6);
    readonly Lock _lock = new();
    Dictionary<(string Item, string Money), LiveCheck>? _checks;

    public LiveCheck? Get(string item, string money)
    {
        lock (_lock) return Load().GetValueOrDefault((item, money));
    }

    public void Record(string item, string money, bool yes, decimal marginPct, DateTime at)
    {
        lock (_lock)
        {
            var checks = Load();
            checks[(item, money)] = new LiveCheck(yes, marginPct, at);
            foreach (var old in checks.Where(c => at - c.Value.At > Keep).Select(c => c.Key).ToList()) checks.Remove(old);
            try
            {
                using var stream = File.Create(path);
                using var w = new Utf8JsonWriter(stream);
                w.WriteStartArray();
                foreach (var ((i, m), c) in checks)
                {
                    w.WriteStartObject();
                    w.WriteString("item", i); w.WriteString("money", m);
                    w.WriteBoolean("yes", c.Yes); w.WriteNumber("margin", c.MarginPct); w.WriteString("at", c.At);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            catch (IOException) { }   // the memory copy still serves this run
        }
    }

    Dictionary<(string, string), LiveCheck> Load()
    {
        if (_checks is not null) return _checks;
        _checks = [];
        try
        {
            if (!File.Exists(path)) return _checks;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            foreach (var e in doc.RootElement.EnumerateArray())
                _checks[(e.GetProperty("item").GetString()!, e.GetProperty("money").GetString()!)] =
                    new LiveCheck(e.GetProperty("yes").GetBoolean(), e.GetProperty("margin").GetDecimal(), e.GetProperty("at").GetDateTime());
        }
        catch (Exception e) when (e is IOException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { _checks.Clear(); }
        return _checks;
    }
}
