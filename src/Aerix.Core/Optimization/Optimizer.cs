using Aerix.Core.Cleanup;
using Aerix.Core.Logging;
using Aerix.Core.Tweaks;
using Aerix.Core.Tweaks.Implementations;

namespace Aerix.Core.Optimization;

/// <summary>Outcome of one step.</summary>
public enum StepOutcome
{
    Changed,
    AlreadyOptimal,
    Skipped,
    Failed
}

/// <summary>Result line shown in the "Optimize My PC" report.</summary>
public sealed record StepResult(string StepId, string Title, StepOutcome Outcome, string Detail)
{
    /// <summary>Disk space a cleanup step recovered (0 for other steps).</summary>
    public long BytesFreed { get; init; }
}

/// <summary>One action that "Optimize My PC" can run.</summary>
public sealed class OptimizationStep
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Summary { get; init; }
    public required bool IsRecommended { get; init; }
    public bool RequiresAdmin { get; init; }
    /// <summary>Runs the step. Must be safe to run repeatedly.</summary>
    public required Func<StepResult> Run { get; init; }
}

/// <summary>
/// "Optimize My PC": a configurable list of safe steps. Tweak steps go through the
/// <see cref="TweakEngine"/>, so every change is backed up and reversible; cleanup steps
/// only remove temporary files. Each step reports exactly what it did.
/// </summary>
public sealed class Optimizer
{
    private readonly TweakEngine _engine;
    private readonly TempCleaner _cleaner;

    public Optimizer(TweakEngine engine, TempCleaner cleaner)
    {
        _engine = engine;
        _cleaner = cleaner;
        Steps = BuildSteps();
    }

    public IReadOnlyList<OptimizationStep> Steps { get; }

    private List<OptimizationStep> BuildSteps()
    {
        var steps = new List<OptimizationStep>
        {
            new()
            {
                Id = "cleanup.temp",
                Title = "Clean temporary files",
                Summary = "Deletes temp files older than 24 hours. Files in use are skipped.",
                IsRecommended = true,
                Run = RunTempCleanup
            }
        };

        // High performance power plan: optional, only offered when that plan is installed.
        if (_engine.Tweaks.OfType<PowerPlanTweak>().FirstOrDefault() is { } plan && HasHighPerformance(plan))
        {
            steps.Add(new OptimizationStep
            {
                Id = "power.high-performance",
                Title = "High performance power plan",
                Summary = "Keeps the processor ready at full speed. Uses more power; on a laptop prefer Balanced on battery.",
                IsRecommended = false,
                Run = () => RunHighPerformance(plan)
            });
        }

        // Every tweak with an "optimised" option becomes a step; recommended ones are on by default.
        foreach (var tweak in _engine.Tweaks.Where(t => t.RecommendedOptionId != null))
        {
            steps.Add(new OptimizationStep
            {
                Id = tweak.Id,
                Title = tweak.Name,
                Summary = tweak.Summary,
                IsRecommended = tweak.IsRecommended,
                RequiresAdmin = tweak.RequiresAdmin,
                Run = () => RunTweak(tweak)
            });
        }
        return steps;
    }

    /// <summary>Runs the given steps in order, reporting each result as it completes.</summary>
    public IReadOnlyList<StepResult> Run(IEnumerable<OptimizationStep> steps, IProgress<StepResult>? progress = null)
    {
        var results = new List<StepResult>();
        foreach (var step in steps)
        {
            StepResult result;
            try
            {
                result = step.Run();
            }
            catch (Exception ex)
            {
                Log.Error($"Optimize step '{step.Id}' failed.", ex);
                result = new StepResult(step.Id, step.Title, StepOutcome.Failed, ex.Message);
            }
            results.Add(result);
            progress?.Report(result);
        }
        Log.Info($"Optimize My PC finished: {results.Count(r => r.Outcome == StepOutcome.Changed)} changed, " +
                 $"{results.Count(r => r.Outcome == StepOutcome.AlreadyOptimal)} already optimal, " +
                 $"{results.Count(r => r.Outcome is StepOutcome.Skipped or StepOutcome.Failed)} skipped/failed.");
        return results;
    }

    private StepResult RunTempCleanup()
    {
        var result = _cleaner.Clean();
        if (result.FilesDeleted == 0)
            return new StepResult("cleanup.temp", "Temporary files", StepOutcome.AlreadyOptimal, "Nothing old enough to remove.");

        var detail = $"Freed {FormatBytes(result.BytesFreed)} ({result.FilesDeleted:N0} files)";
        if (result.FilesSkipped > 0) detail += $", {result.FilesSkipped:N0} in use were left alone";
        return new StepResult("cleanup.temp", "Temporary files", StepOutcome.Changed, detail + ".") { BytesFreed = result.BytesFreed };
    }

    /// <summary>Windows' built-in "High performance" scheme (documented well-known GUID).</summary>
    public const string HighPerformanceGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    private static bool HasHighPerformance(PowerPlanTweak plan)
    {
        try { return plan.GetOptions().Any(o => o.Id == HighPerformanceGuid); }
        catch { return false; }
    }

    private StepResult RunHighPerformance(PowerPlanTweak plan)
    {
        const string title = "High performance power plan";
        if (!_engine.CanModify(plan, out var reason)) return new StepResult(plan.Id, title, StepOutcome.Skipped, reason);
        var status = _engine.GetStatus(plan);
        if (status.CurrentOptionId == HighPerformanceGuid)
            return new StepResult("power.high-performance", title, StepOutcome.AlreadyOptimal, "Already active.");
        var result = _engine.Apply(plan, HighPerformanceGuid);
        return result.Success
            ? new StepResult("power.high-performance", title, StepOutcome.Changed, $"{status.CurrentDescription} → High performance. Original backed up.")
            : new StepResult("power.high-performance", title, StepOutcome.Failed, result.Message);
    }

    private StepResult RunTweak(Tweak tweak)
    {
        var optionId = tweak.RecommendedOptionId!;
        var label = tweak.GetOptions().First(o => o.Id == optionId).Label;

        if (!_engine.CanModify(tweak, out var reason))
            return new StepResult(tweak.Id, tweak.Name, StepOutcome.Skipped, reason);

        var status = _engine.GetStatus(tweak);
        if (status.Backup == null && !tweak.IsApplicable())
            return new StepResult(tweak.Id, tweak.Name, StepOutcome.AlreadyOptimal, "Nothing to change on this PC.");
        if (status.CurrentOptionId == optionId)
            return new StepResult(tweak.Id, tweak.Name, StepOutcome.AlreadyOptimal, $"Already {label.ToLowerInvariant()}.");

        var result = _engine.Apply(tweak, optionId);
        return result.Success
            ? new StepResult(tweak.Id, tweak.Name, StepOutcome.Changed, $"{status.CurrentDescription} → {label}. Original backed up.")
            : new StepResult(tweak.Id, tweak.Name, StepOutcome.Failed, result.Message);
    }

    public static string FormatBytes(double bytes)
    {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        var i = 0;
        while (bytes >= 1024 && i < units.Length - 1) { bytes /= 1024; i++; }
        return i == 0 ? $"{bytes:F0} {units[i]}" : $"{bytes:F1} {units[i]}";
    }
}
