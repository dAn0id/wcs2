using System.Text.Json;
using WCS2.Config;
using WCS2.Services;
using Xunit;

namespace WCS2.Tests;

public class DamageNumbersTests
{
    [Fact]
    public void OlderConfigsEnableNumbersAndExplicitOffSurvivesRoundTrip()
    {
        Assert.True(JsonSerializer.Deserialize<WcsConfig>("{}")!.DamageNumbersEnabled);
        var config = JsonSerializer.Deserialize<WcsConfig>("{\"damage_numbers_enabled\":false}")!;
        Assert.False(config.DamageNumbersEnabled);
        Assert.False(JsonSerializer.Deserialize<WcsConfig>(JsonSerializer.Serialize(config))!.DamageNumbersEnabled);
    }

    [Theory]
    [InlineData(1, 0xffffff)]
    [InlineData(35, 0xffffff)]
    [InlineData(36, 0xffdc00)]
    [InlineData(75, 0xffdc00)]
    [InlineData(76, 0xff0000)]
    public void ColorFollowsOriginalThresholds(int damage, int rgb)
        => Assert.Equal(rgb, DamageNumbers.DamageColor(damage).ToArgb() & 0xffffff);

    [Fact]
    public void OptOutFollowsSteamIdAndSurvivesRoundCleanup()
    {
        var numbers = new DamageNumbers();
        Assert.True(numbers.Visible(100));
        Assert.False(numbers.Toggle(100, 1));
        numbers.Clear();
        Assert.True(numbers.Visible(200));
        Assert.False(numbers.Visible(100));
        Assert.True(numbers.Toggle(100, 2));
        Assert.True(numbers.Visible(100));
    }
}
