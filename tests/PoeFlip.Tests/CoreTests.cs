using PoeFlip.Core;

namespace PoeFlip.Tests;

public class CoreTests
{
    [Fact]
    public void Dot_is_decimal_in_ratios_and_thousands_in_stock()
    {
        var list = FaustusText.ParseList([("1:27.50", "3.000"), ("1 : 33.33", "43.886"), ("<1:71", "209")]);

        Assert.Equal([new TradeRow(new Ratio(1, 27.5m), 3000), new TradeRow(new Ratio(1, 33.33m), 43886)], list.Rows);
        Assert.Equal(new AggregateRow('<', new Ratio(1, 71), 209), list.Aggregate);
    }

    [Fact]
    public void Fixture_15_gives_the_expected_analysis()
    {
        var a = Analyser.Analyse(Books.FromView(Fixtures.View("15")));
        var e = Fixtures.Entry("15").GetProperty("expected_analysis");

        Assert.Equal(e.GetProperty("best_bid_chaos").GetDecimal(), a.BestBid!.Price);
        Assert.Equal(e.GetProperty("best_bid_depth_items").GetDecimal(), a.BestBid.Items);
        Assert.Equal(e.GetProperty("best_ask_chaos").GetDecimal(), a.BestAsk!.Price);
        Assert.Equal(e.GetProperty("best_ask_depth_items").GetDecimal(), a.BestAsk.Items);
        Assert.Equal(e.GetProperty("suggested_buy").GetDecimal(), a.SuggestedBuy);
        Assert.Equal(e.GetProperty("suggested_sell").GetDecimal(), a.SuggestedSell);
        Assert.Equal(e.GetProperty("profit_per_item").GetDecimal(), a.ProfitPerItem);
        Assert.Equal(e.GetProperty("margin_pct").GetDecimal(), a.MarginPct);
        Assert.Equal(Verdict.Go, a.Verdict);
        // The 1:3 and 1:2 bids are lowballs; the best ask has only 4 items.
        Assert.Contains(a.Warnings, w => w.Kind == WarningKind.LowballsIgnored);
        Assert.Contains(a.Warnings, w => w.Kind == WarningKind.ThinAsk);
        Assert.DoesNotContain(a.Bids, l => l.Price < 25);
        // Exact amounts to type keep the suggested prices.
        Assert.Equal(51m, (decimal)a.Buy!.HaveAmount / a.Buy.WantAmount);
        Assert.Equal(67m, (decimal)a.Sell!.WantAmount / a.Sell.HaveAmount);
        Assert.Equal("Chaos Orb", a.Buy.Have);
    }

    [Fact]
    public void Buying_and_selling_views_of_one_pair_give_the_same_book()
    {
        // Available on one side is Competing on the other.
        Book buy = Books.FromView(Fixtures.View("15")), sell = Books.FromView(Fixtures.View("16"));

        Assert.Equal(buy.Item, sell.Item);
        Assert.Equal(buy.Asks, sell.Asks);
        Assert.Equal(buy.Bids, sell.Bids);
        Assert.Equal(buy.Asks, Books.Merge(buy, sell).Asks);

        // Fixtures 12/13 were taken moments apart (one stock changed), so only the prices must agree.
        Book b12 = Books.FromView(Fixtures.View("12")), b13 = Books.FromView(Fixtures.View("13"));
        Assert.Equal(b12.Asks.Select(l => l.Price), b13.Asks.Select(l => l.Price));
        Assert.Equal(b12.Bids.Select(l => l.Price), b13.Bids.Select(l => l.Price));
    }

    [Fact]
    public void Cheap_items_quoted_as_items_per_chaos_normalise_to_price_per_item()
    {
        var book = Books.FromView(Fixtures.View("03"));   // 1 chaos : 1.32 scouring

        Assert.Equal("Orb of Scouring", book.Item);
        Assert.Equal(0.758m, Math.Round(book.Bids[0].Price, 3));
        Assert.Equal(12540m, Math.Round(book.Bids[0].Items));       // 9.500 chaos of buyers at 0.758
        Assert.Equal(0.769m, Math.Round(book.Asks[0].Price, 3));    // 1 : 1.30, stock already in items
        Assert.Equal(13449m, book.Asks[0].Items);
    }

    [Fact]
    public void One_sided_books_are_read_but_not_tradeable()
    {
        // Fixture 10: untitled single list = Available (divine buyers). Fixture 11: same orders seen as Competing.
        Book selling = Books.FromView(Fixtures.View("10")), buying = Books.FromView(Fixtures.View("11"));

        Assert.Empty(selling.Asks);
        Assert.Equal(0.4m, selling.Bids[0].Price);                   // 1 divine : 2.5 embers
        Assert.Equal(selling.Bids, buying.Bids);
        Assert.Equal(Verdict.NoData, Analyser.Analyse(selling).Verdict);
    }

    [Fact]
    public void An_order_already_inside_the_spread_is_called_out()
    {
        // Fixture 12: bid 24.5 against ask 25, with the next bid at 21.
        var a = Analyser.Analyse(Books.FromView(Fixtures.View("12")));

        Assert.Equal(Verdict.Skip, a.Verdict);
        Assert.Contains(a.Warnings, w => w.Kind == WarningKind.InsideSpread);
        Assert.Null(a.Buy);
    }

    [Fact]
    public void Own_order_far_above_the_next_buyer_is_overbidding()
    {
        // Fixture 15's order card: bidding 27.92 when the next buyer is at 23.
        var card = new OrderCard(OrderSide.Buying, 0, 670, 24, new Ratio(27.92m, 1), new Ratio(23, 1));

        Assert.Equal(WarningKind.Overbidding, Analyser.CheckCard(card, step: 1)!.Kind);
        Assert.Null(Analyser.CheckCard(card with { YourRatio = new Ratio(23.5m, 1) }, step: 1));
    }

    [Theory]
    [InlineData(24.5, 500)]
    [InlineData(51, 500)]
    [InlineData(0.758, 100)]
    public void Amounts_to_type_are_whole_and_keep_the_price(double price, double budget)
    {
        var (items, money) = Analyser.Amounts((decimal)price, (decimal)budget);

        Assert.True(items > 0 && money > 0 && money <= (decimal)budget);
        Assert.Equal((double)price, (double)money / items, 0.005);
    }

    [Fact]
    public void Ocr_names_snap_to_the_known_list()
    {
        Assert.Equal("Tattoo of the Arohongui Warmonger", ItemNames.Closest("Tattoo of the Arohongui Warm0nger", Fixtures.KnownNames));
        Assert.Null(ItemNames.Closest("Place Order", Fixtures.KnownNames));
    }

    [Fact]
    public void A_wide_spread_that_nobody_trades_through_is_not_a_go()
    {
        var book = Books.FromView(Fixtures.View("15"));
        Assert.Equal(Verdict.Go, Analyser.Analyse(book, itemsPerHour: 200).Verdict);

        var slow = Analyser.Analyse(book, itemsPerHour: 3);
        Assert.Equal(Verdict.Marginal, slow.Verdict);
        Assert.Contains(slow.Warnings, w => w.Kind == WarningKind.SlowTrades);

        var dead = Analyser.Analyse(book, itemsPerHour: 0);
        Assert.Equal(Verdict.Skip, dead.Verdict);
        Assert.Contains(dead.Warnings, w => w.Kind == WarningKind.NoTrades);
    }

    [Fact]
    public void Hourly_digests_average_into_items_per_hour_by_display_name()
    {
        const string hour = """
            {"next_change_id":1,"markets":[
              {"league":"Covens","market_pair":["T","C"],"volume_traded":{"T":30,"C":1500}},
              {"league":"Standard","market_pair":["T","C"],"volume_traded":{"T":999,"C":1}}]}
            """;
        var names = new Dictionary<string, string> { ["T"] = "Tattoo", ["C"] = "Chaos Orb", ["D"] = "Divine Orb" };
        var parsed = PoeFlip.Market.Digest.Parse(System.Text.Encoding.UTF8.GetBytes(hour))["Covens"];
        var now = new DateTime(2026, 12, 4, 12, 30, 0, DateTimeKind.Utc);
        var market = new PoeFlip.Market.MarketData("Covens", [parsed, []], names, now.AddMinutes(-30));

        Assert.Equal(15m, market.Volume("Tattoo", "Chaos Orb", now)!.ItemsPerHour);   // 30 over two hours
        Assert.Null(market.Volume("Tattoo", "Divine Orb", now));                       // divine never seen: unknown, not zero
    }

    [Fact]
    public void Flip_candidates_rank_by_range_and_live_checks_overrule()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        PoeFlip.Market.PairStats Pair(string name, decimal price, decimal perHour, decimal range, string money = "Chaos Orb") =>
            new(name, money, 3, perHour, perHour * price, price, range);
        var pairs = new[]
        {
            Pair("Cheap", 4, 100000, 60),            // under 10c: the digest's ratios are whole numbers there
            Pair("Mirror-ish", 9000, 100, 30),       // too dear to flip
            Pair("Busy", 100, 1000, 15),
            Pair("Wide", 300, 20, 25),               // widest range: first, whatever the volume
            Pair("Odd trades", 100, 100, 900),       // someone sold for 1c: not a spread
            Pair("Stable", 200, 5000, 3),            // busy but the price barely moves
            Pair("Rejected", 500, 100, 30),          // would lead, but was just checked live and failed
            Pair("In divine", 12, 1, 40, "Divine Orb"),   // too few items per hour
            Pair("Divine ok", 12, 10, 20, "Divine Orb"),  // 12 div = 2,400c at 200c per divine: under the price cap
        };
        PoeFlip.Market.LiveCheck? Live(string item, string money) =>
            item == "Rejected" ? new(false, 1.5m, now.AddMinutes(-5)) : null;

        var names = PoeFlip.Market.FlipScanner.Rank(pairs, chaosPerDivine: 200, liveCheck: Live, now: now).Select(c => c.Name).ToList();

        Assert.Equal(["Wide", "Divine ok", "Busy", "Rejected"], names);
    }

    [Fact]
    public void Survey_picks_stay_in_the_price_band_and_go_round_the_categories()
    {
        PoeFlip.Market.PairStats Pair(string name, decimal price, decimal perHour, string money = "Chaos Orb") =>
            new(name, money, 3, perHour, perHour * price, price, 20);
        var pairs = new[]
        {
            Pair("Essence A", 12, 3000), Pair("Essence B", 11, 2500), Pair("Essence C", 13, 2000),   // the busiest category
            Pair("Tattoo A", 30, 300), Pair("Tattoo B", 40, 100),
            Pair("Catalyst A", 18, 200),
            Pair("Too cheap", 5, 9000), Pair("Too dear", 150, 9000), Pair("Too slow", 50, 5),
            Pair("Checked", 20, 5000), Pair("In divine", 20, 5000, "Divine Orb"),
        };

        var picks = PoeFlip.Market.SurveyPlan.Pick(pairs, name => name.Split(' ')[0], name => name == "Checked",
            new PoeFlip.Market.SurveySettings { Min = 10, Max = 100, Count = 5 });

        // One from each category before a second from any, however busy the first category is.
        Assert.Equal(["Essence A", "Tattoo A", "Catalyst A", "Essence B", "Tattoo B"], picks.Select(p => p.Name));
    }

    // Max's Tainted Catalyst screenshot: his own buy order (10 for 350c) is the top line of the buyers' list.
    static Book TaintedCatalyst() => Books.FromView(new RawView("Tainted Catalyst", "Chaos Orb", null,
        FaustusText.ParseList([("1:52", "69"), ("1:53", "34"), ("1:54", "22")]),
        FaustusText.ParseList([("1:35", "350"), ("1:34", "136"), ("1:33", "2.871")])));

    [Fact]
    public void My_own_order_is_recognised_by_its_card_and_left_out_of_the_advice()
    {
        var book = TaintedCatalyst();

        Assert.Equal((OrderSide.Buying, 10L, 35m), Books.MatchCard(book, wanted: 10, offered: 350));
        Assert.Null(Books.MatchCard(book, wanted: 670, offered: 24));       // a card for some other pair

        var clean = Books.WithoutOwn(book, OrderSide.Buying, 35, 10, out var level);
        Assert.Equal(10m, level);
        var a = Analyser.Analyse(clean);
        Assert.Equal(35m, a.SuggestedBuy);                                  // one above the next buyer (34), not above myself
    }

    [Fact]
    public void A_shrunken_level_at_my_price_shows_how_much_has_filled_and_none_that_the_order_is_gone()
    {
        var book = TaintedCatalyst();

        // I wanted 20 at 35 but only 10 items' worth stands there: at least 10 are bought.
        Books.WithoutOwn(book, OrderSide.Buying, 35, 20, out var level);
        Assert.Equal(10m, level);

        Books.WithoutOwn(book, OrderSide.Buying, 36, 10, out var none);
        Assert.Null(none);
    }

    [Fact]
    public void A_flip_goes_from_buying_to_sold_and_then_leaves_the_open_list()
    {
        var t = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        var flips = new PoeFlip.Market.FlipBook(null);
        var f = flips.Track("Tainted Catalyst", "Chaos Orb", 10, 35, 51, t);

        // Tracking the same pair again corrects the open flip; it does not add a second one.
        flips.Track("Tainted Catalyst", "Chaos Orb", 12, 35, 51, t);
        Assert.Equal(12, Assert.Single(flips.Open).Qty);

        Assert.Equal(PoeFlip.Market.FlipState.Holding, flips.Advance(f.Id, t.AddMinutes(30))!.State);
        Assert.Equal(PoeFlip.Market.FlipState.Selling, flips.Advance(f.Id, t.AddMinutes(31))!.State);
        var done = flips.Advance(f.Id, t.AddHours(2))!;
        Assert.Equal((PoeFlip.Market.FlipState.Done, 51m, 12L), (done.State, done.SellPrice, done.Sold));
        Assert.Empty(flips.Open);
    }

    [Fact]
    public void Cancelling_keeps_what_is_still_mine_and_records_why()
    {
        var t = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        var flips = new PoeFlip.Market.FlipBook(null);

        // A buy that never filled ends the flip.
        var a = flips.Track("A", "Chaos Orb", 10, 35, 51, t);
        var ended = flips.Cancel(a.Id, t.AddHours(3))!;
        Assert.Equal(PoeFlip.Market.FlipState.Cancelled, ended.State);
        Assert.Contains("never filled", Assert.Single(ended.History));

        // A buy that partly filled goes on with the items bought.
        var b = flips.Track("B", "Chaos Orb", 10, 35, 51, t);
        flips.Update(b with { Filled = 4, Standing = "outbid" });
        var kept = flips.Cancel(b.Id, t.AddHours(1))!;
        Assert.Equal((PoeFlip.Market.FlipState.Holding, 4L), (kept.State, kept.Qty));
        Assert.Contains("outbid", kept.History[0]);

        // A cancelled sell goes back to "to be listed" with what is not sold, and keeps the buy price.
        flips.Advance(b.Id, t.AddHours(2));
        flips.Update(flips.For("B", "Chaos Orb")! with { Sold = 1, Standing = "undercut" });
        var relist = flips.Cancel(b.Id, t.AddHours(5))!;
        Assert.Equal((PoeFlip.Market.FlipState.Holding, 3L, 35m), (relist.State, relist.Qty, relist.BuyPrice));
        Assert.Equal(2, relist.History.Count);
    }

    [Fact]
    public void An_order_is_stale_when_it_waits_much_longer_than_the_volume_needs()
    {
        var t = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        var f = new PoeFlip.Market.Flip("x", "A", "Chaos Orb", 10, 35, 51, PoeFlip.Market.FlipState.Buying, t);

        Assert.False(f.IsStale(1000, t.AddMinutes(25)));    // busy market: still gets half an hour
        Assert.True(f.IsStale(1000, t.AddMinutes(40)));
        Assert.False(f.IsStale(20, t.AddMinutes(80)));      // 10 items at 20/h: about 1.5 h allowed
        Assert.True(f.IsStale(20, t.AddHours(2)));
        Assert.True(f.IsStale(null, t.AddHours(3)));        // volume unknown: 2 h
    }

    [Fact]
    public void The_suggested_quantity_is_what_the_budget_buys_but_no_more_than_the_market_fills_in_two_hours()
    {
        var book = TaintedCatalyst();

        // 500c at 36c each: 13 items for 468c.
        var byBudget = Analyser.Analyse(book).Buy!;
        Assert.Equal((13L, 468L), (byBudget.WantAmount, byBudget.HaveAmount));

        // 20 items/h, a tenth of it mine, two hours: 4 items.
        Assert.Equal(4L, Analyser.Analyse(book, itemsPerHour: 20).Buy!.WantAmount);
    }

    [Fact]
    public void A_card_with_only_its_offered_amount_readable_is_my_buy_order_when_it_is_exactly_a_bid()
    {
        var book = TaintedCatalyst();

        Assert.Equal((OrderSide.Buying, 10L, 35m), Books.MatchCard(book, wanted: 0, offered: 350));
        Assert.Null(Books.MatchCard(book, wanted: 0, offered: 351));
        Assert.Null(Books.MatchCard(book, wanted: 0, offered: 34));         // too small to tell from other numbers on screen
    }
}
