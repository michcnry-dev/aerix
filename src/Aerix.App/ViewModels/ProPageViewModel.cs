using Aerix.Core.Logging;
using Aerix.Core.Pro;

namespace Aerix.App.ViewModels;

/// <summary>Wraps a sidebar page supplied by the AERIX Pro add-on.</summary>
public sealed class ProPageViewModel : PageViewModel
{
    private readonly ProPage _page;
    private object? _view;

    public ProPageViewModel(ProPage page, string? sectionTitle = null)
    {
        _page = page;
        SectionTitle = sectionTitle;
    }

    public override string Title => _page.Title;
    public override string Glyph => _page.Glyph;

    /// <summary>The add-on's content, created the first time the page is opened.</summary>
    public object? View
    {
        get
        {
            if (_view != null) return _view;
            try { _view = _page.CreateView(); }
            catch (Exception ex)
            {
                Log.Warning($"The AERIX Pro page '{Title}' could not be shown.", ex);
                _view = "This AERIX Pro page couldn't be loaded. See the log for details.";
            }
            return _view;
        }
    }

    public override void OnNavigatedTo() => Safe(_page.Shown);
    public override void OnNavigatedFrom() => Safe(_page.Hidden);

    private void Safe(Action? action)
    {
        try { action?.Invoke(); }
        catch (Exception ex) { Log.Warning($"The AERIX Pro page '{Title}' failed.", ex); }
    }
}
