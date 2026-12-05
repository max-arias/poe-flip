using System.Runtime.InteropServices.WindowsRuntime;
using PoeFlip.Vision;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace PoeFlip.WinOcr;

/// <summary>
/// Reads item names with the OCR engine built into Windows (Windows.Media.Ocr, runs locally on CPU).
/// The region is enlarged and inverted to dark-on-light first, which the engine reads far better.
/// </summary>
public sealed class WindowsNameReader : INameReader, IWordReader
{
    const int Scale = 3;
    readonly OcrEngine _engine =
        OcrEngine.TryCreateFromLanguage(new Language("en-US"))
        ?? OcrEngine.TryCreateFromUserProfileLanguages()
        ?? throw new InvalidOperationException("No Windows OCR language is installed.");

    public string Read(Bitmap image, int x, int y, int width, int height) =>
        string.Join(" ", Recognise(image, x, y, width, height).Lines.Select(l => l.Text));

    public IReadOnlyList<Word> ReadWords(Bitmap image, int x, int y, int width, int height) =>
        [.. Recognise(image, x, y, width, height).Lines.SelectMany(l => l.Words).Select(w => new Word(w.Text,
            x + (int)(w.BoundingRect.X / Scale), y + (int)(w.BoundingRect.Y / Scale),
            (int)Math.Ceiling(w.BoundingRect.Width / Scale), (int)Math.Ceiling(w.BoundingRect.Height / Scale)))];

    OcrResult Recognise(Bitmap image, int x, int y, int width, int height)
    {
        int w = width * Scale, h = height * Scale;
        var bgra = new byte[w * h * 4];
        for (int py = 0; py < h; py++)
            for (int px = 0; px < w; px++)
            {
                // Bilinear sample of the luma plane, inverted.
                float sx = x + (px + 0.5f) / Scale - 0.5f, sy = y + (py + 0.5f) / Scale - 0.5f;
                int x0 = (int)MathF.Floor(sx), y0 = (int)MathF.Floor(sy);
                float fx = sx - x0, fy = sy - y0;
                float v = Luma(image, x0, y0) * (1 - fx) * (1 - fy) + Luma(image, x0 + 1, y0) * fx * (1 - fy)
                        + Luma(image, x0, y0 + 1) * (1 - fx) * fy + Luma(image, x0 + 1, y0 + 1) * fx * fy;
                byte inv = (byte)(255 - Math.Clamp(v, 0, 255));
                int o = (py * w + px) * 4;
                bgra[o] = bgra[o + 1] = bgra[o + 2] = inv;
                bgra[o + 3] = 255;
            }

        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(bgra.AsBuffer(), BitmapPixelFormat.Bgra8, w, h, BitmapAlphaMode.Premultiplied);
        return _engine.RecognizeAsync(bitmap).AsTask().GetAwaiter().GetResult();
    }

    static float Luma(Bitmap image, int x, int y) =>
        image.Contains(x, y) ? image.Gray[y * image.Width + x] : 0;
}
