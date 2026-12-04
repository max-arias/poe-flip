namespace PoeFlip.Vision;

/// <summary>A grayscale patch to look for, with its statistics precomputed.</summary>
public sealed class Template
{
    public int Width { get; }
    public int Height { get; }
    internal readonly float[] Centered;   // pixel minus mean
    internal readonly float Norm;         // sqrt(sum of squares of Centered)

    public Template(int width, int height, ReadOnlySpan<byte> gray)
    {
        (Width, Height) = (width, height);
        Centered = new float[width * height];
        float mean = 0;
        foreach (var v in gray) mean += v;
        mean /= gray.Length;
        float ss = 0;
        for (int i = 0; i < gray.Length; i++)
        {
            Centered[i] = gray[i] - mean;
            ss += Centered[i] * Centered[i];
        }
        Norm = MathF.Sqrt(ss);
    }

    public static Template FromBitmap(Bitmap b) => new(b.Width, b.Height, b.Gray);

    /// <summary>The bitmap's luma resampled by <paramref name="scale"/> (bilinear), as a template.</summary>
    public static Template FromBitmap(Bitmap b, float scale)
    {
        int w = Math.Max(2, (int)MathF.Round(b.Width * scale)), h = Math.Max(2, (int)MathF.Round(b.Height * scale));
        if (w == b.Width && h == b.Height) return FromBitmap(b);
        var src = b.Gray;
        var g = new byte[w * h];
        for (int y = 0; y < h; y++)
        {
            float fy = Math.Clamp((y + 0.5f) * b.Height / h - 0.5f, 0, b.Height - 1);
            int y0 = (int)fy, y1 = Math.Min(y0 + 1, b.Height - 1);
            for (int x = 0; x < w; x++)
            {
                float fx = Math.Clamp((x + 0.5f) * b.Width / w - 0.5f, 0, b.Width - 1);
                int x0 = (int)fx, x1 = Math.Min(x0 + 1, b.Width - 1);
                float top = src[y0 * b.Width + x0] * (1 - (fx - x0)) + src[y0 * b.Width + x1] * (fx - x0);
                float bottom = src[y1 * b.Width + x0] * (1 - (fx - x0)) + src[y1 * b.Width + x1] * (fx - x0);
                g[y * w + x] = (byte)(top * (1 - (fy - y0)) + bottom * (fy - y0) + 0.5f);
            }
        }
        return new Template(w, h, g);
    }

    /// <summary>Half-size copy (2x2 box average) for the coarse search pass.</summary>
    public Template Half()
    {
        int w = Width / 2, h = Height / 2;
        var g = new byte[w * h];
        // Rebuild pixel values from Centered; the mean offset does not matter for correlation.
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float sum = Centered[2 * y * Width + 2 * x] + Centered[2 * y * Width + 2 * x + 1]
                          + Centered[(2 * y + 1) * Width + 2 * x] + Centered[(2 * y + 1) * Width + 2 * x + 1];
                g[y * w + x] = (byte)Math.Clamp(sum / 4 + 128, 0, 255);
            }
        return new Template(w, h, g);
    }
}

public static class TemplateMatch
{
    /// <summary>Normalised cross-correlation of the template placed at (x, y) on a gray plane. 1 = identical up to brightness/contrast.</summary>
    public static float Score(ReadOnlySpan<byte> gray, int width, int x, int y, Template t)
    {
        float sum = 0, sumSq = 0, dot = 0;
        int n = t.Width * t.Height;
        for (int ty = 0; ty < t.Height; ty++)
        {
            var row = gray.Slice((y + ty) * width + x, t.Width);
            var trow = t.Centered.AsSpan(ty * t.Width, t.Width);
            for (int tx = 0; tx < row.Length; tx++)
            {
                float v = row[tx];
                sum += v;
                sumSq += v * v;
                dot += v * trow[tx];
            }
        }
        float var = sumSq - sum * sum / n;
        return var <= 1e-3f ? 0 : dot / (MathF.Sqrt(var) * t.Norm);
    }

    /// <summary>
    /// Finds every place the template occurs. A coarse pass on half-size images proposes candidates,
    /// which are then confirmed at full resolution.
    /// </summary>
    public static List<(int X, int Y, float Score)> FindAll(Bitmap image, Template t, float threshold, float coarseThreshold = 0.45f)
    {
        var gray = image.Gray;
        int hw = image.Width / 2, hh = image.Height / 2;
        var half = new byte[hw * hh];
        for (int y = 0; y < hh; y++)
            for (int x = 0; x < hw; x++)
                half[y * hw + x] = (byte)((gray[2 * y * image.Width + 2 * x] + gray[2 * y * image.Width + 2 * x + 1]
                                         + gray[(2 * y + 1) * image.Width + 2 * x] + gray[(2 * y + 1) * image.Width + 2 * x + 1]) / 4);
        var th = t.Half();

        var hits = new List<(int X, int Y, float Score)>();
        for (int y = 0; y + th.Height <= hh; y++)
            for (int x = 0; x + th.Width <= hw; x++)
            {
                if (Score(half, hw, x, y, th) < coarseThreshold) continue;
                var best = (X: 0, Y: 0, Score: -1f);
                for (int fy = 2 * y - 2; fy <= 2 * y + 2; fy++)
                    for (int fx = 2 * x - 2; fx <= 2 * x + 2; fx++)
                    {
                        if (fx < 0 || fy < 0 || fx + t.Width > image.Width || fy + t.Height > image.Height) continue;
                        var sc = Score(gray, image.Width, fx, fy, t);
                        if (sc > best.Score) best = (fx, fy, sc);
                    }
                if (best.Score >= threshold) hits.Add(best);
            }

        // Keep the best hit of each cluster.
        hits.Sort((a, b) => b.Score.CompareTo(a.Score));
        var kept = new List<(int X, int Y, float Score)>();
        foreach (var h in hits)
            if (!kept.Any(k => Math.Abs(k.X - h.X) < t.Width / 2 && Math.Abs(k.Y - h.Y) < t.Height / 2))
                kept.Add(h);
        return kept;
    }

    /// <summary>Best score of the template inside a small search window (clipped to the image).</summary>
    public static float BestIn(Bitmap image, Template t, int x0, int y0, int x1, int y1) =>
        BestIn(image.Gray, image.Width, image.Height, t, x0, y0, x1, y1).Score;

    /// <summary>Best placement of the template with its top-left inside the window (clipped to the plane).</summary>
    public static (int X, int Y, float Score) BestIn(ReadOnlySpan<byte> gray, int width, int height, Template t, int x0, int y0, int x1, int y1)
    {
        var best = (X: 0, Y: 0, Score: -1f);
        for (int y = Math.Max(0, y0); y <= Math.Min(y1, height - t.Height); y++)
            for (int x = Math.Max(0, x0); x <= Math.Min(x1, width - t.Width); x++)
            {
                var sc = Score(gray, width, x, y, t);
                if (sc > best.Score) best = (x, y, sc);
            }
        return best;
    }

    /// <summary>Box-averaged copy of a gray plane, <paramref name="factor"/> times smaller each way.</summary>
    public static byte[] Shrink(ReadOnlySpan<byte> gray, int width, int height, int factor, out int w, out int h)
    {
        w = width / factor; h = height / factor;
        var small = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int sum = 0;
                for (int dy = 0; dy < factor; dy++)
                    for (int dx = 0; dx < factor; dx++) sum += gray[(y * factor + dy) * width + x * factor + dx];
                small[y * w + x] = (byte)(sum / (factor * factor));
            }
        return small;
    }
}
