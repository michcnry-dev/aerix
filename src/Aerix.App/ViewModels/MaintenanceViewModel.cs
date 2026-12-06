using System.Collections.ObjectModel;
using System.Windows.Input;
using Aerix.App.Converters;
using Aerix.App.Mvvm;
using Aerix.App.Services;
using Aerix.Core.Common;
using Aerix.Core.Logging;
using Aerix.Core.Maintenance;

namespace Aerix.App.ViewModels;

/// <summary>One of the two Windows repair tools, with its live progress and last result.</summary>
public sealed class RepairTaskViewModel : ObservableObject
{
    private readonly MaintenanceViewModel _owner;
    private bool _isRunning;
    private double _percent;
    private string _status = "";
    private string? _result;
    private RepairVerdict? _verdict;
    private string? _logPath;

    public RepairTaskViewModel(MaintenanceViewModel owner, RepairTool tool, string title, string description, string duration)
    {
        _owner = owner;
        Tool = tool;
        Title = title;
        Description = description;
        Duration = duration;
        RunCommand = new AsyncRelayCommand(() => _owner.RunRepairAsync(this), () => _owner.CanRunRepair);
        OpenLogCommand = new RelayCommand(() => ShellLauncher.OpenTextFile(_logPath!), () => _logPath != null);
    }

    public RepairTool Tool { get; }
    public string Title { get; }
    public string Description { get; }
    public string Duration { get; }
    public string Command => RepairTools.CommandLine(Tool);
    public ICommand RunCommand { get; }
    public ICommand OpenLogCommand { get; }

    public bool IsRunning { get => _isRunning; set => SetProperty(ref _isRunning, value); }
    public double Percent { get => _percent; set => SetProperty(ref _percent, value); }
    public string Status { get => _status; set => SetProperty(ref _status, value); }

    public string? Result { get => _result; private set => SetProperty(ref _result, value); }
    public bool HasResult => Result != null;
    public bool IsGood => _verdict is RepairVerdict.Healthy or RepairVerdict.Repaired;
    public bool IsProblem => _verdict is RepairVerdict.NotRepaired or RepairVerdict.Failed;
    public bool HasLog => _logPath != null;

    public void SetOutcome(RepairVerdict verdict, string summary, string? logPath)
    {
        _verdict = verdict;
        _logPath = logPath;
        Result = summary;
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(IsGood));
        OnPropertyChanged(nameof(IsProblem));
        OnPropertyChanged(nameof(HasLog));
    }
}

public sealed class DriverRowViewModel
{
    public DriverRowViewModel(DriverInfo d)
    {
        Info = d;
        Category = d.Category;
        Name = d.DeviceName;
        var when = d.IsInbox ? "Built into Windows, updated with Windows"
            : d.Date == null ? "Date unknown"
            : $"{d.Date:d MMM yyyy}{AgeText(d.AgeYears)}";
        Detail = $"{(d.IsInbox ? "Microsoft" : d.Provider)} · Version {d.DisplayVersion} · {when}";
        IsOld = d.AgeYears >= 2;
    }

    public DriverInfo Info { get; }
    public string Category { get; }
    public string Name { get; }
    public string Detail { get; }
    /// <summary>Two years or more. Shown as a hint only: an older driver is not automatically a problem.</summary>
    public bool IsOld { get; }

    private static string AgeText(double? years) => years switch
    {
        null => "",
        < 1 => "",
        < 2 => " · about a year old",
        _ => $" · about {Math.Floor(years.Value):0} years old",
    };
}

public sealed class DiskRowViewModel
{
    public DiskRowViewModel(DiskHealthInfo d)
    {
        Name = d.Name;
        Kind = string.Join(" · ", new[] { d.MediaType, d.BusType, Formatting.Bytes(d.SizeBytes) }.Where(s => s.Length > 0));
        HealthText = d.Health switch
        {
            DiskHealthStatus.Healthy => "Healthy",
            DiskHealthStatus.Warning => "Warning",
            DiskHealthStatus.Unhealthy => "Unhealthy",
            _ => "Unknown",
        };
        IsHealthy = d.Health == DiskHealthStatus.Healthy;
        IsProblem = d.Health is DiskHealthStatus.Warning or DiskHealthStatus.Unhealthy;

        var parts = new List<string>();
        if (d.TemperatureC != null) parts.Add($"{d.TemperatureC} °C");
        if (d.WearPercent != null && d.MediaType == "SSD") parts.Add($"{d.WearPercent}% worn");
        if (d.PowerOnHours != null) parts.Add($"{d.PowerOnHours:N0} hours powered on");
        if (d.UncorrectedReadErrors is > 0) parts.Add($"{d.UncorrectedReadErrors:N0} unrecoverable read errors");
        Reliability = parts.Count > 0 ? string.Join(" · ", parts) : null;

        Advice = IsProblem
            ? (d.Problems.Count > 0 ? string.Join(", ", d.Problems) + ". " : "") +
              "Back up anything important on this disk now, then check it in Settings › System › Storage › Disks & volumes."
            : null;
    }

    public string Name { get; }
    public string Kind { get; }
    public string HealthText { get; }
    public bool IsHealthy { get; }
    public bool IsProblem { get; }
    public string? Reliability { get; }
    public string? Advice { get; }
}

/// <summary>
/// Optimization › Maintenance: Windows' own repair tools with progress, driver versions,
/// disk health, and one place to undo everything AERIX changed.
/// </summary>
public sealed class MaintenanceViewModel : ObservableObject
{
    private readonly AppServices _services;
    private bool _repairRunning;
    private bool _loaded;
    private string _driverStatus = "Loading…";
    private string _diskStatus = "Loading…";
    private string _restoreSummary = "";
    private int _changeCount;
    private (string Vendor, string Url)? _gpuPage;

    public MaintenanceViewModel(AppServices services)
    {
        _services = services;
        Repairs = new[]
        {
            new RepairTaskViewModel(this, RepairTool.ImageRepair, "Repair Windows image",
                "Checks the store Windows repairs itself from and downloads clean copies from Windows Update if anything is damaged. Run this first.",
                "Usually 5–20 minutes. Needs an internet connection."),
            new RepairTaskViewModel(this, RepairTool.SystemFileCheck, "Check system files",
                "Scans every protected Windows file and replaces damaged ones from that store.",
                "Usually 5–15 minutes."),
        };

        RefreshCommand = new AsyncRelayCommand(LoadAsync);
        OpenDeviceManagerCommand = new RelayCommand(() => ShellLauncher.OpenDeviceManager());
        OpenOptionalUpdatesCommand = new RelayCommand(() => ShellLauncher.OpenUri("ms-settings:windowsupdate-optionalupdates"));
        OpenGpuPageCommand = new RelayCommand(() => ShellLauncher.OpenUri(_gpuPage!.Value.Url), () => _gpuPage != null);
        OpenDisksSettingsCommand = new RelayCommand(() => ShellLauncher.OpenUri("ms-settings:disksandvolumes"));
        RestoreEverythingCommand = new AsyncRelayCommand(RestoreEverythingAsync, () => _changeCount > 0 && !_repairRunning);
        RestartAsAdminCommand = new RelayCommand(services.RestartAsAdmin);
        InitRegistryBackup();

        services.Backups.Changed += () => services.Ui.BeginInvoke(UpdateRestoreSummary);
    }

    public bool IsElevated => _services.IsElevated;

    // ------------------------------------------------------------------ repair

    public IReadOnlyList<RepairTaskViewModel> Repairs { get; }
    public bool CanRunRepair => IsElevated && !_repairRunning;

    internal async Task RunRepairAsync(RepairTaskViewModel task)
    {
        var ok = _services.Dialogs.Confirm($"{task.Title}?",
            $"Runs Microsoft's built-in “{task.Command}”. It only replaces damaged Windows files with clean copies from Microsoft; " +
            "your apps, games and personal files are not touched. " + task.Duration +
            " You can keep using your PC, but don't restart or shut down until it finishes.",
            "Start", DialogKind.Info);
        if (!ok) return;

        _repairRunning = true;
        task.IsRunning = true;
        task.Percent = 0;
        task.Status = "Starting…";
        CommandManager.InvalidateRequerySuggested();

        var progress = new Progress<RepairProgress>(p =>
        {
            if (p.Percent is { } pc)
            {
                task.Percent = pc;
                task.Status = $"{pc:0.#}% complete";
            }
            else if (p.Line.Length < 120 && !p.Line.StartsWith("Deployment Image", StringComparison.OrdinalIgnoreCase)
                     && !p.Line.StartsWith("Version", StringComparison.OrdinalIgnoreCase)
                     && !p.Line.StartsWith("Image Version", StringComparison.OrdinalIgnoreCase))
            {
                task.Status = p.Line;
            }
        });

        try
        {
            var outcome = await RepairTools.RunAsync(task.Tool, progress);
            task.SetOutcome(outcome.Verdict, outcome.Summary, outcome.LogPath);
            if (outcome.Verdict is RepairVerdict.Healthy or RepairVerdict.Repaired) _services.Notifications.Success(outcome.Summary);
            else _services.Notifications.Warning($"{task.Title}: {outcome.Summary}");
        }
        catch (Exception ex)
        {
            Log.Error($"{task.Title} failed to run.", ex);
            task.SetOutcome(RepairVerdict.Failed, $"Could not run: {ex.Message}", null);
        }
        finally
        {
            task.IsRunning = false;
            task.Status = "";
            _repairRunning = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    // ------------------------------------------------------------------ drivers

    public ObservableCollection<DriverRowViewModel> Drivers { get; } = new();
    public string DriverStatus { get => _driverStatus; private set => SetProperty(ref _driverStatus, value); }
    public string GpuPageText => _gpuPage == null ? "" : $"{_gpuPage.Value.Vendor} drivers";
    public bool HasGpuPage => _gpuPage != null;
    public ICommand OpenDeviceManagerCommand { get; }
    public ICommand OpenOptionalUpdatesCommand { get; }
    public ICommand OpenGpuPageCommand { get; }

    // ------------------------------------------------------------------ disks

    public ObservableCollection<DiskRowViewModel> Disks { get; } = new();
    public string DiskStatus { get => _diskStatus; private set => SetProperty(ref _diskStatus, value); }
    public ICommand OpenDisksSettingsCommand { get; }

    // ------------------------------------------------------------------ registry backup

    private string _registryBackupText = "";
    private bool _exporting;
    public string RegistryBackupText { get => _registryBackupText; private set => SetProperty(ref _registryBackupText, value); }
    public ICommand ExportRegistryCommand { get; private set; } = null!;
    public ICommand OpenRegistryBackupsCommand { get; private set; } = null!;

    private void InitRegistryBackup()
    {
        ExportRegistryCommand = new AsyncRelayCommand(ExportRegistryAsync, () => !_exporting);
        OpenRegistryBackupsCommand = new RelayCommand(() =>
        {
            System.IO.Directory.CreateDirectory(RegistryBackup.RootFolder);
            ShellLauncher.OpenFolder(RegistryBackup.Latest() ?? RegistryBackup.RootFolder);
        });
        UpdateRegistryBackupText();
    }

    private void UpdateRegistryBackupText()
    {
        var latest = RegistryBackup.Latest();
        RegistryBackupText = latest == null
            ? "No registry backup yet."
            : $"Last backup: {System.IO.Directory.GetCreationTime(latest):d MMM yyyy, HH:mm}";
    }

    private async Task ExportRegistryAsync()
    {
        _exporting = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var result = await Task.Run(() => RegistryBackup.Export());
            UpdateRegistryBackupText();
            if (result.Failed.Count == 0)
                _services.Notifications.Success($"{result.Exported} registry keys saved as .reg files.");
            else
                _services.Notifications.Warning($"{result.Exported} keys saved, {result.Failed.Count} could not be exported. See the log.");
        }
        catch (Exception ex)
        {
            Log.Error("Registry backup failed.", ex);
            _services.Notifications.Error("The registry backup could not be made. See the log for details.");
        }
        finally
        {
            _exporting = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    // ------------------------------------------------------------------ restore

    public string RestoreSummary { get => _restoreSummary; private set => SetProperty(ref _restoreSummary, value); }
    public bool HasChanges => _changeCount > 0;
    public ICommand RestoreEverythingCommand { get; }
    public ICommand RestartAsAdminCommand { get; }
    public ICommand RefreshCommand { get; }

    private (int Settings, IReadOnlyList<Aerix.Core.Startup.StartupItem> Startup, IReadOnlyList<Aerix.Core.Startup.ScheduledTaskItem> Tasks) CountChanges()
    {
        var settings = _services.Backups.Originals.Count;
        IReadOnlyList<Aerix.Core.Startup.StartupItem> startup;
        try { startup = _services.Startup.GetItems().Where(i => !i.IsEnabled).ToList(); }
        catch (Exception ex)
        {
            Log.Warning("Could not read startup items for the restore summary.", ex);
            startup = Array.Empty<Aerix.Core.Startup.StartupItem>();
        }
        IReadOnlyList<Aerix.Core.Startup.ScheduledTaskItem> tasks;
        try { tasks = _services.Tasks.DisabledByAerix(); }
        catch (Exception ex)
        {
            Log.Warning("Could not read scheduled tasks for the restore summary.", ex);
            tasks = Array.Empty<Aerix.Core.Startup.ScheduledTaskItem>();
        }
        return (settings, startup, tasks);
    }

    private void UpdateRestoreSummary()
    {
        var (settings, startup, tasks) = CountChanges();
        _changeCount = settings + startup.Count + tasks.Count;
        var parts = new List<string>();
        if (settings > 0) parts.Add(settings == 1 ? "1 Windows setting" : $"{settings} Windows settings");
        if (startup.Count > 0) parts.Add(startup.Count == 1 ? "1 startup app" : $"{startup.Count} startup apps");
        if (tasks.Count > 0) parts.Add(tasks.Count == 1 ? "1 scheduled task" : $"{tasks.Count} scheduled tasks");
        RestoreSummary = parts.Count == 0
            ? "AERIX hasn't changed anything on this PC right now. Cleaned files are not included: deleted temporary files can't be brought back."
            : $"AERIX changed {JoinParts(parts)}. This puts all of them back exactly as they were before AERIX touched them.";
        OnPropertyChanged(nameof(HasChanges));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task RestoreEverythingAsync()
    {
        var (settings, startup, tasks) = CountChanges();
        var details = _services.Backups.Originals.Select(b => new DialogDetail(b.TweakName, $"back to {b.OriginalDescription}"))
            .Concat(startup.Select(s => new DialogDetail(s.Name, "starts with Windows again")))
            .Concat(tasks.Select(t => new DialogDetail(ScheduledTaskViewModel.FriendlyName(t.Name), "scheduled task turned back on")))
            .ToList();
        if (details.Count == 0) return;

        var ok = _services.Dialogs.Confirm("Restore everything AERIX changed?",
            "Every Windows setting goes back to its saved original value, and every startup app and scheduled task AERIX turned off is switched back on. " +
            "Settings that need administrator rights are skipped when AERIX isn't running as administrator.",
            "Restore everything", DialogKind.Warning, details);
        if (!ok) return;

        var failures = new List<string>();
        var restored = 0;
        await Task.Run(() =>
        {
            foreach (var (tweak, result) in _services.Tweaks.RestoreAll())
            {
                if (result.Success) restored++;
                else failures.Add($"{tweak.Name}: {result.Message}");
            }
            foreach (var item in startup)
            {
                if (!_services.Startup.CanModify(item, out var reason))
                {
                    failures.Add($"{item.Name}: {reason}");
                    continue;
                }
                try
                {
                    _services.Startup.Enable(item);
                    restored++;
                }
                catch (Exception ex)
                {
                    Log.Error($"Could not turn {item.Name} back on.", ex);
                    failures.Add($"{item.Name}: {ex.Message}");
                }
            }
            foreach (var task in tasks)
            {
                try
                {
                    _services.Tasks.Enable(task);
                    restored++;
                }
                catch (Exception ex)
                {
                    Log.Error($"Could not turn task {task.Name} back on.", ex);
                    failures.Add($"{ScheduledTaskViewModel.FriendlyName(task.Name)}: {ex.Message}");
                }
            }
        });

        UpdateRestoreSummary();
        if (failures.Count == 0)
            _services.Notifications.Success(restored == 1 ? "1 change restored." : $"{restored} changes restored.");
        else
            _services.Dialogs.ShowInfo("Some changes were not restored", string.Join(Environment.NewLine, failures), DialogKind.Warning);
    }

    private static string JoinParts(List<string> parts) =>
        parts.Count <= 1 ? string.Concat(parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];

    // ------------------------------------------------------------------ loading

    public async Task LoadAsync()
    {
        UpdateRestoreSummary();
        if (_loaded && Drivers.Count > 0) return;
        _loaded = true;

        var driversTask = Task.Run(DriverInventory.Read);
        var disksTask = Task.Run(() => DiskHealth.Read(includeReliability: IsElevated));

        try
        {
            var drivers = await driversTask;
            Drivers.Clear();
            foreach (var d in drivers) Drivers.Add(new DriverRowViewModel(d));
            var gpu = drivers.FirstOrDefault(d => d.Category == DriverInventory.Graphics && !d.IsInbox);
            _gpuPage = gpu == null ? null : DriverInventory.GpuDriverPage(gpu);
            OnPropertyChanged(nameof(GpuPageText));
            OnPropertyChanged(nameof(HasGpuPage));
            DriverStatus = drivers.Count == 0 ? "No drivers found." : "";
        }
        catch (Exception ex)
        {
            Log.Warning("Could not read drivers.", ex);
            DriverStatus = "Could not read driver information. See the log for details.";
        }

        try
        {
            var disks = await disksTask;
            Disks.Clear();
            foreach (var d in disks) Disks.Add(new DiskRowViewModel(d));
            DiskStatus = disks.Count == 0 ? "No disks found."
                : IsElevated ? "" : "Run as administrator to also see temperature, wear and powered-on hours.";
        }
        catch (Exception ex)
        {
            Log.Warning("Could not read disk health.", ex);
            DiskStatus = "Windows did not report disk health on this PC.";
        }
    }
}
