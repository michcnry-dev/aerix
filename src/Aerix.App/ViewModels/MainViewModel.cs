using System.Collections.ObjectModel;
using Aerix.App.Mvvm;
using Aerix.App.Services;

namespace Aerix.App.ViewModels;

/// <summary>Shell view model: the four sections and which one is visible.</summary>
public sealed class MainViewModel : ObservableObject, INavigator
{
    private PageViewModel? _currentPage;
    private bool _windowVisible = true;

    public MainViewModel(AppServices services)
    {
        Pages = new ObservableCollection<PageViewModel>
        {
            new HomeViewModel(services),
            new GamingViewModel(services),
            new OptimizationViewModel(services),
        };
        // AERIX Pro pages go before Settings.
        if (services.IsPro)
        {
            try
            {
                // Grouped under a "PRO" heading in the sidebar.
                var first = true;
                foreach (var page in services.ProModule!.Pages)
                {
                    Pages.Add(new ProPageViewModel(page, first ? "PRO" : null));
                    first = false;
                }
            }
            catch (Exception ex) { Aerix.Core.Logging.Log.Warning("Could not add the AERIX Pro pages.", ex); }
        }
        Pages.Add(new SettingsViewModel(services));
        CurrentPage = Pages[0];
        services.Navigator = this;
        ElevationText = services.IsElevated ? "Running as administrator" : "Running as standard user";
        var version = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        EditionText = $"v{version?.Major ?? 0}.{version?.Minor ?? 1} · {(services.IsPro ? "Pro" : "Free")}";
    }

    /// <summary>Sidebar footer: version and edition, e.g. "v0.1 · Free".</summary>
    public string EditionText { get; }

    public ObservableCollection<PageViewModel> Pages { get; }

    /// <summary>Sidebar footer: whether AERIX runs as a standard user or as administrator.</summary>
    public string ElevationText { get; }

    public PageViewModel? CurrentPage
    {
        get => _currentPage;
        set
        {
            if (value == null || ReferenceEquals(value, _currentPage)) return;
            if (_windowVisible) _currentPage?.OnNavigatedFrom();
            _currentPage = value;
            OnPropertyChanged();
            if (_windowVisible) _currentPage.OnNavigatedTo();
        }
    }

    /// <summary>Opens the page whose title starts with <paramref name="title"/> (used by --page).</summary>
    public void NavigateTo(string title)
    {
        var page = Pages.FirstOrDefault(p => p.Title.Equals(title, StringComparison.OrdinalIgnoreCase))
                   ?? Pages.FirstOrDefault(p => p.Title.StartsWith(title, StringComparison.OrdinalIgnoreCase));
        if (page != null) CurrentPage = page;
    }

    public void Open(string target)
    {
        var parts = target.Split(':', 2);
        NavigateTo(parts[0]);
        if (parts.Length == 2)
        {
            if (CurrentPage is OptimizationViewModel o) o.SelectedTab = parts[1];
            else if (CurrentPage is GamingViewModel g) g.SelectedTab = parts[1];
        }
    }

    public void NavigateTo<T>() where T : PageViewModel
    {
        var page = Pages.OfType<T>().FirstOrDefault();
        if (page != null) CurrentPage = page;
    }

    /// <summary>Pauses live monitoring while the window is minimised or hidden, so AERIX idles at ~0 % CPU.</summary>
    public void SetWindowVisible(bool visible)
    {
        if (visible == _windowVisible) return;
        _windowVisible = visible;
        if (visible) _currentPage?.OnNavigatedTo();
        else _currentPage?.OnNavigatedFrom();
    }

    /// <summary>Stops timers and releases monitors before exit.</summary>
    public void Shutdown()
    {
        _currentPage?.OnNavigatedFrom();
        foreach (var page in Pages.OfType<IDisposable>()) page.Dispose();
    }
}
