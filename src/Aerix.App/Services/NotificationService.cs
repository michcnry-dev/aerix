namespace Aerix.App.Services;

/// <summary>Short, non-blocking toast notifications shown in the corner of the main window.</summary>
public sealed class NotificationService
{
    /// <summary>Raised on the UI thread; the main window animates the toast.</summary>
    public event Action<string, DialogKind>? Notified;

    public void Success(string message) => Notified?.Invoke(message, DialogKind.Success);
    public void Info(string message) => Notified?.Invoke(message, DialogKind.Info);
    public void Warning(string message) => Notified?.Invoke(message, DialogKind.Warning);
    public void Error(string message) => Notified?.Invoke(message, DialogKind.Danger);
}
