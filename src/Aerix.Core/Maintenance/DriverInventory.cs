using System.Management;
using Aerix.Core.Logging;

namespace Aerix.Core.Maintenance;

public sealed record DriverInfo(string Category, string DeviceName, string Provider, string Version, DateTime? Date)
{
    /// <summary>The version people know, e.g. NVIDIA "566.36" instead of Windows' "32.0.15.6636".</summary>
    public string DisplayVersion =>
        Category == DriverInventory.Graphics && DriverInventory.NvidiaVersion(Provider, Version) is { } nv ? $"{nv} ({Version})" : Version;

    /// <summary>Drivers that ship inside Windows carry a placeholder 2006 date and update with Windows itself.</summary>
    public bool IsInbox => Provider.Equals("Microsoft", StringComparison.OrdinalIgnoreCase);

    public double? AgeYears => Date == null || IsInbox ? null : (DateTime.Today - Date.Value.Date).TotalDays / 365.25;
}

/// <summary>
/// Reads installed driver versions for the devices that matter most for games (graphics,
/// network, audio, storage) from Win32_PnPSignedDriver. Read only: AERIX never installs or
/// removes drivers. Updates come from Windows Update or the hardware maker.
/// </summary>
public static class DriverInventory
{
    public const string Graphics = "Graphics";
    public const string Network = "Network";
    public const string Audio = "Audio";
    public const string Storage = "Storage";

    public static IReadOnlyList<DriverInfo> Read()
    {
        var list = new List<DriverInfo>();
        const string wql = "SELECT DeviceName, DeviceClass, DriverVersion, DriverDate, DriverProviderName FROM Win32_PnPSignedDriver " +
                           "WHERE DeviceClass='DISPLAY' OR DeviceClass='NET' OR DeviceClass='MEDIA' OR DeviceClass='SCSIADAPTER' OR DeviceClass='HDC'";
        using var searcher = new ManagementObjectSearcher(@"root\cimv2", wql);
        using var results = searcher.Get();
        foreach (ManagementBaseObject o in results)
        {
            using (o)
            {
                var name = o["DeviceName"]?.ToString()?.Trim() ?? "";
                var provider = o["DriverProviderName"]?.ToString()?.Trim() ?? "";
                var category = Classify(o["DeviceClass"]?.ToString() ?? "", name, provider);
                if (category == null) continue;

                DateTime? date = null;
                try
                {
                    if (o["DriverDate"] is string d && d.Length > 0) date = ManagementDateTimeConverter.ToDateTime(d);
                }
                catch (Exception ex)
                {
                    Log.Debug($"Unreadable driver date for {name}: {ex.Message}");
                }

                list.Add(new DriverInfo(category, name, provider, o["DriverVersion"]?.ToString() ?? "", date));
            }
        }

        return list
            .GroupBy(d => (d.DeviceName, d.Version))
            .Select(g => g.First())
            .OrderBy(d => Order(d.Category)).ThenBy(d => d.DeviceName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static int Order(string category) => category switch
    {
        Graphics => 0, Network => 1, Audio => 2, _ => 3,
    };

    private static readonly string[] VirtualNetworkMarkers =
    {
        "wan miniport", "virtual", "loopback", "kernel debug", "wi-fi direct", "teredo", "isatap", "6to4",
        "bluetooth device (personal", "bluetooth device (rfcomm", "vpn", "tap-windows", "hyper-v", "vmware", "virtualbox", "npcap",
    };

    /// <summary>Picks the devices worth showing; virtual adapters and Microsoft's generic helpers are left out.</summary>
    public static string? Classify(string deviceClass, string name, string provider)
    {
        if (name.Length == 0) return null;
        var n = name.ToLowerInvariant();
        switch (deviceClass.ToUpperInvariant())
        {
            case "DISPLAY":
                return Graphics;
            case "NET":
                if (VirtualNetworkMarkers.Any(n.Contains)) return null;
                return n.Contains("ethernet") || n.Contains("wi-fi") || n.Contains("wifi") || n.Contains("wireless")
                       || n.Contains("lan") || n.Contains("gbe") || n.Contains("802.11") || n.Contains("network")
                       || n.Contains("killer") || n.Contains("realtek") || n.Contains("intel")
                    ? Network : null;
            case "MEDIA":
                // Real sound hardware; skips per-app virtual devices and Microsoft's streaming helpers.
                if (provider.Equals("Microsoft", StringComparison.OrdinalIgnoreCase)) return null;
                if (n.Contains("virtual")) return null;
                return n.Contains("audio") || n.Contains("sound") ? Audio : null;
            case "SCSIADAPTER":
            case "HDC":
                if (n.Contains("storage spaces")) return null;
                return n.Contains("nvm") || n.Contains("sata") || n.Contains("ahci") || n.Contains("raid") || n.Contains("storage")
                    ? Storage : null;
            default:
                return null;
        }
    }

    /// <summary>
    /// NVIDIA's public version is the last five digits of the Windows driver version:
    /// 32.0.15.6636 → 566.36. Returns null for other vendors or unexpected formats.
    /// </summary>
    public static string? NvidiaVersion(string provider, string windowsVersion)
    {
        if (!provider.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return null;
        var parts = windowsVersion.Split('.');
        if (parts.Length != 4) return null;
        var digits = parts[2] + parts[3].PadLeft(4, '0');
        if (digits.Length < 5 || !digits.All(char.IsDigit)) return null;
        var last5 = digits[^5..];
        return $"{int.Parse(last5[..3])}.{last5[3..]}";
    }

    /// <summary>The maker's driver page for a graphics card, or null when the vendor is not recognised.</summary>
    public static (string Vendor, string Url)? GpuDriverPage(DriverInfo gpu)
    {
        var s = (gpu.Provider + " " + gpu.DeviceName).ToLowerInvariant();
        if (s.Contains("nvidia")) return ("NVIDIA", "https://www.nvidia.com/Download/index.aspx");
        if (s.Contains("amd") || s.Contains("advanced micro devices") || s.Contains("radeon")) return ("AMD", "https://www.amd.com/en/support/download/drivers.html");
        if (s.Contains("intel")) return ("Intel", "https://www.intel.com/content/www/us/en/download-center/home.html");
        return null;
    }
}
