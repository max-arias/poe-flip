using PoeFlip.Core;

namespace PoeFlip.Vision;

public enum ListKind { Available, Competing, Untitled }

/// <summary>One trade list as read: its title and the text of each line, top to bottom.</summary>
public sealed record ReadList(ListKind Kind, int AnchorX, int AnchorY, IReadOnlyList<(string Ratio, string Stock)> Lines);

/// <summary>Reads free text (item names) from a region. Numbers never go through this.</summary>
public interface INameReader
{
    string Read(Bitmap image, int x, int y, int width, int height);
}

/// <summary>What was read from one capture, still as text.</summary>
/// <param name="Confidence">Worst glyph match among the table numbers; 1 = every glyph matched exactly.</param>
public sealed record ScreenRead(IReadOnlyList<ReadList> Lists, string? MarketRatio, string? WantText, string? HaveText, float Confidence)
{
    /// <summary>
    /// Interprets the text. A list with no title is Available (one side empty hides the titles).
    /// <paramref name="resolveName"/> maps OCR'd name text to a known item name.
    /// </summary>
    public RawView ToRawView(Func<string, string> resolveName)
    {
        TradeList Of(params ListKind[] kinds) =>
            Lists.FirstOrDefault(l => kinds.Contains(l.Kind)) is { } l ? FaustusText.ParseList(l.Lines) : TradeList.Empty;

        Ratio? market = null;
        if (MarketRatio is { } text && !text.Contains('?'))
        {
            try { market = FaustusText.ParseRatio(text).Ratio; }
            catch (FormatException) { }
        }
        return new RawView(
            resolveName(WantText ?? ""), resolveName(HaveText ?? ""), market,
            Of(ListKind.Available, ListKind.Untitled), Of(ListKind.Competing));
    }
}

/// <summary>
/// Finds the trade lists in a capture of the Currency Exchange and reads their numbers.
/// Every list has a "Ratio  Stock" header; the "Ratio" word is the anchor and everything else
/// sits at fixed offsets from it. Offsets are for the UI scale of the fixtures.
/// </summary>
public sealed class FaustusReader
{
    // All offsets are relative to the top-left of the "Ratio" header word.
    const int FirstRow = 27;          // first line's band starts here (minus RowSlack)
    const double RowPitch = 27.6;
    const int MaxRows = 6;
    const int RowSlack = 3, RowHeight = 23;
    const int TableLeft = -30, TableRight = 200, ColumnSplit = 96;
    const int BannerHeight = 32;      // a titled list sits this much lower than an untitled one
    const int TableBright = 160, MarketBright = 130;

    readonly Template _header = LoadTemplate("hdr_ratio.png");
    readonly Template _available = LoadTemplate("banner_available.png");
    readonly Template _competing = LoadTemplate("banner_competing.png");
    readonly GlyphAtlas _tableGlyphs = LoadAtlas("glyphs_table.txt");
    readonly GlyphAtlas _marketGlyphs = LoadAtlas("glyphs_market.txt");

    public ScreenRead Read(Bitmap image, INameReader? names = null)
    {
        var anchors = TemplateMatch.FindAll(image, _header, threshold: 0.85f).OrderBy(a => a.Y).ToList();
        if (anchors.Count == 0) return new ScreenRead([], null, null, null, 0);

        float confidence = 1;
        var lists = new List<ReadList>();
        foreach (var (ax, ay, _) in anchors)
        {
            var lines = new List<(string, string)>();
            for (int k = 0; k < MaxRows; k++)
            {
                int y = ay + FirstRow + (int)Math.Round(RowPitch * k) - RowSlack;
                var ratio = ReadText(image, ax + TableLeft, y, ColumnSplit - TableLeft, RowHeight, TableBright, minChannel: false, _tableGlyphs, ref confidence);
                var stock = ReadText(image, ax + ColumnSplit, y, TableRight - ColumnSplit, RowHeight, TableBright, minChannel: false, _tableGlyphs, ref confidence);
                if (ratio.Length == 0 || stock.Length == 0 || !ratio.Contains(':')) break;
                lines.Add((ratio, stock));
            }
            lists.Add(new ReadList(TitleOf(image, ax, ay), ax, ay, lines));
        }

        var (tx, ty, _) = anchors[0];
        bool titled = lists[0].Kind != ListKind.Untitled;
        int top = ty - (titled ? BannerHeight : 0);

        float ignored = 1;
        var market = ReadText(image, tx + 30, top - 38, 120, 24, MarketBright, minChannel: true, _marketGlyphs, ref ignored);

        string? want = null, have = null;
        if (names is not null)
        {
            want = names.Read(image, tx - 292, top - 2, 214, 54);
            have = names.Read(image, tx + 306, top - 2, 194, 54);
        }
        return new ScreenRead(lists, market.Length == 0 ? null : market, want, have, confidence);
    }

    ListKind TitleOf(Bitmap image, int ax, int ay)
    {
        // The title's text box sits just above the header; allow a few pixels of play.
        int x0 = ax - 18, y0 = ay - 36, x1 = ax - 10, y1 = ay - 28;
        float a = TemplateMatch.BestIn(image, _available, x0, y0, x1, y1);
        float c = TemplateMatch.BestIn(image, _competing, x0, y0, x1, y1);
        if (MathF.Max(a, c) < 0.6f) return ListKind.Untitled;
        return a >= c ? ListKind.Available : ListKind.Competing;
    }

    /// <summary>Reads one line of bright number glyphs from a band, left to right.</summary>
    static string ReadText(Bitmap image, int x0, int y0, int width, int height, int bright, bool minChannel, GlyphAtlas atlas, ref float confidence)
    {
        var mask = new bool[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (!image.Contains(x0 + x, y0 + y)) continue;
                var (r, g, b) = image[x0 + x, y0 + y];
                mask[y * width + x] = minChannel ? Math.Min(r, Math.Min(g, b)) > bright : Math.Max(r, g) > bright;
            }

        var text = new System.Text.StringBuilder();
        int start = -1;
        for (int x = 0; x <= width; x++)
        {
            bool any = false;
            if (x < width)
                for (int y = 0; y < height && !any; y++) any = mask[y * width + x];
            if (any && start < 0) start = x;
            if (!any && start >= 0)
            {
                // Tight vertical bounds of this glyph.
                int top = height, bottom = -1;
                for (int y = 0; y < height; y++)
                    for (int gx = start; gx < x; gx++)
                        if (mask[y * width + gx]) { top = Math.Min(top, y); bottom = Math.Max(bottom, y); }
                int gw = x - start, gh = bottom - top + 1;
                var bits = new bool[gw * gh];
                for (int y = 0; y < gh; y++)
                    for (int gx = 0; gx < gw; gx++) bits[y * gw + gx] = mask[(top + y) * width + start + gx];
                var (ch, conf) = atlas.Match(bits, gw, gh);
                if (conf < 0.8f) ch = '?';
                text.Append(ch);
                confidence = MathF.Min(confidence, conf);
                start = -1;
            }
        }
        return text.ToString();
    }

    static Stream Asset(string name) =>
        typeof(FaustusReader).Assembly.GetManifestResourceStream($"PoeFlip.Vision.Assets.{name}")
        ?? throw new InvalidOperationException($"Missing embedded asset {name}");

    static Template LoadTemplate(string name)
    {
        using var s = Asset(name);
        return Template.FromBitmap(Bitmap.Load(s));
    }

    static GlyphAtlas LoadAtlas(string name)
    {
        using var r = new StreamReader(Asset(name));
        return GlyphAtlas.Parse(r);
    }
}
