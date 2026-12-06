using System.Windows;
using System.Windows.Input;
using Aerix.App.Mvvm;
using Aerix.App.Services;
using Aerix.Core.Common;
using Aerix.Core.Tweaks;

namespace Aerix.App.ViewModels;

/// <summary>
/// One setting in a minimal list: name, one-line summary, Recommended/Optional label and
/// either a toggle (on = optimised) or a segmented choice (power plan).
///
/// Every change asks for confirmation, goes through the TweakEngine (backup → apply →
/// verify) and can be undone. Turning a toggle off restores the original value when AERIX
/// made the change.
/// </summary>
public sealed class TweakRowViewModel : ObservableObject
{
    private readonly AppServices _services;
    private TweakStatus? _status;
    private bool _isBusy;
    private bool _canModify;
    private string _disabledReason = "";

    public TweakRowViewModel(Tweak tweak, AppServices services)
    {
        Tweak = tweak;
        _services = services;
        UndoCommand = new AsyncRelayCommand(UndoAsync, () => HasBackup && !IsBusy);
        InfoCommand = new RelayCommand(ShowInfo);
    }

    public Tweak Tweak { get; }
    public string Name => Tweak.Name;
    public string Summary => Tweak.Summary;
    public bool IsRecommended => Tweak.IsRecommended;
    public bool RequiresAdmin => Tweak.RequiresAdmin;
    public bool IsHighRisk => Tweak.Risk == RiskLevel.High;
    public bool IsToggle => Tweak.RecommendedOptionId != null;
    public bool IsChoice => !IsToggle;
    /// <summary>Choices, re-read on refresh (power plans can be added or removed in Windows).</summary>
    public IReadOnlyList<TweakOption> Options { get; private set; } = Array.Empty<TweakOption>();

    public ICommand UndoCommand { get; }
    public ICommand InfoCommand { get; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value)) OnPropertyChanged(nameof(IsInteractive));
        }
    }

    public bool CanModify
    {
        get => _canModify;
        private set
        {
            if (SetProperty(ref _canModify, value)) OnPropertyChanged(nameof(IsInteractive));
        }
    }

    /// <summary>True when the toggle / choice can be used right now.</summary>
    public bool IsInteractive => CanModify && !IsBusy && _status?.Error == null;

    public string DisabledReason
    {
        get => _disabledReason;
        private set => SetProperty(ref _disabledReason, value);
    }

    public bool HasBackup => _status?.Backup != null;

    /// <summary>The option currently active in Windows / the game, or null when unknown.</summary>
    public string? CurrentOptionId => _status?.CurrentOptionId;
    public string CurrentDescription => _status?.CurrentDescription ?? "Unknown";

    private bool _isShown = true;

    /// <summary>False when the change would do nothing on this PC (and AERIX hasn't changed it): hidden.</summary>
    public bool IsShown
    {
        get => _isShown;
        private set => SetProperty(ref _isShown, value);
    }

    /// <summary>Small status line under the summary ("Changed by AERIX · was On").</summary>
    public string StatusText
    {
        get
        {
            if (_status == null) return "";
            if (_status.Error != null) return "Could not read the current value.";
            if (!CanModify && !string.IsNullOrEmpty(DisabledReason)) return DisabledReason;
            if (_status.Backup != null) return $"Changed by AERIX · originally {_status.Backup.OriginalDescription}";
            return IsChoice ? $"Current: {_status.CurrentDescription}" : "";
        }
    }

    /// <summary>Toggle state: on when the optimised option is active.</summary>
    public bool IsOn
    {
        get => IsToggle && _status?.CurrentOptionId == Tweak.RecommendedOptionId;
        set
        {
            if (value == IsOn || IsBusy) return;
            // Defer: the toggle already moved, the dialog decides whether it stays there.
            Application.Current.Dispatcher.BeginInvoke(async () => await ToggleAsync(value));
        }
    }

    /// <summary>Selected option for multi-choice settings.</summary>
    public TweakOption? SelectedOption
    {
        get => Options.FirstOrDefault(o => o.Id == _status?.CurrentOptionId);
        set
        {
            if (value == null || value.Id == _status?.CurrentOptionId || IsBusy) return;
            Application.Current.Dispatcher.BeginInvoke(async () => await ChooseAsync(value));
        }
    }

    /// <summary>Re-reads the setting from Windows (off the UI thread: some reads start powercfg).</summary>
    public async Task RefreshAsync()
    {
        var (status, canModify, reason, options, applicable) = await Task.Run(() =>
        {
            var ok = _services.Tweaks.CanModify(Tweak, out var why);
            IReadOnlyList<TweakOption> opts;
            try { opts = Tweak.GetOptions(); }
            catch { opts = Array.Empty<TweakOption>(); }
            bool useful;
            try { useful = Tweak.IsApplicable(); }
            catch { useful = true; }
            return (_services.Tweaks.GetStatus(Tweak), ok, why, opts, useful);
        });
        _status = status;
        IsShown = applicable || status.Backup != null;
        if (!options.SequenceEqual(Options))
        {
            Options = options;
            OnPropertyChanged(nameof(Options));
        }
        CanModify = canModify;
        DisabledReason = reason;
        OnPropertyChanged(nameof(IsOn));
        OnPropertyChanged(nameof(SelectedOption));
        OnPropertyChanged(nameof(HasBackup));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsInteractive));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ToggleAsync(bool turnOn)
    {
        if (turnOn)
        {
            await ApplyAsync(Tweak.RecommendedOptionId!);
        }
        else if (HasBackup)
        {
            await UndoAsync();
        }
        else
        {
            // AERIX did not change it, so there is no backup: switch to the other option (which is backed up).
            var other = Options.FirstOrDefault(o => o.Id != Tweak.RecommendedOptionId);
            if (other != null) await ApplyAsync(other.Id);
            else await RefreshAsync();
        }
    }

    private Task ChooseAsync(TweakOption option) => ApplyAsync(option.Id);

    private async Task ApplyAsync(string optionId)
    {
        var option = Options.First(o => o.Id == optionId);
        var current = _status?.CurrentDescription ?? "Unknown";

        var details = new List<DialogDetail>
        {
            new("Change", $"{current} → {option.Label}"),
            new("Effect", Tweak.Effect),
            new("Risk", $"{Tweak.Risk} · {Tweak.RiskReason}"),
            new("Applies to", Tweak.Scope),
        };
        var confirmed = _services.Dialogs.Confirm(
            Tweak.Name, Tweak.Description, "Apply",
            Tweak.Risk == RiskLevel.Low ? DialogKind.Info : DialogKind.Warning,
            details,
            (Tweak.ApplyNote is { } n ? n + " " : "") + "The current value is saved first, so you can undo this any time.");

        if (!confirmed)
        {
            await RefreshAsync(); // snap the toggle back
            return;
        }

        IsBusy = true;
        try
        {
            var result = await Task.Run(() => _services.Tweaks.Apply(Tweak, optionId));
            if (result.Success) _services.Notifications.Success(result.Message);
            else _services.Notifications.Error(result.Message);
        }
        finally
        {
            IsBusy = false;
            await RefreshAsync();
        }
    }

    private async Task UndoAsync()
    {
        var backup = _status?.Backup;
        if (backup == null) return;

        var confirmed = _services.Dialogs.Confirm(
            $"Undo “{Tweak.Name}”?",
            $"Puts this setting back to the value it had before AERIX changed it: {backup.OriginalDescription}.",
            "Undo", DialogKind.Info);
        if (!confirmed)
        {
            await RefreshAsync();
            return;
        }

        IsBusy = true;
        try
        {
            var result = await Task.Run(() => _services.Tweaks.Restore(Tweak));
            if (result.Success) _services.Notifications.Success(result.Message);
            else _services.Notifications.Error(result.Message);
        }
        finally
        {
            IsBusy = false;
            await RefreshAsync();
        }
    }

    private void ShowInfo()
    {
        var details = new List<DialogDetail>
        {
            new("Effect", Tweak.Effect),
            new("Risk", $"{Tweak.Risk} · {Tweak.RiskReason}"),
            new("Applies to", Tweak.Scope),
            new("How", Tweak.Mechanism),
        };
        if (Tweak.RecommendationReason is { } why) details.Insert(0, new DialogDetail("Why", why));

        _services.Dialogs.Show(new DialogRequest
        {
            Title = Tweak.Name,
            Message = Tweak.Description,
            Details = details,
            ConfirmText = "Close",
            LinkText = "Microsoft documentation",
            LinkUri = Tweak.DocumentationUrl,
            Kind = DialogKind.Info
        });
    }
}

/// <summary>A link to the Windows Settings page that owns a feature AERIX does not change itself.</summary>
public sealed class ShortcutViewModel
{
    public ShortcutViewModel(Core.Tweaks.SettingsShortcut shortcut)
    {
        Title = shortcut.Title;
        Description = shortcut.Description;
        OpenCommand = new RelayCommand(() => ShellLauncher.OpenUri(shortcut.Uri));
    }

    public string Title { get; }
    public string Description { get; }
    public ICommand OpenCommand { get; }
}
