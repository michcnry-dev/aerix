using Aerix.Core.Backup;
using Aerix.Core.Cleanup;
using Aerix.Core.Optimization;
using Aerix.Core.Tweaks;
using Xunit;

namespace Aerix.Tests;

public sealed class OptimizerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "AerixTests", Guid.NewGuid().ToString("N"));
    private readonly string _tempDir;

    public OptimizerTests()
    {
        _tempDir = Path.Combine(_dir, "temp");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* ignore */ }
    }

    private (Optimizer Optimizer, FakeTweak Tweak, BackupStore Store) Create(bool elevated = false, bool adminTweak = false)
    {
        var tweak = new FakeTweak { Optimised = "b", Admin = adminTweak };
        var store = new BackupStore(Path.Combine(_dir, "backups.json"));
        var engine = new TweakEngine(new[] { tweak }, store, () => elevated);
        return (new Optimizer(engine, new TempCleaner(new[] { _tempDir })), tweak, store);
    }

    private string MakeFile(string name, TimeSpan age, int size = 100)
    {
        var path = Path.Combine(_tempDir, name);
        File.WriteAllBytes(path, new byte[size]);
        var when = DateTime.Now - age;
        File.SetLastWriteTime(path, when);
        File.SetLastAccessTime(path, when);
        return path;
    }

    [Fact]
    public void Steps_IncludeCleanupAndOptimisableTweaks()
    {
        var (optimizer, _, _) = Create();
        Assert.Equal(new[] { "cleanup.temp", "fake" }, optimizer.Steps.Select(s => s.Id));
        Assert.All(optimizer.Steps, s => Assert.True(s.IsRecommended));
    }

    [Fact]
    public void Run_AppliesTweak_WithBackup_ThenReportsAlreadyOptimal()
    {
        var (optimizer, tweak, store) = Create();
        var step = optimizer.Steps.Single(s => s.Id == "fake");

        var first = optimizer.Run(new[] { step }).Single();
        Assert.Equal(StepOutcome.Changed, first.Outcome);
        Assert.Equal("b", tweak.Value);
        Assert.Equal("a", store.GetOriginal("fake")!.OriginalRaw);

        var second = optimizer.Run(new[] { step }).Single();
        Assert.Equal(StepOutcome.AlreadyOptimal, second.Outcome);
    }

    [Fact]
    public void Run_SkipsAdminTweak_WhenNotElevated()
    {
        var (optimizer, tweak, store) = Create(elevated: false, adminTweak: true);
        var result = optimizer.Run(optimizer.Steps.Where(s => s.Id == "fake")).Single();

        Assert.Equal(StepOutcome.Skipped, result.Outcome);
        Assert.Equal("a", tweak.Value);
        Assert.Null(store.GetOriginal("fake"));
    }

    [Fact]
    public void Cleanup_DeletesOnlyOldFiles()
    {
        var old = MakeFile("old.tmp", TimeSpan.FromDays(3));
        var fresh = MakeFile("fresh.tmp", TimeSpan.FromMinutes(5));
        var (optimizer, _, _) = Create();

        var result = optimizer.Run(optimizer.Steps.Where(s => s.Id == "cleanup.temp")).Single();

        Assert.Equal(StepOutcome.Changed, result.Outcome);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
    }

    [Fact]
    public void Cleanup_ReportsNothingToDo_WhenEmpty()
    {
        var (optimizer, _, _) = Create();
        var result = optimizer.Run(optimizer.Steps.Where(s => s.Id == "cleanup.temp")).Single();
        Assert.Equal(StepOutcome.AlreadyOptimal, result.Outcome);
    }

    [Fact]
    public void Scan_CountsOnlyOldFiles()
    {
        MakeFile("a.tmp", TimeSpan.FromDays(2), 1000);
        MakeFile("b.tmp", TimeSpan.FromHours(1), 5000);
        var scan = new TempCleaner(new[] { _tempDir }).Scan();
        Assert.Equal(1, scan.FileCount);
        Assert.Equal(1000, scan.Bytes);
    }
}
