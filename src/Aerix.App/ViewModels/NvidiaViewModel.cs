using System.Windows.Input;
using Aerix.App.Converters;
using Aerix.App.Mvvm;
using Aerix.App.Services;
using Aerix.Core.Common;
using Aerix.Core.Logging;
using Aerix.Core.Nvidia;

namespace Aerix.App.ViewModels;

public sealed record NvidiaGameGroupViewModel(string Name, IReadOnlyList<TweakRowViewModel> Rows);

/// <summary>
/// Gaming › NVIDIA: live readings from NVML, driver settings (global and per game) through NVAPI, the
/// Windows graphics preference page, and one button that puts back every NVIDIA setting AERIX changed.
/// </summary>
public sealed class NvidiaViewModel : ObservableObject
{
    private readonly AppServices _services;
    private NvidiaMonitor? _monitor;
    private bool _monitorTried;
    private bool _sampling;
    private string _gpuName = "NVIDIA graphics card";
    private string _driverText = "";
    private string _usageText = "—", _tempText = "—", _vramText = "—", _powerText = "—", _clockText = "—", _fanText = "—";
    private string _restoreSummary = "";

    public NvidiaViewModel(AppServices services, IEnumerable<string> installedGames)
    {
        _services = services;
        var tweaks = services.Tweaks.Tweaks.OfType<NvidiaSettingTweak>().ToList();
        GlobalRows = tweaks.Where(t => t.Game == null).Select(t => new TweakRowViewModel(t, services)).ToList();
        var installed = installedGames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        GameGroups = NvidiaSettings.Games
            .Where(g => installed.Contains(g.Name))
            .Select(g => new NvidiaGameGroupViewModel(g.Name,
                tweaks.Where(t => t.Game == g).Select(t => new TweakRowViewModel(t, services)).ToList()))
            .Where(g => g.Rows.Count > 0)
            .ToList();

        RestoreDefaultsCommand = new AsyncRelayCommand(RestoreDefaultsAsync, () => ChangedTweaks().Any());
        OpenGraphicsSettingsCommand = new RelayCommand(() => ShellLauncher.OpenUri("ms-settings:display-advancedgraphics"));
        OpenDriverDetailsCommand = new RelayCommand(() => _services.Navigator?.Open("Optimization:Maintenance"));
        services.Backups.Changed += () => services.Ui.BeginInvoke(UpdateRestoreSummary);
        UpdateRestoreSummary();
    }

    public IReadOnlyList<TweakRowViewModel> GlobalRows { get; }
    public IReadOnlyList<NvidiaGameGroupViewModel> GameGroups { get; }
    public bool HasGameGroups => GameGroups.Count > 0;

    public string GpuName { get => _gpuName; private set => SetProperty(ref _gpuName, value); }
    public string DriverText { get => _driverText; private set => SetProperty(ref _driverText, value); }
    public string UsageText { get => _usageText; private set => SetProperty(ref _usageText, value); }
    public string TempText { get => _tempText; private set => SetProperty(ref _tempText, value); }
    public string VramText { get => _vramText; private set => SetProperty(ref _vramText, value); }
    public string PowerText { get => _powerText; private set => SetProperty(ref _powerText, value); }
    public string ClockText { get => _clockText; private set => SetProperty(ref _clockText, value); }
    public string FanText { get => _fanText; private set => SetProperty(ref _fanText, value); }
    public string RestoreSummary { get => _restoreSummary; private set => SetProperty(ref _restoreSummary, value); }

    public ICommand RestoreDefaultsCommand { get; }
    public ICommand OpenGraphicsSettingsCommand { get; }
    public ICommand OpenDriverDetailsCommand { get; }

    public async Task RefreshAsync()
    {
        await Task.WhenAll(GlobalRows.Concat(GameGroups.SelectMany(g => g.Rows)).Select(r => r.RefreshAsync()));
        UpdateRestoreSummary();
    }

    /// <summary>Called every 2 seconds while the tab is visible. The NVML handle stays open until <see cref="Stop"/>.</summary>
    public async Task SampleAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var reading = await Task.Run(() =>
            {
                if (_monitor == null && !_monitorTried)
                {
                    _monitorTried = true;
                    _monitor = NvidiaMonitor.TryOpen();
                }
                return _monitor?.Read();
            });
            if (reading == null)
            {
                DriverText = "Live readings aren't available: NVIDIA's monitoring library (NVML) wasn't found.";
                return;
            }

            GpuName = reading.Name;
            DriverText = reading.DriverVersion.Length > 0 ? $"Driver {reading.DriverVersion}" : "";
            UsageText = reading.GpuPercent is { } u ? $"{u}%" : "—";
            TempText = reading.TemperatureC is { } t ? $"{t} °C" : "—";
            VramText = reading is { MemoryUsedBytes: { } used, MemoryTotalBytes: { } total }
                ? $"{Formatting.Bytes(used)} / {Formatting.Bytes(total)}" : "—";
            PowerText = reading.PowerWatts is { } w ? $"{w:0} W" : "—";
            ClockText = reading.GraphicsClockMHz is { } c ? $"{c:N0} MHz" : "—";
            FanText = reading.FanPercent is { } f ? $"{f}%" : "—";
        }
        catch (Exception ex)
        {
            Log.Warning("Reading the NVIDIA card failed.", ex);
        }
        finally
        {
            _sampling = false;
        }
    }

    public void Stop()
    {
        _monitor?.Dispose();
        _monitor = null;
        _monitorTried = false;
    }

    private IEnumerable<NvidiaSettingTweak> ChangedTweaks() =>
        _services.Tweaks.Tweaks.OfType<NvidiaSettingTweak>().Where(t => _services.Backups.GetOriginal(t.Id) != null);

    private void UpdateRestoreSummary()
    {
        var count = ChangedTweaks().Count();
        RestoreSummary = count == 0
            ? "AERIX hasn't changed any NVIDIA settings. Settings you changed yourself in NVIDIA Control Panel are never touched."
            : $"AERIX changed {count} NVIDIA {(count == 1 ? "setting" : "settings")}. This puts {(count == 1 ? "it" : "them")} back exactly as before; " +
              "settings you changed yourself in NVIDIA Control Panel stay as they are.";
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task RestoreDefaultsAsync()
    {
        var changed = ChangedTweaks().ToList();
        if (changed.Count == 0) return;
        var details = changed.Select(t => new DialogDetail($"{t.Group}: {t.Name}", $"back to {_services.Backups.GetOriginal(t.Id)!.OriginalDescription}")).ToList();
        var ok = _services.Dialogs.Confirm("Restore NVIDIA settings?",
            "Puts every NVIDIA setting AERIX changed back to the value it had before. Games pick it up the next time they start.",
            "Restore", DialogKind.Info, details);
        if (!ok) return;

        var failures = new List<string>();
        await Task.Run(() =>
        {
            foreach (var t in changed)
            {
                var result = _services.Tweaks.Restore(t);
                if (!result.Success) failures.Add($"{t.Group}: {t.Name}: {result.Message}");
            }
        });
        await RefreshAsync();
        if (failures.Count == 0) _services.Notifications.Success("NVIDIA settings restored.");
        else _services.Dialogs.ShowInfo("Some NVIDIA settings were not restored", string.Join(Environment.NewLine, failures), DialogKind.Warning);
    }
}
