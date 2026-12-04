using System.Globalization;
using PoeFlip.Market;

namespace PoeFlip.App;

public enum RowState { Todo, Next, Yes, No }

public sealed record SurveyRow(string Name, RowState State, string Buy, string Sell, string Margin);

/// <summary>The survey card as plain text, ready to draw.</summary>
public sealed record SurveyModel(string Title, IReadOnlyList<SurveyRow> Rows, IReadOnlyList<string> Notes)
{
    public static SurveyModel Message(string text) => new("Survey", [], [text]);

    public IEnumerable<string> ToTextLines() =>
        [Title, .. Rows.Select(r => $"{r.Name,-30} {r.State,-5} {r.Buy,7} {r.Sell,7} {r.Margin,6}"), .. Notes];
}

/// <summary>One run through a list of items: which are checked, what they said, which is next.</summary>
public sealed class SurveySession(IReadOnlyList<SurveyPick> picks, SurveySettings band)
{
    const int MaxRows = 14;
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    readonly List<(string Name, Check? Check)> _items = [.. picks.Select(p => (p.Name, (Check?)null))];

    /// <summary>The first item not checked yet; null when all are done.</summary>
    public string? Next => _items.FirstOrDefault(i => i.Check is null).Name;
    public bool Done => Next is null;

    /// <summary>Files a live look under its row; an item that was not on the list gets a row of its own.</summary>
    public void Apply(Check check)
    {
        int i = _items.FindIndex(x => string.Equals(x.Name, check.Item, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) _items[i] = (_items[i].Name, check);
        else _items.Add((check.Item, check));
    }

    public SurveyModel ToModel(string? copied)
    {
        int done = _items.Count(i => i.Check is not null);
        string title = $"Survey {done}/{_items.Count} \u00b7 {band.Min.ToString("0.#", Inv)}\u2013{band.Max.ToString("0.#", Inv)}c";
        if (_items.Count == 0) return new SurveyModel(title, [], ["Nothing in this price band trades enough right now."]);

        string next = Next ?? "";
        // While running: list order, scrolled to keep the next row in view. Finished: the flips first, best first.
        var ordered = Done
            ? _items.OrderByDescending(i => i.Check!.Yes).ThenByDescending(i => i.Check!.Yes ? i.Check.ProfitPerHour ?? 0 : i.Check.MarginPct).ToList()
            : _items;
        int first = Done ? 0 : Math.Clamp(_items.FindIndex(i => i.Name == next) - 4, 0, Math.Max(0, _items.Count - MaxRows));
        var rows = ordered.Skip(first).Take(MaxRows).Select(i => new SurveyRow(
            i.Name.Length > 24 ? i.Name[..23] + "\u2026" : i.Name,
            i.Check is { } c ? (c.Yes ? RowState.Yes : RowState.No) : i.Name == next ? RowState.Next : RowState.Todo,
            i.Check is { } b ? Price(b.Buy) : "", i.Check is { } s ? Price(s.Sell) : "",
            i.Check is { } m ? m.MarginPct.ToString("+0;-0;0", Inv) + "%" : "")).ToList();

        var notes = new List<string>();
        if (ordered.Count > first + rows.Count) notes.Add($"+{ordered.Count - first - rows.Count} more below");
        notes.Add(Done ? "All checked. Flips are on top, best first."
            : copied == next ? "Copied. Paste in Faustus, then hold Alt." : "Next: " + next);
        return new SurveyModel(title, rows, notes);
    }

    static string Price(decimal p) => p.ToString(p >= 100 ? "0" : "0.#", Inv);
}
