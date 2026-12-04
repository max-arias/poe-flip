namespace PoeFlip.Vision;

/// <summary>
/// Labelled glyph bitmaps for one font size. The game renders these numbers pixel-identically,
/// so reading is a lookup, with a small tolerance for stray pixels.
/// Built by tools/build_atlas.py from the fixtures.
/// </summary>
public sealed class GlyphAtlas
{
    readonly List<(char Ch, int W, int H, bool[] Bits)> _glyphs = [];

    public static GlyphAtlas Parse(TextReader reader)
    {
        var atlas = new GlyphAtlas();
        while (reader.ReadLine() is { Length: > 0 } header)
        {
            var ch = header[0];
            var dims = header[2..].Split(' ');
            int w = int.Parse(dims[0]), h = int.Parse(dims[1]);
            var bits = new bool[w * h];
            for (int y = 0; y < h; y++)
            {
                var line = reader.ReadLine()!;
                for (int x = 0; x < w; x++) bits[y * w + x] = line[x] == '#';
            }
            atlas._glyphs.Add((ch, w, h, bits));
        }
        return atlas;
    }

    /// <summary>Returns the character for a tight glyph bitmap and how well it matched (1 = exact).</summary>
    public (char Ch, float Confidence) Match(bool[] bits, int w, int h)
    {
        var best = ('?', 0f);
        foreach (var g in _glyphs)
        {
            if (Math.Abs(g.W - w) > 1 || Math.Abs(g.H - h) > 1) continue;
            // Slide the smaller over the larger by the size difference and count disagreeing pixels.
            int W = Math.Max(g.W, w), H = Math.Max(g.H, h), bestDiff = int.MaxValue;
            for (int oy = 0; oy <= H - Math.Min(g.H, h); oy++)
                for (int ox = 0; ox <= W - Math.Min(g.W, w); ox++)
                {
                    int diff = 0;
                    for (int y = 0; y < H; y++)
                        for (int x = 0; x < W; x++)
                        {
                            bool a = At(g.Bits, g.W, g.H, x - (g.W < W ? ox : 0), y - (g.H < H ? oy : 0));
                            bool b = At(bits, w, h, x - (w < W ? ox : 0), y - (h < H ? oy : 0));
                            if (a != b) diff++;
                        }
                    bestDiff = Math.Min(bestDiff, diff);
                }
            float conf = 1f - (float)bestDiff / (W * H);
            if (conf > best.Item2) best = (g.Ch, conf);
        }
        return best;

        static bool At(bool[] b, int w, int h, int x, int y) => x >= 0 && y >= 0 && x < w && y < h && b[y * w + x];
    }
}
