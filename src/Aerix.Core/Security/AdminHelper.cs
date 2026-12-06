using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using Aerix.Core.Logging;

namespace Aerix.Core.Security;

/// <summary>
/// Elevation helpers. The application runs as a standard user ("asInvoker") and only asks
/// for administrator rights when the user chooses a feature that genuinely needs them.
/// </summary>
public static class AdminHelper
{
    private static readonly Lazy<bool> Elevated = new(() =>
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    });

    /// <summary>True when the current process has an elevated administrator token.</summary>
    public static bool IsElevated => Elevated.Value;

    /// <summary>
    /// Starts a new elevated instance of the application (Windows shows the UAC prompt).
    /// Returns false if the user declined the prompt or the restart failed.
    /// </summary>
    public static bool TryRestartElevated()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe)) return false;

        try
        {
            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas"
            });
            Log.Info("Restarting with administrator rights at the user's request.");
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            Log.Info("User cancelled the UAC prompt.");
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("Failed to restart elevated.", ex);
            return false;
        }
    }
}
