namespace PoeFlip.Market;

/// <summary>
/// Keeps <see cref="Current"/> filled from GGG's hourly digests: the last few complete hours, fetched in the
/// background, each hour downloaded once and kept on disk. Never blocks the caller.
/// </summary>
public sealed class MarketFeed(string cacheDir, string? league = null, int hours = 3) : IDisposable
{
    const string DigestUrl = "https://web.poecdn.com/api/currency-exchange/";
    const string NamesUrl = "https://repoe-fork.github.io/base_items.min.json";
    static readonly TimeSpan NamesMaxAge = TimeSpan.FromDays(7);
    static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30), DefaultRequestHeaders = { { "User-Agent", "poe-flip/0.1 (personal read-only tool)" } } };
    int _running;
    DateTime _lastAttempt;

    public volatile MarketData? Current;
    /// <summary>Item name -> category, filled with the market data; empty until then or if poe.ninja failed.</summary>
    public volatile IReadOnlyDictionary<string, string> CategoryOf = new Dictionary<string, string>();
    /// <summary>Why the last refresh failed, if it did.</summary>
    public volatile string? Error;

    /// <summary>Starts a refresh if a newer complete hour should exist. Returns at once.</summary>
    public void EnsureFresh(DateTime now)
    {
        if (Current is { } c && now - c.NewestEnd < TimeSpan.FromMinutes(65)) return;
        if (now - _lastAttempt < RetryAfter) return;
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        _lastAttempt = now;
        Task.Run(async () =>
        {
            try { Current = await Load(now) ?? Current; Error = null; }
            catch (Exception e) { Error = e.Message; }
            finally { Volatile.Write(ref _running, 0); }
        });
    }

    async Task<MarketData?> Load(DateTime now)
    {
        Directory.CreateDirectory(cacheDir);
        var names = Digest.ParseNames(await Names());

        long newest = new DateTimeOffset(now).ToUnixTimeSeconds() / 3600 * 3600 - 3600;   // start of the last complete hour
        var perHour = new List<Dictionary<string, List<MarketHour>>>();
        long newestGot = 0;
        // The newest digest can lag a little: look one hour further back than needed.
        for (long ts = newest; ts > newest - (hours + 1) * 3600L && perHour.Count < hours; ts -= 3600)
        {
            if (await Hour(ts) is not { } bytes) continue;
            perHour.Add(Digest.Parse(bytes));
            if (newestGot == 0) newestGot = ts;
        }
        if (perHour.Count == 0) throw new InvalidOperationException("no exchange digest available");

        foreach (var old in Directory.EnumerateFiles(cacheDir, "cx-*.json"))
            if (File.GetLastWriteTimeUtc(old) < now.AddDays(-1)) File.Delete(old);

        // Without a configured league, take the busiest one that is not permanent: the current challenge league.
        var name = league ?? perHour[0].Where(l => l.Key != "Standard" && l.Key != "Hardcore")
                                       .OrderByDescending(l => l.Value.Count).Select(l => l.Key).FirstOrDefault()
                          ?? "Standard";
        try { CategoryOf = await Categories.Load(_http, cacheDir, name, now); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or IOException) { }
        var mine = perHour.Select(h => h.GetValueOrDefault(name) ?? []).ToList();
        return new MarketData(name, mine, names, DateTimeOffset.FromUnixTimeSeconds(newestGot + 3600).UtcDateTime);
    }

    async Task<byte[]?> Hour(long ts)
    {
        var path = Path.Combine(cacheDir, $"cx-{ts}.json");
        if (File.Exists(path)) return await File.ReadAllBytesAsync(path);
        using var response = await _http.GetAsync(DigestUrl + ts);
        if (!response.IsSuccessStatusCode) return null;
        var bytes = await response.Content.ReadAsByteArrayAsync();
        await File.WriteAllBytesAsync(path, bytes);
        return bytes;
    }

    async Task<byte[]> Names()
    {
        var path = Path.Combine(cacheDir, "base_items.json");
        bool have = File.Exists(path);
        if (have && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < NamesMaxAge) return await File.ReadAllBytesAsync(path);
        try
        {
            var bytes = await _http.GetByteArrayAsync(NamesUrl);
            await File.WriteAllBytesAsync(path, bytes);
            return bytes;
        }
        catch (HttpRequestException) when (have) { return await File.ReadAllBytesAsync(path); }
    }

    public void Dispose() => _http.Dispose();
}
