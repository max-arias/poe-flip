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

/// <summary>A word found by OCR, with its box in image pixels.</summary>
public sealed record Word(string Text, int X, int Y, int W, int H);

/// <summary>Reads free text with word positions. Used for the order cards, whose numbers check each other.</summary>
public interface IWordReader
{
    IReadOnlyList<Word> ReadWords(Bitmap image, int x, int y, int width, int height);
}

/// <summary>What was read from one capture, still as text.</summary>
/// <param name="Confidence">Worst glyph score among the table numbers. 1 = exact at the reference scale; correct reads at other scales score about 0.6 and up.</param>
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
/// Every list has a "Ratio  Stock" header; the "Ratio" word is the anchor. The game UI scales with
/// the window size, so everything is expressed at the reference scale (that of the fixtures) and
/// multiplied by the capture's scale, which <see cref="FindScale"/> measures.
/// </summary>
public sealed partial class FaustusReader
{
    [System.Text.RegularExpressions.GeneratedRegex(@"^[<>]?\d+(\.\d\d)?:\d+(\.\d\d)?$")]
    private static partial System.Text.RegularExpressions.Regex RatioText();
    [System.Text.RegularExpressions.GeneratedRegex(@"^[1-9]\d{0,2}(\.\d{3})*$")]
    private static partial System.Text.RegularExpressions.Regex StockText();

    // Reference-scale geometry, relative to the top-left of the "Ratio" header word.
    const int MaxRows = 6;
    const float TableLeft = -30, TableRight = 200, RowsTop = 20, RowsDepth = 185;
    const float BannerHeight = 32;    // a titled list sits this much lower than an untitled one
    const int TableBright = 160, MarketBright = 150;
    const float MinGlyphScore = 0.5f, HeaderMatch = 0.8f;

    readonly Bitmap _headerSource = LoadBitmap("hdr_ratio.png");
    readonly Bitmap _availableSource = LoadBitmap("banner_available.png");
    readonly Bitmap _competingSource = LoadBitmap("banner_competing.png");
    readonly GlyphAtlas _tableGlyphs = LoadAtlas("glyphs_table.txt");
    readonly GlyphAtlas _marketGlyphs = LoadAtlas("glyphs_market.txt");
    readonly Dictionary<int, (Template Header, Template Available, Template Competing)> _templates = [];

    /// <summary>
    /// Measures the UI scale of a capture from the list header. With a <paramref name="hint"/> only
    /// scales within <paramref name="tolerance"/> of it are tried; without one the whole plausible range is swept (slower).
    /// Returns null when no list header is on screen.
    /// </summary>
    public float? FindScale(Bitmap image, float? hint = null, float tolerance = 0.06f)
    {
        const int Factor = 3;
        var small = TemplateMatch.Shrink(image.Gray, image.Width, image.Height, Factor, out int sw, out int sh);
        // The header still matches when the scale is off by about 2.5%, so 4% steps cannot miss it.
        var (from, to, step) = hint is { } h ? (h - tolerance, h + tolerance, 0.03f) : (0.6f, 1.8f, 0.03f);

        // Coarse: every scale on a third-size image.
        var coarse = new List<(float Scale, int X, int Y, float Score)>();
        for (float s = from; s <= to + 1e-4f; s += step)
        {
            var t = Template.FromBitmap(_headerSource, s / Factor);
            if (t.Width > sw || t.Height > sh) continue;
            var (x, y, score) = TemplateMatch.BestIn(small, sw, sh, t, 0, 0, sw, sh);
            coarse.Add((s, x, y, score));
        }

        // Fine: the best few, at full resolution around where they matched.
        (float Scale, float Score) best = (0, -1);
        foreach (var c in coarse.OrderByDescending(c => c.Score).Take(4))
            for (int i = -8; i <= 8; i++)
            {
                float s = MathF.Round((c.Scale + i * 0.005f) * 200) / 200;     // multiples of 0.005, so 1.0 is exact
                var t = Template.FromBitmap(_headerSource, s);
                int cx = c.X * Factor, cy = c.Y * Factor;
                var score = TemplateMatch.BestIn(image.Gray, image.Width, image.Height, t, cx - 6, cy - 6, cx + 6, cy + 6).Score;
                if (score > best.Score) best = (s, score);
            }
        return best.Score >= HeaderMatch ? best.Scale : null;
    }

    /// <summary>Reads a capture whose UI is <paramref name="scale"/> times the reference size.</summary>
    public ScreenRead Read(Bitmap image, float scale = 1f, INameReader? names = null)
    {
        var templates = TemplatesFor(scale);
        var anchors = TemplateMatch.FindAll(image, templates.Header, HeaderMatch).OrderBy(a => a.Y).ToList();
        if (anchors.Count == 0) return new ScreenRead([], null, null, null, 0);
        int S(float reference) => (int)MathF.Round(reference * scale);

        float confidence = 1;
        var lists = new List<ReadList>();
        foreach (var (ax, ay, _) in anchors)
        {
            var lines = new List<(string, string)>();
            int x0 = ax + S(TableLeft), width = S(TableRight - TableLeft), y0 = ay + S(RowsTop);
            var mask = Mask(image, x0, y0, width, S(RowsDepth), TableBright);
            foreach (var (top, bottom) in TextRows(mask, width, scale))
            {
                var line = Glyphs(mask, width, top, bottom, scale);
                if (line is null) break;                           // no colon: not a ratio line
                var glyphs = line.Value.Glyphs;
                var chars = new char[glyphs.Count];
                for (int i = 0; i < glyphs.Count; i++)
                {
                    var g = glyphs[i];
                    var (ch, score) = _tableGlyphs.Match(g.Bits, g.W, g.H, g.Top - line.Value.Baseline, scale);
                    confidence = MathF.Min(confidence, score);
                    chars[i] = score < MinGlyphScore ? '?' : ch;
                }
                // Ratio and stock normally sit far apart, so the split is the widest gap that leaves a
                // well-formed ratio and stock. In a squeezed line ("173.17" "3.089.645" almost touching)
                // no gap stands out; then the split whose ratio is closest to the line above wins, since
                // a list is sorted by ratio.
                var splits = new List<(int Index, int Gap)>();
                int fallback = -1, fallbackGap = int.MinValue;
                for (int i = line.Value.Colon + 2; i < glyphs.Count; i++)
                {
                    int gap = glyphs[i].X - (glyphs[i - 1].X + glyphs[i - 1].W);
                    if (gap > fallbackGap) (fallback, fallbackGap) = (i, gap);
                    if (RatioText().IsMatch(chars.AsSpan(0, i)) && StockText().IsMatch(chars.AsSpan(i))) splits.Add((i, gap));
                }
                splits.Sort((p, q) => q.Gap.CompareTo(p.Gap));
                int firstStock = splits.Count > 0 ? splits[0].Index : fallback;
                bool clear = splits.Count < 2 || (splits[0].Gap >= 6 * scale && splits[0].Gap >= 1.5f * splits[1].Gap);
                if (!clear && lines.Count > 0)
                {
                    double previous = Price(lines[^1].Item1);
                    firstStock = splits.MinBy(c => Math.Abs(Math.Log(Price(new string(chars, 0, c.Index)) / previous))).Index;
                }
                if (firstStock < 0) break;
                string ratio = new(chars, 0, firstStock), stock = new(chars, firstStock, chars.Length - firstStock);
                lines.Add((ratio, stock));
            }
            lists.Add(new ReadList(TitleOf(image, ax, ay, templates, scale), ax, ay, lines));
        }

        var (tx, ty, _) = anchors[0];
        int listTop = ty - (lists[0].Kind != ListKind.Untitled ? S(BannerHeight) : 0);

        string? market = null;
        {
            int mx = tx + S(30), mw = S(120), my = listTop - S(38), mh = S(24);
            var mask = Mask(image, mx, my, mw, mh, MarketBright);
            if (Glyphs(mask, mw, 0, mh - 1, scale) is { } line)
            {
                var text = new System.Text.StringBuilder();
                foreach (var g in line.Glyphs)
                {
                    var (ch, score) = _marketGlyphs.Match(g.Bits, g.W, g.H, g.Top - line.Baseline, scale);
                    text.Append(score < MinGlyphScore ? '?' : ch);
                }
                market = text.ToString();
            }
        }

        string? want = null, have = null;
        if (names is not null)
        {
            want = names.Read(image, tx - S(292), listTop - S(2), S(214), S(54));
            have = names.Read(image, tx + S(306), listTop - S(2), S(194), S(54));
        }
        return new ScreenRead(lists, market, want, have, confidence);
    }

    (Template Header, Template Available, Template Competing) TemplatesFor(float scale)
    {
        int key = (int)MathF.Round(scale * 1000);
        if (!_templates.TryGetValue(key, out var t))
            _templates[key] = t = (Template.FromBitmap(_headerSource, scale), Template.FromBitmap(_availableSource, scale), Template.FromBitmap(_competingSource, scale));
        return t;
    }

    static ListKind TitleOf(Bitmap image, int ax, int ay, (Template Header, Template Available, Template Competing) t, float scale)
    {
        // The title's text box starts 14 left of and 32 above the header (reference scale); allow some play.
        int x = ax - (int)MathF.Round(14 * scale), y = ay - (int)MathF.Round(32 * scale);
        float a = TemplateMatch.BestIn(image, t.Available, x - 4, y - 4, x + 4, y + 4);
        float c = TemplateMatch.BestIn(image, t.Competing, x - 4, y - 4, x + 4, y + 4);
        if (MathF.Max(a, c) < 0.6f) return ListKind.Untitled;
        return a >= c ? ListKind.Available : ListKind.Competing;
    }

    /// <summary>Bright-text mask of a region (pixels outside the image are off).</summary>
    static bool[] Mask(Bitmap image, int x0, int y0, int width, int height, int bright)
    {
        var mask = new bool[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                if (!image.Contains(x0 + x, y0 + y)) continue;
                var (r, g, _) = image[x0 + x, y0 + y];
                mask[y * width + x] = Math.Max(r, g) > bright;
            }
        return mask;
    }

    /// <summary>Vertical extents of the text lines in a mask: runs of rows with bright pixels, stopping at the first large gap.</summary>
    static List<(int Top, int Bottom)> TextRows(bool[] mask, int width, float scale)
    {
        int height = mask.Length / width;
        var runs = new List<(int Top, int Bottom)>();
        int start = -1;
        for (int y = 0; y <= height; y++)
        {
            bool any = y < height && Array.IndexOf(mask, true, y * width, width) >= 0;
            if (any && start < 0) start = y;
            if (!any && start >= 0)
            {
                if (runs.Count > 0 && start - runs[^1].Bottom < 4) runs[^1] = (runs[^1].Top, y - 1);   // same line, split by a thin gap
                else runs.Add((start, y - 1));
                start = -1;
            }
        }
        var rows = new List<(int, int)>();
        foreach (var run in runs)
        {
            if (run.Bottom - run.Top < 8 * scale) continue;
            if (rows.Count > 0 && run.Top - rows[^1].Item2 > 24 * scale) break;
            rows.Add(run);
            if (rows.Count == MaxRows) break;
        }
        return rows;
    }

    /// <summary>The varying number of a ratio text ("1:173.17" or "50:1"), for comparing neighbouring lines.</summary>
    static double Price(string ratioText)
    {
        var parts = ratioText.TrimStart('<', '>').Split(':');
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (parts.Length != 2 || !double.TryParse(parts[0], culture, out var a) || !double.TryParse(parts[1], culture, out var b)) return 1;   // unreadable line above
        return Math.Max(a, 1e-9) / Math.Max(b, 1e-9);
    }

    readonly record struct Glyph(int X, int Top, int W, int H, bool[] Bits);

    /// <summary>
    /// Splits one text line into glyphs, left to right. The baseline is the bottom of the colon
    /// (a narrow glyph with a gap in the middle); a line without one is not a ratio and gives null.
    /// </summary>
    static (List<Glyph> Glyphs, int Baseline, int Colon)? Glyphs(bool[] mask, int width, int top, int bottom, float scale)
    {
        var glyphs = new List<Glyph>();
        int baseline = int.MinValue, start = -1, colon = -1;
        for (int x = 0; x <= width; x++)
        {
            bool any = false;
            if (x < width)
                for (int y = top; y <= bottom && !any; y++) any = mask[y * width + x];
            if (any && start < 0) start = x;
            if (any || start < 0) continue;

            // Condensed text can make neighbours share pixel columns without touching (a decimal point under
            // a digit's tail), so a column run is split further into its connected parts.
            foreach (var g in SplitRun(mask, width, start, x, top, bottom, scale))
            {
                bool hasGap = false;
                for (int y = 0; y < g.H && !hasGap; y++) hasGap = Array.IndexOf(g.Bits, true, y * g.W, g.W) < 0;
                if (baseline == int.MinValue && hasGap && g.W <= 4 * scale && g.H >= 6 * scale) (baseline, colon) = (g.Top + g.H - 1, glyphs.Count);
                glyphs.Add(g);
            }
            start = -1;
        }
        return baseline == int.MinValue ? null : (glyphs, baseline, colon);
    }

    /// <summary>
    /// Glyphs inside one run of columns [x0, x1). Usually one. Each tall connected part is a glyph of its own,
    /// each dot-sized part too, and other fragments join the nearest tall part. With no tall part
    /// (a colon, a lone point) the run stays whole.
    /// </summary>
    static List<Glyph> SplitRun(bool[] mask, int width, int x0, int x1, int top, int bottom, float scale)
    {
        int w = x1 - x0, h = bottom - top + 1;
        var label = new int[w * h];
        var parts = new List<(int MinX, int MaxX, int MinY, int MaxY)>();
        var stack = new Stack<(int X, int Y)>();
        for (int sy = 0; sy < h; sy++)
            for (int sx = 0; sx < w; sx++)
            {
                if (label[sy * w + sx] != 0 || !mask[(top + sy) * width + x0 + sx]) continue;
                int id = parts.Count + 1;
                var box = (MinX: sx, MaxX: sx, MinY: sy, MaxY: sy);
                label[sy * w + sx] = id;
                stack.Push((sx, sy));
                while (stack.Count > 0)
                {
                    var (cx, cy) = stack.Pop();
                    box = (Math.Min(box.MinX, cx), Math.Max(box.MaxX, cx), Math.Min(box.MinY, cy), Math.Max(box.MaxY, cy));
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = cx + dx, ny = cy + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h || label[ny * w + nx] != 0 || !mask[(top + ny) * width + x0 + nx]) continue;
                            label[ny * w + nx] = id;
                            stack.Push((nx, ny));
                        }
                }
                parts.Add(box);
            }

        bool Tall(int i) => parts[i].MaxY - parts[i].MinY + 1 >= 8 * scale;
        bool Dot(int i) => parts[i].MaxX - parts[i].MinX + 1 <= 4.5f * scale && parts[i].MaxY - parts[i].MinY + 1 <= 4.5f * scale;
        float Centre(int i) => (parts[i].MinX + parts[i].MaxX) / 2f;

        // owner[i] = the glyph (by part index) that part i belongs to
        var owner = new int[parts.Count];
        var tall = Enumerable.Range(0, parts.Count).Where(Tall).ToList();
        for (int i = 0; i < parts.Count; i++)
            owner[i] = tall.Count == 0 ? 0
                     : Tall(i) || Dot(i) ? i
                     : tall.MinBy(t => MathF.Abs(Centre(t) - Centre(i)));

        var glyphs = new List<Glyph>();
        foreach (int id in owner.Distinct().OrderBy(o => owner.Select((own, i) => own == o ? Centre(i) : float.NaN).Where(c => !float.IsNaN(c)).Average()))
        {
            int minX = w, maxX = -1, minY = h, maxY = -1;
            for (int i = 0; i < parts.Count; i++)
                if (owner[i] == id)
                    (minX, maxX, minY, maxY) = (Math.Min(minX, parts[i].MinX), Math.Max(maxX, parts[i].MaxX), Math.Min(minY, parts[i].MinY), Math.Max(maxY, parts[i].MaxY));
            int gw = maxX - minX + 1, gh = maxY - minY + 1;
            var bits = new bool[gw * gh];
            for (int y = 0; y < gh; y++)
                for (int x = 0; x < gw; x++)
                {
                    int l = label[(minY + y) * w + minX + x];
                    bits[y * gw + x] = l != 0 && owner[l - 1] == id;
                }
            glyphs.Add(new Glyph(x0 + minX, top + minY, gw, gh, bits));
        }
        return glyphs;
    }

    static Stream Asset(string name) =>
        typeof(FaustusReader).Assembly.GetManifestResourceStream($"PoeFlip.Vision.Assets.{name}")
        ?? throw new InvalidOperationException($"Missing embedded asset {name}");

    static Bitmap LoadBitmap(string name)
    {
        using var s = Asset(name);
        return Bitmap.Load(s);
    }

    static GlyphAtlas LoadAtlas(string name)
    {
        using var r = new StreamReader(Asset(name));
        return GlyphAtlas.Parse(r);
    }
}
