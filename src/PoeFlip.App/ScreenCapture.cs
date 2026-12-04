using PoeFlip.Vision;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace PoeFlip.App;

/// <summary>One GDI BitBlt of a screen rectangle. Called once per key press, never in a loop.</summary>
static unsafe class ScreenCapture
{
    public static PoeFlip.Vision.Bitmap Capture(RECT r)
    {
        int w = r.right - r.left, h = r.bottom - r.top;
        if (w <= 0 || h <= 0) throw new ArgumentException("Empty capture rectangle.");

        var screen = PInvoke.GetDC(default);
        var mem = PInvoke.CreateCompatibleDC(screen);
        var dib = Dib.Create(screen, w, h, out var bits);
        var old = PInvoke.SelectObject(mem, dib);
        try
        {
            // No CAPTUREBLT: layered windows (our own overlay) stay out of the capture.
            if (!PInvoke.BitBlt(mem, 0, 0, w, h, screen, r.left, r.top, ROP_CODE.SRCCOPY))
                throw new InvalidOperationException("BitBlt failed.");
            return PoeFlip.Vision.Bitmap.FromBgra(w, h, new ReadOnlySpan<byte>(bits, w * h * 4), w * 4);
        }
        finally
        {
            PInvoke.SelectObject(mem, old);
            PInvoke.DeleteObject(dib);
            PInvoke.DeleteDC(mem);
            PInvoke.ReleaseDC(default, screen);
        }
    }
}
