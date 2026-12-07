using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PoeFlip.Market;

/// <summary>
/// The settings a user can change, kept in <c>settings.json</c> in the data folder. Keys this class does not
/// know are left alone when it saves. A missing or bad value falls back to its default.
/// </summary>
public sealed record AppSettings
{
    /// <summary>Paying currency to commit to one buy order.</summary>
    public decimal Budget { get; init; } = 500m;
    public decimal SurveyMin { get; init; } = 10m;
    public decimal SurveyMax { get; init; } = 100m;
    public int SurveyCount { get; init; } = 25;
    /// <summary>Blank: the busiest non-permanent league.</summary>
    public string? League { get; init; }
    /// <summary>Wait between the Alt press and the capture.</summary>
    public uint DelayMs { get; init; } = 1000;

    public const string FileName = "settings.json";

    public static AppSettings Load(string dataDir)
    {
        var s = new AppSettings();
        JsonObject? root;
        try
        {
            var path = Path.Combine(dataDir, FileName);
            if (!File.Exists(path)) return s;
            root = JsonNode.Parse(File.ReadAllBytes(path)) as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return s; }
        if (root is null) return s;

        decimal? Dec(string key) => Read(root, key, n => n.GetValue<decimal>());
        if (Dec("budget") is > 0 and var budget) s = s with { Budget = budget };
        if (Dec("surveyMin") is >= 0 and var min) s = s with { SurveyMin = min };
        if (Dec("surveyMax") is > 0 and var max) s = s with { SurveyMax = max };
        if (Read(root, "surveyCount", n => n.GetValue<int>()) is > 0 and var count) s = s with { SurveyCount = count };
        if (Read(root, "delayMs", n => n.GetValue<uint>()) is { } delay) s = s with { DelayMs = delay };
        if (Read(root, "league", n => n.GetValue<string>()) is { } league && league.Trim().Length > 0) s = s with { League = league.Trim() };
        if (s.SurveyMin >= s.SurveyMax) s = s with { SurveyMin = new AppSettings().SurveyMin, SurveyMax = new AppSettings().SurveyMax };
        return s;
    }

    static T? Read<T>(JsonObject root, string key, Func<JsonNode, T> get) where T : struct
    {
        try { return root[key] is { } n ? get(n) : null; }
        catch (Exception e) when (e is InvalidOperationException or FormatException or OverflowException) { return null; }
    }

    static string? Read(JsonObject root, string key, Func<JsonNode, string> get)
    {
        try { return root[key] is { } n ? get(n) : null; }
        catch (Exception e) when (e is InvalidOperationException or FormatException) { return null; }
    }

    /// <summary>Writes these values into <c>settings.json</c>, keeping any other keys in it.</summary>
    public void Save(string dataDir)
    {
        Directory.CreateDirectory(dataDir);
        var path = Path.Combine(dataDir, FileName);
        JsonObject root;
        try { root = File.Exists(path) ? JsonNode.Parse(File.ReadAllBytes(path)) as JsonObject ?? [] : []; }
        catch (JsonException) { root = []; }
        root["budget"] = Budget;
        root["surveyMin"] = SurveyMin;
        root["surveyMax"] = SurveyMax;
        root["surveyCount"] = SurveyCount;
        root["delayMs"] = DelayMs;
        if (string.IsNullOrWhiteSpace(League)) root.Remove("league"); else root["league"] = League.Trim();
        File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// The values typed into the settings window, checked. Returns null and a reason when one is wrong.
    /// </summary>
    public static AppSettings? Parse(string budget, string surveyMin, string surveyMax, string surveyCount, string league, string delayMs, out string? error)
    {
        var inv = CultureInfo.InvariantCulture;
        var num = NumberStyles.Number;
        error = null;
        if (!decimal.TryParse(budget, num, inv, out var b) || b <= 0) { error = "Budget must be a number above 0."; return null; }
        if (!decimal.TryParse(surveyMin, num, inv, out var min) || min < 0) { error = "Survey min must be a number, 0 or more."; return null; }
        if (!decimal.TryParse(surveyMax, num, inv, out var max) || max <= min) { error = "Survey max must be a number above survey min."; return null; }
        if (!int.TryParse(surveyCount, inv, out var count) || count is < 1 or > 200) { error = "Survey count must be a whole number from 1 to 200."; return null; }
        if (!uint.TryParse(delayMs, inv, out var delay) || delay > 10_000) { error = "Capture delay must be a whole number of ms, at most 10000."; return null; }
        return new AppSettings
        {
            Budget = b, SurveyMin = min, SurveyMax = max, SurveyCount = count, DelayMs = delay,
            League = string.IsNullOrWhiteSpace(league) ? null : league.Trim(),
        };
    }
}
