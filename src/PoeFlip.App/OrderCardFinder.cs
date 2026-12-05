using PoeFlip.Vision;

namespace PoeFlip.App;

static class OrderCardFinder
{
    /// <summary>Reads the words of a capture and picks out my order cards, leaving out what the trade lists cover.</summary>
    public static List<CardRead> Find(IWordReader words, Bitmap capture, ScreenRead read, float scale)
    {
        // A trade list spans from a little left of its "Ratio" header to the end of its stock column.
        var popups = read.Lists.Select(l => (l.AnchorX - (int)(50 * scale), l.AnchorX + (int)(215 * scale))).ToList();
        return OrderCards.Find(words.ReadWords(capture, 0, 0, capture.Width, capture.Height), popups, scale);
    }
}
