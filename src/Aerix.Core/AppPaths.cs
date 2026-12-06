namespace Aerix.Core;

/// <summary>
/// Central definition of every location the application writes to.
/// Everything lives under %LOCALAPPDATA%\Aerix so no administrator rights are needed.
/// </summary>
public static class AppPaths
{
    private static string _dataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Aerix");

    /// <summary>Root folder for settings, backups and logs.</summary>
    public static string DataDirectory => _dataDirectory;

    /// <summary>Folder that holds rolling daily log files.</summary>
    public static string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>User preferences (accent colour, motion, refresh rate).</summary>
    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    /// <summary>Original-value backups and the change history.</summary>
    public static string BackupFile => Path.Combine(DataDirectory, "backups.json");

    /// <summary>The AERIX Pro license key and when it was last checked.</summary>
    public static string LicenseFile => Path.Combine(DataDirectory, "license.json");

    /// <summary>Where the AERIX Pro add-on installs its files (see <see cref="Pro.ProLoader"/>).</summary>
    public static string ProDirectory => Path.Combine(DataDirectory, "pro");

    /// <summary>
    /// Redirects all storage to another folder. Intended for automated tests so they never
    /// touch the real user data.
    /// </summary>
    public static void OverrideDataDirectory(string directory) => _dataDirectory = directory;
}
