using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using Aerix.App.Converters;
using Aerix.App.Mvvm;
using Aerix.App.Services;
using Aerix.Core.Logging;
using Aerix.Core.Optimization;
using Aerix.Core.SystemInfo;

namespace Aerix.App.ViewModels;

public enum OptimizeState
{
    Idle,
    Running,
    Done
}

/// <summary>A step in the "Customize" list. The on/off choice is remembered in settings.</summary>
public sealed class OptimizeStepViewModel : ObservableObject
{
    private readonly Action _changed;
    private bool _isSelected;

    public OptimizeStepViewModel(OptimizationStep step, bool isSelected, bool canRun, Action changed)
    {
        Step = step;
        _isSelected = isSelected;
        CanRun = canRun;
        _changed = changed;
    }

    public OptimizationStep Step { get; }
    public string Title => Step.Title;
    public string Summary => Step.Summary;
    public bool IsRecommended => Step.IsRecommended;
    public bool RequiresAdmin => Step.RequiresAdmin;
    /// <summary>False for admin-only steps when AERIX is not elevated (they would be skipped).</summary>
    public bool CanRun { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value)) _changed();
        }
    }
}

/// <summary>One line of the Performance Score checklist.</summary>
public sealed record ScoreCategoryViewModel(string Name, string PointsText, double Fraction, string Explanation)
{
    /// <summary>Scores at 85% or more count as good; anything lower is shown as worth improving.</summary>
    public const double GoodThreshold = 0.85;

    public bool IsGood => Fraction >= GoodThreshold;
    public string Glyph => IsGood ? "" : "";
}

/// <summary>A scanner finding with an optional button that opens the right page.</summary>
public sealed class FindingViewModel
{
    public FindingViewModel(ScanFinding finding, INavigator? navigator)
    {
        Finding = finding;
        OpenCommand = new RelayCommand(() => { if (finding.Target != null) navigator?.Open(finding.Target); });
    }

    public ScanFinding Finding { get; }
    public string Title => Finding.Title;
    public string Detail => Finding.Detail;
    public bool IsSuggestion => Finding.Kind == FindingKind.Suggestion;
    public bool IsGood => Finding.Kind == FindingKind.Good;
    public bool HasAction => Finding.Target != null && Finding.Target != "Home";
    public string ActionText => Finding.ActionText ?? "Open";
    public string Glyph => Finding.Kind switch { FindingKind.Good => "", FindingKind.Suggestion => "", _ => "" };
    public ICommand OpenCommand { get; }
}

/// <summary>A switch in the Home "Quick tweaks" card: a real TweakRow (confirm, back up, undo) plus an icon.</summary>
public sealed record QuickTweakViewModel(TweakRowViewModel Row, string Glyph);

/// <summary>One line of the result report.</summary>
public sealed record StepResultViewModel(string Title, string Detail, StepOutcome Outcome)
{
    public string Glyph => Outcome switch
    {
        StepOutcome.Changed => "\uE73E",
        StepOutcome.AlreadyOptimal => "\uE73E",
        StepOutcome.Skipped => "\uE738",
        _ => "\uE711"
    };

    public string OutcomeText => Outcome switch
    {
        StepOutcome.Changed => "Changed",
        StepOutcome.AlreadyOptimal => "Already optimal",
        StepOutcome.Skipped => "Skipped",
        _ => "Failed"
    };

    public bool IsChanged => Outcome == StepOutcome.Changed;
    public bool IsProblem => Outcome is StepOutcome.Failed;
}

/// <summary>
/// Home: live CPU / memory / GPU usage, "Optimize My PC" and a short system summary.
/// Sampling runs once per second only while the page is visible.
/// </summary>
public sealed class HomeViewModel : PageViewModel, IDisposable
{
    private readonly AppServices _services;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly LiveMetrics _cpu = new();
    private GpuMonitor? _gpu;
    private bool _sampling;
    private bool _hardwareLoaded;

    private double _cpuPercent, _ramPercent, _gpuPercent;
    private string _ramText = "—", _gpuText = "—", _gpuTempText = "—";
    private bool _hasGpuUsage = true;

    private OptimizeState _state = OptimizeState.Idle;
    private bool _isCustomizing;
    private int _progress, _progressMax = 1;
    private string _currentStepText = "";
    private string _resultSummary = "";

    private bool _applyingProfile;
    private string _selectedProfileName = "Balanced";

    private bool _isScanning, _hasScan, _showScanDetails;
    private int _score;
    private string _rating = "", _scanStatusText = "Not scanned yet", _scoreChangeText = "";
    private ScanReport? _lastScan;

    private string _windowsText = "Detecting…", _cpuName = "Detecting…", _gpuName = "Detecting…",
        _memoryText = "Detecting…", _storageText = "Detecting…";

    public HomeViewModel(AppServices services)
    {
        _services = services;
        _timer.Tick += async (_, _) => await SampleAsync();

        var saved = services.Settings.Current.OptimizeSteps;
        Steps = new ObservableCollection<OptimizeStepViewModel>(services.Optimizer.Steps.Select(s =>
        {
            var canRun = !s.RequiresAdmin || services.IsElevated;
            var selected = canRun && (saved.TryGetValue(s.Id, out var on) ? on : s.IsRecommended);
            return new OptimizeStepViewModel(s, selected, canRun, SaveStepChoices);
        }));

        var profile = OptimizationProfiles.Get(services.Settings.Current.OptimizeProfile ?? "balanced");
        _selectedProfileName = profile.Name;
        if (!profile.IsCustom) ApplyProfile(profile);
        ScanCommand = new AsyncRelayCommand(ScanAsync, () => !IsScanning && State != OptimizeState.Running);
        ToggleScanDetailsCommand = new RelayCommand(() => ShowScanDetails = !ShowScanDetails);

        OptimizeCommand = new AsyncRelayCommand(OptimizeAsync, () => State != OptimizeState.Running);
        CustomizeCommand = new RelayCommand(() => IsCustomizing = !IsCustomizing, () => State != OptimizeState.Running);
        DoneCommand = new RelayCommand(() => { State = OptimizeState.Idle; Results.Clear(); _ = RefreshQuickTweaksAsync(); });

        QuickTweaks = QuickTweakIds
            .Select(q => (Tweak: services.Tweaks.Tweaks.FirstOrDefault(t => t.Id == q.Id), q.Glyph))
            .Where(q => q.Tweak != null)
            .Select(q => new QuickTweakViewModel(new TweakRowViewModel(q.Tweak!, services), q.Glyph))
            .ToList();
        foreach (var q in QuickTweaks)
            q.Row.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(TweakRowViewModel.IsOn) or nameof(TweakRowViewModel.IsShown)) UpdateBadge();
            };
    }

    public override string Title => "Home";
    public override string Glyph => "\uE80F";

    public string Greeting => DateTime.Now.Hour switch
    {
        < 5 => "Good evening",
        < 12 => "Good morning",
        < 18 => "Good afternoon",
        _ => "Good evening"
    };

    // ------------------------------------------------------------------ live metrics

    public double CpuPercent { get => _cpuPercent; private set => SetProperty(ref _cpuPercent, value); }
    public double RamPercent { get => _ramPercent; private set => SetProperty(ref _ramPercent, value); }
    public double GpuPercent { get => _gpuPercent; private set => SetProperty(ref _gpuPercent, value); }
    public string RamText { get => _ramText; private set => SetProperty(ref _ramText, value); }
    public string GpuText { get => _gpuText; private set => SetProperty(ref _gpuText, value); }
    public string GpuTempText { get => _gpuTempText; private set => SetProperty(ref _gpuTempText, value); }
    public bool HasGpuUsage { get => _hasGpuUsage; private set => SetProperty(ref _hasGpuUsage, value); }

    private const int HistoryLength = 40;
    private string _tempValueText = "—";

    /// <summary>Last ~40 seconds of samples for the sparklines.</summary>
    public ObservableCollection<double> CpuHistory { get; } = new();
    public ObservableCollection<double> GpuHistory { get; } = new();
    public ObservableCollection<double> RamHistory { get; } = new();
    public ObservableCollection<double> TempHistory { get; } = new();

    /// <summary>GPU temperature ("47°C"), or "—" when the driver does not report it.</summary>
    public string TempValueText { get => _tempValueText; private set => SetProperty(ref _tempValueText, value); }

    private static void Push(ObservableCollection<double> history, double value)
    {
        history.Add(value);
        while (history.Count > HistoryLength) history.RemoveAt(0);
    }

    // ------------------------------------------------------------------ quick tweaks

    /// <summary>Ids of the everyday settings shown as switches on Home (all work without admin).</summary>
    private static readonly (string Id, string Glyph)[] QuickTweakIds =
    {
        ("input.mouse-acceleration", ""),
        ("input.sticky-keys-shortcut", ""),
        ("visual.animation-effects", ""),
    };

    public IReadOnlyList<QuickTweakViewModel> QuickTweaks { get; private set; } = Array.Empty<QuickTweakViewModel>();

    private string _statusBadgeText = "Checking…";
    private bool _isAllSet;

    /// <summary>Top-right badge: real state of the quick tweaks, never an FPS claim.</summary>
    public string StatusBadgeText { get => _statusBadgeText; private set => SetProperty(ref _statusBadgeText, value); }
    public bool IsAllSet { get => _isAllSet; private set => SetProperty(ref _isAllSet, value); }

    private void UpdateBadge()
    {
        var off = QuickTweaks.Count(q => q.Row.IsShown && !q.Row.IsOn);
        IsAllSet = off == 0;
        StatusBadgeText = off == 0 ? "All set" : off == 1 ? "1 tweak to try" : $"{off} tweaks to try";
    }

    // ------------------------------------------------------------------ short system facts (info strip)

    private string _osShort = "…", _cpuShort = "…", _gpuShort = "…", _ramShort = "…", _diskShort = "…";
    public string OsShort { get => _osShort; private set => SetProperty(ref _osShort, value); }
    public string CpuShort { get => _cpuShort; private set => SetProperty(ref _cpuShort, value); }
    public string GpuShort { get => _gpuShort; private set => SetProperty(ref _gpuShort, value); }
    public string RamShort { get => _ramShort; private set => SetProperty(ref _ramShort, value); }
    public string DiskShort { get => _diskShort; private set => SetProperty(ref _diskShort, value); }

    private static string ShortCpu(string name)
    {
        var s = name;
        foreach (var junk in new[] { "(R)", "(TM)", "(tm)", " CPU", " Processor", "AMD ", "Intel ", "Core " })
            s = s.Replace(junk, "", StringComparison.OrdinalIgnoreCase);
        var cut = s.IndexOfAny(new[] { '@', ',' });
        if (cut > 0) s = s[..cut];
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+\d+-Core|\s+with Radeon.*$|\s+w/ Radeon.*$", "",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static string ShortGpu(string name) =>
        name.Replace("NVIDIA ", "").Replace("GeForce ", "").Replace("AMD ", "").Replace("Radeon(TM) ", "Radeon ")
            .Replace("(R)", "").Replace("(TM)", "").Trim();

    /// <summary>Windows has no documented, driver-free API for CPU temperature, so AERIX says so.</summary>
    public string CpuTempText => "Temperature not available";

    // ------------------------------------------------------------------ system status

    public string WindowsText { get => _windowsText; private set => SetProperty(ref _windowsText, value); }
    public string CpuName { get => _cpuName; private set => SetProperty(ref _cpuName, value); }
    public string GpuName { get => _gpuName; private set => SetProperty(ref _gpuName, value); }
    public string MemoryText { get => _memoryText; private set => SetProperty(ref _memoryText, value); }
    public string StorageText { get => _storageText; private set => SetProperty(ref _storageText, value); }

    // ------------------------------------------------------------------ optimize

    public ObservableCollection<OptimizeStepViewModel> Steps { get; }
    public ObservableCollection<StepResultViewModel> Results { get; } = new();

    public ICommand OptimizeCommand { get; }
    public ICommand CustomizeCommand { get; }
    public ICommand DoneCommand { get; }

    public OptimizeState State
    {
        get => _state;
        private set
        {
            if (!SetProperty(ref _state, value)) return;
            OnPropertyChanged(nameof(IsIdle));
            OnPropertyChanged(nameof(IsRunning));
            OnPropertyChanged(nameof(IsDone));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsIdle => State == OptimizeState.Idle;
    public bool IsRunning => State == OptimizeState.Running;
    public bool IsDone => State == OptimizeState.Done;

    public bool IsCustomizing { get => _isCustomizing; set => SetProperty(ref _isCustomizing, value); }
    public int Progress { get => _progress; private set => SetProperty(ref _progress, value); }
    public int ProgressMax { get => _progressMax; private set => SetProperty(ref _progressMax, value); }
    public string CurrentStepText { get => _currentStepText; private set => SetProperty(ref _currentStepText, value); }
    public string ResultSummary { get => _resultSummary; private set => SetProperty(ref _resultSummary, value); }

    public string StepCountText
    {
        get
        {
            var n = Steps.Count(s => s.IsSelected);
            return n == 1 ? "1 step selected" : $"{n} steps selected";
        }
    }

    // ------------------------------------------------------------------ optimization profiles

    public IReadOnlyList<string> ProfileNames { get; } = OptimizationProfiles.All.Select(p => p.Name).ToList();
    public OptimizationProfile SelectedProfile => OptimizationProfiles.All.First(p => p.Name == _selectedProfileName);
    public string ProfileDescription => SelectedProfile.Description;

    public string SelectedProfileName
    {
        get => _selectedProfileName;
        set
        {
            if (value == null || !SetProperty(ref _selectedProfileName, value)) return;
            var profile = SelectedProfile;
            if (!profile.IsCustom) ApplyProfile(profile);
            _services.Settings.Current.OptimizeProfile = profile.Id;
            SaveStepChoices();
            OnPropertyChanged(nameof(ProfileDescription));
        }
    }

    /// <summary>Ticks exactly the steps the profile includes (steps that need admin stay off when not elevated).</summary>
    private void ApplyProfile(OptimizationProfile profile)
    {
        _applyingProfile = true;
        try
        {
            foreach (var s in Steps) s.IsSelected = s.CanRun && profile.Includes!(s.Step);
        }
        finally
        {
            _applyingProfile = false;
        }
        OnPropertyChanged(nameof(StepCountText));
    }

    // ------------------------------------------------------------------ Performance Score / scanner

    public ObservableCollection<ScoreCategoryViewModel> ScoreCategories { get; } = new();
    public ObservableCollection<FindingViewModel> Findings { get; } = new();
    public ICommand ScanCommand { get; }
    public ICommand ToggleScanDetailsCommand { get; }

    public bool IsScanning
    {
        get => _isScanning;
        private set { if (SetProperty(ref _isScanning, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    public bool HasScan { get => _hasScan; private set => SetProperty(ref _hasScan, value); }
    public int Score { get => _score; private set => SetProperty(ref _score, value); }
    public string Rating { get => _rating; private set => SetProperty(ref _rating, value); }
    public string ScanStatusText { get => _scanStatusText; private set => SetProperty(ref _scanStatusText, value); }
    public string ScoreChangeText { get => _scoreChangeText; private set => SetProperty(ref _scoreChangeText, value); }
    public int SuggestionCount => Findings.Count(f => f.IsSuggestion);

    public string CategorySummary
    {
        get
        {
            var good = ScoreCategories.Count(c => c.IsGood);
            var improve = ScoreCategories.Count - good;
            return improve == 0 ? $"All {good} areas look good" : $"{good} good · {improve} to improve";
        }
    }
    public string FindingsSummary => SuggestionCount == 0 ? "Nothing important to fix." : SuggestionCount == 1 ? "1 thing worth fixing" : $"{SuggestionCount} things worth fixing";

    public bool ShowScanDetails
    {
        get => _showScanDetails;
        set { if (SetProperty(ref _showScanDetails, value)) OnPropertyChanged(nameof(DetailsButtonText)); }
    }

    public string DetailsButtonText => ShowScanDetails ? "Hide details" : "Show details";

    private async Task ScanAsync()
    {
        IsScanning = true;
        ScanStatusText = "Scanning…";
        try
        {
            var hw = await _services.Hardware;
            var progress = new Progress<string>(s => ScanStatusText = s);
            var report = await Task.Run(() => _services.Scanner.Scan(hw, progress));
            ShowReport(report);
            _services.ProHost?.RaiseScanCompleted(report);
        }
        catch (Exception ex)
        {
            Log.Error("Scan failed.", ex);
            ScanStatusText = "The scan could not finish. See the log for details.";
        }
        finally
        {
            IsScanning = false;
        }
    }

    private void ShowReport(ScanReport report)
    {
        _lastScan = report;
        Score = report.Score;
        Rating = report.Rating;
        ScoreCategories.Clear();
        foreach (var c in report.Categories)
            ScoreCategories.Add(new ScoreCategoryViewModel(c.Name, $"{c.Points}/{c.Max}", c.Fraction, c.Explanation));
        Findings.Clear();
        foreach (var f in report.Findings) Findings.Add(new FindingViewModel(f, _services.Navigator));
        OnPropertyChanged(nameof(SuggestionCount));
        OnPropertyChanged(nameof(FindingsSummary));
        OnPropertyChanged(nameof(CategorySummary));
        ScanStatusText = $"Scanned at {report.ScannedAt:t}. Rates how well this PC is set up, not how many FPS you'll get.";
        HasScan = true;
    }

    // ------------------------------------------------------------------ before / after report

    public ObservableCollection<ReportRow> ReportRows { get; } = new();
    public bool HasReport => ReportRows.Count > 0;

    // ------------------------------------------------------------------ lifecycle

    public override void OnNavigatedTo()
    {
        OnPropertyChanged(nameof(Greeting));
        _ = LoadHardwareAsync();
        if (!HasScan && !IsScanning) _ = ScanAsync(); // read-only, so it runs once on its own
        _ = SampleAsync();
        _ = RefreshQuickTweaksAsync();
        _timer.Start();
    }

    private async Task RefreshQuickTweaksAsync()
    {
        try
        {
            await Task.WhenAll(QuickTweaks.Select(q => q.Row.RefreshAsync()));
            UpdateBadge();
        }
        catch (Exception ex)
        {
            Log.Warning("Refreshing quick tweaks failed.", ex);
        }
    }

    public override void OnNavigatedFrom() => _timer.Stop();

    public void Dispose()
    {
        _timer.Stop();
        _gpu?.Dispose();
    }

    private async Task SampleAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var (cpu, mem, gpu) = await Task.Run(() =>
            {
                _gpu ??= new GpuMonitor();
                return (_cpu.SampleCpuPercent(), LiveMetrics.SampleMemory(), _gpu.Sample());
            });

            CpuPercent = Math.Round(cpu);
            RamPercent = mem.LoadPercent;
            RamText = mem.TotalBytes == 0 ? "—" : $"{Formatting.Bytes(mem.UsedBytes)} of {Formatting.Bytes(mem.TotalBytes)}";

            HasGpuUsage = gpu.UsagePercent.HasValue;
            GpuPercent = Math.Round(gpu.UsagePercent ?? 0);
            GpuText = gpu.UsagePercent.HasValue ? $"{GpuPercent:F0}%" : "—";
            GpuTempText = gpu.TemperatureC is { } t ? $"{t:F0} °C" : "Temperature not available";
            TempValueText = gpu.TemperatureC is { } tc ? $"{tc:F0}°C" : "—";

            Push(CpuHistory, CpuPercent);
            Push(RamHistory, RamPercent);
            if (gpu.UsagePercent.HasValue) Push(GpuHistory, GpuPercent);
            if (gpu.TemperatureC is { } temp) Push(TempHistory, temp);
        }
        catch (Exception ex)
        {
            Log.Warning("Live sample failed.", ex);
        }
        finally
        {
            _sampling = false;
        }
    }

    private async Task LoadHardwareAsync()
    {
        if (_hardwareLoaded) return;
        _hardwareLoaded = true;
        try
        {
            var hw = await _services.Hardware;

            WindowsText = hw.Os is { } os
                ? $"{os.Name.Replace("Microsoft ", "")} {os.DisplayVersion}".Trim()
                : "Unknown";
            CpuName = hw.Cpu is { } cpu ? $"{cpu.Name} · {cpu.Cores} cores" : "Unknown";
            GpuName = hw.Gpus.Count == 0 ? "Unknown" : string.Join(", ", hw.Gpus.Select(g => g.Name));
            MemoryText = hw.Memory is { } m
                ? Formatting.Bytes(m.TotalBytes) + (m.ConfiguredSpeedMTs > 0 ? $" · {m.ConfiguredSpeedMTs} MT/s" : "")
                : "Unknown";

            OsShort = hw.Os is { } o
                ? System.Text.RegularExpressions.Regex.Match(o.Name, @"Windows \d+").Value is { Length: > 0 } w ? w : "Windows"
                : "Windows";
            CpuShort = hw.Cpu is { } c ? ShortCpu(c.Name) : "Unknown CPU";
            var gpuMain = hw.Gpus.FirstOrDefault(g => !g.Name.Contains("Basic", StringComparison.OrdinalIgnoreCase)) ?? hw.Gpus.FirstOrDefault();
            GpuShort = gpuMain == null ? "Unknown GPU" : ShortGpu(gpuMain.Name);
            RamShort = hw.Memory is { } mem ? $"{Math.Round(mem.TotalBytes / 1024d / 1024 / 1024)} GB RAM" : "RAM unknown";
            // Every physical disk, fastest kind first: "224 GB SSD + 466 GB HDD".
            DiskShort = hw.Disks.Count == 0
                ? "Storage unknown"
                : string.Join(" + ", hw.Disks
                    .OrderBy(d => d.MediaType == "SSD" ? 0 : d.MediaType == "HDD" ? 2 : 1)
                    .Select(d => $"{Math.Round(d.SizeBytes / 1024d / 1024 / 1024)} GB" + (d.MediaType is "SSD" or "HDD" ? $" {d.MediaType}" : "")));

            var systemRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\";
            var sys = hw.Volumes.FirstOrDefault(v => v.Name.StartsWith(systemRoot[..2], StringComparison.OrdinalIgnoreCase));
            StorageText = sys == null
                ? "Unknown"
                : $"{Formatting.Bytes(sys.FreeBytes)} free of {Formatting.Bytes(sys.TotalBytes)} ({systemRoot[..2]})";
        }
        catch (Exception ex)
        {
            Log.Error("Hardware detection failed.", ex);
            WindowsText = CpuName = GpuName = MemoryText = StorageText = "Unavailable";
            _hardwareLoaded = false;
        }
    }

    private void SaveStepChoices()
    {
        var map = _services.Settings.Current.OptimizeSteps;
        if (_applyingProfile) return;
        foreach (var s in Steps.Where(s => s.CanRun)) map[s.Step.Id] = s.IsSelected;
        // Ticking a step by hand turns the selection into a Custom profile.
        if (!SelectedProfile.IsCustom && Steps.Any(s => s.CanRun && s.IsSelected != SelectedProfile.Includes!(s.Step)))
        {
            _selectedProfileName = OptimizationProfiles.All.First(p => p.IsCustom).Name;
            _services.Settings.Current.OptimizeProfile = OptimizationProfiles.CustomId;
            OnPropertyChanged(nameof(SelectedProfileName));
            OnPropertyChanged(nameof(ProfileDescription));
        }
        try { _services.Settings.Save(); }
        catch { /* logged by the store; the choice still applies for this session */ }
        OnPropertyChanged(nameof(StepCountText));
    }

    private async Task OptimizeAsync()
    {
        var selected = Steps.Where(s => s.IsSelected && s.CanRun).Select(s => s.Step).ToList();
        if (selected.Count == 0)
        {
            _services.Dialogs.ShowInfo("Nothing selected", "Choose at least one step under Customize.");
            IsCustomizing = true;
            return;
        }

        var ok = _services.Dialogs.Confirm(
            "Optimize your PC?",
            "AERIX will run the steps below. Every Windows setting it changes is backed up first and can be undone in Settings.",
            "Optimize", DialogKind.Info,
            selected.Select(s => new DialogDetail(s.Title, s.Summary)).ToList(),
            "Only temporary files are deleted. Results depend on your PC; AERIX does not promise a specific FPS gain.");
        if (!ok) return;

        IsCustomizing = false;
        Results.Clear();
        ReportRows.Clear();
        OnPropertyChanged(nameof(HasReport));
        ScoreChangeText = "";
        Progress = 0;
        ProgressMax = selected.Count;
        State = OptimizeState.Running;
        CurrentStepText = "Measuring your PC before changes…";
        var before = await Task.Run(_services.Scanner.TakeSnapshot);
        CurrentStepText = selected[0].Title;

        var index = 0;
        var progress = new Progress<StepResult>(r =>
        {
            Results.Add(new StepResultViewModel(r.Title, r.Detail, r.Outcome));
            Progress++;
            index++;
            CurrentStepText = index < selected.Count ? selected[index].Title : "Finishing…";
        });

        IReadOnlyList<StepResult> results;
        try
        {
            results = await Task.Run(() => _services.Optimizer.Run(selected, progress));
        }
        catch (Exception ex)
        {
            Log.Error("Optimize My PC failed.", ex);
            State = OptimizeState.Idle;
            _services.Dialogs.ShowError("Optimization stopped", ex.Message);
            return;
        }

        // Progress<T> posts asynchronously; let the last report land before summarising.
        await Task.Yield();

        CurrentStepText = "Measuring your PC after changes…";
        int? scoreBefore = _lastScan?.Score, scoreAfter = null;
        try
        {
            var after = await Task.Run(_services.Scanner.TakeSnapshot);
            foreach (var row in BeforeAfterReport.Build(before, after, results.Sum(r => r.BytesFreed), results.Count(r => r.Outcome == StepOutcome.Changed)))
                ReportRows.Add(row);
            OnPropertyChanged(nameof(HasReport));

            if (_lastScan != null)
            {
                var old = _lastScan.Score;
                var hw = await _services.Hardware;
                var report = await Task.Run(() => _services.Scanner.Scan(hw));
                ShowReport(report);
                scoreAfter = report.Score;
                _services.ProHost?.RaiseScanCompleted(report);
                ScoreChangeText = report.Score == old ? $"Performance Score unchanged at {old}." : $"Performance Score {old} → {report.Score}.";
            }
        }
        catch (Exception ex)
        {
            Log.Warning("The after-measurement failed.", ex);
        }
        _services.ProHost?.RaiseOptimizeCompleted(new Aerix.Core.Pro.OptimizeRunReport(DateTime.Now, results, scoreBefore, scoreAfter));

        var changed = results.Count(r => r.Outcome == StepOutcome.Changed);
        var optimal = results.Count(r => r.Outcome == StepOutcome.AlreadyOptimal);
        var other = results.Count - changed - optimal;
        ResultSummary = changed == 0 && other == 0
            ? "Everything was already optimal."
            : $"{changed} changed · {optimal} already optimal" + (other > 0 ? $" · {other} skipped" : "");
        State = OptimizeState.Done;
    }
}
