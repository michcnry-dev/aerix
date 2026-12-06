using System.Windows;
using System.Windows.Threading;
using Aerix.Core.Backup;
using Aerix.Core.Cleanup;
using Aerix.Core.Network;
using Aerix.Core.Optimization;
using Aerix.Core.Security;
using Aerix.Core.Settings;
using Aerix.Core.SystemInfo;
using Aerix.Core.Tweaks;

namespace Aerix.App.Services;

/// <summary>
/// Composition root: creates every long-lived service once at startup and hands them to
/// view models through their constructors.
/// </summary>
public sealed class AppServices
{
    private Task<HardwareSnapshot>? _hardware;

    private AppServices()
    {
        Backups = new BackupStore();
        Tweaks = new TweakEngine(TweakCatalog.CreateDefault(), Backups);
        // Read-only check in the background: forget backups of settings already back at their original value.
        _ = Task.Run(() =>
        {
            try { Tweaks.PruneUnchanged(); }
            catch (Exception ex) { Aerix.Core.Logging.Log.Warning("Checking backups failed.", ex); }
        });
        Cleaner = new TempCleaner();
        Optimizer = new Optimizer(Tweaks, Cleaner);
        Startup = new Aerix.Core.Startup.StartupManager(Backups);
        Tasks = new Aerix.Core.Startup.ScheduledTaskManager(Backups);
        Scanner = new SystemScanner(Tweaks, Startup, Cleaner, Backups);
    }

    public SystemScanner Scanner { get; }

    /// <summary>Opens a page (and tab) by name, e.g. "Optimization:Startup". Set by the shell.</summary>
    public ViewModels.INavigator? Navigator { get; set; }

    public Aerix.Core.Startup.StartupManager Startup { get; }
    public Aerix.Core.Startup.ScheduledTaskManager Tasks { get; }

    /// <summary>The running instance (used only by infrastructure such as AsyncRelayCommand).</summary>
    public static AppServices? Current { get; private set; }

    public SettingsStore Settings { get; } = new();
    public ThemeService Theme { get; } = new();
    public DialogService Dialogs { get; } = new();
    public NotificationService Notifications { get; } = new();
    public BackupStore Backups { get; }
    public TweakEngine Tweaks { get; }
    public TempCleaner Cleaner { get; }
    public Optimizer Optimizer { get; }
    public NetworkDiagnostics Network { get; } = new();
    public SystemRestoreService RestorePoints { get; } = new();

    /// <summary>
    /// Hardware is detected once, in the background (WMI queries take a second or two).
    /// Every page awaits the same task.
    /// </summary>
    public Task<HardwareSnapshot> Hardware => _hardware ??= Task.Run(() => new SystemInfoService().Capture());

    /// <summary>UI-thread dispatcher for events raised on background threads.</summary>
    public Dispatcher Ui => Application.Current.Dispatcher;

    public bool IsElevated => AdminHelper.IsElevated;

    /// <summary>Asks, then relaunches AERIX with a UAC prompt. Used by the few admin-only features.</summary>
    public void RestartAsAdmin()
    {
        var ok = Dialogs.Confirm(
            "Restart as administrator?",
            "Only a few clearly labelled features need administrator rights (system-wide policies, " +
            "the Windows temp folder and restore points). AERIX will close and reopen with a Windows prompt.",
            "Restart", DialogKind.Info);
        if (!ok) return;

        if (AdminHelper.TryRestartElevated())
            Application.Current.Shutdown();
        else
            Notifications.Warning("Restart cancelled. Still running as a standard user.");
    }

    public static AppServices Create()
    {
        Current = new AppServices();
        return Current;
    }
}
