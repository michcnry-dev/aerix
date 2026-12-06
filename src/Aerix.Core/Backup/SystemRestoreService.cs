using System.Management;
using Aerix.Core.Logging;
using Aerix.Core.Security;

namespace Aerix.Core.Backup;

/// <summary>Outcome of a restore point request.</summary>
public sealed record RestorePointResult(bool Created, string Message);

/// <summary>
/// Creates Windows System Restore points through the documented WMI SystemRestore class
/// (https://learn.microsoft.com/windows/win32/sr/createrestorepoint-systemrestore).
/// Requires administrator rights and System Protection enabled on the system drive.
/// </summary>
public sealed class SystemRestoreService
{
    private const string Scope = @"root\default";

    public RestorePointResult CreateRestorePoint(string description)
    {
        if (!AdminHelper.IsElevated)
            return new RestorePointResult(false, "Creating a restore point requires administrator rights.");

        try
        {
            var before = LatestSequenceNumber();

            using var restoreClass = new ManagementClass(Scope, "SystemRestore", null);
            using var inParams = restoreClass.GetMethodParameters("CreateRestorePoint");
            inParams["Description"] = description;
            inParams["RestorePointType"] = 12; // MODIFY_SETTINGS
            inParams["EventType"] = 100;       // BEGIN_SYSTEM_CHANGE
            using var outParams = restoreClass.InvokeMethod("CreateRestorePoint", inParams, null);
            var code = Convert.ToUInt32(outParams["ReturnValue"]);

            if (code != 0)
            {
                Log.Warning($"CreateRestorePoint returned {code}.");
                return new RestorePointResult(false, code == 1058
                    ? "System Protection is turned off for the system drive. Turn it on in System Properties → System Protection."
                    : $"Windows could not create a restore point (error {code}). Check that System Protection is enabled for the system drive.");
            }

            var after = LatestSequenceNumber();
            if (after.HasValue && after == before)
            {
                // Windows silently skips creation if another point was made in the last 24 hours.
                return new RestorePointResult(false,
                    "Windows accepted the request but did not create a new point because one was already created in the last 24 hours. " +
                    "That existing restore point can still be used.");
            }

            Log.Info($"Restore point created: {description}");
            return new RestorePointResult(true, "Restore point created.");
        }
        catch (Exception ex)
        {
            Log.Error("Creating restore point failed.", ex);
            return new RestorePointResult(false, $"Creating the restore point failed: {ex.Message}");
        }
    }

    private static uint? LatestSequenceNumber()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(Scope, "SELECT SequenceNumber FROM SystemRestore");
            using var results = searcher.Get();
            uint? max = null;
            foreach (ManagementBaseObject o in results)
            {
                using (o)
                {
                    var n = Convert.ToUInt32(o["SequenceNumber"]);
                    max = max == null ? n : Math.Max(max.Value, n);
                }
            }
            return max;
        }
        catch (Exception ex)
        {
            Log.Warning("Could not list restore points.", ex);
            return null;
        }
    }
}
