using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using Aerix.App.Converters;
using Aerix.App.Mvvm;
using Aerix.App.Services;
using Aerix.Core.Processes;
using Aerix.Core.Startup;

namespace Aerix.App.ViewModels;

/// <summary>One running program in the Processes tab. Updated in place every couple of seconds.</summary>
public sealed class ProcessRowViewModel : ObservableObject
{
    private ProcessGroup _group;

    public ProcessRowViewModel(ProcessGroup group, Func<ProcessRowViewModel, Task> end)
    {
        _group = group;
        EndCommand = new AsyncRelayCommand(() => end(this), () => _group.CanEnd);
    }

    public ProcessGroup Group => _group;
    public string Key => _group.Name;
    public string DisplayName => _group.DisplayName;
    public string Detail
    {
        get
        {
            var parts = new List<string>();
            if (!_group.DisplayName.Equals(_group.Name, StringComparison.OrdinalIgnoreCase)) parts.Add(_group.Name + ".exe");
            if (_group.Count > 1) parts.Add($"{_group.Count} processes");
            parts.Add(_group.HasWindow ? "Open window" : "Background");
            return string.Join(" · ", parts);
        }
    }
    public string CpuText => _group.CpuPercent < 0.1 ? "0%" : $"{_group.CpuPercent:0.#}%";
    /// <summary>3D-engine GPU use from Windows' counters; null when they aren't available.</summary>
    public double? GpuPercent { get; private set; }
    public string GpuText => GpuPercent is not { } g ? "—" : g < 0.1 ? "0%" : $"{g:0.#}%";
    public string MemoryText => Formatting.Bytes(_group.MemoryBytes);
    public bool CanEnd => _group.CanEnd;
    public string? ProtectedReason => _group.ProtectedReason;
    public bool IsBusy => _group.CpuPercent >= 10;
    public ICommand EndCommand { get; }

    public void Update(ProcessGroup group, double? gpuPercent)
    {
        _group = group;
        GpuPercent = gpuPercent;
        OnPropertyChanged(nameof(GpuPercent));
        OnPropertyChanged(nameof(GpuText));
        OnPropertyChanged(nameof(Group));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(CpuText));
        OnPropertyChanged(nameof(MemoryText));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(CanEnd));
        OnPropertyChanged(nameof(ProtectedReason));
    }
}

/// <summary>A scheduled task an app installed, with an on/off switch that asks first.</summary>
public sealed class ScheduledTaskViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Func<Task> _reload;
    private bool _isBusy;

    public ScheduledTaskViewModel(ScheduledTaskItem item, AppServices services, Func<Task> reload)
    {
        Item = item;
        _services = services;
        _reload = reload;
    }

    public ScheduledTaskItem Item { get; }
    public string Name => FriendlyName(Item.Name);

    public string Detail
    {
        get
        {
            if (!Item.CanChange) return Item.ProtectedReason!;
            var program = Item.Program == null ? null : Path.GetFileName(Item.Program);
            var text = Item.When + (program != null ? $" · {program}" : "");
            return Item.DisabledByAerix && !Item.IsEnabled ? "Turned off by AERIX · " + text : text;
        }
    }

    public bool IsInteractive => Item.CanChange && !_isBusy;

    public bool IsOn
    {
        get => Item.IsEnabled;
        set
        {
            if (value == IsOn || _isBusy) return;
            Application.Current.Dispatcher.BeginInvoke(async () => await ChangeAsync(value));
        }
    }

    /// <summary>Strips the user SID and GUID suffixes apps append to task names.</summary>
    public static string FriendlyName(string name)
    {
        var n = Regex.Replace(name, @"[-_ ]?S-1-5-21(-\d+)+", "");
        n = Regex.Replace(n, @"[-_ ]?\{?[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}?", "");
        n = Regex.Replace(n, @"\s[0-9A-F]{16}$", "");
        return n.Trim(' ', '-', '_').Length > 0 ? n.Trim(' ', '-', '_') : name;
    }

    private async Task ChangeAsync(bool turnOn)
    {
        var details = new List<DialogDetail> { new("Runs", Item.When) };
        if (Item.Program != null) details.Add(new DialogDetail("Program", Item.Program));
        details.Add(new DialogDetail("Task", Item.Path));

        var ok = turnOn
            ? _services.Dialogs.Confirm($"Turn “{Name}” back on?", "The task runs on its schedule again.", "Turn on", DialogKind.Info, details)
            : _services.Dialogs.Confirm($"Turn off “{Name}”?",
                "The task stays installed but won't run on its own. The app itself still works when you open it; " +
                "only this automatic background job stops. You can turn it back on here any time.",
                "Turn off", DialogKind.Info, details);
        if (!ok)
        {
            OnPropertyChanged(nameof(IsOn));
            return;
        }

        _isBusy = true;
        OnPropertyChanged(nameof(IsInteractive));
        try
        {
            await Task.Run(() =>
            {
                if (turnOn) _services.Tasks.Enable(Item);
                else _services.Tasks.Disable(Item);
            });
            _services.Notifications.Success(turnOn ? $"{Name} is on again." : $"{Name} is turned off.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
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
