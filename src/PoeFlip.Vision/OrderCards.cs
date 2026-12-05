using System.Text.RegularExpressions;

namespace PoeFlip.Vision;

/// <summary>
/// The two amounts on one of my order cards: what I want, and what I offer for it. <c>Wanted</c> is 0 for a
/// lone large number, which may be a card whose other half is hidden.
/// </summary>
public sealed record CardRead(long Wanted, long Offered, int X, int Y);

/// <summary>
/// Finds my order cards among OCR words. A card shows "wanted ⇄ offered" as two large numbers on one line;
/// it carries no item name. The trade-list popup covers part of the card area, so numbers under it are
/// left out and a half-covered card is simply not found.
/// </summary>
public static partial class OrderCards
{
    [GeneratedRegex(@"^\d{1,3}(\.\d{3})+$|^\d+$")]
    private static partial Regex Amount();

    /// <param name="popups">Horizontal extents (x0, x1) of the trade lists in the capture.</param>
    /// <param name="scale">UI scale relative to the reference.</param>
    public static List<CardRead> Find(IReadOnlyList<Word> words, IReadOnlyList<(int X0, int X1)> popups, float scale)
    {
        var numbers = words
            .Where(w => Amount().IsMatch(w.Text) && w.H >= 11 * scale && w.H <= 28 * scale)
            .Where(w => !popups.Any(p => w.X + w.W / 2 >= p.X0 && w.X + w.W / 2 <= p.X1))
            .OrderBy(w => w.X).ToList();
        var cards = new List<CardRead>();
        var used = new HashSet<Word>();
        foreach (var a in numbers)
        {
            if (used.Contains(a)) continue;
            // The nearest number to the right on the same line, at the distance the arrows between them leave.
            var b = numbers.FirstOrDefault(n => !used.Contains(n) && n.X > a.X + a.W
                && Math.Abs((n.Y + n.H / 2) - (a.Y + a.H / 2)) <= 7 * scale);
            if (b is null) continue;
            int gap = b.X - (a.X + a.W);
            if (gap < 50 * scale || gap > 135 * scale) continue;
            if (!long.TryParse(a.Text.Replace(".", ""), out var wanted) || !long.TryParse(b.Text.Replace(".", ""), out var offered)) continue;
            if (wanted <= 0 || offered <= 0) continue;
            used.Add(a); used.Add(b);
            cards.Add(new CardRead(wanted, offered, a.X, a.Y));
        }
        // Lone numbers: possibly the visible half of a card. Whether one is an order is decided against the book.
        foreach (var n in numbers)
            if (!used.Contains(n) && long.TryParse(n.Text.Replace(".", ""), out var value) && value >= 50)
                cards.Add(new CardRead(0, value, n.X, n.Y));
        return cards;
    }
}
