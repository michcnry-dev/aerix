using System.Windows;
using Aerix.App.Views.Dialogs;

namespace Aerix.App.Services;

/// <summary>Visual tone of a dialog (icon and colour).</summary>
public enum DialogKind
{
    Info,
    Success,
    Warning,
    Danger
}

/// <summary>A label/value row shown in a dialog.</summary>
public sealed record DialogDetail(string Label, string Value);

/// <summary>Everything a dialog needs to render.</summary>
public sealed class DialogRequest
{
    public required string Title { get; init; }
    public required string Message { get; init; }
    public IReadOnlyList<DialogDetail> Details { get; init; } = Array.Empty<DialogDetail>();
    public string? Note { get; init; }
    public string ConfirmText { get; init; } = "OK";
    /// <summary>Null hides the cancel button (information dialog).</summary>
    public string? CancelText { get; init; }
    public DialogKind Kind { get; init; } = DialogKind.Info;
    /// <summary>Optional link shown bottom-left (https:// or ms-settings: only).</summary>
    public string? LinkText { get; init; }
    public string? LinkUri { get; init; }

    public bool HasLink => !string.IsNullOrEmpty(LinkText) && !string.IsNullOrEmpty(LinkUri);
    public bool HasDetails => Details.Count > 0;
    public bool HasNote => !string.IsNullOrWhiteSpace(Note);
    public bool HasCancel => CancelText != null;
}

/// <summary>Implemented by the main window to dim itself while a dialog is open.</summary>
public interface IDialogHost
{
    void SetDialogOverlay(bool visible);
}

/// <summary>Shows modal, themed confirmation and message dialogs.</summary>
public sealed class DialogService
{
    /// <summary>The window dialogs are centred on. Set once the main window exists.</summary>
    public Window? Owner { get; set; }

    /// <summary>Shows a dialog and returns true if the confirm button was pressed.</summary>
    public bool Show(DialogRequest request)
    {
        var host = Owner as IDialogHost;
        var dialog = new ConfirmDialog(request);
        if (Owner is { IsLoaded: true }) dialog.Owner = Owner;
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;

        host?.SetDialogOverlay(true);
        try
        {
            return dialog.ShowDialog() == true;
        }
        finally
        {
            host?.SetDialogOverlay(false);
        }
    }

    public bool Confirm(string title, string message, string confirmText = "Confirm", DialogKind kind = DialogKind.Warning,
        IReadOnlyList<DialogDetail>? details = null, string? note = null) =>
        Show(new DialogRequest
        {
            Title = title,
            Message = message,
            ConfirmText = confirmText,
            CancelText = "Cancel",
            Kind = kind,
            Details = details ?? Array.Empty<DialogDetail>(),
            Note = note
        });

    public void ShowInfo(string title, string message, DialogKind kind = DialogKind.Info) =>
        Show(new DialogRequest { Title = title, Message = message, Kind = kind });

    public void ShowError(string title, string message) =>
        Show(new DialogRequest
        {
            Title = title,
            Message = message,
            Kind = DialogKind.Danger,
            Note = "Details were written to the log (Settings → Data folder)."
        });
}
