using Aerix.Core.Tweaks.Implementations;

namespace Aerix.Core.Tweaks;

/// <summary>
/// A Windows Settings page AERIX links to for options Windows only exposes through its own
/// UI (no documented API to change them). AERIX opens the page; it never edits the
/// underlying undocumented registry values.
/// </summary>
public sealed record SettingsShortcut(string Category, string Title, string Description, string Uri);

/// <summary>The complete list of tweaks and settings shortcuts shipped with AERIX.</summary>
public static class TweakCatalog
{
    /// <summary>
    /// Every tweak uses a documented mechanism. Deliberately NOT included: anything touching
    /// Defender, Firewall, Windows Update, security features, services, BIOS/firmware, or
    /// undocumented registry values (e.g. "Nagle", network throttling or "FPS boost" scripts).
    /// </summary>
    public static IReadOnlyList<Tweak> CreateDefault() => CreateWindowsTweaks()
        .Concat(Games.GameCatalog.Installed.SelectMany(g => g.Tweaks))
        .Concat(Nvidia.NvApi.IsAvailable ? Nvidia.NvidiaSettings.CreateTweaks() : Array.Empty<Tweak>())
        .ToList();

    /// <summary>Windows tweaks only (no game detection; used by tests).</summary>
    public static IReadOnlyList<Tweak> CreateWindowsTweaks() => CreateFixedTweaks()
        .Concat(AdapterPowerSavingTweak.FindAdapters().Select(a => (Tweak)new AdapterPowerSavingTweak(a)))
        .ToList();

    private static Tweak[] CreateFixedTweaks() => new Tweak[]
    {
        // Gaming
        new RefreshRateTweak(),
        new StickyKeysShortcutTweak(),
        new FilterKeysShortcutTweak(),
        new ToggleKeysShortcutTweak(),
        new MouseAccelerationTweak(),
        new GameDvrPolicyTweak(),
        new PowerPlanTweak(),

        // Windows
        new AnimationEffectsTweak(),
        new MinimizeAnimationTweak(),
        new LightVisualEffectsTweak(),

        // Network (adapter power settings are added per physical adapter)
        new DnsServerTweak(),
        new WifiPowerSavingTweak(),
    };

    /// <summary>Windows Settings pages (documented ms-settings: launch URIs).</summary>
    /// <remarks>https://learn.microsoft.com/windows/apps/develop/launch/launch-settings-app</remarks>
    public static IReadOnlyList<SettingsShortcut> Shortcuts { get; } = new[]
    {
        new SettingsShortcut("Gaming", "Game Mode",
            "Prioritises your game and pauses Windows Update installs while you play. On by default.",
            "ms-settings:gaming-gamemode"),
        new SettingsShortcut("Gaming", "Captures",
            "Turn off background recording for your account only.",
            "ms-settings:gaming-gamedvr"),
        new SettingsShortcut("Gaming", "Graphics",
            "GPU scheduling, windowed-game optimisations and per-game GPU preference.",
            "ms-settings:display-advancedgraphics"),

        new SettingsShortcut("Gaming", "Xbox Game Bar",
            "Choose whether Win+G opens Game Bar and whether a controller button opens it.",
            "ms-settings:gaming-gamebar"),

        new SettingsShortcut("Windows", "Notifications and Do not disturb",
            "Turn on Do not disturb automatically while you play a game, so pop-ups don't interrupt full-screen games.",
            "ms-settings:notifications"),
        new SettingsShortcut("Windows", "Apps running in the background",
            "On Windows 11, choose per app under Installed apps → Advanced options → Background app permissions.",
            "ms-settings:appsfeatures"),
        new SettingsShortcut("Windows", "Power mode",
            "Windows 11 power mode, applied on top of the power plan.",
            "ms-settings:powersleep"),
    };
}
