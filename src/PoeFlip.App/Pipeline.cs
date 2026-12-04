using PoeFlip.Core;
using PoeFlip.Market;
using PoeFlip.Vision;

namespace PoeFlip.App;

/// <summary>What one read turned into: the panel, plus short facts for the log.</summary>
/// <param name="Panel">The short answer.</param>
/// <param name="Details">The full panel: depth, amounts to type, volume, warnings, ladder.</param>
public sealed record PipelineResult(PanelModel Panel, PanelModel Details, string Verdict, float Confidence, int Lists, Check? Check = null)
{
    public PipelineResult(PanelModel status, float confidence, int lists) : this(status, status, "-", confidence, lists) { }
}

/// <summary>The facts of one live look, for the survey card and the log.</summary>
public sealed record Check(string Item, string Money, decimal Buy, decimal Sell, decimal MarginPct, bool Yes, decimal? ProfitPerHour);

/// <summary>Read -> book -> analysis -> panel. Keeps the last book so the two views of a pair can be merged.</summary>
public sealed class Pipeline
{
    // Exact matches score 1; correct reads at other UI scales score about 0.6 and up.
    public const float MinConfidence = 0.55f;
    static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(60);
    static readonly string[] Money = ["Chaos Orb", "Divine Orb"];

    readonly AnalysisSettings _settings;
    Book? _last;
    DateTime _lastAt;

    readonly MarketFeed? _feed;
    readonly LiveChecks? _checks;
    readonly SurveyLog? _log;

    public Pipeline(AnalysisSettings? settings = null, MarketFeed? feed = null, LiveChecks? checks = null, SurveyLog? log = null) =>
        (_settings, _feed, _checks, _log) = (settings ?? new AnalysisSettings(), feed, checks, log);

    /// <summary>Snaps OCR text to a money name, else to the name of something that trades on the exchange.</summary>
    string ResolveName(string text) =>
        ItemNames.Closest(text, Money)
        ?? (_feed?.Current is { } market ? ItemNames.Closest(text, market.Names) : null)
        ?? text.Trim();

    public PipelineResult Process(ScreenRead read, DateTime now)
    {
        if (read.Lists.Count == 0)
            return new(PanelModel.Status("No trade lists found"), read.Confidence, 0);
        if (read.Confidence < MinConfidence)
            return new(PanelModel.Status($"Unreadable (confidence {read.Confidence:0.00})"), read.Confidence, read.Lists.Count);

        Book book;
        try { book = Books.FromView(read.ToRawView(ResolveName)); }
        catch (Exception e) when (e is NotSupportedException or ArgumentException or FormatException or InvalidOperationException)
        {
            return new(PanelModel.Status(e.Message), read.Confidence, read.Lists.Count);
        }

        string? status = null;
        if (_last is { } old && old.Item == book.Item && old.Money == book.Money
            && now - _lastAt < MergeWindow && (book.Asks.Count == 0 || book.Bids.Count == 0))
        {
            // Keep the older timestamp: the carried-over side must not live on forever.
            book = Books.Merge(old, book);
            status = "Merged with the earlier look at this pair";
        }
        else
            _lastAt = now;
        _last = book;

        // Volume is at least an hour old by the time GGG publishes it; the note says how old.
        _feed?.EnsureFresh(now);
        var market = _feed?.Current;
        var volume = market?.Volume(book.Item, book.Money, now);
        string? note = volume is not null ? $" (avg of {volume.Hours} h, {Age(volume.AgeMinutes)} old)"
                     : _feed is null ? null
                     : market is null ? (_feed.Error is { } error ? "unavailable: " + error : "loading")
                     : "unknown for this item";

        var analysis = Analyser.Analyse(book, _settings, itemsPerHour: volume?.ItemsPerHour);
        // Remembered for the flip list: what this pair looked like live.
        Check? check = null;
        if (analysis.MarginPct is { } margin)
        {
            bool yes = analysis.Verdict == Verdict.Go;
            _checks?.Record(book.Item, book.Money, yes, margin, now);
            check = new Check(book.Item, book.Money, analysis.SuggestedBuy!.Value, analysis.SuggestedSell!.Value, margin, yes, analysis.ProfitPerHour);
            if (_log is not null)
            {
                var stats = market?.Pairs().FirstOrDefault(p => p.Name == book.Item && p.Money == book.Money);
                _log.Append(new SurveyEntry(now, book.Item, book.Money, _feed?.CategoryOf.GetValueOrDefault(book.Item) ?? "Other",
                    check.Buy, check.Sell, margin, analysis.Verdict.ToString(), volume?.ItemsPerHour, stats?.RangePct,
                    stats is { Imbalance: > 0 } ? Math.Round(stats.Imbalance, 2) : null, analysis.ProfitPerHour));
            }
        }
        return new(PanelModel.Simple(book, analysis), PanelModel.From(book, analysis, status, note), analysis.Verdict.ToString(), read.Confidence, read.Lists.Count, check);
    }

    static string Age(int minutes) => minutes < 90 ? $"{minutes} min" : $"{minutes / 60} h";
}
