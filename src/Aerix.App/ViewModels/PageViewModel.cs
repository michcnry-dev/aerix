using Aerix.App.Mvvm;

namespace Aerix.App.ViewModels;

/// <summary>Base class for every page shown in the sidebar.</summary>
public abstract class PageViewModel : ObservableObject
{
    /// <summary>Name shown in the sidebar and page header.</summary>
    public abstract string Title { get; }

    /// <summary>Segoe Fluent Icons glyph for the sidebar.</summary>
    public abstract string Glyph { get; }

    /// <summary>Small heading shown above this page in the sidebar (e.g. "PRO" above the AERIX Pro pages).</summary>
    public string? SectionTitle { get; init; }
    public bool HasSectionTitle => SectionTitle != null;

    /// <summary>Called when the page becomes visible (start timers, refresh state).</summary>
    public virtual void OnNavigatedTo() { }

    /// <summary>Called when the user leaves the page (stop timers).</summary>
    public virtual void OnNavigatedFrom() { }
}

/// <summary>Lets a page ask the shell to switch to another page.</summary>
public interface INavigator
{
    void NavigateTo<T>() where T : PageViewModel;

    /// <summary>Opens "Page" or "Page:Tab".</summary>
    void Open(string target);
}
