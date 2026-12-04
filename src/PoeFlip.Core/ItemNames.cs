namespace PoeFlip.Core;

/// <summary>Item names come from a closed list, so OCR text is snapped to the nearest known name.</summary>
public static class ItemNames
{
    /// <summary>Returns the known name closest to <paramref name="text"/>, or null if nothing is reasonably close.</summary>
    public static string? Closest(string text, IEnumerable<string> known, double maxDistanceFraction = 0.25)
    {
        var key = Normalise(text);
        if (key.Length == 0) return null;
        string? best = null;
        double bestScore = double.MaxValue;
        foreach (var name in known)
        {
            var candidate = Normalise(name);
            double score = (double)Distance(key, candidate) / Math.Max(key.Length, candidate.Length);
            if (score < bestScore) (best, bestScore) = (name, score);
        }
        return bestScore <= maxDistanceFraction ? best : null;
    }

    static string Normalise(string s) => new(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    static int Distance(string a, string b)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) prev[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (int j = 1; j <= b.Length; j++)
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }
}
