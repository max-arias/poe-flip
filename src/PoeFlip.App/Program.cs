using PoeFlip.Core;
using PoeFlip.Vision;
using PoeFlip.WinOcr;

namespace PoeFlip.App;

static class Program
{
    static int Main(string[] args)
    {
        try
        {
            string? Opt(string name)
            {
                int i = Array.IndexOf(args, name);
                return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
            }

            var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "poe-flip");
            var band = SurveyBand(dataDir, Opt);
            if (args.Contains("--survey"))
                return RunSurvey(Opt("--out") ?? "survey.png", Opt("--league"), band);
            if (Opt("--ocr") is { } ocrPng)
            {
                // Debug aid: --ocr <png> --rect x,y,w,h  -> the words Windows OCR finds there, to <png>.ocr.txt
                var img = Bitmap.Load(ocrPng);
                var r = (Opt("--rect") ?? $"0,0,{img.Width},{img.Height}").Split(',').Select(int.Parse).ToArray();
                File.WriteAllLines(ocrPng + ".ocr.txt", new WindowsNameReader().ReadWords(img, r[0], r[1], r[2], r[3]).Select(w => $"{w.X},{w.Y},{w.W},{w.H}	{w.Text}"));
                return 0;
            }
            if (args.Contains("--orders"))
                return RunOrders(Opt("--out") ?? "orders.png");
            if (args.Contains("--scan"))
                return RunScan(Opt("--out") ?? "flips.png", Opt("--league"));
            if (Opt("--fixture") is { } fixture)
                return RunFixture(fixture, Opt("--out") ?? Path.ChangeExtension(fixture, ".panel.png"), Opt("--league"), Opt("--held"));

            var options = new AppOptions(
                GameClass: Opt("--class") ?? GameWindow.DefaultClass,
                Title: Opt("--title"),
                DelayMs: uint.TryParse(Opt("--delay-ms"), out var d) ? d : 1000,
                CaptureNow: args.Contains("--capture-now"),
                LogPath: Opt("--log"),
                DumpPath: Opt("--dump"),
                League: Opt("--league"),
                Survey: band,
                Analysis: Budget(dataDir, Opt));
            using var app = new OverlayApp(options);
            app.Run();
            return 0;
        }
        catch (Exception e)
        {
            // WinExe has no console; leave a trace next to the exe.
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "poeflip-error.txt"), e.ToString());
            return 1;
        }
    }

    /// <summary>Money to commit to one buy order (sets the suggested quantity): --budget, then "budget" in settings.json, then 500.</summary>
    static AnalysisSettings Budget(string dataDir, Func<string, string?> opt)
    {
        var s = new AnalysisSettings();
        try
        {
            var path = Path.Combine(dataDir, "settings.json");
            if (File.Exists(path))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
                if (doc.RootElement.TryGetProperty("budget", out var b) && b.GetDecimal() > 0) s = s with { Budget = b.GetDecimal() };
            }
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException or FormatException) { }
        if (decimal.TryParse(opt("--budget"), System.Globalization.CultureInfo.InvariantCulture, out var cli) && cli > 0) s = s with { Budget = cli };
        return s;
    }

    /// <summary>The survey's price band and size: command line first, then settings.json in the data folder, then the defaults.</summary>
    static PoeFlip.Market.SurveySettings SurveyBand(string dataDir, Func<string, string?> opt)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var s = new PoeFlip.Market.SurveySettings();
        try
        {
            var path = Path.Combine(dataDir, "settings.json");
            if (File.Exists(path))
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(path));
                var root = doc.RootElement;
                if (root.TryGetProperty("surveyMin", out var min)) s = s with { Min = min.GetDecimal() };
                if (root.TryGetProperty("surveyMax", out var max)) s = s with { Max = max.GetDecimal() };
                if (root.TryGetProperty("surveyCount", out var count)) s = s with { Count = count.GetInt32() };
            }
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException or InvalidOperationException or FormatException) { }
        if (decimal.TryParse(opt("--min"), inv, out var a)) s = s with { Min = a };
        if (decimal.TryParse(opt("--max"), inv, out var b)) s = s with { Max = b };
        if (int.TryParse(opt("--count"), out var n) && n > 0) s = s with { Count = n };
        return s;
    }

    /// <summary>Offline: the survey card as a PNG and as text (<c>&lt;out&gt;.txt</c>), with two made-up results filled in. No window.</summary>
    static int RunSurvey(string outPath, string? league, PoeFlip.Market.SurveySettings band)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "poe-flip");
        using var feed = new PoeFlip.Market.MarketFeed(dir, league);
        feed.EnsureFresh(DateTime.UtcNow);
        for (int i = 0; i < 600 && feed.Current is null && feed.Error is null; i++) Thread.Sleep(100);
        var lines = new List<string>();
        SurveyModel model;
        if (feed.Current is { } market)
        {
            var picks = PoeFlip.Market.SurveyPlan.Pick(market.Pairs(), n => feed.CategoryOf.GetValueOrDefault(n) ?? "Other", _ => false, band);
            lines.AddRange(picks.Select(p => $"{p.Name,-36} {p.Category,-15} {p.Price,7:0.#}c {p.ItemsPerHour,6:0}/h range {p.RangePct,3:0}% imbalance {p.Imbalance:0.0}"));
            var session = new SurveySession(picks, band);
            if (picks.Count > 1)
            {
                session.Apply(new Check(picks[0].Name, "Chaos Orb", picks[0].Price * 0.9m, picks[0].Price * 1.1m, 22.2m, true, 40));
                session.Apply(new Check(picks[1].Name, "Chaos Orb", picks[1].Price, picks[1].Price * 1.03m, 3m, false, null));
            }
            model = session.ToModel(session.Next);
        }
        else model = SurveyModel.Message("Market data unavailable: " + feed.Error);
        using var renderer = new PanelRenderer();
        PngOut.Write(outPath, renderer.RenderSurvey(model));
        PngOut.Write(Path.ChangeExtension(outPath, ".widget.png"), renderer.RenderWidget(listOpen: false, surveyOpen: true));
        File.WriteAllLines(outPath + ".txt", [.. model.ToTextLines(), "---- picks ----", .. lines]);
        return 0;
    }

    /// <summary>Offline: the orders list with one made-up flip in each state, as a PNG and as text. No window.</summary>
    static int RunOrders(string outPath)
    {
        var now = DateTime.UtcNow;
        var flips = new PoeFlip.Market.FlipBook(null);
        flips.Track("Tainted Catalyst", "Chaos Orb", 10, 35, 51, now.AddMinutes(-12));
        var bought = flips.Track("Tattoo of the Ramako Archer", "Chaos Orb", 20, 26, 38, now.AddHours(-2));
        flips.Advance(bought.Id, now.AddMinutes(-40));
        var selling = flips.Track("Memory of Reverence", "Chaos Orb", 8, 43, 62, now.AddHours(-5));
        flips.Advance(selling.Id, now.AddHours(-3));
        flips.Advance(selling.Id, now.AddHours(-3));
        flips.Update(flips.For("Memory of Reverence", "Chaos Orb")! with { Sold = 3 });
        var gone = flips.Track("Prismatic Catalyst", "Chaos Orb", 60, 16, 19, now.AddMinutes(-50));
        flips.Update(gone with { Missing = true, Filled = 22 });
        var outbid = flips.Track("Silver Oil", "Chaos Orb", 15, 44, 55, now.AddHours(-4));
        flips.Update(outbid with { Standing = "outbid" });
        var model = OrdersModel.From(flips.Open, now, _ => 40);
        using var renderer = new PanelRenderer();
        PngOut.Write(outPath, renderer.RenderOrders(model, out _));
        PngOut.Write(Path.ChangeExtension(outPath, ".widget.png"), renderer.RenderWidget(false, false, ordersOpen: true, orders: model.Rows.Count));
        File.WriteAllLines(outPath + ".txt", model.ToTextLines());
        return 0;
    }

    /// <summary>Offline: the flip list and the bar as PNGs, the list also as text (<c>&lt;out&gt;.txt</c>). No window.</summary>
    static int RunScan(string outPath, string? league)
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "poe-flip");
        using var feed = new PoeFlip.Market.MarketFeed(dir, league);
        feed.EnsureFresh(DateTime.UtcNow);
        for (int i = 0; i < 600 && feed.Current is null && feed.Error is null; i++) Thread.Sleep(100);
        var model = feed.Current is { } market
            ? FlipListModel.From(market, new PoeFlip.Market.LiveChecks(Path.Combine(dir, "checks.json")), null, DateTime.UtcNow)
            : FlipListModel.Message("Market data unavailable: " + feed.Error);
        using var renderer = new PanelRenderer();
        PngOut.Write(outPath, renderer.RenderList(model, out _));
        PngOut.Write(Path.ChangeExtension(outPath, ".widget.png"), renderer.RenderWidget(listOpen: true));
        File.WriteAllLines(outPath + ".txt", model.ToTextLines());
        return 0;
    }

    /// <summary>Offline: screenshot in, panel PNG and its text (<c>&lt;out&gt;.txt</c>) out. No window.</summary>
    /// <param name="held">"qty@price": pretend I already hold that many of the item (chaos pairs), to see the exit advice.</param>
    static int RunFixture(string png, string outPath, string? league, string? held = null)
    {
        var reader = new FaustusReader();
        var image = Bitmap.Load(png);
        // Wait for the market data here (the overlay never does) so the offline panel shows volume.
        using var feed = new PoeFlip.Market.MarketFeed(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "poe-flip"), league);
        feed.EnsureFresh(DateTime.UtcNow);
        for (int i = 0; i < 600 && feed.Current is null && feed.Error is null; i++) Thread.Sleep(100);
        var names = new WindowsNameReader();
        float scale = reader.FindScale(image) ?? 1f;
        var read = reader.Read(image, scale, names);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var cards = OrderCardFinder.Find(names, image, read, scale);
        long cardMs = clock.ElapsedMilliseconds;
        var flips = new PoeFlip.Market.FlipBook(null);
        if (held?.Split('@') is [var q, var at] && long.TryParse(q, out var qty)
            && decimal.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, out var paid))
        {
            string item = new Pipeline(feed: feed).Process(read, DateTime.UtcNow, []).Panel.Title;
            flips.Track(item, "Chaos Orb", qty, paid, paid, DateTime.UtcNow.AddMinutes(-20), PoeFlip.Market.FlipState.Holding);
        }
        var result = new Pipeline(feed: feed, flips: flips).Process(read, DateTime.UtcNow, cards);
        using var renderer = new PanelRenderer();
        PngOut.Write(outPath, renderer.Render(result.Panel));
        PngOut.Write(Path.ChangeExtension(outPath, ".details.png"), renderer.Render(result.Details));
        File.WriteAllLines(outPath + ".txt", [.. result.Panel.ToTextLines(), "---- details ----", .. result.Details.ToTextLines(),
            $"---- cards (scale {scale:0.000}, {cardMs} ms) ----", .. cards.Select(c => $"{c.Wanted} <-> {c.Offered} at {c.X},{c.Y}"),
            "---- flips ----", .. OrdersModel.From(flips.Open, DateTime.UtcNow).ToTextLines()]);
        return 0;
    }
}
