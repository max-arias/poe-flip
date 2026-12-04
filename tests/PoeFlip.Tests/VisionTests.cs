using PoeFlip.Core;
using PoeFlip.Vision;
using PoeFlip.WinOcr;

namespace PoeFlip.Tests;

public class VisionTests
{
    static readonly FaustusReader Reader = new();
    static readonly WindowsNameReader Names = new();

    /// <summary>Screenshot in, exactly the hand-transcribed values out. Fixture 03 is at another UI scale and is covered in CoreTests.</summary>
    [Theory]
    [InlineData("05")]
    [InlineData("06")]
    [InlineData("10")]   // untitled single list
    [InlineData("11")]   // "No Stock", Competing only
    [InlineData("12")]
    [InlineData("13")]
    [InlineData("15")]
    [InlineData("16")]
    public void Screenshot_reads_exactly_as_transcribed(string fixture)
    {
        var read = Reader.Read(Bitmap.Load(Fixtures.Png(fixture)), Names);
        var view = read.ToRawView(text => ItemNames.Closest(text, Fixtures.KnownNames) ?? $"?{text}");

        Fixtures.AssertSame(Fixtures.View(fixture), view);
        Assert.True(read.Confidence > 0.95f, $"confidence {read.Confidence}");
    }

    [Fact]
    public void A_screen_without_the_trade_lists_reads_as_nothing()
    {
        var read = Reader.Read(Bitmap.Load(Fixtures.Png("01")), Names);

        Assert.Empty(read.Lists);
    }
}
