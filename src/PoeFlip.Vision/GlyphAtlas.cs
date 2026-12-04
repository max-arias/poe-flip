namespace PoeFlip.Vision;

/// <summary>
/// Labelled glyph bitmaps for one font, recorded at the reference UI scale.
/// The game UI scales with the window, so a glyph is compared by shape after both are resampled
/// to a fixed grid, with its size and its height above the baseline (both divided by the scale)
/// narrowing the candidates. At the reference scale a correct match scores 1.
/// Built by tools/build_atlas.py from the fixtures.
/// </summary>
public sealed class GlyphAtlas
{
    const int GridW = 14, GridH = 20;
    readonly List<(char Ch, int W, int H, int Top, float[] Shape)> _glyphs = [];

    /// <summary>Format per glyph: a line "char width height top" (top = rows above the baseline, negative), then the rows.</summary>
    public static GlyphAtlas Parse(TextReader reader)
    {
        var atlas = new GlyphAtlas();
        while (reader.ReadLine() is { Length: > 0 } header)
        {
            var ch = header[0];
            var dims = header[2..].Split(' ');
            int w = int.Parse(dims[0]), h = int.Parse(dims[1]), top = int.Parse(dims[2]);
            var bits = new bool[w * h];
            for (int y = 0; y < h; y++)
            {
                var line = reader.ReadLine()!;
                for (int x = 0; x < w; x++) bits[y * w + x] = line[x] == '#';
            }
            atlas._glyphs.Add((ch, w, h, top, Normalise(bits, w, h)));
        }
        return atlas;
    }

    /// <summary>Classifies a tight glyph bitmap.</summary>
    /// <param name="top">Row of the glyph's top edge minus the line's baseline row, in image pixels.</param>
    /// <param name="scale">UI scale of the image relative to the reference.</param>
    public (char Ch, float Score) Match(bool[] bits, int w, int h, int top, float scale)
    {
        float rw = w / scale, rh = h / scale, rtop = top / scale;
        var shape = Normalise(bits, w, h);
        var best = ('?', -1f);
        foreach (var g in _glyphs)
        {
            float dw = MathF.Abs(rw - g.W), dh = MathF.Abs(rh - g.H), dt = MathF.Abs(rtop - g.Top);
            if (dw > 2.2f || dh > 2.5f || dt > 3f) continue;
            float diff = 0;
            for (int i = 0; i < shape.Length; i++) diff += MathF.Abs(shape[i] - g.Shape[i]);
            float score = 1f - diff / shape.Length - 0.03f * (dw + dh + dt);
            if (score > best.Item2) best = (g.Ch, score);
        }
        return best;
    }

    /// <summary>Resamples a bitmap to the fixed grid by area coverage (works for enlarging and shrinking).</summary>
    static float[] Normalise(bool[] bits, int w, int h)
    {
        var grid = new float[GridW * GridH];
        float sx = (float)w / GridW, sy = (float)h / GridH;
        for (int gy = 0; gy < GridH; gy++)
        {
            float y0 = gy * sy, y1 = y0 + sy;
            for (int gx = 0; gx < GridW; gx++)
            {
                float x0 = gx * sx, x1 = x0 + sx, sum = 0;
                for (int y = (int)y0; y < h && y < y1; y++)
                {
                    float hy = MathF.Min(y + 1, y1) - MathF.Max(y, y0);
                    for (int x = (int)x0; x < w && x < x1; x++)
                        if (bits[y * w + x]) sum += hy * (MathF.Min(x + 1, x1) - MathF.Max(x, x0));
                }
                grid[gy * GridW + gx] = sum / (sx * sy);
            }
        }
        return grid;
    }
}
