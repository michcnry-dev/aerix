using Aerix.Core.Native;
using Microsoft.Win32;

namespace Aerix.Core.Games;

/// <summary>
/// Read-only checks of Windows settings that matter for one game: monitor refresh rate, which
/// graphics card Windows gives the game, and (for shooters) mouse settings. AERIX doesn't change
/// any of these here; each finding links to the Windows Settings page that owns it.
/// </summary>
public static class GameSystemChecks
{
    private const string UserGpuPreferences = @"Software\Microsoft\DirectX\UserGpuPreferences";

    public static IReadOnlyList<GameCheck> Run(GameProfile game, GameCheckContext context)
    {
        var checks = new List<GameCheck>();

        if (context.MaxRefreshHz > 0 && context.CurrentRefreshHz > 0)
        {
            var low = context.CurrentRefreshHz < context.MaxRefreshHz - 1;
            checks.Add(new GameCheck("Monitor refresh rate", $"{context.CurrentRefreshHz} Hz", $"{context.MaxRefreshHz} Hz (highest available)",
                low ? CheckStatus.Suggestion : CheckStatus.Good,
                low
                    ? "Your monitor can refresh faster than Windows is using. Games can't show more frames per second than this."
                    : "Windows uses your monitor's highest refresh rate.",
                low ? "Settings → System → Display → Advanced display" : null,
                low ? "ms-settings:display-advanced" : null));
        }

        checks.Add(GpuPreference(game, context.GpuCount));

        if (game.Id == "valorant")
        {
            checks.Add(PointerSpeed());
            checks.Add(new GameCheck("Mouse polling rate and DPI", "Not readable", "Check your mouse software", CheckStatus.Guide,
                "Windows doesn't report a mouse's polling rate or DPI. Your mouse maker's app shows both; 1000 Hz is a common choice for shooters.",
                null));
        }
        return checks;
    }

    /// <summary>
    /// Windows' per-app graphics preference, as set in Settings → Display → Graphics (stored per
    /// executable path). Only meaningful on PCs with more than one GPU, such as gaming laptops.
    /// </summary>
    public static GameCheck GpuPreference(GameProfile game, int gpuCount)
    {
        const string where = "Settings → System → Display → Graphics";
        const string uri = "ms-settings:display-advancedgraphics";
        if (gpuCount <= 1)
            return new GameCheck("Graphics card used", "Your only graphics card", "—", CheckStatus.Good,
                "This PC has one graphics card, so the game always uses it.");

        var exe = game.ExecutablePath();
        var pref = exe == null ? null : ReadGpuPreference(exe);
        var label = pref switch { 2 => "High performance", 1 => "Power saving", 0 => "Let Windows decide", _ => "Let Windows decide" };
        var why = game.Id == "roblox"
            ? "On PCs with two graphics cards Windows may run the game on the weaker one to save power. Roblox installs each update in a new folder, so you may need to set this again after updates."
            : "On PCs with two graphics cards Windows may run the game on the weaker one to save power.";
        return new GameCheck("Graphics card used", label, "High performance", pref == 2 ? CheckStatus.Good : CheckStatus.Suggestion,
            why, $"{where} → add {game.Name}", uri);
    }

    /// <summary>Reads "GpuPreference=N;" for an executable, or null when none is set.</summary>
    public static int? ReadGpuPreference(string exePath)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UserGpuPreferences);
            return ParseGpuPreference(key?.GetValue(exePath) as string);
        }
        catch
        {
            return null;
        }
    }

    public static int? ParseGpuPreference(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        foreach (var part in value.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = part.Split('=');
            if (kv.Length == 2 && kv[0].Trim().Equals("GpuPreference", StringComparison.OrdinalIgnoreCase) && int.TryParse(kv[1], out var v))
                return v;
        }
        return null;
    }

    private static GameCheck PointerSpeed()
    {
        var speed = 0;
        var ok = NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETMOUSESPEED, 0, ref speed, 0);
        if (!ok)
            return new GameCheck("Windows pointer speed", "Unknown", "10 (default)", CheckStatus.Unknown, "Windows didn't report the pointer speed.");
        return new GameCheck("Windows pointer speed", speed == 10 ? "10 (default)" : speed.ToString(), "Any",
            CheckStatus.Good,
            "VALORANT reads the mouse directly (raw input), so this only changes the desktop and menus. In game, only VALORANT's own sensitivity counts.");
    }
}
