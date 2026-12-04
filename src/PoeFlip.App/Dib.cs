using Windows.Win32;
using Windows.Win32.Graphics.Gdi;

namespace PoeFlip.App;

static unsafe class Dib
{
    /// <summary>A 32bpp top-down DIB section; <paramref name="bits"/> points at its pixels (BGRA).</summary>
    public static HBITMAP Create(HDC hdc, int width, int height, out byte* bits)
    {
        var bi = new BITMAPINFO();
        bi.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
        bi.bmiHeader.biWidth = width;
        bi.bmiHeader.biHeight = -height;
        bi.bmiHeader.biPlanes = 1;
        bi.bmiHeader.biBitCount = 32;
        void* p;
        var bmp = PInvoke.CreateDIBSection(hdc, &bi, DIB_USAGE.DIB_RGB_COLORS, &p, default, 0);
        if (bmp.IsNull) throw new InvalidOperationException("CreateDIBSection failed.");
        bits = (byte*)p;
        return bmp;
    }
}
