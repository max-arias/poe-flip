using System.Globalization;

namespace PoeFlip.Core;

/// <summary>
/// Parses the text of the Faustus window column by column. The same character means different
/// things per column: in ratios '.' is a decimal point ("27.50"), in stock it separates thousands ("3.000").
/// </summary>
public static class FaustusText
{
    public static decimal ParseRatioNumber(string text) =>
        decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);

    public static long ParseStock(string text)
    {
        var digits = text.Replace(".", "");
        if (digits.Length == 0 || !digits.All(char.IsAsciiDigit)) throw new FormatException($"Not a stock value: '{text}'");
        return long.Parse(digits, CultureInfo.InvariantCulture);
    }

    /// <summary>Parses "1:67.50", "< 1 : 71" etc. Returns the aggregate marker if the line starts with one.</summary>
    public static (Ratio Ratio, char? Marker) ParseRatio(string text)
    {
        var s = text.Replace(" ", "");
        char? marker = null;
        if (s.Length > 0 && s[0] is '<' or '>')
        {
            marker = s[0];
            s = s[1..];
        }
        var parts = s.Split(':');
        if (parts.Length != 2) throw new FormatException($"Not a ratio: '{text}'");
        return (new Ratio(ParseRatioNumber(parts[0]), ParseRatioNumber(parts[1])), marker);
    }

    /// <summary>Builds a list from (ratio text, stock text) lines in screen order.</summary>
    public static TradeList ParseList(IEnumerable<(string Ratio, string Stock)> lines)
    {
        var rows = new List<TradeRow>();
        AggregateRow? aggregate = null;
        foreach (var (ratioText, stockText) in lines)
        {
            if (aggregate is not null) throw new FormatException("Line found after the aggregate line.");
            var (ratio, marker) = ParseRatio(ratioText);
            var stock = ParseStock(stockText);
            if (marker is { } m) aggregate = new AggregateRow(m, ratio, stock);
            else rows.Add(new TradeRow(ratio, stock));
        }
        return new TradeList(rows, aggregate);
    }
}
