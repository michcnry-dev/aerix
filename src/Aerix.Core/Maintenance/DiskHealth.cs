using System.Management;
using Aerix.Core.Logging;

namespace Aerix.Core.Maintenance;

public enum DiskHealthStatus { Healthy, Warning, Unhealthy, Unknown }

public sealed record DiskHealthInfo(
    string Name,
    string MediaType,
    string BusType,
    ulong SizeBytes,
    DiskHealthStatus Health,
    IReadOnlyList<string> Problems,
    int? TemperatureC,
    int? WearPercent,
    ulong? PowerOnHours,
    ulong? UncorrectedReadErrors)
{
    public bool HasReliabilityData => TemperatureC != null || WearPercent != null || PowerOnHours != null;
}

/// <summary>
/// Disk health as Windows itself reports it (Storage Management API: MSFT_PhysicalDisk and
/// MSFT_StorageReliabilityCounter, the same data as Settings › Storage › Disks &amp; volumes).
/// Read only. The reliability counters (temperature, wear) need administrator rights and are
/// simply left out otherwise.
/// <see href="https://learn.microsoft.com/windows-hardware/drivers/storage/msft-physicaldisk"/>
/// </summary>
public static class DiskHealth
{
    private const string Scope = @"root\Microsoft\Windows\Storage";

    public static IReadOnlyList<DiskHealthInfo> Read(bool includeReliability)
    {
        var disks = new List<DiskHealthInfo>();
        using var searcher = new ManagementObjectSearcher(Scope,
            "SELECT FriendlyName, MediaType, BusType, Size, HealthStatus, OperationalStatus FROM MSFT_PhysicalDisk");
        using var results = searcher.Get();
        foreach (ManagementObject disk in results)
        {
            using (disk)
            {
                int? temp = null, wear = null;
                ulong? hours = null, readErrors = null;
                if (includeReliability)
                {
                    try
                    {
                        foreach (ManagementObject c in disk.GetRelated("MSFT_StorageReliabilityCounter"))
                        {
                            using (c)
                            {
                                temp = PositiveInt(c["Temperature"]);
                                wear = c["Wear"] == null ? null : Convert.ToInt32(c["Wear"]);
                                hours = PositiveULong(c["PowerOnHours"]);
                                readErrors = c["ReadErrorsUncorrected"] == null ? null : Convert.ToUInt64(c["ReadErrorsUncorrected"]);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Log.Debug($"No reliability counters for {disk["FriendlyName"]}: {ex.Message}");
                    }
                }

                var operational = (disk["OperationalStatus"] as ushort[] ?? Array.Empty<ushort>()).Select(OperationalText)
                    .Where(s => s != null).Cast<string>().ToList();

                disks.Add(new DiskHealthInfo(
                    Name: disk["FriendlyName"]?.ToString() ?? "Disk",
                    MediaType: Convert.ToInt32(disk["MediaType"] ?? 0) switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Disk" },
                    BusType: BusText(Convert.ToInt32(disk["BusType"] ?? 0)),
                    SizeBytes: Convert.ToUInt64(disk["Size"] ?? 0UL),
                    Health: HealthFrom(Convert.ToInt32(disk["HealthStatus"] ?? 5)),
                    Problems: operational,
                    TemperatureC: temp,
                    WearPercent: wear,
                    PowerOnHours: hours,
                    UncorrectedReadErrors: readErrors));
            }
        }
        return disks.OrderBy(d => d.MediaType == "SSD" ? 0 : 1).ThenBy(d => d.Name).ToList();
    }

    public static DiskHealthStatus HealthFrom(int code) => code switch
    {
        0 => DiskHealthStatus.Healthy,
        1 => DiskHealthStatus.Warning,
        2 => DiskHealthStatus.Unhealthy,
        _ => DiskHealthStatus.Unknown,
    };

    /// <summary>Only the operational states worth telling someone about; "OK" and "Online" are left out.</summary>
    public static string? OperationalText(ushort code) => code switch
    {
        3 => "Degraded",
        5 => "Predictive failure (Windows expects this disk to fail soon)",
        6 => "Error",
        7 => "Non-recoverable error",
        10 => "Stopped",
        11 => "In service",
        12 => "No contact",
        13 => "Lost communication",
        0xD00B => "Transient error",
        0xD00C => "Failed media",
        0xD012 => "Threshold exceeded",
        0xD013 => "Too many I/O errors",
        0xD015 => "Hardware error",
        _ => null,
    };

    private static string BusText(int code) => code switch
    {
        7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC", 17 => "NVMe", 18 => "SCM", 19 => "UFS",
        _ => "",
    };

    private static int? PositiveInt(object? v) => v == null ? null : Convert.ToInt32(v) is var i && i > 0 ? i : null;
    private static ulong? PositiveULong(object? v) => v == null ? null : Convert.ToUInt64(v) is var u && u > 0 ? u : null;
}
