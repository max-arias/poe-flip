using StbImageSharp;

namespace PoeFlip.Vision;

/// <summary>An 8-bit RGB image in memory. Vision works on this only, never on files or the screen directly.</summary>
public sealed class Bitmap
{
    public int Width { get; }
    public int Height { get; }
    readonly byte[] _rgb;      // 3 bytes per pixel
    byte[]? _gray;

    public Bitmap(int width, int height, byte[] rgb)
    {
        if (rgb.Length != width * height * 3) throw new ArgumentException("Buffer size does not match dimensions.");
        (Width, Height, _rgb) = (width, height, rgb);
    }

    public static Bitmap Load(Stream stream)
    {
        var img = ImageResult.FromStream(stream, ColorComponents.RedGreenBlue);
        return new Bitmap(img.Width, img.Height, img.Data);
    }

    public static Bitmap Load(string path)
    {
        using var f = File.OpenRead(path);
        return Load(f);
    }

    /// <summary>From a BGRA buffer as screen capture APIs return it.</summary>
    public static Bitmap FromBgra(int width, int height, ReadOnlySpan<byte> bgra, int stride)
    {
        var rgb = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            var row = bgra.Slice(y * stride, width * 4);
            for (int x = 0, o = y * width * 3; x < width; x++, o += 3)
            {
                rgb[o] = row[x * 4 + 2];
                rgb[o + 1] = row[x * 4 + 1];
                rgb[o + 2] = row[x * 4];
            }
        }
        return new Bitmap(width, height, rgb);
    }

    /// <summary>Raw pixels, 3 bytes per pixel, row by row.</summary>
    public ReadOnlySpan<byte> Rgb => _rgb;

    public bool Contains(int x, int y) => (uint)x < (uint)Width && (uint)y < (uint)Height;

    public (byte R, byte G, byte B) this[int x, int y]
    {
        get
        {
            int o = (y * Width + x) * 3;
            return (_rgb[o], _rgb[o + 1], _rgb[o + 2]);
        }
    }

    /// <summary>Luma plane, computed once.</summary>
    public byte[] Gray
    {
        get
        {
            if (_gray is not null) return _gray;
            var g = new byte[Width * Height];
            for (int i = 0, o = 0; i < g.Length; i++, o += 3)
                g[i] = (byte)((_rgb[o] * 299 + _rgb[o + 1] * 587 + _rgb[o + 2] * 114) / 1000);
            return _gray = g;
        }
    }
}
