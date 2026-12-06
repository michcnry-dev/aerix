using Aerix.Core.Backup;
using Aerix.Core.Network;
using Aerix.Core.Tweaks;
using Aerix.Core.Tweaks.Implementations;
using Xunit;

namespace Aerix.Tests;

/// <summary>
/// Tests that touch the real system. The round-trip test changes two cosmetic, per-user
/// settings and immediately restores them, so it only runs when the environment variable
/// AERIX_INTEGRATION=1 is set.
/// </summary>
public sealed class IntegrationTests
{
    private static bool Enabled => Environment.GetEnvironmentVariable("AERIX_INTEGRATION") == "1";

    [Fact]
    public void RealCosmeticTweaks_ApplyAndRestore_RoundTrip()
    {
        if (!Enabled) return;

        var path = Path.Combine(Path.GetTempPath(), "AerixTests", Guid.NewGuid().ToString("N"), "backups.json");
        var tweaks = new Tweak[] { new AnimationEffectsTweak(), new MinimizeAnimationTweak() };
        var engine = new TweakEngine(tweaks, new BackupStore(path), () => false);

        foreach (var tweak in tweaks)
        {
            var original = tweak.CaptureState();
            var target = tweak.MatchOption(original) == "on" ? "off" : "on";

            var applied = engine.Apply(tweak, target);
            Assert.True(applied.Success && applied.Verified, $"{tweak.Id}: {applied.Message}");
            Assert.Equal(target, tweak.MatchOption(tweak.CaptureState()));

            var restored = engine.Restore(tweak);
            Assert.True(restored.Success, $"{tweak.Id}: {restored.Message}");
            Assert.Equal(original, tweak.CaptureState());
        }
    }

    [Fact]
    public async Task Ping_Loopback_ReportsStats()
    {
        var stats = await new NetworkDiagnostics().PingAsync("127.0.0.1", 3, null, CancellationToken.None);
        Assert.Equal(3, stats.Sent);
        Assert.Equal(3, stats.Received);
        Assert.Equal(0, stats.LossPercent);
    }

    [Fact]
    public void Adapters_CanBeEnumerated()
    {
        var adapters = new NetworkDiagnostics().GetActiveAdapters();
        Assert.NotNull(adapters);
    }
}
