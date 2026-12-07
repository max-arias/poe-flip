using System.Net;
using System.Text.Json;

namespace PoeFlip.Market;

public enum UpdateStatus { Available, UpToDate, NoReleases, Failed }

public sealed record UpdateResult(UpdateStatus Status, string? Latest = null, string? Url = null, string? Error = null);

/// <summary>
/// Asks GitHub for the latest published release of the public repo and compares its tag with this build's
/// version. One request per call; nothing is downloaded or installed.
/// </summary>
public static class UpdateCheck
{
    public const string Repo = "max-arias/poe-flip";
    public const string ReleasesPage = "https://github.com/" + Repo + "/releases";
    const string LatestUrl = "https://api.github.com/repos/" + Repo + "/releases/latest";

    public static async Task<UpdateResult> Run(Version current, CancellationToken cancel = default)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.Add("User-Agent", "poe-flip");
            http.DefaultRequestHeaders.Add("Accept", "application/vnd.github+json");
            using var response = await http.GetAsync(LatestUrl, cancel);
            if (response.StatusCode == HttpStatusCode.NotFound) return new UpdateResult(UpdateStatus.NoReleases, Url: ReleasesPage);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancel));
            var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            var url = doc.RootElement.TryGetProperty("html_url", out var u) ? u.GetString() : ReleasesPage;
            return IsNewer(tag, current)
                ? new UpdateResult(UpdateStatus.Available, tag, url)
                : new UpdateResult(UpdateStatus.UpToDate, tag, url);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new UpdateResult(UpdateStatus.Failed, Error: e.Message);
        }
    }

    /// <summary>True when <paramref name="tag"/> (<c>v1.2.3</c> or <c>1.2.3</c>, optional suffix after a dash) is a later version.</summary>
    public static bool IsNewer(string tag, Version current) => ParseTag(tag) is { } v && v > Normalise(current);

    public static Version? ParseTag(string tag)
    {
        var t = tag.Trim().TrimStart('v', 'V');
        int dash = t.IndexOfAny(['-', '+']);
        if (dash >= 0) t = t[..dash];
        return Version.TryParse(t, out var v) && t.Contains('.') ? Normalise(v) : null;
    }

    /// <summary>1.2 and 1.2.0 compare equal.</summary>
    static Version Normalise(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));
}
