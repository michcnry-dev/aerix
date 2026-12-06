using System.Collections.ObjectModel;
using System.Windows.Input;
using Aerix.App.Converters;
using Aerix.App.Mvvm;
using Aerix.App.Services;
using Aerix.Core.Cleanup;
using Aerix.Core.Common;
using Aerix.Core.Logging;

namespace Aerix.App.ViewModels;

public sealed class StorageFolderViewModel
{
    public StorageFolderViewModel(StorageFolder f, long largest)
    {
        Name = f.Name;
        Path = f.Path;
        SizeText = Formatting.Bytes(f.Bytes);
        Percent = largest <= 0 ? 0 : 100.0 * f.Bytes / largest;
        KindText = f.Kind switch
        {
            StorageKind.Personal => "Your files",
            StorageKind.Games => "Games",
            _ => "App data",
        };
        OpenCommand = new RelayCommand(() => ShellLauncher.OpenFolder(Path));
    }

    public string Name { get; }
    public string Path { get; }
    public string SizeText { get; }
    public string KindText { get; }
    public double Percent { get; }
    public ICommand OpenCommand { get; }
}

public sealed class InstalledAppViewModel
{
    public InstalledAppViewModel(InstalledApp a)
    {
        Name = a.Name;
        var parts = new List<string>();
        if (a.Publisher.Length > 0) parts.Add(a.Publisher);
        if (a.InstalledOn is { } d) parts.Add($"Installed {d:d MMM yyyy}");
        Detail = string.Join(" · ", parts);
        SizeText = a.SizeBytes is { } b ? Formatting.Bytes(b) : "Size not reported";
    }

    public string Name { get; }
    public string Detail { get; }
    public string SizeText { get; }
}

/// <summary>
/// Cleanup › "What's using space" and "Installed apps". Read-only: AERIX opens folders and Settings,
/// it never deletes personal files or uninstalls anything.
/// </summary>
public sealed class StorageViewModel : ObservableObject
{
    private const int CollapsedAppCount = 8;
    private IReadOnlyList<InstalledApp> _apps = Array.Empty<InstalledApp>();
    private bool _isAnalyzing;
    private bool _showAllApps;
    private string _status = "Not measured yet";
    private string _appsStatus = "Loading…";

    public StorageViewModel()
    {
        AnalyzeCommand = new AsyncRelayCommand(AnalyzeAsync, () => !_isAnalyzing);
        ToggleAppsCommand = new RelayCommand(() =>
        {
            _showAllApps = !_showAllApps;
            FillApps();
        });
        OpenAppsSettingsCommand = new RelayCommand(() => ShellLauncher.OpenUri("ms-settings:appsfeatures"));
        OpenStorageSettingsCommand = new RelayCommand(() => ShellLauncher.OpenUri("ms-settings:storagesense"));
    }

    public ObservableCollection<StorageFolderViewModel> Folders { get; } = new();
    public ObservableCollection<InstalledAppViewModel> Apps { get; } = new();
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string AppsStatus { get => _appsStatus; private set => SetProperty(ref _appsStatus, value); }
    public bool IsAnalyzing { get => _isAnalyzing; private set { if (SetProperty(ref _isAnalyzing, value)) CommandManager.InvalidateRequerySuggested(); } }
    public bool HasMoreApps => _apps.Count > CollapsedAppCount;
    public string ToggleAppsText => _showAllApps ? "Show fewer" : $"Show all {_apps.Count}";

    public ICommand AnalyzeCommand { get; }
    public ICommand ToggleAppsCommand { get; }
    public ICommand OpenAppsSettingsCommand { get; }
    public ICommand OpenStorageSettingsCommand { get; }

    private bool _loaded;

    public async Task LoadAsync()
    {
        if (_loaded) return;
        _loaded = true;
        await Task.WhenAll(AnalyzeAsync(), LoadAppsAsync());
    }

    private async Task AnalyzeAsync()
    {
        if (IsAnalyzing) return;
        IsAnalyzing = true;
        Status = "Measuring folders…";
        try
        {
            var progress = new Progress<string>(s => Status = s);
            var report = await Task.Run(() => StorageAnalyzer.Analyze(progress));
            var shown = report.Folders.Where(f => f.Bytes > 0).ToList();
            var largest = Math.Max(shown.Select(f => f.Bytes).DefaultIfEmpty(0).Max(), report.OtherBytes);
            Folders.Clear();
            foreach (var f in shown) Folders.Add(new StorageFolderViewModel(f, largest));
            Status = report.DriveTotalBytes == 0
                ? "Sizes of the folders that usually take the most space."
                : $"{Formatting.Bytes(report.DriveUsedBytes)} used on {report.Drive} · " +
                  $"{Formatting.Bytes(report.OtherBytes)} is Windows, programs and everything else.";
        }
        catch (Exception ex)
        {
            Log.Warning("Storage analysis failed.", ex);
            Status = "Could not measure folders. See the log for details.";
        }
        finally
        {
            IsAnalyzing = false;
        }
    }

    private async Task LoadAppsAsync()
    {
        try
        {
            _apps = await Task.Run(InstalledApps.Read);
            AppsStatus = _apps.Count == 0 ? "No desktop apps found." : "";
        }
        catch (Exception ex)
        {
            Log.Warning("Could not list installed apps.", ex);
            AppsStatus = "Could not list installed apps.";
        }
        FillApps();
    }

    private void FillApps()
    {
        Apps.Clear();
        foreach (var a in _showAllApps ? _apps : _apps.Take(CollapsedAppCount)) Apps.Add(new InstalledAppViewModel(a));
        OnPropertyChanged(nameof(HasMoreApps));
        OnPropertyChanged(nameof(ToggleAppsText));
    }
}
