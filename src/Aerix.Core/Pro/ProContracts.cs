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

    /// <summary>Extra accent colour themes.</summary>
    IReadOnlyList<AccentTheme> AccentThemes { get; }

    /// <summary>Extra settings, run through the same back up → apply → verify → undo engine.</summary>
    IReadOnlyList<Tweak> CreateTweaks();
}

public static class ProContract
{
    /// <summary>Bump when <see cref="IAerixProModule"/> changes in a breaking way.</summary>
    public const int Version = 1;
}

/// <summary>
/// An accent colour theme. Colours are "#RRGGBB" strings so this assembly stays free of WPF.
/// The app picks the shades that stay readable in light and dark mode.
/// </summary>
/// <param name="Accent">Main accent (buttons, toggles, rings).</param>
/// <param name="AccentLight">Lighter shade: accent text in dark mode, gradient highlight.</param>
/// <param name="AccentDeep">Darker shade: accent text in light mode, gradient end.</param>
public sealed record AccentTheme(string Id, string Name, string Accent, string AccentLight, string AccentDeep);
