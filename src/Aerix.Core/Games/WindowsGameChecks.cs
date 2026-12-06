using Microsoft.Win32;

namespace Aerix.Core.Games;

/// <summary>
/// Read-only checks of Windows gaming features that only Windows Settings can change (there is no
/// documented API, so AERIX reads the value and opens the right Settings page instead of writing it).
/// Only findings that are worth acting on are returned.
/// </summary>
public static class WindowsGameChecks
{
    public static IReadOnlyList<GameCheck> Run()
    {
        var checks = new List<GameCheck>();

        // Game Mode: on unless the user switched it off (AutoGameModeEnabled = 0).
        if (ReadDword(Registry.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled") == 0)
            checks.Add(new GameCheck("Game Mode is off", "Off", "On", CheckStatus.Suggestion,
                "Game Mode gives the game priority and stops Windows Update from installing drivers or showing restart " +
                "notifications while you play.",
                "Settings → Gaming → Game Mode", "ms-settings:gaming-gamemode"));

        // "Record what happened": continuous background recording uses the GPU's video encoder.
        if (ReadDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "HistoricalCaptureEnabled") == 1)
            checks.Add(new GameCheck("Background recording is on", "On", "Off", CheckStatus.Suggestion,
                "\"Record what happened\" records your game continuously so you can save the last few minutes. Windows " +
                "itself notes this can affect game performance.",
                "Settings → Gaming → Captures", "ms-settings:gaming-gamedvr"));

        // Hardware-accelerated GPU scheduling: HwSchMode 2 = on, 1 = off, absent = driver default.
        if (ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode") == 1)
            checks.Add(new GameCheck("GPU scheduling is off", "Off", "On", CheckStatus.Suggestion,
                "Hardware-accelerated GPU scheduling lets the graphics card manage its own memory. It is required for " +
                "DLSS Frame Generation and can reduce latency slightly. Needs a restart.",
                "Settings → Display → Graphics → Change default graphics settings", "ms-settings:display-advancedgraphics"));

        // Optimizations for windowed games (Windows 11 only): stored by Settings as
        // "SwapEffectUpgradeEnable=1;" inside DirectXUserGlobalSettings. Absent means the Windows default,
        // so it is only flagged when the user explicitly switched it off.
        if (Environment.OSVersion.Version.Build >= 22000 && ParseWindowedOptimizations(ReadString(
                Registry.CurrentUser, @"Software\Microsoft\DirectX\UserGpuPreferences", "DirectXUserGlobalSettings")) == false)
            checks.Add(new GameCheck("Optimizations for windowed games are off", "Off", "On", CheckStatus.Suggestion,
                "Lets older DirectX 10/11 games that run in a window or borderless window use the same modern " +
                "presentation as fullscreen, which can lower latency and allows Auto HDR and variable refresh rate. " +
                "It has no effect on fullscreen-exclusive games.",
                "Settings → Display → Graphics → Change default graphics settings", "ms-settings:display-advancedgraphics"));

        return checks;
    }

    /// <summary>
    /// Reads "SwapEffectUpgradeEnable=N" from the DirectXUserGlobalSettings string.
    /// True = on, false = off, null = not set (Windows default).
    /// </summary>
    public static bool? ParseWindowedOptimizations(string? settings)
    {
        if (string.IsNullOrWhiteSpace(settings)) return null;
        foreach (var part in settings.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            if (!part[..eq].Trim().Equals("SwapEffectUpgradeEnable", StringComparison.OrdinalIgnoreCase)) continue;
            return part[(eq + 1)..].Trim() switch
            {
                "1" => true,
                "0" => false,
                _ => null,
            };
        }
        return null;
    }

    private static string? ReadString(RegistryKey hive, string path, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            return key?.GetValue(name) as string;
        }
        catch
        {
            return null;
        }
    }

    private static int? ReadDword(RegistryKey hive, string path, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            return key?.GetValue(name) is int v ? v : null;
        }
        catch
        {
            return null;
        }
    }
}
