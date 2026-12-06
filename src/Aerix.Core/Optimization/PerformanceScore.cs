namespace Aerix.Core.Optimization;

/// <summary>Everything the scanner measured. Plain numbers so the score can be tested and explained.</summary>
public sealed record ScanInputs
{
    // Settings
    public int RecommendedTweaks { get; init; }
    public int RecommendedTweaksApplied { get; init; }
    public IReadOnlyList<string> WindowsIssues { get; init; } = Array.Empty<string>();
    public int CurrentRefreshHz { get; init; }
    public int MaxRefreshHz { get; init; }

    // Background
    public int StartupAppsEnabled { get; init; }
    public double BackgroundCpuPercent { get; init; }
    /// <summary>Non-Windows apps using a lot right now: name and what they use.</summary>
    public IReadOnlyList<string> HeavyApps { get; init; } = Array.Empty<string>();
    public double MemoryLoadPercent { get; init; }
    public double TotalMemoryGb { get; init; }

    // Storage
    public double SystemDriveFreePercent { get; init; } = 100;
    public long SystemDriveFreeBytes { get; init; }
    /// <summary>True = SSD, false = HDD, null = unknown.</summary>
    public bool? SystemDriveIsSsd { get; init; }
    public long CleanableBytes { get; init; }

    // Health
    public IReadOnlyList<string> DiskProblems { get; init; } = Array.Empty<string>();
    public int? GpuDriverAgeDays { get; init; }
    public string? GpuName { get; init; }
}

public enum FindingKind { Good, Suggestion, Info }

/// <summary>
/// One scanner finding. <see cref="Target"/> is where it can be dealt with in AERIX
/// ("Page" or "Page:Tab"), or null when there is nothing to do in AERIX.
/// </summary>
public sealed record ScanFinding(string Title, string Detail, FindingKind Kind, string? Target = null, string? ActionText = null);

/// <summary>Points earned in one part of the score, with the reason in plain words.</summary>
public sealed record ScoreCategory(string Name, int Points, int Max, string Explanation)
{
    public double Fraction => Max == 0 ? 1 : (double)Points / Max;
}

public sealed record ScanReport(int Score, string Rating, IReadOnlyList<ScoreCategory> Categories, IReadOnlyList<ScanFinding> Findings, DateTime ScannedAt);

/// <summary>
/// The AERIX Performance Score: 0–100 for how well this PC is set up for gaming, from things
/// AERIX measured. It is not an FPS prediction, and every point is explained. Most of it is
/// about things you can change; 10 points reflect installed memory, which you can't change in software.
/// </summary>
public static class PerformanceScore
{
    public static ScanReport Evaluate(ScanInputs i)
    {
        var categories = new List<ScoreCategory>
        {
            Settings(i),
            Background(i),
            Storage(i),
            Health(i),
            Hardware(i),
        };
        var score = Math.Clamp(categories.Sum(c => c.Points), 0, 100);
        return new ScanReport(score, Rate(score), categories, Findings(i), DateTime.Now);
    }

    public static string Rate(int score) => score switch
    {
        >= 90 => "Excellent",
        >= 75 => "Good",
        >= 60 => "Fair",
        _ => "Needs attention",
    };

    private static ScoreCategory Settings(ScanInputs i)
    {
        const int max = 25;
        var share = i.RecommendedTweaks == 0 ? 1 : (double)i.RecommendedTweaksApplied / i.RecommendedTweaks;
        var points = 15 * share;
        points += Math.Max(0, 6 - 3 * i.WindowsIssues.Count);
        points += RefreshLow(i) ? 0 : 4;
        var why = $"{i.RecommendedTweaksApplied} of {i.RecommendedTweaks} recommended settings in place" +
                  (i.WindowsIssues.Count > 0 ? $", {i.WindowsIssues.Count} Windows gaming feature{(i.WindowsIssues.Count == 1 ? "" : "s")} worth changing" : "") +
                  (RefreshLow(i) ? $", monitor at {i.CurrentRefreshHz} of {i.MaxRefreshHz} Hz" : "") + ".";
        return new ScoreCategory("Windows settings", (int)Math.Round(Math.Min(max, points)), max, why);
    }

    private static ScoreCategory Background(ScanInputs i)
    {
        const int max = 25;
        var startup = Math.Clamp(10 - Math.Max(0, i.StartupAppsEnabled - 5), 0, 10);
        var cpu = i.BackgroundCpuPercent < 5 ? 10 : i.BackgroundCpuPercent < 15 ? 6 : 2;
        var memory = i.MemoryLoadPercent < 60 ? 5 : i.MemoryLoadPercent < 80 ? 3 : 0;
        var why = $"{i.StartupAppsEnabled} startup app{(i.StartupAppsEnabled == 1 ? "" : "s")}, " +
                  $"other apps using {i.BackgroundCpuPercent:0}% CPU, memory {i.MemoryLoadPercent:0}% full.";
        return new ScoreCategory("Background load", startup + cpu + memory, max, why);
    }

    private static ScoreCategory Storage(ScanInputs i)
    {
        const int max = 20;
        var free = i.SystemDriveFreePercent >= 20 ? 12 : i.SystemDriveFreePercent >= 10 ? 7 : 2;
        var junk = i.CleanableBytes < 1L << 30 ? 4 : i.CleanableBytes < 5L << 30 ? 2 : 0;
        var ssd = i.SystemDriveIsSsd switch { true => 4, null => 2, false => 0 };
        var why = $"System drive {i.SystemDriveFreePercent:0}% free, {FormatBytes(i.CleanableBytes)} of temporary files and caches" +
                  (i.SystemDriveIsSsd switch { true => ", Windows on an SSD.", false => ", Windows on a hard drive.", null => "." });
        return new ScoreCategory("Storage", free + junk + ssd, max, why);
    }

    private static ScoreCategory Health(ScanInputs i)
    {
        const int max = 20;
        var disks = i.DiskProblems.Count == 0 ? 10 : 0;
        var driver = i.GpuDriverAgeDays switch { null => 6, <= 180 => 10, <= 365 => 6, _ => 3 };
        var why = (i.DiskProblems.Count == 0 ? "Disks report healthy" : $"{i.DiskProblems.Count} disk warning{(i.DiskProblems.Count == 1 ? "" : "s")}") +
                  (i.GpuDriverAgeDays is { } d ? $", graphics driver {AgeText(d)} old." : ", graphics driver age unknown.");
        return new ScoreCategory("Health", disks + driver, max, why);
    }

    private static ScoreCategory Hardware(ScanInputs i)
    {
        const int max = 10;
        var points = i.TotalMemoryGb >= 15 ? 10 : i.TotalMemoryGb >= 7.5 ? 6 : 2;
        return new ScoreCategory("Memory installed", points, max,
            $"{Math.Round(i.TotalMemoryGb)} GB of RAM. 16 GB is comfortable for most games today. This part can't be changed in software.");
    }

    private static bool RefreshLow(ScanInputs i) => i.MaxRefreshHz > 0 && i.CurrentRefreshHz > 0 && i.CurrentRefreshHz < i.MaxRefreshHz - 1;

    /// <summary>What the scan found, most useful first.</summary>
    public static IReadOnlyList<ScanFinding> Findings(ScanInputs i)
    {
        var list = new List<ScanFinding>();

        if (RefreshLow(i))
            list.Add(new ScanFinding("Monitor below its best refresh rate",
                $"Windows runs it at {i.CurrentRefreshHz} Hz but it supports {i.MaxRefreshHz} Hz. Games can't show more frames than this.",
                FindingKind.Suggestion, "Gaming", "Open Gaming"));

        var missing = i.RecommendedTweaks - i.RecommendedTweaksApplied;
        if (missing > 0)
            list.Add(new ScanFinding($"{missing} recommended setting{(missing == 1 ? "" : "s")} not applied",
                "Optimize Now applies them, backs each one up first and lists exactly what changed.",
                FindingKind.Suggestion, "Home", "Optimize"));

        foreach (var issue in i.WindowsIssues)
            list.Add(new ScanFinding(issue, "A Windows gaming feature that's worth changing in Windows Settings.", FindingKind.Suggestion, "Gaming", "Open Gaming"));

        if (i.StartupAppsEnabled > 5)
            list.Add(new ScanFinding($"{i.StartupAppsEnabled} apps start with Windows",
                "Each one adds to start-up time and may keep running in the background. Review which you need.",
                FindingKind.Suggestion, "Optimization:Startup", "Review"));

        if (i.HeavyApps.Count > 0)
            list.Add(new ScanFinding("Apps using a lot right now", string.Join(" · ", i.HeavyApps) + ". Close the ones you don't need before playing.",
                i.BackgroundCpuPercent >= 15 ? FindingKind.Suggestion : FindingKind.Info, "Optimization:Processes", "See processes"));

        if (i.MemoryLoadPercent >= 80)
            list.Add(new ScanFinding("Memory almost full", $"{i.MemoryLoadPercent:0}% of memory is in use. Games may stutter when Windows has to swap to disk.",
                FindingKind.Suggestion, "Optimization:Processes", "See processes"));

        if (i.SystemDriveFreePercent < 15)
            list.Add(new ScanFinding("System drive is getting full", $"{FormatBytes(i.SystemDriveFreeBytes)} free ({i.SystemDriveFreePercent:0}%). Windows and game updates need room.",
                FindingKind.Suggestion, "Optimization:Cleanup", "Clean up"));

        if (i.CleanableBytes >= 1L << 30)
            list.Add(new ScanFinding($"{FormatBytes(i.CleanableBytes)} of temporary files and caches",
                "Safe to remove; Windows and apps recreate what they need.", FindingKind.Suggestion, "Optimization:Cleanup", "Clean up"));

        if (i.SystemDriveIsSsd == false)
            list.Add(new ScanFinding("Windows is on a hard drive",
                "Loading screens and start-up are much faster on an SSD. This needs new hardware; AERIX can't change it.", FindingKind.Info));

        foreach (var problem in i.DiskProblems)
            list.Add(new ScanFinding("Disk warning", problem + " Back up important files.", FindingKind.Suggestion, "Optimization:Maintenance", "Details"));

        if (i.GpuDriverAgeDays is > 365)
            list.Add(new ScanFinding("Graphics driver is over a year old",
                $"{i.GpuName ?? "Your graphics card"}'s driver is {AgeText(i.GpuDriverAgeDays.Value)} old. New drivers often fix game bugs and performance problems.",
                FindingKind.Suggestion, "Optimization:Maintenance", "Driver details"));

        if (i.TotalMemoryGb is > 0 and < 7.5)
            list.Add(new ScanFinding("Less than 8 GB of memory",
                "Many current games want 16 GB. Closing other apps helps most; more RAM needs a hardware upgrade.", FindingKind.Info));

        if (list.Count(f => f.Kind == FindingKind.Suggestion) == 0)
            list.Insert(0, new ScanFinding("Nothing important to fix", "Your PC is set up well for gaming.", FindingKind.Good));

        return list.OrderBy(f => f.Kind switch { FindingKind.Suggestion => 0, FindingKind.Good => 1, _ => 2 }).ToList();
    }

    private static string AgeText(int days) => days switch
    {
        < 45 => $"{days} days",
        < 730 => $"{Math.Round(days / 30.4)} months",
        _ => $"{days / 365.0:0.#} years",
    };

    private static string FormatBytes(long bytes) => Optimizer.FormatBytes(bytes);
}
