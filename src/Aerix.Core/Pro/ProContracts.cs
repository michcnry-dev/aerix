using Aerix.Core.Backup;
using Aerix.Core.Optimization;
using Aerix.Core.Tweaks;

namespace Aerix.Core.Pro;

/// <summary>
/// The contract between the free, open-source AERIX app and the optional AERIX Pro add-on.
///
/// The add-on is a separate, closed-source assembly (Aerix.Pro.dll) that buyers get with their
/// license key. The free app contains no Pro features: it only loads the add-on when it is
/// installed AND a valid license is present. Everything the add-on adds must follow the same
/// rules as the rest of AERIX (documented mechanisms, backed up, undoable).
/// </summary>
public interface IAerixProModule
{
    /// <summary>Must equal <see cref="ProContract.Version"/>; older or newer add-ons are not loaded.</summary>
    int ContractVersion { get; }

    /// <summary>Add-on version shown in Settings, e.g. "1.0.0".</summary>
    string Version { get; }

    /// <summary>Called once at startup, before anything else is used.</summary>
    void Initialize(IProHost host);

    /// <summary>Extra accent colour themes.</summary>
    IReadOnlyList<AccentTheme> AccentThemes { get; }

    /// <summary>Extra settings, run through the same back up → apply → verify → undo engine.</summary>
    IReadOnlyList<Tweak> CreateTweaks();

    /// <summary>Extra pages for the sidebar (shown before Settings).</summary>
    IReadOnlyList<ProPage> Pages { get; }
}

/// <summary>
/// Optional: an add-on that also implements this adds game tabs to Gaming. Each game follows the same rules
/// as the built-in ones (only the game's own user-settings file, game closed, backed up; read-only for
/// games with anti-cheat or cloud-synced settings).
/// </summary>
public interface IProGameProvider
{
    IReadOnlyList<Games.GameProfile> CreateGames();
}

public static class ProContract
{
    /// <summary>Bump when <see cref="IAerixProModule"/> or <see cref="IProHost"/> change in a breaking way.</summary>
    public const int Version = 1;
}

/// <summary>What the free app offers the add-on. Events are raised on the UI thread.</summary>
public interface IProHost
{
    /// <summary>A Performance Score scan finished (on Home, or after Optimize Now).</summary>
    event Action<ScanReport>? ScanCompleted;

    /// <summary>An Optimize Now run finished.</summary>
    event Action<OptimizeRunReport>? OptimizeCompleted;

    /// <summary>Original values and the history of every setting change AERIX made.</summary>
    BackupStore Backups { get; }

    /// <summary>%LocalAppData%\Aerix: where the add-on may keep its own files.</summary>
    string DataDirectory { get; }

    /// <summary>Opens a page in the app: "Home", "Gaming", "Optimization:Startup", ...</summary>
    void Navigate(string target);

    /// <summary>Asks the user with AERIX's own dialog. True when they confirm.</summary>
    bool Confirm(string title, string message, string confirmText);

    /// <summary>Shows a short AERIX notification.</summary>
    void Notify(string message, bool isError = false);
}

/// <summary>One Optimize Now run: what each step did and the score around it (when a scan existed).</summary>
public sealed record OptimizeRunReport(DateTime FinishedAt, IReadOnlyList<StepResult> Steps, int? ScoreBefore, int? ScoreAfter);

/// <summary>A sidebar page supplied by the add-on.</summary>
/// <param name="Title">Sidebar and header text.</param>
/// <param name="Glyph">Segoe Fluent Icons glyph.</param>
/// <param name="CreateView">Creates the page content (a WPF UIElement; typed as object so this assembly stays free of WPF).</param>
public sealed record ProPage(string Title, string Glyph, Func<object> CreateView)
{
    /// <summary>Called each time the page is shown.</summary>
    public Action? Shown { get; init; }

    /// <summary>Called when the user leaves the page.</summary>
    public Action? Hidden { get; init; }
}

/// <summary>
/// An accent colour theme. Colours are "#RRGGBB" strings so this assembly stays free of WPF.
/// The app picks the shades that stay readable in light and dark mode.
/// </summary>
/// <param name="Accent">Main accent (buttons, toggles, rings).</param>
/// <param name="AccentLight">Lighter shade: accent text in dark mode, gradient highlight.</param>
/// <param name="AccentDeep">Darker shade: accent text in light mode, gradient end.</param>
public sealed record AccentTheme(string Id, string Name, string Accent, string AccentLight, string AccentDeep);
