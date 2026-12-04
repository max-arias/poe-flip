using PoeFlip.Market;
using System.Diagnostics;
using System.Drawing;
using Bitmap = PoeFlip.Vision.Bitmap;
using PoeFlip.Vision;
using PoeFlip.WinOcr;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace PoeFlip.App;

public sealed record AppOptions(string GameClass, string? Title, uint DelayMs, bool CaptureNow, string? LogPath, string? DumpPath = null, string? League = null);

/// <summary>
/// The overlay loop: Alt down -> one-shot delay -> one capture (two at most, see <see cref="Grab"/>) -> panel.
/// Nothing runs between key presses.
/// </summary>
public sealed class OverlayApp : IDisposable
{
    // Capture region around the first list's "Ratio" header, in pixels.
    const int RegionLeft = 330, RegionTop = 130, RegionRight = 560, RegionBottom = 520;
    // Panel placement relative to that anchor: right of the exchange window, else left of it.
    const int PanelRight = 236, PanelUp = 50, PanelLeftGap = 75;

    readonly AppOptions _options;
    readonly FaustusReader _reader = new();
    readonly WindowsNameReader _names = new();
    readonly PanelRenderer _renderer = new();
    readonly MarketFeed _feed;
    readonly Pipeline _pipeline;
    readonly OverlayWindow _window;
    Point? _anchor;   // first list's anchor, relative to the client origin
    // UI scale relative to the fixtures, and the client size it was measured at. Seeded from a measured
    // pair (1.085 at 1360 high); corrected by the first read.
    float _scale = 1.085f;
    Size _calibratedFor = new(0, 1360);
    Size _sweptFor;
    volatile bool _busy;
    readonly Lock _render = new();
    PipelineResult? _shown;   // what the panel is showing, for the details toggle
    bool _details;
    Point _moved;     // how far the user has dragged the panel from its default place

    public OverlayApp(AppOptions options)
    {
        _options = options;
        _feed = new MarketFeed(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "poe-flip"), options.League);
        _feed.EnsureFresh(DateTime.UtcNow);
        _pipeline = new Pipeline(feed: _feed);
        _window = new OverlayWindow(OnAltDown, OnTimer, onClose: () => _window!.Hide(), onToggle: ToggleDetails, onMoved: (dx, dy) => _moved.Offset(dx, dy));
    }

    public void Run()
    {
        if (_options.CaptureNow) _window.ScheduleOnce(1000);
        _window.Run();
    }

    PanelImage Render(PipelineResult result)
    {
        lock (_render) return _renderer.Render(_details ? result.Details : result.Panel);
    }

    /// <summary>The handle's middle button: swap the short answer and the full panel in place.</summary>
    void ToggleDetails()
    {
        _details = !_details;
        if (_shown is { } shown) _window.Replace(Render(shown));
    }

    void OnAltDown()
    {
        if (_busy) return;                 // a read is still running; this press is ignored
        // Hide first so the panel is never part of the capture.
        _window.Hide();
        _window.StartSpinner();
        _window.ScheduleOnce(_options.DelayMs);
    }

    /// <summary>The delay after Alt has passed: capture and read on a worker so the spinner keeps turning.</summary>
    void OnTimer()
    {
        if (_busy) return;
        _busy = true;
        Task.Run(() =>
        {
            var clock = Stopwatch.StartNew();
            string log;
            try { log = CaptureAndShow(); }
            catch (Exception e)
            {
                try
                {
                    PanelImage image;
                    lock (_render) image = _renderer.Render(PanelModel.Status("Error: " + e.Message));
                    _window.Post(() => _window.Show(image, 20, 20));
                }
                catch { }
                log = "error=" + e.Message.ReplaceLineEndings(" ");
            }
            WriteLog($"{DateTime.Now:O}\t{clock.ElapsedMilliseconds} ms\t{log}");
            _window.Post(() => { _window.StopSpinner(); _busy = false; });
        });
    }

    /// <summary>Runs on the worker thread; everything that touches a window is posted to the window thread.</summary>
    string CaptureAndShow()
    {
        var hwnd = GameWindow.Find(_options.GameClass, _options.Title);
        if (hwnd.IsNull) return "game window not found";
        if (GameWindow.IsMinimised(hwnd) || !GameWindow.TryGetClientRect(hwnd, out var client))
            return "game window minimised";

        var (read, offset) = Grab(client);
        string size = $"client={client.right - client.left}x{client.bottom - client.top}";
        // Alt is pressed for many things in game; stay out of the way unless the lists are on screen.
        if (read.Lists.Count == 0) { return size + "	no trade lists on screen"; }
        var result = _pipeline.Process(read, DateTime.UtcNow);

        if (read.Lists.Count > 0)
        {
            var first = read.Lists[0];
            _anchor = new Point(offset.X + first.AnchorX, offset.Y + first.AnchorY);
        }
        _shown = result;
        var image = Render(result);
        var pos = Place(client, image.Width, image.Height);
        _window.Post(() => _window.Show(image, pos.X, pos.Y));

        return $"{size}\tscale={_scale:0.000}\tlists={result.Lists}\tconfidence={result.Confidence:0.00}\tverdict={result.Verdict}\tpos={pos.X},{pos.Y}";
    }

    /// <summary>
    /// One grab of the calibrated region; if no list is in it (or nothing is calibrated yet), one grab of the
    /// whole client area. Returns the read and the grab's origin relative to the client origin.
    /// </summary>
    (ScreenRead Read, Point Offset) Grab(RECT client)
    {
        var size = new Size(client.right - client.left, client.bottom - client.top);
        if (size != _calibratedFor) { _anchor = null; }      // window resized: the UI scale and layout moved

        if (_anchor is { } a)
        {
            int R(int reference) => (int)MathF.Round(reference * _scale);
            var region = new RECT
            {
                left = Math.Max(client.left, client.left + a.X - R(RegionLeft)),
                top = Math.Max(client.top, client.top + a.Y - R(RegionTop)),
                right = Math.Min(client.right, client.left + a.X + R(RegionRight)),
                bottom = Math.Min(client.bottom, client.top + a.Y + R(RegionBottom)),
            };
            if (region.right > region.left && region.bottom > region.top)
            {
                var read = _reader.Read(Dump(ScreenCapture.Capture(region)), _scale, _names);
                if (read.Lists.Count > 0) return (read, new Point(region.left - client.left, region.top - client.top));
            }
        }

        // Whole window. The UI scales with the window height, so the last known scale predicts this one;
        // the full sweep of scales runs once per window size at most.
        var full = Dump(ScreenCapture.Capture(client));
        float predicted = _scale * size.Height / Math.Max(1, _calibratedFor.Height);
        float? scale = _reader.FindScale(full, predicted);
        if (scale is null && _sweptFor != size)
        {
            _sweptFor = size;
            scale = _reader.FindScale(full, predicted, 0.3f);
        }
        if (scale is null) return (new ScreenRead([], null, null, null, 0), Point.Empty);
        (_scale, _calibratedFor) = (scale.Value, size);
        return (_reader.Read(full, _scale, _names), Point.Empty);
    }

    Point Place(RECT client, int width, int height)
    {
        // Without a calibrated anchor, park the panel in the client's top-left corner.
        int R(int reference) => (int)MathF.Round(reference * _scale);
        var anchor = _anchor ?? new Point(-R(PanelRight) + 20, R(PanelUp) + 20);
        int x = client.left + anchor.X + R(PanelRight);
        int y = client.top + anchor.Y - R(PanelUp);

        var monitor = PInvoke.MonitorFromRect(client, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        PInvoke.GetMonitorInfo(monitor, ref info);
        var work = info.rcWork;

        if (x + width > work.right) x = client.left + anchor.X - R(PanelLeftGap) - width;
        x = Math.Clamp(x, work.left, Math.Max(work.left, work.right - width));
        y = Math.Clamp(y, work.top, Math.Max(work.top, work.bottom - height));
        return new Point(x + _moved.X, y + _moved.Y);
    }

    /// <summary>Debug aid (--dump): saves what was just captured, overwriting the previous file.</summary>
    Bitmap Dump(Bitmap capture)
    {
        if (_options.DumpPath is { } path)
            try { PngOut.Write(path, capture); } catch { }
        return capture;
    }

    void WriteLog(string line)
    {
        if (_options.LogPath is null) return;
        try { File.AppendAllText(_options.LogPath, line + Environment.NewLine); } catch { }
    }

    public void Dispose()
    {
        _window.Dispose();
        _renderer.Dispose();
    }
}
