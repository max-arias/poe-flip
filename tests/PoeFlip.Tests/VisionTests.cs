using PoeFlip.Core;
using PoeFlip.Vision;
using PoeFlip.WinOcr;

namespace PoeFlip.Tests;

public class VisionTests
{
    static readonly FaustusReader Reader = new();
    static readonly WindowsNameReader Names = new();

    /// <summary>Screenshot in, exactly the hand-transcribed values out. 03 and 17 were taken at other window sizes (UI scale).</summary>
    [Theory]
    [InlineData("03", null)]   // full sweep for the scale
    [InlineData("17", null)]
    [InlineData("18", 1.1f)]   // ratio and stock nearly touching
    [InlineData("05", 1f)]
    [InlineData("06", 1f)]
    [InlineData("10", 1f)]     // untitled single list
    [InlineData("11", 1f)]     // "No Stock", Competing only
    [InlineData("12", 1f)]
    [InlineData("13", 1f)]
    [InlineData("15", 1f)]
    [InlineData("16", 0.96f)]  // hint a little off, as after a window resize
    public void Screenshot_reads_exactly_as_transcribed(string fixture, float? scaleHint)
    {
        var image = Bitmap.Load(Fixtures.Png(fixture));
        var scale = Reader.FindScale(image, scaleHint);
        Assert.NotNull(scale);
        var read = Reader.Read(image, scale.Value, Names);
        var view = read.ToRawView(text => ItemNames.Closest(text, Fixtures.KnownNames) ?? $"?{text}");

        Fixtures.AssertSame(Fixtures.View(fixture), view);
        Assert.True(read.Confidence > 0.55f, $"confidence {read.Confidence}");
    }

    [Fact]
    public void A_screen_without_the_trade_lists_reads_as_nothing()
    {
        var image = Bitmap.Load(Fixtures.Png("01"));

        Assert.Null(Reader.FindScale(image));
        Assert.Empty(Reader.Read(image, 1f, Names).Lists);
    }

    [Fact]
    public void Order_card_amounts_are_found_and_numbers_under_the_trade_lists_are_not()
    {
        // Fixture 15: one card, "670 <-> 24"; the lists beside it are full of numbers.
        var image = Bitmap.Load(Fixtures.Png("15"));
        var read = Reader.Read(image, 1f, Names);
        var popups = read.Lists.Select(l => (l.AnchorX - 50, l.AnchorX + 215)).ToList();

        var cards = OrderCards.Find(Names.ReadWords(image, 0, 0, image.Width, image.Height), popups, 1f);

        var card = Assert.Single(cards);
        Assert.Equal((670L, 24L), (card.Wanted, card.Offered));
    }
}
