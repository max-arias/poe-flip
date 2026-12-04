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

            if (Opt("--fixture") is { } fixture)
                return RunFixture(fixture, Opt("--out") ?? Path.ChangeExtension(fixture, ".panel.png"), Opt("--league"));

            var options = new AppOptions(
                GameClass: Opt("--class") ?? GameWindow.DefaultClass,
                Title: Opt("--title"),
                DelayMs: uint.TryParse(Opt("--delay-ms"), out var d) ? d : 1000,
                CaptureNow: args.Contains("--capture-now"),
                LogPath: Opt("--log"),
                DumpPath: Opt("--dump"),
                League: Opt("--league"));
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

    /// <summary>Offline: screenshot in, panel PNG and its text (<c>&lt;out&gt;.txt</c>) out. No window.</summary>
    static int RunFixture(string png, string outPath, string? league)
    {
        var reader = new FaustusReader();
        var image = Bitmap.Load(png);
        // Wait for the market data here (the overlay never does) so the offline panel shows volume.
        using var feed = new PoeFlip.Market.MarketFeed(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "poe-flip"), league);
        feed.EnsureFresh(DateTime.UtcNow);
        for (int i = 0; i < 600 && feed.Current is null && feed.Error is null; i++) Thread.Sleep(100);
        var read = reader.Read(image, reader.FindScale(image) ?? 1f, new WindowsNameReader());
        var result = new Pipeline(feed: feed).Process(read, DateTime.UtcNow);
        using var renderer = new PanelRenderer();
        PngOut.Write(outPath, renderer.Render(result.Panel));
        PngOut.Write(Path.ChangeExtension(outPath, ".details.png"), renderer.Render(result.Details));
        File.WriteAllLines(outPath + ".txt", [.. result.Panel.ToTextLines(), "---- details ----", .. result.Details.ToTextLines()]);
        return 0;
    }
}
