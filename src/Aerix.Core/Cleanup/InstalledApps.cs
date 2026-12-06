using System.Globalization;
using Aerix.Core.Logging;
using Microsoft.Win32;

namespace Aerix.Core.Cleanup;

/// <summary>A desktop app as listed in Windows' uninstall registry. Size is the app's own estimate and may be missing.</summary>
public sealed record InstalledApp(string Name, string Publisher, string Version, long? SizeBytes, DateTime? InstalledOn);

/// <summary>
/// Read-only list of installed desktop apps from the same registry keys "Installed apps" in Settings uses.
/// AERIX never uninstalls anything: it links to Settings, where Windows runs the app's own uninstaller.
/// Windows does not keep a reliable "last used" date for apps, so none is shown.
/// </summary>
public static class InstalledApps
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallPath32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    public static IReadOnlyList<InstalledApp> Read()
    {
        var apps = new List<InstalledApp>();
        ReadFrom(Registry.LocalMachine, UninstallPath, apps);
        ReadFrom(Registry.LocalMachine, UninstallPath32, apps);
        ReadFrom(Registry.CurrentUser, UninstallPath, apps);
        return Deduplicate(apps);
    }

    /// <summary>Same app listed twice (e.g. 32- and 64-bit keys): keep the entry with a size.</summary>
    public static IReadOnlyList<InstalledApp> Deduplicate(IEnumerable<InstalledApp> apps) =>
        apps.GroupBy(a => (a.Name.ToUpperInvariant(), a.Version))
            .Select(g => g.OrderByDescending(a => a.SizeBytes ?? -1).First())
            .OrderByDescending(a => a.SizeBytes ?? -1)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static void ReadFrom(RegistryKey hive, string path, List<InstalledApp> apps)
    {
        try
        {
            using var root = hive.OpenSubKey(path);
            if (root == null) return;
            foreach (var sub in root.GetSubKeyNames())
            {
                try
                {
                    using var key = root.OpenSubKey(sub);
                    if (key == null) continue;
                    var app = FromValues(name => key.GetValue(name));
                    if (app != null) apps.Add(app);
                }
                catch
                {
                    // One unreadable entry shouldn't hide the rest.
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not read {path}: {ex.Message}");
        }
    }

    /// <summary>
    /// Builds an app from one uninstall entry, or null for entries Settings also hides:
    /// no name, system components, updates/hotfixes and child entries of another app.
    /// </summary>
    public static InstalledApp? FromValues(Func<string, object?> get)
    {
        var name = (get("DisplayName") as string)?.Trim();
        if (string.IsNullOrEmpty(name)) return null;
        if (get("SystemComponent") is int sc && sc == 1) return null;
        if (get("ParentKeyName") is string parent && parent.Length > 0) return null;
        var release = get("ReleaseType") as string;
        if (release is "Update" or "Hotfix" or "Security Update") return null;

        long? size = get("EstimatedSize") switch
        {
            int kb when kb > 0 => kb * 1024L,
            _ => null,
        };

        DateTime? installed = null;
        if (get("InstallDate") is string d &&
            DateTime.TryParseExact(d.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            installed = dt;

        return new InstalledApp(name, (get("Publisher") as string)?.Trim() ?? "", (get("DisplayVersion") as string)?.Trim() ?? "",
            size, installed);
    }
}
