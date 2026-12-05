using System.Text.Json;
using System.Text.Json.Serialization;

namespace PoeFlip.Market;

/// <summary>Buying: my buy order is listed. Holding: bought, not yet listed for sale. Selling: my sell order is listed.</summary>
public enum FlipState { Buying, Holding, Selling, Done, Cancelled }

/// <summary>One flip I am running: buy an item at one price, sell it at another.</summary>
/// <param name="BuyPrice">Money per item of my buy order; 0 when the flip was first seen at its sell order.</param>
/// <param name="SellTarget">The price to sell at, as suggested when the flip was tracked.</param>
public sealed record Flip(string Id, string Item, string Money, long Qty, decimal BuyPrice, decimal SellTarget, FlipState State, DateTime TrackedAt)
{
    /// <summary>Items bought so far, as far as the book showed (a lower bound).</summary>
    public long Filled { get; init; }
    /// <summary>Items sold so far (a lower bound).</summary>
    public long Sold { get; init; }
    /// <summary>The sell price planned when the flip was tracked; <c>SellTarget</c> then follows the market.</summary>
    public decimal? PlannedSell { get; init; }
    /// <summary>The price my sell order is listed at, once known.</summary>
    public decimal? SellPrice { get; init; }
    public DateTime? BoughtAt { get; init; }
    public DateTime? ListedAt { get; init; }
    public DateTime? DoneAt { get; init; }
    /// <summary>At the last look my order was not in the book: filled or cancelled. Only the user can say which.</summary>
    public bool Missing { get; init; }
    /// <summary>How my order stood at the last look: "best", "outbid", "undercut", "gap closed", "gone", or empty if never looked at.</summary>
    public string Standing { get; init; } = "";
    /// <summary>Orders of this flip that were cancelled, oldest first: what, after how long, and why.</summary>
    public List<string> History { get; init; } = [];

    /// <summary>When the step the flip is in began.</summary>
    public DateTime Since => State switch
    {
        FlipState.Buying => TrackedAt,
        FlipState.Holding => BoughtAt ?? TrackedAt,
        FlipState.Selling => ListedAt ?? TrackedAt,
        _ => DoneAt ?? TrackedAt,
    };

    /// <summary>
    /// How long the current step may take before it counts as stale. An order should fill within about three
    /// times what the pair's hourly volume would need for it (an assumption: I get a fair share of the trades
    /// while I am the best price), never under 30 minutes or over 6 hours; 2 hours when the volume is unknown.
    /// Bought items waiting to be listed are stale after 30 minutes.
    /// </summary>
    public TimeSpan StaleAfter(decimal? itemsPerHour)
    {
        if (State == FlipState.Holding) return TimeSpan.FromMinutes(30);
        if (itemsPerHour is not { } perHour || perHour <= 0) return TimeSpan.FromHours(2);
        long left = Qty - (State == FlipState.Buying ? Filled : Sold);
        return TimeSpan.FromHours((double)Math.Clamp(3m * left / perHour, 0.5m, 6m));
    }

    public bool IsStale(decimal? itemsPerHour, DateTime now) => now - Since > StaleAfter(itemsPerHour);
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(List<Flip>))]
[JsonSerializable(typeof(Flip))]
partial class FlipJson : JsonSerializerContext;

/// <summary>
/// My open flips, kept in a JSON file; finished ones are also appended to a .jsonl beside it and never trimmed.
/// A null path keeps everything in memory. Safe to call from any thread.
/// </summary>
public sealed class FlipBook(string? path)
{
    readonly Lock _lock = new();
    List<Flip>? _flips;

    public IReadOnlyList<Flip> Open
    {
        get { lock (_lock) return [.. Load().OrderBy(f => f.TrackedAt)]; }
    }

    /// <summary>The open flip of a pair, if there is one.</summary>
    public Flip? For(string item, string money)
    {
        lock (_lock) return Load().FirstOrDefault(f => f.Item == item && f.Money == money);
    }

    /// <summary>Starts a flip, or corrects the open one of the same pair while it is still at the same stage.</summary>
    public Flip Track(string item, string money, long qty, decimal buyPrice, decimal sellTarget, DateTime now, FlipState state = FlipState.Buying)
    {
        lock (_lock)
        {
            var flips = Load();
            var flip = flips.FirstOrDefault(f => f.Item == item && f.Money == money);
            if (flip is null)
                flip = new Flip(Guid.NewGuid().ToString("N")[..8], item, money, qty, buyPrice, sellTarget, state, now)
                { ListedAt = state == FlipState.Selling ? now : null, SellPrice = state == FlipState.Selling ? sellTarget : null };
            else if (flip.State == state)
                flip = flip with { Qty = qty, BuyPrice = buyPrice, SellTarget = sellTarget, Missing = false };
            Put(flip);
            return flip;
        }
    }

    /// <summary>Replaces a flip with a changed copy.</summary>
    public void Update(Flip flip)
    {
        lock (_lock) Put(flip);
    }

    /// <summary>The next stage: bought, then listed for sale, then sold (which closes the flip).</summary>
    public Flip? Advance(string id, DateTime now)
    {
        lock (_lock)
        {
            if (Load().FirstOrDefault(f => f.Id == id) is not { } f) return null;
            var next = f.State switch
            {
                FlipState.Buying => f with { State = FlipState.Holding, Filled = f.Qty, BoughtAt = now, Missing = false },
                FlipState.Holding => f with { State = FlipState.Selling, ListedAt = now, SellPrice = f.SellPrice ?? f.SellTarget, Missing = false },
                _ => f with { State = FlipState.Done, Sold = f.Qty, DoneAt = now, SellPrice = f.SellPrice ?? f.SellTarget, Missing = false },
            };
            Put(next);
            return next;
        }
    }

    /// <summary>
    /// Cancels the order of the step the flip is in, and keeps what is still mine:
    /// a buy with nothing bought ends the flip; a buy that partly filled goes on with the items bought;
    /// a sell goes back to "bought, to be listed" with the items not sold; bought items not yet listed end the flip.
    /// Why it was cancelled is taken from how the order last stood, and kept in the flip's history.
    /// </summary>
    public Flip? Cancel(string id, DateTime now)
    {
        lock (_lock)
        {
            if (Load().FirstOrDefault(f => f.Id == id) is not { } f) return null;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            long progress = f.State == FlipState.Buying ? f.Filled : f.Sold;
            string reason = f.Standing is "outbid" or "undercut" or "gap closed" ? f.Standing
                          : f.State == FlipState.Holding ? "not listed"
                          : progress == 0 ? "never filled" : "partly filled";
            decimal price = f.State == FlipState.Selling ? f.SellPrice ?? f.SellTarget : f.BuyPrice;
            string what = f.State switch { FlipState.Buying => "buy", FlipState.Selling => "sell", _ => "hold" };
            var history = new List<string>(f.History)
                { $"{now:yyyy-MM-dd HH:mm} cancelled {what} of {f.Qty} at {price.ToString("0.##", inv)} after {(int)(now - f.Since).TotalMinutes} min, {progress} done: {reason}" };

            var next = f.State switch
            {
                FlipState.Buying when f.Filled > 0 => f with { State = FlipState.Holding, Qty = f.Filled, BoughtAt = now },
                FlipState.Selling when f.Sold < f.Qty => f with { State = FlipState.Holding, Qty = f.Qty - f.Sold, Sold = 0, SellPrice = null, ListedAt = null, BoughtAt = now },
                _ => f with { State = FlipState.Cancelled, DoneAt = now },
            };
            next = next with { History = history, Missing = false, Standing = "" };
            Put(next);
            return next;
        }
    }

    /// <summary>Stores the flip. One that is finished or cancelled leaves the open list and goes to the history file.</summary>
    void Put(Flip flip)
    {
        var flips = Load();
        flips.RemoveAll(f => f.Id == flip.Id);
        bool closed = flip.State is FlipState.Done or FlipState.Cancelled;
        if (!closed) flips.Add(flip);
        if (path is null) return;
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(flips, FlipJson.Default.ListFlip));
            if (closed)
                File.AppendAllText(Path.ChangeExtension(path, ".jsonl"),
                    JsonSerializer.Serialize(flip, new FlipJson(new JsonSerializerOptions { Converters = { new JsonStringEnumConverter<FlipState>() } }).Flip) + "\n");
        }
        catch (IOException) { }   // the memory copy still serves this run
    }

    List<Flip> Load()
    {
        if (_flips is not null) return _flips;
        _flips = [];
        try
        {
            if (path is not null && File.Exists(path))
                _flips = JsonSerializer.Deserialize(File.ReadAllText(path), FlipJson.Default.ListFlip) ?? [];
        }
        catch (Exception e) when (e is IOException or JsonException) { }
        return _flips;
    }
}
