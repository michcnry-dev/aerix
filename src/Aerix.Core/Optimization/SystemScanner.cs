using Aerix.Core.Backup;
using Aerix.Core.Cleanup;
using Aerix.Core.Common;
using Aerix.Core.Games;
using Aerix.Core.Logging;
using Aerix.Core.Maintenance;
using Aerix.Core.Processes;
using Aerix.Core.Startup;
using Aerix.Core.SystemInfo;
using Aerix.Core.Tweaks;

namespace Aerix.Core.Optimization;

/// <summary>
/// The optimization scanner: reads this PC's settings, background load, storage and health,
/// turns them into <see cref="ScanInputs"/> and a <see cref="ScanReport"/>. It only reads;
/// nothing is changed. Also takes the snapshots for the before/after report.
/// </summary>
public sealed class SystemScanner
{
    private readonly TweakEngine _tweaks;
    private readonly StartupManager _startup;
    private readonly TempCleaner _temp;
    private readonly BackupStore _backups;

    public SystemScanner(TweakEngine tweaks, StartupManager startup, TempCleaner temp, BackupStore backups)
    {
        _tweaks = tweaks;
        _startup = startup;
        _temp = temp;
        _backups = backups;
    }

    /// <summary>Runs every check (a few seconds: WMI, one second of CPU sampling, folder sizes).</summary>
    public ScanReport Scan(HardwareSnapshot hardware, IProgress<string>? progress = null) => PerformanceScore.Evaluate(Measure(hardware, progress));

    public ScanInputs Measure(HardwareSnapshot hardware, IProgress<string>? progress = null)
    {
        progress?.Report("Checking settings…");
        var (recommended, applied) = CountRecommended();
        var windowsIssues = Safe(() => WindowsGameChecks.Run().Where(c => c.Status == CheckStatus.Suggestion).Select(c => c.Title).ToList(), new List<string>());
        var display = hardware.Displays.FirstOrDefault(d => d.IsPrimary) ?? hardware.Displays.FirstOrDefault();

        progress?.Report("Measuring background activity…");
        var (cpu, heavy) = Safe(MeasureBackground, (0.0, (IReadOnlyList<string>)Array.Empty<string>()));
        var memory = LiveMetrics.SampleMemory();
        var startupApps = Safe(CountStartupApps, 0);

        progress?.Report("Checking storage…");
        var sysRoot = (Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\")[..2];
        var volume = hardware.Volumes.FirstOrDefault(v => v.Name.StartsWith(sysRoot, StringComparison.OrdinalIgnoreCase));
        var cleanable = Safe(MeasureCleanable, 0L);
        var ssd = Safe(() => SystemDriveIsSsd(sysRoot[0]), (bool?)null);

        progress?.Report("Checking disk and driver health…");
        var diskProblems = Safe(() => DiskHealth.Read(includeReliability: false)
            .Where(d => d.Health is DiskHealthStatus.Warning or DiskHealthStatus.Unhealthy)
            .Select(d => $"{d.Name}: {(d.Problems.Count > 0 ? string.Join(", ", d.Problems) : d.Health.ToString())}.")
            .ToList(), new List<string>());
        var gpuDriver = Safe(() => DriverInventory.Read().FirstOrDefault(d => d.Category == DriverInventory.Graphics && !d.IsInbox), null);

        return new ScanInputs
        {
            RecommendedTweaks = recommended,
            RecommendedTweaksApplied = applied,
            WindowsIssues = windowsIssues,
            CurrentRefreshHz = display?.CurrentRefreshHz ?? 0,
            MaxRefreshHz = display?.MaxRefreshHzAtCurrentResolution ?? 0,
            StartupAppsEnabled = startupApps,
            BackgroundCpuPercent = cpu,
            HeavyApps = heavy,
            MemoryLoadPercent = memory.LoadPercent,
            TotalMemoryGb = memory.TotalBytes / 1024d / 1024 / 1024,
            SystemDriveFreePercent = volume == null || volume.TotalBytes == 0 ? 100 : 100.0 * volume.FreeBytes / volume.TotalBytes,
            SystemDriveFreeBytes = (long)(volume?.FreeBytes ?? 0),
            SystemDriveIsSsd = ssd,
            CleanableBytes = cleanable,
            DiskProblems = diskProblems,
            GpuDriverAgeDays = gpuDriver?.Date is { } date ? (int)(DateTime.Today - date.Date).TotalDays : null,
            GpuName = gpuDriver?.DeviceName,
        };
    }

    /// <summary>Recommended tweaks that matter on this PC, and how many are already in place.</summary>
    private (int Total, int Applied) CountRecommended()
    {
        int total = 0, applied = 0;
        foreach (var t in _tweaks.Tweaks.Where(t => t.IsRecommended && t.RecommendedOptionId != null))
        {
            try
            {
                var status = _tweaks.GetStatus(t);
                if (status.Error != null) continue;
                if (status.Backup == null && !t.IsApplicable()) continue; // nothing to change here
                total++;
                if (status.CurrentOptionId == t.RecommendedOptionId) applied++;
            }
            catch (Exception ex)
            {
                Log.Debug($"Scanner skipped {t.Id}: {ex.Message}");
            }
        }
        return (total, applied);
    }

    private int CountStartupApps() => _startup.GetItems().Count(i => i.IsEnabled && !i.DisabledInTaskManager);

    /// <summary>CPU used by non-Windows apps over one second, and the heaviest of them.</summary>
    private static (double Cpu, IReadOnlyList<string> Heavy) MeasureBackground()
    {
        var explorer = new ProcessExplorer();
        explorer.Sample();
        Thread.Sleep(1000);
        var apps = explorer.Sample()
            .Where(g => !g.IsWindowsComponent && !g.Name.Equals("AERIX", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var heavy = apps
            .Where(g => g.CpuPercent >= 5 || g.MemoryBytes >= 700UL * 1024 * 1024)
            .OrderByDescending(g => g.CpuPercent).ThenByDescending(g => g.MemoryBytes)
            .Take(4)
            .Select(g => $"{g.DisplayName} ({g.CpuPercent:0}% CPU, {Optimizer.FormatBytes(g.MemoryBytes)})")
            .ToList();
        return (apps.Sum(g => g.CpuPercent), heavy);
    }

    /// <summary>Temp files plus the app caches the Cleanup tab can clear.</summary>
    private long MeasureCleanable()
    {
        var total = _temp.Scan().Bytes;
        foreach (var cache in CacheCatalog.Detect())
        {
            try { total += cache.Cleaner.Scan().Bytes; }
            catch (Exception ex) { Log.Debug($"Cache scan skipped: {ex.Message}"); }
        }
        return total;
    }

    /// <summary>Media type of the disk holding the system drive (Get-PhysicalDisk works without admin).</summary>
    private static bool? SystemDriveIsSsd(char letter)
    {
        if (!char.IsLetter(letter)) return null;
        var r = ProcessRunner.RunPowerShell(
            $"$n = (Get-Partition -DriveLetter {letter} -ErrorAction Stop).DiskNumber; " +
            "(Get-PhysicalDisk -ErrorAction Stop | Where-Object { $_.DeviceId -eq \"$n\" }).MediaType", 20000);
        var type = r.Output.Trim();
        return type.Equals("SSD", StringComparison.OrdinalIgnoreCase) ? true
            : type.Equals("HDD", StringComparison.OrdinalIgnoreCase) ? false
            : null;
    }

    /// <summary>Measurements for the before/after report (about one second).</summary>
    public SystemSnapshot TakeSnapshot()
    {
        var metrics = new LiveMetrics();
        metrics.SampleCpuPercent();
        var explorer = new ProcessExplorer();
        explorer.Sample();
        Thread.Sleep(1000);
        var cpu = metrics.SampleCpuPercent();
        var apps = explorer.Sample().Count(g => !g.IsWindowsComponent && !g.Name.Equals("AERIX", StringComparison.OrdinalIgnoreCase));
        var memory = LiveMetrics.SampleMemory();
        return new SystemSnapshot(cpu, (long)memory.UsedBytes, apps, Safe(CountStartupApps, 0), Safe(MeasureCleanable, 0L),
            _backups.Originals.Count, DateTime.Now);
    }

    private static T Safe<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception ex)
        {
            Log.Warning("A scanner check failed; it was skipped.", ex);
            return fallback;
        }
    }
}
