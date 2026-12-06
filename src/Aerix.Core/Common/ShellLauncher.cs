using System.Diagnostics;
using Aerix.Core.Logging;

namespace Aerix.Core.Common;

/// <summary>
/// Opens documentation links, Windows Settings pages (ms-settings: URIs) and folders.
/// Only those three kinds of target are allowed, so data can never cause an arbitrary
/// program to be launched.
/// </summary>
public static class ShellLauncher
{
    /// <summary>Opens an https:// link or an ms-settings: page. Returns false on failure.</summary>
    public static bool OpenUri(string uri)
    {
        var allowed = uri.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                      || uri.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase);
        if (!allowed)
        {
            Log.Warning($"Refused to open non-whitelisted URI '{uri}'.");
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
            Log.Info($"Opened {uri}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to open '{uri}'.", ex);
            return false;
        }
    }

    /// <summary>Opens the built-in System Properties → System Protection dialog.</summary>
    public static bool OpenSystemProtection()
    {
        try
        {
            var exe = Path.Combine(Environment.SystemDirectory, "SystemPropertiesProtection.exe");
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning("Could not open System Protection.", ex);
            return false;
        }
    }

    /// <summary>Opens Device Manager (devmgmt.msc from System32).</summary>
    public static bool OpenDeviceManager()
    {
        try
        {
            var mmc = Path.Combine(Environment.SystemDirectory, "mmc.exe");
            var msc = Path.Combine(Environment.SystemDirectory, "devmgmt.msc");
            Process.Start(new ProcessStartInfo(mmc, $"\"{msc}\"") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning("Could not open Device Manager.", ex);
            return false;
        }
    }

    /// <summary>Opens a text file (such as a saved repair log) in Notepad.</summary>
    public static bool OpenTextFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            var notepad = Path.Combine(Environment.SystemDirectory, "notepad.exe");
            Process.Start(new ProcessStartInfo(notepad, $"\"{path}\"") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning($"Could not open '{path}'.", ex);
            return false;
        }
    }

    /// <summary>Opens a folder in File Explorer, creating it if needed.</summary>
    public static bool OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to open folder '{path}'.", ex);
            return false;
        }
    }
}
