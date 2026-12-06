using System.Collections.ObjectModel;
using System.Windows.Input;
using Aerix.App.Mvvm;
using Aerix.App.Services;
using Aerix.Core.Games;
using Aerix.Core.Logging;
using Aerix.Core.Tweaks;

namespace Aerix.App.ViewModels;

/// <summary>
/// Gaming: a "Windows" tab (suggestions for this PC, recommended and optional settings, power plan)
/// and one tab per detected game.
/// </summary>
public sealed class GamingViewModel : PageViewModel
{
    private readonly AppServices _services;
    private string _selectedTab = "Windows";
    private bool _hasSuggestions;
    private readonly System.Windows.Threading.DispatcherTimer _liveTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public GamingViewModel(AppServices services)
    {
        _services = services;
        var rows = services.Tweaks.Tweaks
            .Where(t => t.Category == "Gaming")
            .Select(t => new TweakRowViewModel(t, services))
            .ToList();

        // Changes that only appear when they would actually help on this PC.
        SuggestedRows = rows.Where(r => r.Tweak.Group == "Display").ToList();
        rows = rows.Except(SuggestedRows).ToList();
        Recommended = rows.Where(r => r.IsToggle && r.IsRecommended).ToList();
        Optional = rows.Where(r => r.IsToggle && !r.IsRecommended).ToList();
        PowerPlan = rows.FirstOrDefault(r => r.IsChoice);
        Shortcuts = TweakCatalog.Shortcuts.Where(s => s.Category == "Gaming").Select(s => new ShortcutViewModel(s)).ToList();
        Games = GameCatalog.Installed.Select(g => new GameTabViewModel(g, services)).ToList();
        Nvidia = Aerix.Core.Nvidia.NvApi.IsAvailable ? new NvidiaViewModel(services, Games.Select(g => g.Name)) : null;
        Tabs = new[] { "Windows" }.Concat(Nvidia != null ? new[] { "NVIDIA" } : Array.Empty<string>()).Concat(Games.Select(g => g.Name)).ToList();

        RestartAsAdminCommand = new RelayCommand(services.RestartAsAdmin);
        foreach (var row in SuggestedRows) row.PropertyChanged += (_, _) => UpdateSuggestionState();
        _liveTimer.Tick += async (_, _) =>
        {
            if (SelectedGame is { } g) await g.SampleAsync();
            else if (SelectedNvidia is { } n) await n.SampleAsync();
        };
    }

    public override string Title => "Gaming";
    public override string Glyph => "";

    public IReadOnlyList<string> Tabs { get; }
    public bool HasTabs => Tabs.Count > 1;

    /// <summary>Null on PCs without an NVIDIA card and driver.</summary>
    public NvidiaViewModel? Nvidia { get; }
    public NvidiaViewModel? SelectedNvidia => SelectedTab == "NVIDIA" ? Nvidia : null;

    public string SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (value == null || !SetProperty(ref _selectedTab, value)) return;
            OnPropertyChanged(nameof(IsWindowsTab));
            OnPropertyChanged(nameof(SelectedGame));
            OnPropertyChanged(nameof(SelectedNvidia));
            UpdateLiveTimer();
            _ = RefreshCurrentAsync();
        }
    }

    public bool IsWindowsTab => SelectedTab == "Windows";
    public GameTabViewModel? SelectedGame => Games.FirstOrDefault(g => g.Name == SelectedTab);

    public IReadOnlyList<GameTabViewModel> Games { get; }
    public IReadOnlyList<TweakRowViewModel> SuggestedRows { get; }
    public ObservableCollection<CheckViewModel> WindowsChecks { get; } = new();
    public IReadOnlyList<TweakRowViewModel> Recommended { get; }
    public IReadOnlyList<TweakRowViewModel> Optional { get; }
    public TweakRowViewModel? PowerPlan { get; }
    public IReadOnlyList<ShortcutViewModel> Shortcuts { get; }

    /// <summary>True when there is at least one change worth making on this PC.</summary>
    public bool HasSuggestions
    {
        get => _hasSuggestions;
        private set
        {
            if (SetProperty(ref _hasSuggestions, value)) OnPropertyChanged(nameof(NoSuggestions));
        }
    }
    public bool NoSuggestions => !HasSuggestions;

    public bool ShowAdminHint => !_services.IsElevated && Recommended.Concat(Optional).Any(r => r.RequiresAdmin);
    public ICommand RestartAsAdminCommand { get; }

public override void OnNavigatedTo()
    {
        UpdateLiveTimer();
        _ = RefreshCurrentAsync();
    }

    public override void OnNavigatedFrom()
    {
        _liveTimer.Stop();
        Nvidia?.Stop();
    }

    /// <summary>The live game monitor only runs while a game tab is on screen.</summary>
    private void UpdateLiveTimer()
    {
        if (SelectedGame is { } game)
        {
            _liveTimer.Start();
            _ = game.SampleAsync();
        }
        else if (SelectedNvidia is { } nvidia)
        {
            _liveTimer.Start();
            _ = nvidia.SampleAsync();
        }
        else
        {
            _liveTimer.Stop();
            Nvidia?.Stop();
        }
    }

    private async Task RefreshCurrentAsync()
    {
        try
        {
            if (SelectedGame is { } game)
            {
                await game.RefreshAsync(await GetContextAsync());
                return;
            }
            if (SelectedNvidia is { } nvidia)
            {
                await nvidia.RefreshAsync();
                return;
            }

            var rows = SuggestedRows.Concat(Recommended).Concat(Optional);
            if (PowerPlan != null) rows = rows.Append(PowerPlan);
            var checksTask = Task.Run(WindowsGameChecks.Run);
            await Task.WhenAll(rows.Select(r => r.RefreshAsync()));

            WindowsChecks.Clear();
            foreach (var c in await checksTask) WindowsChecks.Add(new CheckViewModel(c));
            UpdateSuggestionState();
        }
        catch (Exception ex)
        {
            Log.Warning("Refreshing the Gaming page failed.", ex);
        }
    }

    private void UpdateSuggestionState() =>
        HasSuggestions = WindowsChecks.Count > 0 || SuggestedRows.Any(r => r.IsShown);

    private async Task<GameCheckContext> GetContextAsync()
    {
        try
        {
            var hw = await _services.Hardware;
            var nvidia = hw.Gpus.Any(g => g.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                                          || g.Vendor.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));
            var primary = hw.Displays.FirstOrDefault(d => d.IsPrimary) ?? hw.Displays.FirstOrDefault();
            var maxHz = hw.Displays.Count == 0 ? 0 : hw.Displays.Max(d => d.MaxRefreshHzAtCurrentResolution);
            // Virtual adapters (remote desktop, basic display driver) don't count as a second graphics card.
            var gpus = hw.Gpus.Count(g => !g.Name.Contains("Basic", StringComparison.OrdinalIgnoreCase)
                                          && !g.Name.Contains("Remote", StringComparison.OrdinalIgnoreCase)
                                          && !g.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase));
            return new GameCheckContext(nvidia, primary?.MaxRefreshHzAtCurrentResolution ?? maxHz,
                primary?.CurrentRefreshHz ?? 0, Math.Max(gpus, 1), primary?.Width ?? 0, primary?.Height ?? 0);
        }
        catch
        {
            return new GameCheckContext(false, 0);
        }
    }
}
