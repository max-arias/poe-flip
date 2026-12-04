using StbImageWriteSharp;

namespace PoeFlip.App;

static class PngOut
{
    /// <summary>Writes a premultiplied BGRA panel as a straight-alpha RGBA PNG.</summary>
    public static void Write(string path, PanelImage image)
    {
        var src = image.PremultipliedBgra;
        var rgba = new byte[src.Length];
        for (int i = 0; i < src.Length; i += 4)
        {
            int a = src[i + 3];
            int Un(int c) => a == 0 ? 0 : Math.Min(255, (c * 255 + a / 2) / a);
            rgba[i] = (byte)Un(src[i + 2]);
            rgba[i + 1] = (byte)Un(src[i + 1]);
            rgba[i + 2] = (byte)Un(src[i]);
            rgba[i + 3] = (byte)a;
        }
        using var f = File.Create(path);
        new ImageWriter().WritePng(rgba, image.Width, image.Height, ColorComponents.RedGreenBlueAlpha, f);
    }

    public static void Write(string path, PoeFlip.Vision.Bitmap image)
    {
        using var f = File.Create(path);
        new ImageWriter().WritePng(image.Rgb.ToArray(), image.Width, image.Height, ColorComponents.RedGreenBlue, f);
    }
}
