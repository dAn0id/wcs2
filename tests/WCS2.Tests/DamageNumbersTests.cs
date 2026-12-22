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
        Assert.Equal(100f, JsonSerializer.Deserialize<WcsConfig>("{}")!.DamageNumbersSize);
        var config = JsonSerializer.Deserialize<WcsConfig>("{\"damage_numbers_enabled\":false}")!;
        Assert.False(config.DamageNumbersEnabled);
        Assert.False(JsonSerializer.Deserialize<WcsConfig>(JsonSerializer.Serialize(config))!.DamageNumbersEnabled);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(28, 28)]
    [InlineData(73.5f, 73.5f)]
    [InlineData(100, 100)]
    [InlineData(250, 250)]
    [InlineData(0, 100)]
    [InlineData(251, 100)]
    [InlineData(float.NaN, 100)]
    public void SizeIsValidatedAndSaved(float input, float expected)
    {
        var config = new WcsConfig { DamageNumbersSize = input };
        config.ValidateAndSanitize();
        var json = JsonSerializer.Serialize(config);
        Assert.Contains("\"damage_numbers_size\"", json);
        Assert.Equal(expected, JsonSerializer.Deserialize<WcsConfig>(json)!.DamageNumbersSize);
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
