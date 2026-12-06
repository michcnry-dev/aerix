using Aerix.Core.Games;
using Aerix.Core.Tweaks.Implementations;
using Xunit;

namespace Aerix.Tests;

public sealed class WindowsSettingsTests
{
    [Fact]
    public void LightVisualEffects_ReadsCurrentStateWithoutChangingIt()
    {
        var tweak = new LightVisualEffectsTweak();
        var raw = tweak.CaptureState();
        Assert.Equal(9, raw.Split(';').Length);
        Assert.Equal(raw, tweak.CaptureState()); // reading twice changes nothing
        Assert.False(string.IsNullOrEmpty(tweak.DescribeState(raw)));
    }

    [Theory]
    [InlineData("menu=0;menufade=0;combo=0", "off", "Off")]
    [InlineData("menu=1;menufade=1;combo=1", "on", "On")]
    [InlineData("menu=1;menufade=0;combo=1", null, "2 of 3 on")]
    public void LightVisualEffects_MatchesAndDescribesStates(string raw, string? option, string description)
    {
        var tweak = new LightVisualEffectsTweak();
        Assert.Equal(option, tweak.MatchOption(raw));
        Assert.Equal(description, tweak.DescribeState(raw));
    }

    [Fact]
    public void FeatureChecks_SuggestLimitingInternetUpdateSharing()
    {
        var checks = WindowsSettingsChecks.Run(new DeliveryOptimizationInfo("Internet", 1000));
        var dO = Assert.Single(checks, c => c.Title == "Sharing Windows updates");
        Assert.Equal(CheckStatus.Suggestion, dO.Status);

        var lan = WindowsSettingsChecks.Run(new DeliveryOptimizationInfo("Lan", 0));
        Assert.Equal(CheckStatus.Good, lan.Single(c => c.Title == "Sharing Windows updates").Status);
    }

    [Fact]
    public void FeatureChecks_AllLinkToSettings()
    {
        foreach (var c in WindowsSettingsChecks.Run(null))
            Assert.StartsWith("ms-settings:", c.ActionUri);
    }
}
