using Aerix.Core;
using Aerix.Core.Backup;
using Aerix.Core.Optimization;
using Aerix.Core.Pro;

namespace Aerix.App.Services;

/// <summary>The free app's side of the AERIX Pro contract.</summary>
public sealed class ProHost : IProHost
{
    private readonly AppServices _services;

    public ProHost(AppServices services) => _services = services;

    public event Action<ScanReport>? ScanCompleted;
    public event Action<OptimizeRunReport>? OptimizeCompleted;

    public BackupStore Backups => _services.Backups;
    public string DataDirectory => AppPaths.DataDirectory;

    public void Navigate(string target) => _services.Navigator?.Open(target);

    public bool Confirm(string title, string message, string confirmText) =>
        _services.Dialogs.Confirm(title, message, confirmText, DialogKind.Warning);

    public void Notify(string message, bool isError = false)
    {
        if (isError) _services.Notifications.Error(message);
        else _services.Notifications.Success(message);
    }

    public void RaiseScanCompleted(ScanReport report) => Safe(() => ScanCompleted?.Invoke(report));
    public void RaiseOptimizeCompleted(OptimizeRunReport report) => Safe(() => OptimizeCompleted?.Invoke(report));

    /// <summary>A problem in the add-on must never break the free app.</summary>
    private static void Safe(Action action)
    {
        try { action(); }
        catch (Exception ex) { Aerix.Core.Logging.Log.Warning("The AERIX Pro add-on failed while handling an event.", ex); }
    }
}
