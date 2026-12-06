using System.IO;
using System.Windows;
using Aerix.App.Converters;
using Aerix.App.Mvvm;
using Aerix.App.Services;
using Aerix.Core.Startup;

namespace Aerix.App.ViewModels;

/// <summary>
/// One app in the Startup list. The switch asks first; turning it off saves the exact entry so
/// turning it back on restores it.
/// </summary>
public sealed class StartupItemViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Func<Task> _reload;
    private bool _isBusy;

    public StartupItemViewModel(StartupItem item, ulong memoryBytes, AppServices services, Func<Task> reload)
    {
        Item = item;
        _services = services;
        _reload = reload;
        CanModify = services.Startup.CanModify(item, out var reason) || !item.IsEnabled;
        DisabledReason = reason;
        // Memory of the app's running processes (all windows/tabs), not just what startup added.
        MemoryText = memoryBytes > 0 ? $"Running · {Formatting.Bytes(memoryBytes)}" : "";
    }

    public StartupItem Item { get; }
    public string Name => Item.Name;
    public string SourceText => Item.SourceText;
    public string MemoryText { get; }
    public bool HasMemory => MemoryText.Length > 0;
    public bool CanModify { get; }
    public string DisabledReason { get; }

    /// <summary>Second line: why it can't be changed, a hint, or where it's registered.</summary>
    public string Detail
    {
        get
        {
            if (!Item.IsEnabled) return "Turned off by AERIX · " + Item.SourceText;
            if (!CanModify) return DisabledReason;
            if (!Item.FileExists) return "The program file no longer exists · " + Item.SourceText;
            return Item.Hint is { } h ? h : Item.SourceText;
        }
    }

    public bool IsInteractive => CanModify && !_isBusy;

    public bool IsOn
    {
        get => Item.IsEnabled && !Item.DisabledInTaskManager;
        set
        {
            if (value == IsOn || _isBusy) return;
            Application.Current.Dispatcher.BeginInvoke(async () => await ChangeAsync(value));
        }
    }

    private async Task ChangeAsync(bool turnOn)
    {
        var ok = turnOn
            ? _services.Dialogs.Confirm($"Start “{Name}” with Windows again?",
                "Puts the startup entry AERIX saved back exactly where it was.", "Turn on", DialogKind.Info)
            : _services.Dialogs.Confirm($"Stop “{Name}” starting with Windows?",
                "The app stays installed and still opens when you start it yourself. AERIX saves the startup entry first, " +
                "so you can turn it back on here any time. Some apps add themselves back when you open them.",
                "Turn off", DialogKind.Info,
                new List<DialogDetail> { new("Command", Item.Command), new("Registered in", Item.SourceText) });
        if (!ok)
        {
            OnPropertyChanged(nameof(IsOn)); // snap the switch back
            return;
        }

        _isBusy = true;
        OnPropertyChanged(nameof(IsInteractive));
        try
        {
            await Task.Run(() =>
            {
                if (turnOn) _services.Startup.Enable(Item);
                else _services.Startup.Disable(Item);
            });
            _services.Notifications.Success(turnOn ? $"{Name} will start with Windows again." : $"{Name} won't start with Windows.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException
                                       or System.Security.SecurityException)
        {
            _services.Notifications.Error(ex.Message);
        }
        finally
        {
            _isBusy = false;
            await _reload();
        }
    }
}
