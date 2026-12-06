using System.Diagnostics;
using Aerix.Core.Games;
using Xunit;
using Xunit.Abstractions;

namespace Aerix.Tests;

public sealed class GameSectionTests
{
    private readonly ITestOutputHelper _out;
    public GameSectionTests(ITestOutputHelper output) => _out = output;

    private static readonly GameCheckContext Ctx = new(true, 144, 144, 1, 1920, 1080);

    private static Dictionary<string, string> Riot(string quality) => new()
    {
        ["EAresIntSettingName::NvidiaReflexLowLatencySetting"] = "1",
        ["EAresIntSettingName::MaterialQuality"] = quality,
        ["EAresIntSettingName::TextureQuality"] = quality,
        ["EAresIntSettingName::DetailQuality"] = quality,
        ["EAresIntSettingName::UIQuality"] = quality,
    };

    private static readonly Dictionary<string, string> Client = new()
    {
        ["PreferredFullscreenMode"] = "0", ["bUseVSync"] = "False", ["ResolutionSizeX"] = "1920", ["ResolutionSizeY"] = "1080",
    };

    [Fact]
    public void Valorant_PresetsChangeTheTarget()
    {
        // Medium quality with Reflex "On": fine for Balanced, worth changing for Competitive.
        var competitive = ValorantProfile.Evaluate(Riot("1"), Client, Ctx, ValorantProfile.Competitive);
        var balanced = ValorantProfile.Evaluate(Riot("1"), Client, Ctx, ValorantProfile.Balanced);
        var custom = ValorantProfile.Evaluate(Riot("2"), Client, Ctx, ValorantProfile.Custom);

        Assert.Equal(5, competitive.Count(c => c.Status == CheckStatus.Suggestion)); // 4 quality + Reflex Boost
        Assert.DoesNotContain(balanced, c => c.Status == CheckStatus.Suggestion);
        Assert.DoesNotContain(custom, c => c.Status == CheckStatus.Suggestion);
        Assert.All(custom.Where(c => c.Title.Contains("quality")), c => Assert.Equal("Your choice", c.Recommended));

        // Values VALORANT never saved are reported as unknown, not as a problem.
        var unknown = ValorantProfile.Evaluate(new Dictionary<string, string>(), new Dictionary<string, string>(), Ctx, ValorantProfile.Competitive);
        Assert.Contains(unknown, c => c.Title == "Material quality" && c.Status == CheckStatus.Unknown);
        Assert.Contains(unknown, c => c.Title == "VSync" && c.Status == CheckStatus.Unknown);
    }

    [Fact]
    public void Valorant_GuideOnlyForNamedPresets()
    {
        Assert.Empty(ValorantProfile.Guide(ValorantProfile.Custom));
        var comp = ValorantProfile.Guide(ValorantProfile.Competitive);
        Assert.All(comp, g => Assert.Equal(CheckStatus.Guide, g.Status));
        Assert.Equal("Off", comp.First(g => g.Title == "Cast shadows").Recommended);
        Assert.Equal("On", ValorantProfile.Guide(ValorantProfile.Balanced).First(g => g.Title == "Cast shadows").Recommended);
    }

    [Fact]
    public void Roblox_FrameCapAndPresets()
    {
        Assert.Equal(60, RobloxProfile.BestCapFor(60));
        Assert.Equal(60, RobloxProfile.BestCapFor(75));
        Assert.Equal(144, RobloxProfile.BestCapFor(144));
        Assert.Equal(144, RobloxProfile.BestCapFor(180));
        Assert.Equal(240, RobloxProfile.BestCapFor(240));

        var presets = new RobloxProfile().GetPresets(Ctx);
        Assert.Equal(new[] { "Performance", "Balanced", "Quality" }, presets.Select(p => p.Name));
        Assert.All(presets, p => Assert.True(p.CanApply));
        // Presets only touch Roblox settings that exist as tweaks.
        var ids = new[] { "roblox.graphics-quality", "roblox.fullscreen" };
        Assert.All(presets.SelectMany(p => p.Changes), c => Assert.Contains(c.TweakId, ids));
    }

    [Fact]
    public void Roblox_ReadsInstalledSettings()
    {
        var roblox = new RobloxProfile();
        if (!roblox.IsInstalled) { _out.WriteLine("Roblox not installed."); return; }
        foreach (var c in roblox.Check(Ctx)) _out.WriteLine($"{c.Title}: {c.Current} → {c.Recommended} [{c.Status}]");
        _out.WriteLine("exe: " + roblox.ExecutablePath());
    }

    [Fact]
    public void GpuPreference_Parses()
    {
        Assert.Equal(2, GameSystemChecks.ParseGpuPreference("GpuPreference=2;"));
        Assert.Equal(1, GameSystemChecks.ParseGpuPreference("SwapEffectUpgradeEnable=1;GpuPreference=1;"));
        Assert.Null(GameSystemChecks.ParseGpuPreference("SwapEffectUpgradeEnable=1;"));
        Assert.Null(GameSystemChecks.ParseGpuPreference(null));
    }

    [Fact]
    public void GameProcessMonitor_MeasuresARunningProcess()
    {
        Assert.Equal(1234, GameProcessMonitor.ParsePid("pid_1234_luid_0x00000000_0x0000D1A2_phys_0_eng_0_engtype_3D"));
        Assert.Null(GameProcessMonitor.ParsePid("luid_0x0"));

        using var self = Process.GetCurrentProcess();
        using var monitor = new GameProcessMonitor(new[] { self.ProcessName });
        monitor.Sample();
        var spin = Stopwatch.StartNew();
        while (spin.ElapsedMilliseconds < 300) { } // some CPU work to measure
        var usage = monitor.Sample();
        _out.WriteLine($"{usage.ProcessCount} process(es), CPU {usage.CpuPercent:0.0}%, {usage.MemoryBytes / 1048576} MB, GPU {usage.GpuPercent?.ToString("0.0") ?? "n/a"}");
        Assert.True(usage.IsRunning);
        Assert.True(usage.MemoryBytes > 0);
        Assert.True(usage.CpuPercent > 0);

        using var none = new GameProcessMonitor(new[] { "no-such-game-aerix" });
        Assert.False(none.Sample().IsRunning);
    }

    [Fact]
    public void SystemChecks_ForBothGames()
    {
        foreach (var game in new GameProfile[] { new RobloxProfile(), new ValorantProfile() })
        {
            var checks = GameSystemChecks.Run(game, Ctx with { GpuCount = 2 });
            foreach (var c in checks) _out.WriteLine($"{game.Name} · {c.Title}: {c.Current} [{c.Status}]");
            Assert.Contains(checks, c => c.Title == "Graphics card used");
        }
    }
}
