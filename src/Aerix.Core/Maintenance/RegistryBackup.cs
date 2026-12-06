using Aerix.Core.Common;
using Aerix.Core.Logging;
using Microsoft.Win32;

namespace Aerix.Core.Maintenance;

public sealed record RegistryBackupResult(string Folder, int Exported, IReadOnlyList<string> Failed);

/// <summary>
/// Exports the registry keys AERIX reads or changes to standard .reg files with Windows' own reg.exe.
/// Read-only for the registry. AERIX never imports them: a person can double-click a file to merge it back,
/// which re-applies the saved values but does not delete values added later.
/// </summary>
public static class RegistryBackup
{
    /// <summary>Every key AERIX's tweaks, startup manager and game checks touch.</summary>
    public static readonly IReadOnlyList<string> Keys = new[]
    {
        @"HKCU\Control Panel\Mouse",
        @"HKCU\Control Panel\Accessibility",
        @"HKCU\Control Panel\Desktop",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
        @"HKCU\Software\Microsoft\GameBar",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\GameDVR",
        @"HKCU\Software\Microsoft\DirectX\UserGpuPreferences",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved",
        @"HKLM\SOFTWARE\Policies\Microsoft\Windows\GameDVR",
        @"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces",
        @"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces",
    };

    public static string RootFolder => Path.Combine(AppPaths.DataDirectory, "RegistryBackups");

    /// <summary>Exports every key that exists into a new timestamped folder.</summary>
    public static RegistryBackupResult Export(DateTime? now = null)
    {
        var folder = Path.Combine(RootFolder, (now ?? DateTime.Now).ToString("yyyy-MM-dd_HHmmss"));
        Directory.CreateDirectory(folder);
        var exported = 0;
        var failed = new List<string>();
        foreach (var key in Keys)
        {
            if (!Exists(key)) continue;
            var file = Path.Combine(folder, FileNameFor(key));
            try
            {
                var result = ProcessRunner.RunSystemTool("reg.exe", $"export \"{key}\" \"{file}\" /y", 30000);
                if (result.Succeeded && File.Exists(file)) exported++;
                else failed.Add(key);
            }
            catch (Exception ex)
            {
                Log.Warning($"Could not export {key}.", ex);
                failed.Add(key);
            }
        }

        File.WriteAllText(Path.Combine(folder, "README.txt"),
            "Registry backup made by AERIX on " + (now ?? DateTime.Now).ToString("f") + Environment.NewLine + Environment.NewLine +
            "Each .reg file is a copy of one registry key as it was at that moment." + Environment.NewLine +
            "To put a key back, double-click its file and confirm. This merges the saved values back in;" + Environment.NewLine +
            "it does not remove values that were added later. AERIX never imports these files itself." + Environment.NewLine +
            "For single settings, Restore in AERIX is the safer way back.");
        Log.Info($"Registry backup: {exported} keys exported to {folder}" + (failed.Count > 0 ? $", {failed.Count} failed." : "."));
        return new RegistryBackupResult(folder, exported, failed);
    }

    /// <summary>The newest backup folder, if any.</summary>
    public static string? Latest()
    {
        try
        {
            return Directory.Exists(RootFolder)
                ? Directory.GetDirectories(RootFolder).OrderByDescending(d => d, StringComparer.Ordinal).FirstOrDefault()
                : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>"HKCU\Control Panel\Mouse" → "HKCU_Control Panel_Mouse.reg".</summary>
    public static string FileNameFor(string key)
    {
        var name = key.Replace('\\', '_');
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return name + ".reg";
    }

    private static bool Exists(string key)
    {
        var slash = key.IndexOf('\\');
        var hive = key[..slash] switch
        {
            "HKCU" => Registry.CurrentUser,
            "HKLM" => Registry.LocalMachine,
            _ => null,
        };
        if (hive == null) return false;
        try
        {
            using var k = hive.OpenSubKey(key[(slash + 1)..]);
            return k != null;
        }
        catch
        {
            return false;
        }
    }
}
