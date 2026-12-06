using Aerix.Core.Backup;
using Aerix.Core.Tweaks;
using Xunit;

namespace Aerix.Tests;

/// <summary>In-memory tweak so engine behaviour can be tested without touching Windows.</summary>
internal sealed class FakeTweak : Tweak
{
    public string Value = "a";
    public bool FailOnApply;
    public bool IgnoreWrites;
    public bool Admin;

    public override string Id => "fake";
    public string? Optimised;

    public override string Name => "Fake";
    public override string Summary => "Fake setting.";
    public override string? RecommendedOptionId => Optimised;
    public override bool IsRecommended => Optimised != null;
    public override string Category => "Gaming";
    public override string Group => "Test";
    public override string Description => "";
    public override string Effect => "";
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason => "";
    public override string Mechanism => "";
    public override string DocumentationUrl => "https://learn.microsoft.com";
    public override bool RequiresAdmin => Admin;
    public override IReadOnlyList<TweakOption> GetOptions() => new[] { new TweakOption("a", "A"), new TweakOption("b", "B"), new TweakOption("c", "C") };
    public override string CaptureState() => Value;
    public override string? MatchOption(string rawState) => rawState is "a" or "b" or "c" ? rawState : null;

    public override void ApplyOption(string optionId)
    {
        if (IgnoreWrites) return;
        Value = optionId;
        if (FailOnApply) throw new TweakException("boom");
    }

    public override void RestoreState(string rawState)
    {
        if (!IgnoreWrites) Value = rawState;
    }
}

public sealed class TweakEngineTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "AerixTests", Guid.NewGuid().ToString("N"));
    private string BackupPath => Path.Combine(_dir, "backups.json");

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* ignore */ }
    }

    private (TweakEngine Engine, FakeTweak Tweak, BackupStore Store) Create(bool elevated = false)
    {
        var tweak = new FakeTweak();
        var store = new BackupStore(BackupPath);
        return (new TweakEngine(new[] { tweak }, store, () => elevated), tweak, store);
    }

    [Fact]
    public void Apply_BacksUpOriginal_BeforeChanging()
    {
        var (engine, tweak, store) = Create();

        var result = engine.Apply(tweak, "b");

        Assert.True(result.Success);
        Assert.True(result.Verified);
        Assert.Equal("b", tweak.Value);
        Assert.Equal("a", store.GetOriginal("fake")!.OriginalRaw);
        Assert.True(File.Exists(BackupPath));
    }

    [Fact]
    public void SettingBackTheOriginalByHand_ClearsBackup()
    {
        var (engine, tweak, store) = Create();
        engine.Apply(tweak, "b");
        Assert.NotNull(store.GetOriginal("fake"));

        engine.Apply(tweak, "a");

        Assert.Equal("a", tweak.Value);
        Assert.Null(store.GetOriginal("fake"));
    }

    [Fact]
    public void Prune_ClearsOnlyBackupsAlreadyAtTheirOriginal()
    {
        var (engine, tweak, store) = Create();
        engine.Apply(tweak, "b");
        Assert.Equal(0, engine.PruneUnchanged());   // still changed: backup kept
        Assert.NotNull(store.GetOriginal("fake"));

        tweak.Value = "a";                          // put back outside AERIX
        Assert.Equal(1, engine.PruneUnchanged());
        Assert.Null(store.GetOriginal("fake"));
    }

    [Fact]
    public void SecondApply_KeepsFirstOriginal()
    {
        var (engine, tweak, store) = Create();

        engine.Apply(tweak, "b");
        engine.Apply(tweak, "c");

        Assert.Equal("a", store.GetOriginal("fake")!.OriginalRaw);
    }

    [Fact]
    public void Restore_ReturnsToOriginal_AndClearsBackup()
    {
        var (engine, tweak, store) = Create();
        engine.Apply(tweak, "b");
        engine.Apply(tweak, "c");

        var result = engine.Restore(tweak);

        Assert.True(result.Success);
        Assert.Equal("a", tweak.Value);
        Assert.Null(store.GetOriginal("fake"));
    }

    [Fact]
    public void FailedApply_RollsBack()
    {
        var (engine, tweak, _) = Create();
        tweak.FailOnApply = true;

        var result = engine.Apply(tweak, "b");

        Assert.False(result.Success);
        Assert.Equal("a", tweak.Value);
    }

    [Fact]
    public void UnverifiedRestore_KeepsBackup()
    {
        var (engine, tweak, store) = Create();
        engine.Apply(tweak, "b");
        tweak.IgnoreWrites = true;

        var result = engine.Restore(tweak);

        Assert.False(result.Success);
        Assert.NotNull(store.GetOriginal("fake"));
    }

    [Fact]
    public void AdminTweak_IsRefused_WhenNotElevated()
    {
        var (engine, tweak, store) = Create(elevated: false);
        tweak.Admin = true;

        var result = engine.Apply(tweak, "b");

        Assert.False(result.Success);
        Assert.Equal("a", tweak.Value);
        Assert.Null(store.GetOriginal("fake"));
    }

    [Fact]
    public void Backups_SurviveReload()
    {
        var (engine, tweak, _) = Create();
        engine.Apply(tweak, "b");

        var reloaded = new BackupStore(BackupPath);

        Assert.Equal("a", reloaded.GetOriginal("fake")!.OriginalRaw);
        Assert.Contains(reloaded.History, h => h.Action == HistoryAction.Applied);
    }

    [Fact]
    public void ApplyingCurrentValue_DoesNotCreateBackup()
    {
        var (engine, tweak, store) = Create();

        var result = engine.Apply(tweak, "a");

        Assert.True(result.Success);
        Assert.Null(store.GetOriginal("fake"));
    }

    [Fact]
    public void Catalog_HasUniqueIds_AndDocumentationLinks()
    {
        var tweaks = TweakCatalog.CreateDefault();
        Assert.Equal(tweaks.Count, tweaks.Select(t => t.Id).Distinct().Count());
        // Windows tweaks cite Microsoft Learn; game tweaks cite the game's own help site.
        Assert.All(TweakCatalog.CreateWindowsTweaks(), t => Assert.StartsWith("https://learn.microsoft.com/", t.DocumentationUrl));
        Assert.All(tweaks, t => Assert.StartsWith("https://", t.DocumentationUrl));
        Assert.All(TweakCatalog.Shortcuts, s => Assert.StartsWith("ms-settings:", s.Uri));
    }

    /// <summary>Game detection and settings checks only read files; they must never throw.</summary>
    [Fact]
    public void GameChecks_ReadWithoutErrors()
    {
        var context = new Aerix.Core.Games.GameCheckContext(true, 144);
        foreach (var game in Aerix.Core.Games.GameCatalog.Installed)
            Assert.NotNull(game.Check(context));
        Assert.NotNull(Aerix.Core.Games.WindowsGameChecks.Run());
    }

    /// <summary>Reads (never writes) every real tweak's state to make sure detection works on this PC.</summary>
    [Fact]
    public void RealTweaks_CanReadCurrentState()
    {
        foreach (var tweak in TweakCatalog.CreateDefault())
        {
            var raw = tweak.CaptureState();
            Assert.False(string.IsNullOrEmpty(raw), tweak.Id);
            Assert.False(string.IsNullOrEmpty(tweak.DescribeState(raw)), tweak.Id);
        }
    }
}
