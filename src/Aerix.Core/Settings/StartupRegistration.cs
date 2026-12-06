using Aerix.Core.Logging;
using Microsoft.Win32;

namespace Aerix.Core.Settings;

/// <summary>
/// "Launch AERIX when I sign in", using the documented per-user Run key
/// (https://learn.microsoft.com/windows/win32/setupapi/run-and-runonce-registry-keys).
/// Only AERIX's own value is ever written or removed.
/// </summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AERIX";

    public static bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
    }

    public static void SetEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        if (enabled)
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot determine AERIX's location.");
            key.SetValue(ValueName, $"\"{exe}\" --minimized", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        Log.Info($"Launch at sign-in {(enabled ? "enabled" : "disabled")}.");
    }
}
