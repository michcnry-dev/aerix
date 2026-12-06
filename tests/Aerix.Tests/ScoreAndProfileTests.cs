using Aerix.Core.Optimization;
using Aerix.Core.SystemInfo;
using Aerix.Core.Tweaks;
using Xunit;
using Xunit.Abstractions;

namespace Aerix.Tests;

public sealed class ScoreAndProfileTests
{
    private readonly ITestOutputHelper _out;
    public ScoreAndProfileTests(ITestOutputHelper output) => _out = output;

    private static readonly ScanInputs Ideal = new()
    {
        RecommendedTweaks = 4, RecommendedTweaksApplied = 4, CurrentRefreshHz = 144, MaxRefreshHz = 144,
        StartupAppsEnabled = 3, BackgroundCpuPercent = 1, MemoryLoadPercent = 40, TotalMemoryGb = 32,
        SystemDriveFreePercent = 50, SystemDriveFreeBytes = 500L << 30, SystemDriveIsSsd = true, CleanableBytes = 100L << 20,
        GpuDriverAgeDays = 30,
    };

    [Fact]
    public void Score_IdealPcGetsFullMarks()
    {
        var r = PerformanceScore.Evaluate(Ideal);
        Assert.Equal(100, r.Score);
        Assert.Equal("Excellent", r.Rating);
        Assert.Equal(100, r.Categories.Sum(c => c.Max));
        Assert.Single(r.Findings);
        Assert.Equal(FindingKind.Good, r.Findings[0].Kind);
    }

    [Fact]
    public void Score_ProblemsLowerItAndAreExplained()
    {
        var bad = Ideal with
        {
            RecommendedTweaksApplied = 1, WindowsIssues = new[] { "Game Mode is off" }, CurrentRefreshHz = 60,
            StartupAppsEnabled = 14, BackgroundCpuPercent = 25, HeavyApps = new[] { "Browser (20% CPU, 3 GB)" },
            MemoryLoadPercent = 90, TotalMemoryGb = 8, SystemDriveFreePercent = 6, SystemDriveIsSsd = false,
            CleanableBytes = 8L << 30, DiskProblems = new[] { "Disk 1: Predictive failure." }, GpuDriverAgeDays = 800,
        };
        var r = PerformanceScore.Evaluate(bad);
        foreach (var c in r.Categories) _out.WriteLine($"{c.Name}: {c.Points}/{c.Max} · {c.Explanation}");
        foreach (var f in r.Findings) _out.WriteLine($"[{f.Kind}] {f.Title} → {f.Target}");

        Assert.True(r.Score < 40, $"score {r.Score}");
        Assert.Equal("Needs attention", r.Rating);
        Assert.All(r.Categories, c => Assert.InRange(c.Points, 0, c.Max));
        Assert.Contains(r.Findings, f => f.Target == "Optimization:Startup");
        Assert.Contains(r.Findings, f => f.Target == "Optimization:Cleanup");
        Assert.Contains(r.Findings, f => f.Title.Contains("refresh"));
        Assert.Contains(r.Findings, f => f.Title.Contains("driver"));
        Assert.Equal(FindingKind.Suggestion, r.Findings[0].Kind); // suggestions first
    }

    private static OptimizationStep Step(string id, bool recommended = false) =>
        new() { Id = id, Title = id, Summary = "", IsRecommended = recommended, Run = () => new StepResult(id, id, StepOutcome.Skipped, "") };

    [Fact]
    public void Profiles_SelectTheRightSteps()
    {
        var steps = new[]
        {
            Step("cleanup.temp", true), Step("power.high-performance"), Step("display.max-refresh", true),
            Step("input.sticky-keys-shortcut", true), Step("input.mouse-acceleration"), Step("policy.game-dvr"),
            Step("visual.animation-effects"), Step("network.adapter-power.abc123"), Step("roblox.fullscreen", true),
        };
        string[] Picked(string id) => steps.Where(OptimizationProfiles.Get(id).Includes!).Select(s => s.Id).ToArray();

        Assert.Equal(steps.Length, Picked("maximum").Length);
        Assert.DoesNotContain("visual.animation-effects", Picked("competitive"));
        Assert.Contains("power.high-performance", Picked("competitive"));
        Assert.Contains("network.adapter-power.abc123", Picked("competitive"));
        Assert.Equal(steps.Where(s => s.IsRecommended).Select(s => s.Id), Picked("balanced"));
        Assert.Equal(new[] { "cleanup.temp", "policy.game-dvr", "visual.animation-effects" }, Picked("minimal"));
        Assert.True(OptimizationProfiles.Get("custom").IsCustom);
        Assert.Equal("balanced", OptimizationProfiles.Get("nonsense").Id);
    }

    [Fact]
    public void BeforeAfter_ReportsRecoveredSpaceAndChanges()
    {
        var before = new SystemSnapshot(12, 8L << 30, 9, 11, 2L << 30, 3, DateTime.Now);
        var after = before with { CpuPercent = 8, CleanableBytes = 200L << 20, SettingsChangedByAerix = 5 };
        var rows = BeforeAfterReport.Build(before, after, (2L << 30) - (200L << 20), 2);
        Assert.Equal(6, rows.Count);
        Assert.Contains(rows, r => r.Metric.StartsWith("Temporary") && r.Note.Contains("1.8 GB recovered"));
        Assert.Contains(rows, r => r.Metric.StartsWith("Settings") && r.Before == "3" && r.After == "5");
    }

    [Fact]
    public void Scanner_RunsOnThisPc()
    {
        var backups = new Aerix.Core.Backup.BackupStore(Path.Combine(Path.GetTempPath(), $"aerix-scan-{Guid.NewGuid():N}.json"));
        var engine = new TweakEngine(TweakCatalog.CreateWindowsTweaks(), backups);
        var scanner = new SystemScanner(engine, new Aerix.Core.Startup.StartupManager(backups), new Aerix.Core.Cleanup.TempCleaner(), backups);
        var hw = new SystemInfoService().Capture();
        var report = scanner.Scan(hw);
        _out.WriteLine($"Score {report.Score} ({report.Rating})");
        foreach (var c in report.Categories) _out.WriteLine($"  {c.Name}: {c.Points}/{c.Max} · {c.Explanation}");
        foreach (var f in report.Findings) _out.WriteLine($"  [{f.Kind}] {f.Title}");
        Assert.InRange(report.Score, 0, 100);

        var snap = scanner.TakeSnapshot();
        _out.WriteLine($"Snapshot: CPU {snap.CpuPercent:0}%, {snap.BackgroundApps} apps, {snap.StartupApps} startup");
        Assert.True(snap.MemoryUsedBytes > 0);
    }
}
