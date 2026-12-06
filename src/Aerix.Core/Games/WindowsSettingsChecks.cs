using System.Globalization;
using Aerix.Core.Common;
using Aerix.Core.Logging;
using Microsoft.Win32;

namespace Aerix.Core.Games;

/// <summary>Delivery Optimization state from the documented Get-DeliveryOptimizationPerfSnap cmdlet.</summary>
public sealed record DeliveryOptimizationInfo(string DownloadMode, long CacheSizeBytes);

/// <summary>
/// Read-only status of Windows features that run in the background. AERIX reports them and opens the
/// right Settings page; it does not write these (Windows has no documented API for them, and indexing
/// and Delivery Optimization are Windows services AERIX never disables).
/// </summary>
public static class WindowsSettingsChecks
{
    public static IReadOnlyList<GameCheck> Run(DeliveryOptimizationInfo? deliveryOptimization)
    {
        var checks = new List<GameCheck>();

        // Storage Sense: automatic cleanup of temp files and the Recycle Bin.
        switch (ReadDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy", "01"))
        {
            case 1:
                checks.Add(new GameCheck("Storage Sense", "On", "On", CheckStatus.Good,
                    "Windows clears temporary files and old Recycle Bin items by itself when space runs low.",
                    null, "ms-settings:storagesense"));
                break;
            case 0:
                checks.Add(new GameCheck("Storage Sense", "Off", "On", CheckStatus.Suggestion,
                    "Turn it on to let Windows clear temporary files and old Recycle Bin items automatically, so a full drive " +
                    "doesn't slow game updates and loading.",
                    "Settings → System → Storage → Storage Sense", "ms-settings:storagesense"));
                break;
        }

        // Delivery Optimization: sharing update downloads with other PCs on the internet uses upload bandwidth.
        if (deliveryOptimization is { } dO)
        {
            var internet = dO.DownloadMode.Equals("Internet", StringComparison.OrdinalIgnoreCase);
            var label = dO.DownloadMode switch
            {
                "Lan" => "Local network only",
                "Internet" => "Local network and internet",
                "HttpOnly" or "Simple" or "Bypass" => "Off",
                "Group" => "Group",
                _ => dO.DownloadMode
            };
            checks.Add(new GameCheck("Sharing Windows updates", label, internet ? "Local network only" : label,
                internet ? CheckStatus.Suggestion : CheckStatus.Good,
                internet
                    ? "Your PC uploads parts of Windows updates to other people's PCs on the internet. Limiting it to your " +
                      "local network keeps your upload bandwidth free while you play online."
                    : "Your PC doesn't upload Windows updates to other people's PCs on the internet.",
                internet ? "Settings → Windows Update → Advanced options → Delivery Optimization" : null,
                "ms-settings:delivery-optimization"));
        }

        // Search indexing: the Windows Search service's start type (read from its service configuration).
        var start = ReadDword(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Services\WSearch", "Start");
        if (start is { } s)
        {
            var on = s is 2 or 3;
            checks.Add(new GameCheck("Search indexing", on ? "On" : "Off", on ? "On" : "Off", CheckStatus.Good,
                on
                    ? "Keeps Start and File Explorer search fast. It slows down while you're using the PC. \"Classic\" mode " +
                      "indexes less than \"Enhanced\", so it does less background work."
                    : "Indexing is off, so searches scan files directly and are slower. AERIX never turns this service off or on.",
                null, "ms-settings:cortana-windowssearch"));
        }

        // Transparency effects: a small amount of extra desktop drawing.
        var transparency = ReadDword(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency");
        if (transparency is { } t)
            checks.Add(new GameCheck("Transparency effects", t == 1 ? "On" : "Off", t == 1 ? "On" : "Off", CheckStatus.Good,
                "Frosted glass in the taskbar, Start and Settings. It has no effect on full-screen games; on very old or " +
                "integrated graphics turning it off makes the desktop a little lighter.",
                null, "ms-settings:colors"));

        return checks;
    }

    /// <summary>Reads Delivery Optimization's mode and cache size; null when the cmdlet isn't available.</summary>
    public static DeliveryOptimizationInfo? ReadDeliveryOptimization()
    {
        try
        {
            var result = ProcessRunner.RunPowerShell(
                "$s = Get-DeliveryOptimizationPerfSnap; Write-Output \"$($s.DownloadMode)|$($s.CacheSizeBytes)\"", 20000);
            if (!result.Succeeded) return null;
            var parts = result.Output.Trim().Split('|');
            if (parts.Length != 2 || parts[0].Length == 0) return null;
            long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var size);
            return new DeliveryOptimizationInfo(parts[0], size);
        }
        catch (Exception ex)
        {
            Log.Warning("Could not read Delivery Optimization status.", ex);
            return null;
        }
    }

    /// <summary>Clears the Delivery Optimization cache with the documented cmdlet (needs administrator rights).</summary>
    public static ProcessResult ClearDeliveryOptimizationCache() =>
        ProcessRunner.RunPowerShell("Delete-DeliveryOptimizationCache -Force", 60000);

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
