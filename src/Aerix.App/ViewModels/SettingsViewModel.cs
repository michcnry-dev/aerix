using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows.Input;
using Aerix.App.Mvvm;
using Aerix.App.Services;
using Aerix.Core;
using Aerix.Core.Backup;
using Aerix.Core.Common;
using Aerix.Core.Logging;
using Aerix.Core.Settings;

namespace Aerix.App.ViewModels;

/// <summary>A Windows setting AERIX changed, with its saved original.</summary>
public sealed class BackupRowViewModel
{
    public BackupRowViewModel(BackupEntry entry, Func<BackupEntry, Task> undo)
    {
        Name = entry.TweakName;
        Detail = $"Original: {entry.OriginalDescription} · saved {entry.CapturedAt:d MMM yyyy, HH:mm}";
        UndoCommand = new AsyncRelayCommand(() => undo(entry));
    }

    public string Name { get; }
    public string Detail { get; }
    public ICommand UndoCommand { get; }
}

/// <summary>Settings: appearance, startup, backups and restore point, about.</summary>
public sealed class SettingsViewModel : PageViewModel
{
    private readonly AppServices _services;
    private bool _launchAtStartup;

    public SettingsViewModel(AppServices services)
    {
        _services = services;
        _launchAtStartup = SafeIsStartupEnabled();

        RestoreAllCommand = new AsyncRelayCommand(RestoreAllAsync, () => Backups.Count > 0);
        RestorePointCommand = new AsyncRelayCommand(CreateRestorePointAsync, () => services.IsElevated);
        RestartAsAdminCommand = new RelayCommand(services.RestartAsAdmin, () => !services.IsElevated);
        OpenDataFolderCommand = new RelayCommand(() => ShellLauncher.OpenFolder(AppPaths.DataDirectory));
        OpenSystemProtectionCommand = new RelayCommand(() => ShellLauncher.OpenSystemProtection());

        services.Backups.Changed += () => services.Ui.BeginInvoke(LoadBackups);
    }

    public override string Title => "Settings";
    public override string Glyph => "";

    // ------------------------------------------------------------------ appearance

    public IReadOnlyList<string> Themes { get; } = new[] { "System", "Light", "Dark" };

    public string SelectedTheme
    {
        get => _services.Settings.Current.Theme.ToString();
        set
        {
            if (!Enum.TryParse<AppTheme>(value, out var theme) || theme == _services.Settings.Current.Theme) return;
            _services.Settings.Current.Theme = theme;
            _services.Theme.Apply(theme);
            TrySave();
            OnPropertyChanged();
        }
    }

    // ------------------------------------------------------------------ startup

    public bool LaunchAtStartup
    {
        get => _launchAtStartup;
        set
        {
            if (value == _launchAtStartup) return;
            try
            {
                StartupRegistration.SetEnabled(value);
                _launchAtStartup = value;
                _services.Notifications.Success(value
                    ? "AERIX will start minimised when you sign in."
                    : "AERIX will no longer start when you sign in.");
            }
            catch (Exception ex)
            {
                Log.Error("Could not change the startup entry.", ex);
                _services.Notifications.Error("Could not change the startup setting.");
            }
            OnPropertyChanged();
        }
    }

    // ------------------------------------------------------------------ backups

    public ObservableCollection<BackupRowViewModel> Backups { get; } = new();
    public bool HasBackups => Backups.Count > 0;

    public string BackupSummary => Backups.Count switch
    {
        0 => "AERIX hasn't changed any Windows settings. When it does, the original value is saved here first.",
        1 => "1 Windows setting was changed by AERIX. Its original value is saved and can be restored.",
        var n => $"{n} Windows settings were changed by AERIX. Their original values are saved and can be restored."
    };

    public bool IsElevated => _services.IsElevated;

    public ICommand RestoreAllCommand { get; }
    public ICommand RestorePointCommand { get; }
    public ICommand RestartAsAdminCommand { get; }
    public ICommand OpenDataFolderCommand { get; }
    public ICommand OpenSystemProtectionCommand { get; }

    private void LoadBackups()
    {
        Backups.Clear();
        foreach (var e in _services.Backups.Originals) Backups.Add(new BackupRowViewModel(e, UndoAsync));
        OnPropertyChanged(nameof(HasBackups));
        OnPropertyChanged(nameof(BackupSummary));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task UndoAsync(BackupEntry entry)
    {
        var tweak = _services.Tweaks.Find(entry.TweakId);
        if (tweak == null) return;
        var ok = _services.Dialogs.Confirm($"Undo “{entry.TweakName}”?",
            $"Puts this setting back to {entry.OriginalDescription}.", "Undo", DialogKind.Info);
        if (!ok) return;

        var result = await Task.Run(() => _services.Tweaks.Restore(tweak));
        if (result.Success) _services.Notifications.Success(result.Message);
        else _services.Notifications.Error(result.Message);
    }

    private async Task RestoreAllAsync()
    {
        var ok = _services.Dialogs.Confirm("Restore all settings?",
            "Puts every Windows setting AERIX changed back to its original value.",
            "Restore all", DialogKind.Warning,
            Backups.Select(b => new DialogDetail(b.Name, b.Detail)).ToList());
        if (!ok) return;

        var results = await Task.Run(_services.Tweaks.RestoreAll);
        var failed = results.Where(r => !r.Result.Success).ToList();
        if (failed.Count == 0)
            _services.Notifications.Success(results.Count == 1 ? "1 setting restored." : $"{results.Count} settings restored.");
        else
            _services.Dialogs.ShowInfo("Some settings were not restored",
                string.Join(Environment.NewLine, failed.Select(f => $"{f.Tweak.Name}: {f.Result.Message}")), DialogKind.Warning);
    }

    private async Task CreateRestorePointAsync()
    {
        var ok = _services.Dialogs.Confirm("Create a restore point?",
            "Windows saves a snapshot of system files and settings that you can return to from System Protection. " +
            "This can take a minute. Windows allows only one restore point every 24 hours by default.",
            "Create", DialogKind.Info);
        if (!ok) return;

        _services.Notifications.Info("Creating restore point…");
        var result = await Task.Run(() => _services.RestorePoints.CreateRestorePoint("AERIX"));
        if (result.Created) _services.Notifications.Success(result.Message);
        else _services.Dialogs.ShowInfo("Restore point not created", result.Message, DialogKind.Warning);
    }

    // ------------------------------------------------------------------ about

    public string Version => "Version " + (Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0");
    public string DataFolder => AppPaths.DataDirectory;

    public override void OnNavigatedTo()
    {
        LoadBackups();
        _launchAtStartup = SafeIsStartupEnabled();
        OnPropertyChanged(nameof(LaunchAtStartup));
    }

    private static bool SafeIsStartupEnabled()
    {
        try { return StartupRegistration.IsEnabled; }
        catch { return false; }
    }

    private void TrySave()
    {
        try { _services.Settings.Save(); }
        catch { _services.Notifications.Error("Could not save settings."); }
    }
}
