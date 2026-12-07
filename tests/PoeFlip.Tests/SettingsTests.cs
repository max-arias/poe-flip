using System.Text.Json.Nodes;
using PoeFlip.Market;

namespace PoeFlip.Tests;

public class SettingsTests
{
    [Theory]
    [InlineData("v0.2.0", true)]
    [InlineData("0.1.1", true)]
    [InlineData("v0.1.0", false)]
    [InlineData("v0.1", false)]
    [InlineData("v0.0.9", false)]
    [InlineData("v0.3.0-beta", true)]
    [InlineData("latest", false)]
    public void Update_check_compares_release_tags_with_the_running_version(string tag, bool newer) =>
        Assert.Equal(newer, UpdateCheck.IsNewer(tag, new Version(0, 1, 0)));

    [Fact]
    public void Saving_keeps_keys_the_app_does_not_know_and_bad_values_fall_back()
    {
        var dir = Directory.CreateTempSubdirectory("poeflip-settings").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, AppSettings.FileName), """{"budget":"lots","surveyMin":50,"surveyMax":20,"custom":7}""");
            var loaded = AppSettings.Load(dir);
            Assert.Equal(new AppSettings(), loaded);     // a text budget and an upside-down band are ignored

            (loaded with { Budget = 800, League = "Standard" }).Save(dir);
            var root = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, AppSettings.FileName)))!;
            Assert.Equal(7, root["custom"]!.GetValue<int>());
            Assert.Equal(new AppSettings { Budget = 800, League = "Standard" }, AppSettings.Load(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Settings_window_rejects_a_band_whose_max_is_not_above_its_min()
    {
        Assert.Null(AppSettings.Parse("500", "100", "100", "25", "", "1000", out var error));
        Assert.NotNull(error);
    }
}
