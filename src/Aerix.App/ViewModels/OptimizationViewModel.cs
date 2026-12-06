using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Windows.Input;
using Aerix.App.Converters;
using Aerix.App.Mvvm;
using Aerix.App.Services;
using Aerix.Core.Cleanup;
using Aerix.Core.Games;
using Aerix.Core.Logging;
using Aerix.Core.SystemInfo;
using Aerix.Core.Tweaks;

namespace Aerix.App.ViewModels;

public sealed record HeavyAppViewModel(string Name, string MemoryText, int Instances)
{
    public string InstancesText => Instances > 1 ? $"{Instances} processes" : "";
}

/// <summary>One cache in the Cleanup tab, with its scanned size and a checkbox.</summary>
public sealed class CacheItemViewModel : ObservableObject
{
    private bool _isSelected = true;
    private long _bytes;
    private string _sizeText = "…";

    public CacheItemViewModel(CacheCategory category) => Category = category;

    public CacheCategory Category { get; }
    public string Title => Category.Title;
    public string Description => Category.Description;
    public bool IsSelected { get => _isSelected; set { if (SetProperty(ref _isSelected, value)) CommandManager.InvalidateRequerySuggested(); } }
    public long Bytes { get => _bytes; set => SetProperty(ref _bytes, value); }
    public string SizeText { get => _sizeText; set => SetProperty(ref _sizeText, value); }
}

public sealed record VolumeViewModel(string Name, string Detail, double UsedPercent);

public sealed record AdapterViewModel(string Name, string Kind, IReadOnlyList<DialogDetail> Rows);

/// <summary>Optimization: Windows settings, cleanup and network, as three simple tabs.</summary>
public sealed class OptimizationViewModel : PageViewModel
{
    private readonly AppServices _services;
    private readonly ProcessMonitor _processes = new();
    private string _selectedTab = "Windows";

    private string _tempText = "Not scanned yet";
    private TempScanResult? _tempScan;
    private string _recycleText = "—";
    private long _recycleItems;
    private bool _isBusy;

    public OptimizationViewModel(AppServices services)
    {
        _services = services;
        Maintenance = new MaintenanceViewModel(services);
        Network = new NetworkViewModel(services);
        _processTimer.Tick += async (_, _) => await SampleProcessesAsync();
        WindowsRows = services.Tweaks.Tweaks.Where(t => t.Category == "Windows")
            .Select(t => new TweakRowViewModel(t, services)).ToList();
        Shortcuts = TweakCatalog.Shortcuts.Where(s => s.Category == "Windows").Select(s => new ShortcutViewModel(s)).ToList();
        // AERIX Pro: advanced settings, one card per group. The tab only exists when Pro provides some.
        AdvancedGroups = services.Tweaks.Tweaks.Where(t => t.Category == AdvancedCategory)
            .GroupBy(t => t.Group)
            .Select(g => new AdvancedGroupViewModel(g.Key, g.Select(t => new TweakRowViewModel(t, services)).ToList()))
            .ToList();
        Tabs = AdvancedGroups.Count > 0
            ? new[] { "Windows", "Startup", "Processes", "Cleanup", "Network", "Maintenance", "Advanced" }
            : new[] { "Windows", "Startup", "Processes", "Cleanup", "Network", "Maintenance" };

        RefreshAppsCommand = new AsyncRelayCommand(RefreshAppsAsync);
        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !IsBusy);
        CleanCommand = new AsyncRelayCommand(CleanAsync, () => !IsBusy && _tempScan is { FileCount: > 0 });
        EmptyRecycleCommand = new AsyncRelayCommand(EmptyRecycleAsync, () => !IsBusy && _recycleItems > 0);
        RestartAsAdminCommand = new RelayCommand(services.RestartAsAdmin);
        RefreshStartupCommand = new AsyncRelayCommand(LoadStartupAsync);
        ClearDoCacheCommand = new AsyncRelayCommand(ClearDoCacheAsync, () => !IsBusy && IsElevated && HasDoCache);
        CleanCachesCommand = new AsyncRelayCommand(CleanCachesAsync, () => !IsBusy && Caches.Any(c => c.IsSelected && c.Bytes > 0));
    }

    public ICommand RefreshStartupCommand { get; }

    // ------------------------------------------------------------------ Windows features status + Delivery Optimization

    private DeliveryOptimizationInfo? _deliveryOptimization;
    private string _doCacheText = "Checking…";
    public ObservableCollection<CheckViewModel> FeatureChecks { get; } = new();
    public string DoCacheText { get => _doCacheText; private set => SetProperty(ref _doCacheText, value); }
    public bool HasDoCache => _deliveryOptimization is { CacheSizeBytes: > 0 };
    public ICommand ClearDoCacheCommand { get; }

    private async Task LoadFeatureChecksAsync()
    {
        try
        {
            _deliveryOptimization = await Task.Run(WindowsSettingsChecks.ReadDeliveryOptimization);
            var checks = await Task.Run(() => WindowsSettingsChecks.Run(_deliveryOptimization));
            FeatureChecks.Clear();
            foreach (var c in checks.OrderBy(c => c.Status == CheckStatus.Suggestion ? 0 : 1))
                FeatureChecks.Add(new CheckViewModel(c));
            UpdateDoText();
        }
        catch (Exception ex)
        {
            Log.Warning("Reading Windows feature status failed.", ex);
        }
    }

    private void UpdateDoText()
    {
        DoCacheText = _deliveryOptimization == null ? "Not available on this PC."
            : _deliveryOptimization.CacheSizeBytes == 0 ? "Empty"
            : Formatting.Bytes(_deliveryOptimization.CacheSizeBytes);
        OnPropertyChanged(nameof(HasDoCache));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ClearDoCacheAsync()
    {
        var ok = _services.Dialogs.Confirm(
            "Clear the Delivery Optimization cache?",
            $"Removes {DoCacheText} of Windows Update and Microsoft Store downloads that Windows keeps to share with other PCs. " +
            "Updates that are still installing are not affected; Windows downloads again if it needs something.",
            "Clear", DialogKind.Info);
        if (!ok) return;

        IsBusy = true;
        try
        {
            var result = await Task.Run(WindowsSettingsChecks.ClearDeliveryOptimizationCache);
            if (result.Succeeded) _services.Notifications.Success($"Delivery Optimization cache cleared ({DoCacheText}).");
            else _services.Notifications.Error("Windows could not clear the Delivery Optimization cache.");
        }
        catch (Exception ex)
        {
            Log.Error("Clearing the Delivery Optimization cache failed.", ex);
            _services.Notifications.Error("Windows could not clear the Delivery Optimization cache.");
        }
        finally
        {
            IsBusy = false;
        }
        _deliveryOptimization = await Task.Run(WindowsSettingsChecks.ReadDeliveryOptimization);
        UpdateDoText();
    }

    public override string Title => "Optimization";
    public override string Glyph => "";

    public IReadOnlyList<string> Tabs { get; }

    // ------------------------------------------------------------------ Advanced tab (AERIX Pro)

    /// <summary>Tweak category the Pro add-on uses for its advanced settings.</summary>
    public const string AdvancedCategory = "Advanced";
    public IReadOnlyList<AdvancedGroupViewModel> AdvancedGroups { get; }
    public bool IsAdvancedTab => SelectedTab == "Advanced";
    public bool ShowAdvancedAdminHint => !_services.IsElevated && AdvancedGroups.SelectMany(g => g.Rows).Any(r => r.RequiresAdmin);

    // ------------------------------------------------------------------ Startup tab

    private string _startupSummary = "Loading…";
    public ObservableCollection<StartupItemViewModel> StartupItems { get; } = new();
    public string StartupSummary { get => _startupSummary; private set => SetProperty(ref _startupSummary, value); }
    public bool IsStartupTab => SelectedTab == "Startup";

    private async Task LoadStartupAsync()
    {
        try
        {
            var rows = await Task.Run(() => _services.Startup.GetItems()
                .Select(i => (Item: i, Memory: i.IsEnabled ? Aerix.Core.Startup.StartupManager.CurrentMemory(i) : 0UL))
                .ToList());
            StartupItems.Clear();
            foreach (var (item, memory) in rows)
                StartupItems.Add(new StartupItemViewModel(item, memory, _services, LoadStartupAsync));

            var on = rows.Count(r => r.Item.IsEnabled && !r.Item.DisabledInTaskManager);
            var offByAerix = rows.Count(r => !r.Item.IsEnabled);
            StartupSummary = $"{on} app{(on == 1 ? "" : "s")} start with Windows" +
                             (offByAerix > 0 ? $" · {offByAerix} turned off by AERIX" : "") + ".";
        }
        catch (Exception ex)
        {
            Log.Warning("Could not list startup apps.", ex);
            StartupSummary = "Could not read the startup list. See the log for details.";
        }
    }

    public string SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (value == null || !SetProperty(ref _selectedTab, value)) return;
            OnPropertyChanged(nameof(IsWindowsTab));
            OnPropertyChanged(nameof(IsStartupTab));
            OnPropertyChanged(nameof(IsCleanupTab));
            OnPropertyChanged(nameof(IsNetworkTab));
            OnPropertyChanged(nameof(IsMaintenanceTab));
            OnPropertyChanged(nameof(IsProcessesTab));
            OnPropertyChanged(nameof(IsAdvancedTab));
            if (value != "Processes") _processTimer.Stop();
            if (value != "Network") Network.Stop();
            _ = LoadTabAsync();
        }
    }

    public bool IsWindowsTab => SelectedTab == "Windows";
    public bool IsCleanupTab => SelectedTab == "Cleanup";
    public bool IsNetworkTab => SelectedTab == "Network";
    public bool IsMaintenanceTab => SelectedTab == "Maintenance";
    public bool IsProcessesTab => SelectedTab == "Processes";

    // ------------------------------------------------------------------ Processes tab

    private readonly Aerix.Core.Processes.ProcessExplorer _explorer = new();
    private readonly System.Windows.Threading.DispatcherTimer _processTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private string _processSort = "CPU";
    private bool _showWindowsProcesses;
    private string _processSummary = "Loading…";
    private bool _sampling;

    public ObservableCollection<ProcessRowViewModel> Processes { get; } = new();
    private readonly Aerix.Core.Processes.GpuUsageSampler _gpuSampler = new();
    public IReadOnlyList<string> ProcessSorts { get; } = new[] { "CPU", "GPU", "Memory" };
    public string ProcessSummary { get => _processSummary; private set => SetProperty(ref _processSummary, value); }

    public string ProcessSort
    {
        get => _processSort;
        set { if (value != null && SetProperty(ref _processSort, value)) _ = SampleProcessesAsync(); }
    }

    public bool ShowWindowsProcesses
    {
        get => _showWindowsProcesses;
        set { if (SetProperty(ref _showWindowsProcesses, value)) _ = SampleProcessesAsync(); }
    }

    private async Task SampleProcessesAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var (groups, gpuUsage) = await Task.Run(() => (_explorer.Sample(), _gpuSampler.Sample()));
            double? Gpu(Aerix.Core.Processes.ProcessGroup g) =>
                gpuUsage == null ? null : Aerix.Core.Processes.GpuUsageSampler.SumFor(gpuUsage, g.Ids);
            var shown = groups.Where(g => ShowWindowsProcesses || !g.IsWindowsComponent);
            shown = ProcessSort switch
            {
                "Memory" => shown.OrderByDescending(g => g.MemoryBytes),
                "GPU" => shown.OrderByDescending(g => Math.Round(Gpu(g) ?? 0, 1)).ThenByDescending(g => g.CpuPercent),
                _ => shown.OrderByDescending(g => Math.Round(g.CpuPercent, 1)).ThenByDescending(g => g.MemoryBytes),
            };
            var ordered = shown.ToList();

            var existing = Processes.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);
            var rows = ordered.Select(g =>
            {
                if (!existing.TryGetValue(g.Name, out var row)) row = new ProcessRowViewModel(g, EndProcessAsync);
                row.Update(g, Gpu(g));
                return row;
            }).ToList();

            // Sync in place so the list doesn't flicker or lose its scroll position.
            for (var i = 0; i < rows.Count; i++)
            {
                var at = Processes.IndexOf(rows[i]);
                if (at == i) continue;
                if (at >= 0) Processes.Move(at, i);
                else Processes.Insert(i, rows[i]);
            }
            while (Processes.Count > rows.Count) Processes.RemoveAt(Processes.Count - 1);

            var apps = groups.Count(g => !g.IsWindowsComponent);
            var total = groups.Sum(g => g.Count);
            ProcessSummary = $"{apps} apps and {groups.Count - apps} Windows components running ({total} processes). Updates every 2 seconds.";
        }
        catch (Exception ex)
        {
            Log.Warning("Could not list processes.", ex);
            ProcessSummary = "Could not read running processes.";
        }
        finally
        {
            _sampling = false;
        }
    }

    private async Task EndProcessAsync(ProcessRowViewModel row)
    {
        var g = row.Group;
        var details = new List<DialogDetail> { new("Processes", g.Count.ToString()), new("Memory", row.MemoryText) };
        if (g.Path != null) details.Add(new DialogDetail("Program", g.Path));
        var ok = _services.Dialogs.Confirm($"End “{g.DisplayName}”?",
            (g.Count == 1 ? "Closes it straight away. " : $"Closes all {g.Count} of its processes straight away. ") +
            "Anything unsaved in it is lost. Nothing else changes, and you can open it again any time.",
            "End task", DialogKind.Warning, details);
        if (!ok) return;

        var result = await Task.Run(() => _explorer.End(g));
        if (result.Failed == 0) _services.Notifications.Success($"{g.DisplayName} was closed.");
        else if (result.Ended > 0) _services.Notifications.Warning($"{result.Ended} of {g.Count} processes closed. {result.Message}");
        else _services.Notifications.Error($"{g.DisplayName} was not closed. {result.Message}");
        await SampleProcessesAsync();
    }

    public override void OnNavigatedFrom()
    {
        _processTimer.Stop();
        Network.Stop();
    }

    // ------------------------------------------------------------------ Scheduled tasks (Startup tab)

    private string _tasksSummary = "Loading…";
    public ObservableCollection<ScheduledTaskViewModel> ScheduledTasks { get; } = new();
    public string TasksSummary { get => _tasksSummary; private set => SetProperty(ref _tasksSummary, value); }

    private async Task LoadTasksAsync()
    {
        try
        {
            var list = await Task.Run(_services.Tasks.GetTasks);
            ScheduledTasks.Clear();
            foreach (var t in list.Tasks) ScheduledTasks.Add(new ScheduledTaskViewModel(t, _services, LoadTasksAsync));
            var on = list.Tasks.Count(t => t.IsEnabled);
            TasksSummary = $"{list.Tasks.Count} from your apps, {on} switched on. {list.WindowsTaskCount} Windows tasks are hidden: AERIX doesn't change those.";
        }
        catch (Exception ex)
        {
            Log.Warning("Could not list scheduled tasks.", ex);
            TasksSummary = "Could not read scheduled tasks.";
        }
    }

    public MaintenanceViewModel Maintenance { get; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            SetProperty(ref _isBusy, value);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public ICommand RestartAsAdminCommand { get; }
    public bool IsElevated => _services.IsElevated;

    // ------------------------------------------------------------------ Windows tab

    public IReadOnlyList<TweakRowViewModel> WindowsRows { get; }
    public IReadOnlyList<ShortcutViewModel> Shortcuts { get; }
    public ObservableCollection<HeavyAppViewModel> HeavyApps { get; } = new();
    public ICommand RefreshAppsCommand { get; }

    private async Task RefreshAppsAsync()
    {
        try
        {
            var own = Process.GetCurrentProcess().ProcessName;
            var list = await Task.Run(() => _processes.Sample()
                .Where(p => p.Name is not ("Idle" or "System" or "Registry" or "Memory Compression" or "Secure System" or "vmmem")
                            && !p.Name.Equals(own, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.MemoryBytes)
                .Take(6)
                .ToList());
            HeavyApps.Clear();
            foreach (var p in list)
                HeavyApps.Add(new HeavyAppViewModel(p.Name, Formatting.Bytes(p.MemoryBytes), p.InstanceCount));
        }
        catch (Exception ex)
        {
            Log.Warning("Could not list processes.", ex);
        }
    }

    // ------------------------------------------------------------------ Cleanup tab

    public string TempText { get => _tempText; private set => SetProperty(ref _tempText, value); }
    public string RecycleText { get => _recycleText; private set => SetProperty(ref _recycleText, value); }
    public ObservableCollection<VolumeViewModel> Volumes { get; } = new();

    public string TempScopeText => _services.IsElevated
        ? "Your temp folder and the Windows temp folder. Only files older than 24 hours; files in use are skipped."
        : "Your temp folder. Only files older than 24 hours; files in use are skipped. Run as administrator to include the Windows temp folder.";

    public ICommand ScanCommand { get; }
    public ICommand CleanCommand { get; }
    public ICommand EmptyRecycleCommand { get; }

    private async Task ScanAsync()
    {
        IsBusy = true;
        TempText = "Scanning…";
        try
        {
            _tempScan = await Task.Run(_services.Cleaner.Scan);
            TempText = _tempScan.FileCount == 0
                ? "Nothing to clean."
                : $"{Formatting.Bytes(_tempScan.Bytes)} in {_tempScan.FileCount:N0} files can be removed.";

            var sizes = await Task.Run(() => Caches.Select(c => c.Category.Cleaner.Scan().Bytes).ToList());
            for (var i = 0; i < Caches.Count; i++)
            {
                Caches[i].Bytes = sizes[i];
                Caches[i].SizeText = sizes[i] == 0 ? "Empty" : Formatting.Bytes(sizes[i]);
            }

            var (bytes, items) = await Task.Run(RecycleBin.Query);
            _recycleItems = items;
            RecycleText = items == 0 ? "Empty" : $"{Formatting.Bytes(bytes)} · {items:N0} items";

            await LoadVolumesAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Cleanup scan failed.", ex);
            TempText = "Scan failed. See the log for details.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task CleanAsync()
    {
        if (_tempScan == null) return;
        var ok = _services.Dialogs.Confirm(
            "Clean temporary files?",
            $"Removes about {Formatting.Bytes(_tempScan.Bytes)} of temporary files that are older than 24 hours. " +
            "Files that are in use are skipped. Your documents, downloads and other personal files are never touched.",
            "Clean", DialogKind.Info);
        if (!ok) return;

        IsBusy = true;
        try
        {
            var result = await Task.Run(_services.Cleaner.Clean);
            var msg = $"Freed {Formatting.Bytes(result.BytesFreed)} ({result.FilesDeleted:N0} files).";
            if (result.FilesSkipped > 0) msg += $" {result.FilesSkipped:N0} in use were left alone.";
            _services.Notifications.Success(msg);
        }
        finally
        {
            IsBusy = false;
        }
        await ScanAsync();
    }

    public IReadOnlyList<CacheItemViewModel> Caches { get; } = CacheCatalog.Detect().Select(c => new CacheItemViewModel(c)).ToList();
    public bool HasCaches => Caches.Count > 0;
    public ICommand CleanCachesCommand { get; }

    private async Task CleanCachesAsync()
    {
        var chosen = Caches.Where(c => c.IsSelected && c.Bytes > 0).ToList();
        if (chosen.Count == 0) return;
        var ok = _services.Dialogs.Confirm(
            "Clear the selected caches?",
            "Windows and your graphics driver rebuild these by themselves. Files that are in use are skipped. " +
            "After clearing shader caches, each game may load or stutter a little more the first time it starts.",
            "Clear", DialogKind.Info,
            chosen.Select(c => new DialogDetail(c.Title, c.SizeText)).ToList());
        if (!ok) return;

        IsBusy = true;
        try
        {
            var results = await Task.Run(() => chosen.Select(c => c.Category.Cleaner.Clean()).ToList());
            var freed = results.Sum(r => r.BytesFreed);
            var skipped = results.Sum(r => r.FilesSkipped);
            var msg = $"Freed {Formatting.Bytes(freed)}.";
            if (skipped > 0) msg += $" {skipped:N0} files in use were left alone.";
            _services.Notifications.Success(msg);
        }
        finally
        {
            IsBusy = false;
        }
        await ScanAsync();
    }

    private async Task EmptyRecycleAsync()
    {
        var ok = _services.Dialogs.Confirm(
            "Empty the Recycle Bin?",
            $"Permanently deletes everything in the Recycle Bin ({RecycleText}). This cannot be undone.",
            "Empty Recycle Bin", DialogKind.Danger);
        if (!ok) return;

        IsBusy = true;
        try
        {
            var emptied = await Task.Run(RecycleBin.Empty);
            if (emptied) _services.Notifications.Success("Recycle Bin emptied.");
            else _services.Notifications.Error("Windows could not empty the Recycle Bin.");
        }
        finally
        {
            IsBusy = false;
        }
        await ScanAsync();
    }

    private async Task LoadVolumesAsync()
    {
        var drives = await Task.Run(() => DriveInfo.GetDrives()
            .Where(d => d.IsReady && d.DriveType == DriveType.Fixed)
            .Select(d => new VolumeViewModel(
                string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name.TrimEnd('\\') : $"{d.VolumeLabel} ({d.Name.TrimEnd('\\')})",
                $"{Formatting.Bytes(d.AvailableFreeSpace)} free of {Formatting.Bytes(d.TotalSize)}",
                d.TotalSize == 0 ? 0 : 100.0 * (d.TotalSize - d.TotalFreeSpace) / d.TotalSize))
            .ToList());
        Volumes.Clear();
        foreach (var v in drives) Volumes.Add(v);
    }

    public StorageViewModel Storage { get; } = new();

    // ------------------------------------------------------------------ Network tab

    public NetworkViewModel Network { get; }

    // ------------------------------------------------------------------ lifecycle

    public override void OnNavigatedTo() => _ = LoadTabAsync();

    private async Task LoadTabAsync()
    {
        switch (SelectedTab)
        {
            case "Windows":
                await Task.WhenAll(WindowsRows.Select(r => r.RefreshAsync()).Append(LoadFeatureChecksAsync()));
                await RefreshAppsAsync();
                break;
            case "Startup":
                await Task.WhenAll(LoadStartupAsync(), LoadTasksAsync());
                break;
            case "Processes":
                await SampleProcessesAsync();
                _processTimer.Start();
                break;
            case "Cleanup":
                if (!IsBusy) await Task.WhenAll(ScanAsync(), LoadFeatureChecksAsync(), Storage.LoadAsync());
                break;
            case "Network":
                await Network.LoadAsync();
                break;
            case "Maintenance":
                await Maintenance.LoadAsync();
                break;
            case "Advanced":
                await Task.WhenAll(AdvancedGroups.SelectMany(g => g.Rows).Select(r => r.RefreshAsync()));
                break;
        }
    }
}

/// <summary>One card on the Advanced tab: a group of related settings.</summary>
public sealed record AdvancedGroupViewModel(string Title, IReadOnlyList<TweakRowViewModel> Rows);
