using System.Collections.ObjectModel;
using System.Net.NetworkInformation;
using System.Windows.Input;
using Aerix.App.Converters;
using Aerix.App.Mvvm;
using Aerix.App.Services;
using Aerix.Core.Common;
using Aerix.Core.Games;
using Aerix.Core.Logging;
using Aerix.Core.Network;

namespace Aerix.App.ViewModels;

/// <summary>One read-only finding with an optional "Open" link to the place it can be changed.</summary>
public sealed class CheckViewModel
{
    public CheckViewModel(GameCheck check)
    {
        Title = check.Title;
        Why = check.Why;
        Status = check.Status;
        ValueText = check.Status == CheckStatus.Good
            ? check.Current
            : $"{check.Current} → {check.Recommended}";
        Recommended = check.Recommended;
        WhereToChange = check.WhereToChange;
        ActionUri = check.ActionUri;
        OpenCommand = new RelayCommand(() => { if (ActionUri != null) ShellLauncher.OpenUri(ActionUri); });
    }

    public string Title { get; }
    public string Why { get; }
    public CheckStatus Status { get; }
    public string ValueText { get; }
    public string Recommended { get; }
    public string? WhereToChange { get; }
    public string? ActionUri { get; }
    public bool HasAction => ActionUri != null;
    public bool IsGood => Status == CheckStatus.Good;
    public bool IsSuggestion => Status == CheckStatus.Suggestion;
    public string Glyph => Status switch
    {
        CheckStatus.Good => "",
        CheckStatus.Suggestion => "",
        _ => ""
    };
    public ICommand OpenCommand { get; }
}

/// <summary>Another app using noticeable resources while the game runs.</summary>
public sealed record OtherAppViewModel(string Name, string Detail);

/// <summary>
/// A tab for one detected game: live usage while it runs, presets, what AERIX can change, a
/// check of the game's own settings, an in-game guide and the Windows settings that matter for it.
/// </summary>
public sealed class GameTabViewModel : ObservableObject, IDisposable
{
    private const int PingWindow = 30;

    private readonly GameProfile _profile;
    private readonly AppServices _services;
    private readonly GameProcessMonitor _monitor;
    private readonly Aerix.Core.Processes.ProcessExplorer _explorer = new();
    private readonly List<double?> _pings = new();
    private readonly Ping _ping = new();
    private GameCheckContext _context = new(false, 0);
    private IReadOnlyList<GamePreset> _presets = Array.Empty<GamePreset>();
    private string? _selectedPresetName;
    private bool _isRunning, _sampling, _applying;
    private string _summary = "";
    private string _presetMatchText = "";
    private string _cpuText = "—", _gpuText = "—", _memoryText = "—", _pingText = "—", _jitterText = "—", _lossText = "—";

    public GameTabViewModel(GameProfile profile, AppServices services)
    {
        _profile = profile;
        _services = services;
        _monitor = new GameProcessMonitor(profile.ProcessNames);
        Rows = services.Tweaks.Tweaks
            .Where(t => t.Category == "Game:" + profile.Id)
            .Select(t => new TweakRowViewModel(t, services))
            .ToList();
        ApplyPresetCommand = new AsyncRelayCommand(ApplyPresetAsync, () => SelectedPreset is { CanApply: true } && !_applying && !IsRunning);
    }

    public string Name => _profile.Name;
    public string Approach => _profile.Approach;
    public string FpsCounterHint => _profile.FpsCounterHint;
    public IReadOnlyList<TweakRowViewModel> Rows { get; }
    public bool HasRows => Rows.Count > 0;
    public ObservableCollection<CheckViewModel> Checks { get; } = new();
    public ObservableCollection<CheckViewModel> GuideItems { get; } = new();
    public ObservableCollection<CheckViewModel> SystemChecks { get; } = new();
    public ObservableCollection<OtherAppViewModel> OtherApps { get; } = new();
    public bool HasGuide => GuideItems.Count > 0;
    public bool HasOtherApps => OtherApps.Count > 0;

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (!SetProperty(ref _isRunning, value)) return;
            OnPropertyChanged(nameof(IsNotRunning));
            OnPropertyChanged(nameof(LiveCaption));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsNotRunning => !IsRunning;
    public string Summary { get => _summary; private set => SetProperty(ref _summary, value); }

    public string LiveCaption => IsRunning
        ? $"{Name} is running. Updates every 2 seconds."
        : $"Start {Name} and this shows how much CPU, graphics card and memory it uses, plus your connection.";

    public string CpuText { get => _cpuText; private set => SetProperty(ref _cpuText, value); }
    public string GpuText { get => _gpuText; private set => SetProperty(ref _gpuText, value); }
    public string MemoryText { get => _memoryText; private set => SetProperty(ref _memoryText, value); }
    public string PingText { get => _pingText; private set => SetProperty(ref _pingText, value); }
    public string JitterText { get => _jitterText; private set => SetProperty(ref _jitterText, value); }
    public string LossText { get => _lossText; private set => SetProperty(ref _lossText, value); }

    // ------------------------------------------------------------------ presets

    public IReadOnlyList<string> PresetNames => _presets.Select(p => p.Name).ToList();
    public bool HasPresets => _presets.Count > 0;
    public GamePreset? SelectedPreset => _presets.FirstOrDefault(p => p.Name == _selectedPresetName);
    public string PresetDescription => SelectedPreset?.Description ?? "";
    public bool PresetCanApply => SelectedPreset?.CanApply == true;
    public bool PresetIsGuide => SelectedPreset is { CanApply: false };
    public string PresetMatchText { get => _presetMatchText; private set => SetProperty(ref _presetMatchText, value); }
    public ICommand ApplyPresetCommand { get; }

    public string? SelectedPresetName
    {
        get => _selectedPresetName;
        set
        {
            if (value == null || !SetProperty(ref _selectedPresetName, value)) return;
            OnPropertyChanged(nameof(SelectedPreset));
            OnPropertyChanged(nameof(PresetDescription));
            OnPropertyChanged(nameof(PresetCanApply));
            OnPropertyChanged(nameof(PresetIsGuide));
            CommandManager.InvalidateRequerySuggested();
            // Guide presets (VALORANT) change what the settings check recommends.
            if (PresetIsGuide) _ = RunChecksAsync();
        }
    }

    public async Task RefreshAsync(GameCheckContext context)
    {
        _context = context;
        var presets = _profile.GetPresets(context);
        if (!presets.Select(p => p.Description).SequenceEqual(_presets.Select(p => p.Description)))
        {
            _presets = presets;
            OnPropertyChanged(nameof(PresetNames));
            OnPropertyChanged(nameof(HasPresets));
            if (_selectedPresetName == null || presets.All(p => p.Name != _selectedPresetName))
            {
                _selectedPresetName = presets.FirstOrDefault()?.Name;
                OnPropertyChanged(nameof(SelectedPresetName));
                OnPropertyChanged(nameof(SelectedPreset));
                OnPropertyChanged(nameof(PresetDescription));
                OnPropertyChanged(nameof(PresetCanApply));
                OnPropertyChanged(nameof(PresetIsGuide));
            }
        }

        await Task.WhenAll(RunChecksAsync(), Task.WhenAll(Rows.Select(r => r.RefreshAsync())));
        UpdatePresetMatch();
    }

    private async Task RunChecksAsync()
    {
        try
        {
            var preset = PresetIsGuide ? SelectedPreset!.Id : null;
            var ctx = _context with { PresetId = preset };
            var (running, checks, system) = await Task.Run(() =>
                (_profile.IsRunning(), _profile.Check(ctx), GameSystemChecks.Run(_profile, ctx)));
            IsRunning = running;

            Checks.Clear();
            // Suggestions first, so the useful items are on top.
            foreach (var c in checks.OrderBy(c => c.Status switch { CheckStatus.Suggestion => 0, CheckStatus.Unknown => 1, _ => 2 }))
                Checks.Add(new CheckViewModel(c));

            GuideItems.Clear();
            if (preset != null)
                foreach (var g in _profile.GetGuide(preset)) GuideItems.Add(new CheckViewModel(g));
            OnPropertyChanged(nameof(HasGuide));

            SystemChecks.Clear();
            foreach (var c in system.OrderBy(c => c.Status switch { CheckStatus.Suggestion => 0, CheckStatus.Good => 1, _ => 2 }))
                SystemChecks.Add(new CheckViewModel(c));

            var todo = checks.Count(c => c.Status == CheckStatus.Suggestion);
            Summary = checks.Count > 0 && checks.All(c => c.Status == CheckStatus.Unknown) ? "AERIX couldn't read this game's settings yet."
                : preset == GameProfile.CustomPresetId ? "Custom preset: your current values, without recommendations."
                : todo == 0 ? "Your settings already match AERIX's recommendations."
                : todo == 1 ? "1 setting is worth changing."
                : $"{todo} settings are worth changing.";
        }
        catch (Exception ex)
        {
            Log.Warning($"Checking {_profile.Name} settings failed.", ex);
            Summary = "Could not read this game's settings.";
        }
    }

    /// <summary>"Your settings match the Balanced preset" when every change of a preset is already in place.</summary>
    private void UpdatePresetMatch()
    {
        if (_presets.Count == 0 || _presets.All(p => !p.CanApply)) { PresetMatchText = ""; return; }
        var current = Rows.ToDictionary(r => r.Tweak.Id, r => r.CurrentOptionId);
        var match = _presets.FirstOrDefault(p => p.Changes.All(c => current.GetValueOrDefault(c.TweakId) == c.OptionId));
        PresetMatchText = match != null ? $"Your settings match the {match.Name} preset." : "Your settings don't match a preset (that's fine).";
    }

    private async Task ApplyPresetAsync()
    {
        var preset = SelectedPreset;
        if (preset is not { CanApply: true }) return;
        if (_profile.IsRunning())
        {
            _services.Notifications.Error($"Close {Name} first. It saves its settings when it exits and would undo the preset.");
            return;
        }

        var steps = preset.Changes
            .Select(c => (Change: c, Row: Rows.FirstOrDefault(r => r.Tweak.Id == c.TweakId)))
            .Where(s => s.Row != null && s.Row.CurrentOptionId != s.Change.OptionId)
            .ToList();
        if (steps.Count == 0)
        {
            _services.Notifications.Success($"Your settings already match the {preset.Name} preset.");
            return;
        }

        var details = steps.Select(s => new DialogDetail(s.Row!.Name,
            $"{s.Row.CurrentDescription} → {s.Row.Tweak.GetOptions().FirstOrDefault(o => o.Id == s.Change.OptionId)?.Label ?? s.Change.OptionId}")).ToList();
        var ok = _services.Dialogs.Confirm($"Apply the {preset.Name} preset?",
            $"Changes {steps.Count} {Name} setting{(steps.Count == 1 ? "" : "s")} in its own settings file, the same values as its Settings menu. " +
            "Each current value is saved first, so you can undo any of them.",
            "Apply", DialogKind.Info, details, "Takes effect the next time the game starts.");
        if (!ok) return;

        _applying = true;
        CommandManager.InvalidateRequerySuggested();
        var failed = new List<string>();
        try
        {
            foreach (var (change, row) in steps)
            {
                var result = await Task.Run(() => _services.Tweaks.Apply(row!.Tweak, change.OptionId));
                if (!result.Success) failed.Add($"{row!.Name}: {result.Message}");
            }
        }
        finally
        {
            _applying = false;
            await Task.WhenAll(Rows.Select(r => r.RefreshAsync()));
            await RunChecksAsync();
            UpdatePresetMatch();
            CommandManager.InvalidateRequerySuggested();
        }

        if (failed.Count == 0) _services.Notifications.Success($"{preset.Name} preset applied to {Name}.");
        else _services.Notifications.Error(string.Join(" ", failed));
    }

    // ------------------------------------------------------------------ live monitor (called every 2 s while the tab is open)

    public async Task SampleAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var usage = await Task.Run(_monitor.Sample);
            var wasRunning = IsRunning;
            IsRunning = usage.IsRunning;
            if (!usage.IsRunning)
            {
                if (wasRunning) await RunChecksAsync(); // it just closed: re-read the saved settings
                ResetLive();
                return;
            }

            CpuText = $"{usage.CpuPercent:0}%";
            GpuText = usage.GpuPercent is { } g ? $"{g:0}%" : "n/a";
            MemoryText = Formatting.Bytes(usage.MemoryBytes);

            double? rtt = null;
            try
            {
                var reply = await _ping.SendPingAsync("1.1.1.1", 1000);
                if (reply.Status == IPStatus.Success) rtt = reply.RoundtripTime;
            }
            catch (PingException) { }
            _pings.Add(rtt);
            if (_pings.Count > PingWindow) _pings.RemoveAt(0);
            var s = ConnectionStats.Compute(_pings);
            PingText = rtt is { } r ? $"{r:0} ms" : "timeout";
            JitterText = s.Jitter is { } j ? $"{j:0.#} ms" : "—";
            LossText = $"{s.LossPercent:0.#}%";

            var groups = await Task.Run(_explorer.Sample);
            var others = groups
                .Where(x => !x.IsWindowsComponent && !_profile.ProcessNames.Contains(x.Name, StringComparer.OrdinalIgnoreCase)
                            && !x.Name.Equals("AERIX", StringComparison.OrdinalIgnoreCase))
                .Where(x => x.CpuPercent >= 2 || x.MemoryBytes >= 500UL * 1024 * 1024)
                .OrderByDescending(x => x.CpuPercent).ThenByDescending(x => x.MemoryBytes)
                .Take(4)
                .Select(x => new OtherAppViewModel(x.DisplayName, $"{x.CpuPercent:0}% CPU · {Formatting.Bytes((long)x.MemoryBytes)}"))
                .ToList();
            if (!others.Select(o => o.Name).SequenceEqual(OtherApps.Select(o => o.Name)) ||
                !others.Select(o => o.Detail).SequenceEqual(OtherApps.Select(o => o.Detail)))
            {
                OtherApps.Clear();
                foreach (var o in others) OtherApps.Add(o);
                OnPropertyChanged(nameof(HasOtherApps));
            }
        }
        catch (Exception ex)
        {
            Log.Warning($"Sampling {_profile.Name} failed.", ex);
        }
        finally
        {
            _sampling = false;
        }
    }

    private void ResetLive()
    {
        _pings.Clear();
        CpuText = GpuText = MemoryText = PingText = JitterText = LossText = "—";
        if (OtherApps.Count > 0)
        {
            OtherApps.Clear();
            OnPropertyChanged(nameof(HasOtherApps));
        }
    }

    public void Dispose()
    {
        _monitor.Dispose();
        _ping.Dispose();
    }
}
