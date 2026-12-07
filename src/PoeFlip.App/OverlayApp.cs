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

public sealed record AppOptions(string GameClass, string? Title, uint DelayMs, bool CaptureNow, string? LogPath, string? DumpPath = null, string? League = null, SurveySettings? Survey = null, PoeFlip.Core.AnalysisSettings? Analysis = null);

/// <summary>
/// The overlay loop: Alt down -> one-shot delay -> one capture (two at most, see <see cref="Grab"/>) -> panel.
/// Nothing runs between key presses.
/// </summary>
public sealed class OverlayApp : IDisposable
{
    // Capture region around the first list's "Ratio" header, in pixels.
    // Wide enough to take in both columns of my order cards under the exchange.
    const int RegionLeft = 420, RegionTop = 130, RegionRight = 640, RegionBottom = 520;
    // Order cards are looked for only in captures up to this size (the calibrated region, not a whole 4K window).
    const int CardsMaxPixels = 2_200_000;
    // Panel placement relative to that anchor: right of the exchange window, else left of it.
    const int PanelRight = 236, PanelUp = 50, PanelLeftGap = 75;

    AppOptions _options;
    AppSettings _settings;
    readonly TrayIcon _tray;
    static readonly string Version = typeof(OverlayApp).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion.Split('+')[0] ?? "0.0.0";
    readonly FaustusReader _reader = new();
    readonly WindowsNameReader _names = new();
    readonly PanelRenderer _renderer = new();
    readonly MarketFeed _feed;
    readonly LiveChecks _checks;
    readonly Pipeline _pipeline;
    readonly WidgetWindow _widget;
    readonly ListWindow _list;
    readonly SurveyWindow _surveyCard;
    readonly SurveyLog _surveyLog;
    SurveySession? _survey;
    bool _surveyOpen;
    string? _surveyCopied;                    // the name the survey last put on the clipboard
    volatile Check? _lastCheck;               // what the read that just finished found, for the survey
    static readonly TimeSpan SurveySkip = TimeSpan.FromHours(2);   // an item checked this recently is not picked again
    readonly string _dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "poe-flip");
    Point _widgetAt = new(int.MinValue, 0);   // the bar's place relative to the game's client area; MinValue = not placed yet
    enum ListMode { None, Flips, Orders }
    ListMode _mode;
    bool _listOpen => _mode != ListMode.None;
    readonly FlipBook _flips;
    IReadOnlyList<OrderRow> _orderRows = [];
    string? _copied;                          // the row last copied to the clipboard
    IReadOnlyList<FlipRow> _rows = [];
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

    public OverlayApp(AppOptions options, AppSettings settings)
    {
        _options = options;
        _settings = settings;
        Directory.CreateDirectory(_dataDir);
        _feed = new MarketFeed(_dataDir, options.League);
        _feed.EnsureFresh(DateTime.UtcNow);
        _checks = new LiveChecks(Path.Combine(_dataDir, "checks.json"));
        _surveyLog = new SurveyLog(Path.Combine(_dataDir, "survey.jsonl"));
        _flips = new FlipBook(Path.Combine(_dataDir, "flips.json"));
        _pipeline = new Pipeline(options.Analysis, feed: _feed, checks: _checks, log: _surveyLog, flips: _flips);
        LoadWidgetPlace();
        _window = new OverlayWindow(OnAltDown, OnTimer, onClose: () => _window!.Hide(), onToggle: ToggleDetails, onMoved: (dx, dy) => _moved.Offset(dx, dy), onTrack: TrackShown);
        _list = new ListWindow(_window, OnRowClicked);
        _surveyCard = new SurveyWindow(_window);
        _widget = new WidgetWindow(_window, onFlips: ToggleList, onSurvey: ToggleSurvey, onOrders: () => Toggle(ListMode.Orders), onExit: () => _window.Quit(),
            onDragging: (x, y) => { if (_listOpen) _list.MoveTo(x, y + PanelRenderer.WidgetHeight + 4); },
            onDropped: OnWidgetDropped);
        ForegroundWatch.Start(PlaceWidget);
        PlaceWidget();
        _tray = new TrayIcon(_window, $"poe-flip {Version} – press Alt over Faustus", OnTrayCommand);
        CheckForUpdates(quiet: true);
    }

    // ---- the tray icon (window thread) ----

    void OnTrayCommand(TrayIcon.Command command)
    {
        switch (command)
        {
            case TrayIcon.Command.Settings: SettingsWindow.Open(_settings, Version, Apply); break;
            case TrayIcon.Command.CheckUpdates: CheckForUpdates(quiet: false); break;
            case TrayIcon.Command.OpenData: TrayIcon.Open(_dataDir); break;
            case TrayIcon.Command.Exit: _window.Quit(); break;
        }
    }

    /// <summary>Saves the settings window's values and uses them from the next Alt press on. Returns an error or null.</summary>
    string? Apply(AppSettings settings)
    {
        try { settings.Save(_dataDir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "Could not save: " + e.Message; }
        _settings = settings;
        _options = _options with { DelayMs = settings.DelayMs, Survey = Program.Band(settings), Analysis = Program.Analysis(settings) };
        _pipeline.Settings = Program.Analysis(settings);
        return null;
    }

    /// <summary>
    /// One request to GitHub for the latest release. <paramref name="quiet"/> (the startup check) speaks only
    /// when there is an update.
    /// </summary>
    void CheckForUpdates(bool quiet)
    {
        var current = PoeFlip.Market.UpdateCheck.ParseTag(Version) ?? new Version(0, 0, 0);
        Task.Run(async () =>
        {
            var r = await PoeFlip.Market.UpdateCheck.Run(current);
            _window.Post(() =>
            {
                switch (r.Status)
                {
                    case UpdateStatus.Available:
                        _tray.Balloon("poe-flip update available", $"{r.Latest} is out (you have {Version}). Click to open the release page.", r.Url);
                        break;
                    case UpdateStatus.UpToDate when !quiet:
                        _tray.Balloon("poe-flip is up to date", $"You have {Version}; the latest release is {r.Latest}.");
                        break;
                    case UpdateStatus.NoReleases when !quiet:
                        _tray.Balloon("No releases yet", "No poe-flip release has been published on GitHub yet.", r.Url);
                        break;
                    case UpdateStatus.Failed when !quiet:
                        _tray.Balloon("Couldn't check for updates", r.Error ?? "Unknown error.");
                        break;
                }
            });
        });
    }

    // ---- the persistent bar and the flip list (all on the window thread) ----

    /// <summary>Shows the bar over the game while the game is the foreground window, and hides it otherwise.</summary>
    void PlaceWidget()
    {
        var game = GameWindow.Find(_options.GameClass, _options.Title);
        if (game.IsNull || PInvoke.GetForegroundWindow() != game || GameWindow.IsMinimised(game)
            || !GameWindow.TryGetClientRect(game, out var client))
        {
            _widget.Hide();
            _list.Hide();
            _surveyCard.Hide();
            return;
        }
        int w = client.right - client.left, h = client.bottom - client.top;
        if (_widgetAt.X == int.MinValue) _widgetAt = new Point(w / 2 - 60, 4);
        // Keep it on the game even after the game window shrank.
        int x = client.left + Math.Clamp(_widgetAt.X, 0, Math.Max(0, w - PanelRenderer.WidgetWidth));
        int y = client.top + Math.Clamp(_widgetAt.Y, 0, Math.Max(0, h - PanelRenderer.WidgetHeight));
        PanelImage image;
        lock (_render) image = _renderer.RenderWidget(_mode == ListMode.Flips, _surveyOpen, _mode == ListMode.Orders, _flips.Open.Count);
        _widget.Show(image, x, y);
        if (_listOpen) ShowList(); else _list.Hide();
        if (_surveyOpen) ShowSurvey(client); else _surveyCard.Hide();
    }

    /// <summary>
    /// The bar's Survey button: opens the card (starting a new run if there is none, or the last one is finished)
    /// or closes it. A run in progress is kept while the card is closed.
    /// </summary>
    void ToggleSurvey()
    {
        _surveyOpen = !_surveyOpen;
        if (_surveyOpen && (_survey is null || _survey.Done) && _feed.Current is { } market)
        {
            var now = DateTime.UtcNow;
            var band = _options.Survey ?? new SurveySettings();
            var picks = SurveyPlan.Pick(market.Pairs(), name => _feed.CategoryOf.GetValueOrDefault(name) ?? "Other",
                name => _surveyLog.LastChecked(name) is { } at && now - at < SurveySkip, band);
            _survey = new SurveySession(picks, band);
        }
        if (_surveyOpen) CopyNext();
        PlaceWidget();
    }

    /// <summary>Puts the next unchecked name on the clipboard, for the user to paste into Faustus. Nothing is sent to the game.</summary>
    void CopyNext()
    {
        if (_survey?.Next is { } next && Clipboard.SetText(next)) _surveyCopied = next;
    }

    /// <summary>Draws the card inside the game's right edge, a quarter of the way down.</summary>
    void ShowSurvey(RECT client)
    {
        _feed.EnsureFresh(DateTime.UtcNow);
        var model = _survey?.ToModel(_surveyCopied)
            ?? SurveyModel.Message(_feed.Error is { } error ? "Market data unavailable: " + error : "Market data is loading; click Survey again in a few seconds.");
        PanelImage image;
        lock (_render) image = _renderer.RenderSurvey(model);
        _surveyCard.Show(image, client.right - image.Width - 12, client.top + (client.bottom - client.top) / 4);
    }

    /// <summary>A read just finished: file it on the card and hand over the next name.</summary>
    void AfterRead()
    {
        if (Interlocked.Exchange(ref _lastCheck, null) is not { } check || !_surveyOpen || _survey is null) return;
        _survey.Apply(check);
        CopyNext();
        PlaceWidget();
    }

    void OnWidgetDropped(int x, int y)
    {
        var game = GameWindow.Find(_options.GameClass, _options.Title);
        if (game.IsNull || !GameWindow.TryGetClientRect(game, out var client)) return;
        _widgetAt = new Point(x - client.left, y - client.top);
        try { File.WriteAllText(Path.Combine(_dataDir, "state.json"), $"{{\"widgetX\":{_widgetAt.X},\"widgetY\":{_widgetAt.Y}}}"); } catch (IOException) { }
    }

    void LoadWidgetPlace()
    {
        try
        {
            var path = Path.Combine(_dataDir, "state.json");
            if (!File.Exists(path)) return;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
            _widgetAt = new Point(doc.RootElement.GetProperty("widgetX").GetInt32(), doc.RootElement.GetProperty("widgetY").GetInt32());
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { }
    }

    void ToggleList() => Toggle(ListMode.Flips);

    /// <summary>The bar's Flips and Orders buttons share the list under the bar: one at a time.</summary>
    void Toggle(ListMode mode)
    {
        _mode = _mode == mode ? ListMode.None : mode;
        PlaceWidget();
    }

    /// <summary>The plus on the Alt panel: remember the flip it shows (buy at, sell at). Nothing is sent to the game.</summary>
    void TrackShown()
    {
        if (_shown?.Check is not { } c) return;
        var flip = _flips.Track(c.Item, c.Money, c.Qty, c.Buy, c.Sell, DateTime.UtcNow);
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        _shown = _shown.WithLine(new PanelLine("Mine", flip.State == FlipState.Buying
            ? $"Tracking: buy {flip.Qty} at {flip.BuyPrice.ToString("0.##", inv)}, then sell at {flip.SellTarget.ToString("0.##", inv)}"
            : "Already tracked; see Orders", Tone.Good));
        _window.Replace(Render(_shown));
        PlaceWidget();
    }

    void ShowOrders()
    {
        var now = DateTime.UtcNow;
        var model = OrdersModel.From(_flips.Open, now, f => _feed.Current?.Volume(f.Item, f.Money, now)?.ItemsPerHour);
        _orderRows = model.Rows;
        PanelImage image;
        int firstRowY;
        lock (_render) image = _renderer.RenderOrders(model, out firstRowY);
        _list.Show(image, _widget.X, _widget.Y + PanelRenderer.WidgetHeight + 4, firstRowY, _orderRows.Count);
    }

    /// <summary>Draws the list under the bar from the market data held right now. No screen reading.</summary>
    void ShowList()
    {
        if (!_widget.Visible) return;
        if (_mode == ListMode.Orders) { ShowOrders(); return; }
        var now = DateTime.UtcNow;
        _feed.EnsureFresh(now);
        var model = _feed.Current is { } market ? FlipListModel.From(market, _checks, _copied, now)
            : FlipListModel.Message(_feed.Error is { } error ? "Market data unavailable: " + error : "Market data is loading; open the list again in a few seconds.");
        _rows = model.Rows;
        PanelImage image;
        int firstRowY;
        lock (_render) image = _renderer.RenderList(model, out firstRowY);
        _list.Show(image, _widget.X, _widget.Y + PanelRenderer.WidgetHeight + 4, firstRowY, _rows.Count);
    }

    /// <summary>Copies the row's item name for the user to paste into Faustus. Nothing is typed into the game.</summary>
    void OnRowClicked(int index, int x)
    {
        if (_mode == ListMode.Orders)
        {
            if (index >= _orderRows.Count) return;
            var row = _orderRows[index];
            if (x >= PanelRenderer.OrdersCancelX) _flips.Cancel(row.Id, DateTime.UtcNow);
            else if (x >= PanelRenderer.OrdersNextX) _flips.Advance(row.Id, DateTime.UtcNow);
            else Clipboard.SetText(row.FullName);
            PlaceWidget();      // the bar shows the count
            return;
        }
        if (index >= _rows.Count) return;
        if (Clipboard.SetText(_rows[index].FullName)) _copied = _rows[index].FullName;
        ShowList();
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
            _window.Post(() => { _window.StopSpinner(); _busy = false; PlaceWidget(); AfterRead(); });
        });
    }

    /// <summary>Runs on the worker thread; everything that touches a window is posted to the window thread.</summary>
    string CaptureAndShow()
    {
        var hwnd = GameWindow.Find(_options.GameClass, _options.Title);
        if (hwnd.IsNull) return "game window not found";
        if (GameWindow.IsMinimised(hwnd) || !GameWindow.TryGetClientRect(hwnd, out var client))
            return "game window minimised";

        var (read, offset, cards) = Grab(client);
        string size = $"client={client.right - client.left}x{client.bottom - client.top}";
        // Alt is pressed for many things in game; stay out of the way unless the lists are on screen.
        if (read.Lists.Count == 0) { return size + "	no trade lists on screen"; }
        var result = _pipeline.Process(read, DateTime.UtcNow, cards);

        if (read.Lists.Count > 0)
        {
            var first = read.Lists[0];
            _anchor = new Point(offset.X + first.AnchorX, offset.Y + first.AnchorY);
        }
        _shown = result;
        _lastCheck = result.Check;
        var image = Render(result);
        var pos = Place(client, image.Width, image.Height);
        _window.Post(() => _window.Show(image, pos.X, pos.Y));

        return $"{size}\tscale={_scale:0.000}\tcards={cards.Count}\tlists={result.Lists}\tconfidence={result.Confidence:0.00}\tverdict={result.Verdict}\tpos={pos.X},{pos.Y}";
    }

    /// <summary>
    /// One grab of the calibrated region; if no list is in it (or nothing is calibrated yet), one grab of the
    /// whole client area. Returns the read and the grab's origin relative to the client origin.
    /// </summary>
    (ScreenRead Read, Point Offset, IReadOnlyList<CardRead> Cards) Grab(RECT client)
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
                var capture = Dump(ScreenCapture.Capture(region));
                var read = _reader.Read(capture, _scale, _names);
                if (read.Lists.Count > 0) return (read, new Point(region.left - client.left, region.top - client.top), Cards(capture, read));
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
        if (scale is null) return (new ScreenRead([], null, null, null, 0), Point.Empty, []);
        (_scale, _calibratedFor) = (scale.Value, size);
        var whole = _reader.Read(full, _scale, _names);
        return (whole, Point.Empty, Cards(full, whole));
    }

    /// <summary>
    /// My order cards in the capture just taken (no further screen reading). The capture is also kept in the
    /// data folder, last 30 only, so card states not seen yet can be looked at later.
    /// </summary>
    IReadOnlyList<CardRead> Cards(Bitmap capture, ScreenRead read)
    {
        if (read.Lists.Count == 0 || capture.Width * capture.Height > CardsMaxPixels) return [];
        try
        {
            var dir = Path.Combine(_dataDir, "cards");
            Directory.CreateDirectory(dir);
            PngOut.Write(Path.Combine(dir, $"{DateTime.Now:yyyyMMdd-HHmmss}.png"), capture);
            foreach (var old in Directory.GetFiles(dir, "*.png").OrderDescending().Skip(30)) File.Delete(old);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return OrderCardFinder.Find(_names, capture, read, _scale);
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
        _tray.Dispose();
        _window.Dispose();
        _renderer.Dispose();
    }
}
