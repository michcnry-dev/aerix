namespace Aerix.Core.Optimization;

/// <summary>
/// A named selection of "Optimize My PC" steps. Profiles only choose among the existing steps
/// (every one backed up and reversible); they never add hidden changes. "Custom" is the
/// user's own selection.
/// </summary>
public sealed record OptimizationProfile(string Id, string Name, string Description, Func<OptimizationStep, bool>? Includes)
{
    public bool IsCustom => Includes == null;
}

public static class OptimizationProfiles
{
    public const string CustomId = "custom";

    private static bool Any(OptimizationStep s, params string[] prefixes) =>
        prefixes.Any(p => s.Id.Equals(p, StringComparison.OrdinalIgnoreCase) ||
                          (p.EndsWith('.') && s.Id.StartsWith(p, StringComparison.OrdinalIgnoreCase)));

    private static readonly string[] Input =
        { "input.sticky-keys-shortcut", "input.filter-keys-shortcut", "input.toggle-keys-shortcut", "input.mouse-acceleration" };
    private static readonly string[] Visual = { "visual.animation-effects", "visual.minimize-animation", "visual.light-effects" };
    private static readonly string[] Network = { "network.wifi-power-saving", "network.adapter-power." };

    public static IReadOnlyList<OptimizationProfile> All { get; } = new[]
    {
        new OptimizationProfile("maximum", "Maximum Performance",
            "Everything AERIX can safely change: cleanup, refresh rate, High performance power plan, input shortcuts, " +
            "lighter visual effects, game capture off, network adapters kept awake and games in fullscreen.",
            s => Any(s, "cleanup.temp", "display.max-refresh", "power.high-performance", "policy.game-dvr")
                 || Any(s, Input) || Any(s, Visual) || Any(s, Network) || s.Id.StartsWith("roblox.", StringComparison.OrdinalIgnoreCase)),

        new OptimizationProfile("competitive", "Competitive Gaming",
            "For low input lag: refresh rate, High performance power plan, no keyboard shortcut pop-ups, mouse acceleration off, " +
            "game capture off and network adapters kept awake. Leaves the look of Windows alone.",
            s => Any(s, "cleanup.temp", "display.max-refresh", "power.high-performance", "policy.game-dvr")
                 || Any(s, Input) || Any(s, Network) || s.Id.StartsWith("roblox.", StringComparison.OrdinalIgnoreCase)),

        new OptimizationProfile("balanced", "Balanced",
            "AERIX's recommended steps only: cleanup and the settings that help almost everyone. Power plan and visuals stay as they are.",
            s => s.IsRecommended),

        new OptimizationProfile("minimal", "Minimal Background",
            "Less going on in the background: cleanup, background game capture off and lighter visual effects. " +
            "Review startup apps and scheduled tasks on the Optimization page too; AERIX never turns those off by itself.",
            s => Any(s, "cleanup.temp", "policy.game-dvr") || Any(s, Visual)),

        new OptimizationProfile(CustomId, "Custom", "Your own selection. Pick steps below.", null),
    };

    public static OptimizationProfile Get(string? id) => All.FirstOrDefault(p => p.Id == id) ?? All.First(p => p.Id == "balanced");
}

/// <summary>A moment-in-time measurement for the before/after report.</summary>
public sealed record SystemSnapshot(
    double CpuPercent,
    long MemoryUsedBytes,
    int BackgroundApps,
    int StartupApps,
    long CleanableBytes,
    int SettingsChangedByAerix,
    DateTime TakenAt);

/// <summary>One line of the before/after report.</summary>
public sealed record ReportRow(string Metric, string Before, string After, string Note);

public static class BeforeAfterReport
{
    /// <summary>Builds the report. CPU and memory are momentary readings and are labelled as such.</summary>
    public static IReadOnlyList<ReportRow> Build(SystemSnapshot before, SystemSnapshot after, long bytesFreed, int settingsChanged)
    {
        static string Bytes(long b) => Optimizer.FormatBytes(b);
        return new[]
        {
            new ReportRow("CPU use", $"{before.CpuPercent:0}%", $"{after.CpuPercent:0}%", "Momentary reading; it changes with whatever is open."),
            new ReportRow("Memory in use", Bytes(before.MemoryUsedBytes), Bytes(after.MemoryUsedBytes), "Momentary reading."),
            new ReportRow("Apps running in the background", before.BackgroundApps.ToString(), after.BackgroundApps.ToString(), "Non-Windows apps; AERIX doesn't close apps."),
            new ReportRow("Startup apps", before.StartupApps.ToString(), after.StartupApps.ToString(), "Change these on Optimization → Startup."),
            new ReportRow("Temporary files and caches", Bytes(before.CleanableBytes), Bytes(after.CleanableBytes), $"{Bytes(bytesFreed)} recovered."),
            new ReportRow("Settings changed by AERIX", before.SettingsChangedByAerix.ToString(), after.SettingsChangedByAerix.ToString(),
                $"{settingsChanged} changed in this run; each can be undone."),
        };
    }
}
