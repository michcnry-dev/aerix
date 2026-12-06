using System.Management;
using System.Runtime.InteropServices;
using Aerix.Core.Logging;
using Aerix.Core.Native;
using Microsoft.Win32;

namespace Aerix.Core.SystemInfo;

/// <summary>
/// Detects hardware and operating-system information using WMI, documented Win32 APIs
/// and read-only registry queries. Nothing here modifies the system and nothing needs
/// administrator rights. Each section is detected independently, so a failure in one
/// (for example a broken WMI class) still returns everything else plus a warning.
/// </summary>
public sealed class SystemInfoService
{
    private const string Cimv2 = @"root\CIMV2";
    private const string StorageScope = @"root\Microsoft\Windows\Storage";
    private const string DisplayClassKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    /// <summary>Collects a full hardware snapshot. Slow (WMI); call from a background thread.</summary>
    public HardwareSnapshot Capture()
    {
        var warnings = new List<string>();
        var started = DateTime.Now;

        var cpu = Safe("processor", DetectCpu, warnings);
        var gpus = Safe("graphics", DetectGpus, warnings) ?? new List<GpuInfo>();
        var memory = Safe("memory", DetectMemory, warnings);
        var os = Safe("operating system", DetectOs, warnings);
        var board = Safe("motherboard", DetectBoard, warnings);
        var disks = Safe("storage", DetectDisks, warnings) ?? new List<DiskInfo>();
        var volumes = Safe("volumes", DetectVolumes, warnings) ?? new List<VolumeInfo>();
        var displays = Safe("displays", DetectDisplays, warnings) ?? new List<DisplayInfo>();

        Log.Info($"Hardware detection finished in {(DateTime.Now - started).TotalMilliseconds:F0} ms with {warnings.Count} warning(s).");
        return new HardwareSnapshot(cpu, gpus, memory, os, board, disks, volumes, displays, warnings, DateTime.Now);
    }

    // ------------------------------------------------------------------ detectors

    private static CpuInfo DetectCpu()
    {
        var row = Query(Cimv2, "SELECT Name, Manufacturer, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize, SocketDesignation FROM Win32_Processor").First();
        var allRows = Query(Cimv2, "SELECT NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor");

        return new CpuInfo(
            Name: Str(row, "Name").Trim(),
            Manufacturer: Str(row, "Manufacturer"),
            Cores: allRows.Sum(r => Int(r, "NumberOfCores")),
            LogicalProcessors: allRows.Sum(r => Int(r, "NumberOfLogicalProcessors")),
            MaxClockMHz: Int(row, "MaxClockSpeed"),
            L2CacheKB: Int(row, "L2CacheSize"),
            L3CacheKB: Int(row, "L3CacheSize"),
            Socket: Str(row, "SocketDesignation"));
    }

    private static List<GpuInfo> DetectGpus()
    {
        var registryMemory = ReadGpuMemoryFromRegistry();
        var result = new List<GpuInfo>();

        foreach (var row in Query(Cimv2, "SELECT Name, AdapterCompatibility, DriverVersion, DriverDate, AdapterRAM, Status FROM Win32_VideoController"))
        {
            var name = Str(row, "Name");
            ulong? memory = null;
            var approximate = false;

            if (registryMemory.TryGetValue(name, out var regBytes) && regBytes > 0)
            {
                memory = regBytes;
            }
            else if (row.TryGetValue("AdapterRAM", out var ram) && ram != null)
            {
                // AdapterRAM is a 32-bit value and caps at 4 GB, so flag it as approximate.
                memory = Convert.ToUInt64(ram);
                approximate = true;
            }

            result.Add(new GpuInfo(
                Name: name,
                Vendor: Str(row, "AdapterCompatibility"),
                DriverVersion: Str(row, "DriverVersion"),
                DriverDate: CimDate(row, "DriverDate"),
                DedicatedMemoryBytes: memory,
                MemoryIsApproximate: approximate,
                Status: Str(row, "Status")));
        }

        return result;
    }

    /// <summary>
    /// Reads HardwareInformation.qwMemorySize from the display adapter class key (read-only).
    /// This reports dedicated video memory above 4 GB, which Win32_VideoController cannot.
    /// </summary>
    private static Dictionary<string, ulong> ReadGpuMemoryFromRegistry()
    {
        var map = new Dictionary<string, ulong>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var classKey = Registry.LocalMachine.OpenSubKey(DisplayClassKey);
            if (classKey == null) return map;

            foreach (var sub in classKey.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)))
            {
                try
                {
                    using var key = classKey.OpenSubKey(sub);
                    if (key?.GetValue("DriverDesc") is not string desc) continue;

                    ulong bytes = key.GetValue("HardwareInformation.qwMemorySize") switch
                    {
                        long l => (ulong)l,
                        byte[] b when b.Length >= 8 => BitConverter.ToUInt64(b, 0),
                        byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0),
                        int i => (uint)i,
                        _ => 0
                    };
                    if (bytes > 0) map[desc] = bytes;
                }
                catch (System.Security.SecurityException)
                {
                    // Some adapter subkeys are protected; skip them.
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning("Could not read GPU memory from the registry.", ex);
        }
        return map;
    }

    private static MemoryInfo DetectMemory()
    {
        var status = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        NativeMethods.GlobalMemoryStatusEx(ref status);

        var modules = new List<MemoryModuleInfo>();
        try
        {
            foreach (var row in Query(Cimv2, "SELECT BankLabel, DeviceLocator, Capacity, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber FROM Win32_PhysicalMemory"))
            {
                // Some boards report the same DeviceLocator for every module; the bank label tells them apart.
                var bank = Str(row, "BankLabel").Trim();
                var locator = Str(row, "DeviceLocator").Trim();
                modules.Add(new MemoryModuleInfo(
                    Slot: string.IsNullOrEmpty(bank) ? locator : $"{bank} · {locator}",
                    CapacityBytes: ULong(row, "Capacity"),
                    SpeedMTs: Int(row, "Speed"),
                    ConfiguredSpeedMTs: Int(row, "ConfiguredClockSpeed"),
                    Manufacturer: Str(row, "Manufacturer").Trim(),
                    PartNumber: Str(row, "PartNumber").Trim()));
            }
        }
        catch (Exception ex)
        {
            Log.Warning("Memory module details unavailable.", ex);
        }

        return new MemoryInfo(status.ullTotalPhys, modules);
    }

    private static OsInfo DetectOs()
    {
        var row = Query(Cimv2, "SELECT Caption, OSArchitecture, InstallDate, LastBootUpTime, CSName FROM Win32_OperatingSystem").First();

        string displayVersion = "", build = Environment.OSVersion.Version.Build.ToString();
        using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
        {
            if (key != null)
            {
                displayVersion = key.GetValue("DisplayVersion") as string ?? "";
                var currentBuild = key.GetValue("CurrentBuild") as string;
                var ubr = key.GetValue("UBR");
                if (!string.IsNullOrEmpty(currentBuild))
                    build = ubr != null ? $"{currentBuild}.{ubr}" : currentBuild;
            }
        }

        return new OsInfo(
            Name: Str(row, "Caption").Replace("Microsoft ", "").Trim(),
            DisplayVersion: displayVersion,
            Build: build,
            Architecture: Str(row, "OSArchitecture"),
            InstallDate: CimDate(row, "InstallDate"),
            LastBoot: CimDate(row, "LastBootUpTime"),
            ComputerName: Str(row, "CSName"));
    }

    private static BoardInfo DetectBoard()
    {
        var board = Query(Cimv2, "SELECT Manufacturer, Product FROM Win32_BaseBoard").FirstOrDefault() ?? new();
        var bios = Query(Cimv2, "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS").FirstOrDefault() ?? new();

        var firmware = "Unknown";
        if (NativeMethods.GetFirmwareType(out var type))
            firmware = type switch { 1 => "Legacy BIOS", 2 => "UEFI", _ => "Unknown" };

        return new BoardInfo(
            Manufacturer: Str(board, "Manufacturer"),
            Product: Str(board, "Product"),
            BiosVendor: Str(bios, "Manufacturer"),
            BiosVersion: Str(bios, "SMBIOSBIOSVersion"),
            BiosDate: CimDate(bios, "ReleaseDate"),
            FirmwareMode: firmware);
    }

    private static List<DiskInfo> DetectDisks()
    {
        var disks = new List<DiskInfo>();
        try
        {
            // MSFT_PhysicalDisk knows SSD vs HDD and NVMe vs SATA.
            foreach (var row in Query(StorageScope, "SELECT FriendlyName, MediaType, BusType, Size FROM MSFT_PhysicalDisk"))
            {
                var media = Int(row, "MediaType") switch { 3 => "HDD", 4 => "SSD", 5 => "SCM", _ => "Unspecified" };
                var bus = Int(row, "BusType") switch
                {
                    7 => "USB", 8 => "RAID", 10 => "SAS", 11 => "SATA", 12 => "SD", 13 => "MMC",
                    15 => "File-backed", 17 => "NVMe", 18 => "SCM", 19 => "UFS", _ => "Other"
                };
                disks.Add(new DiskInfo(Str(row, "FriendlyName"), media, bus, ULong(row, "Size")));
            }
        }
        catch (Exception ex)
        {
            Log.Warning("MSFT_PhysicalDisk unavailable, falling back to Win32_DiskDrive.", ex);
            foreach (var row in Query(Cimv2, "SELECT Model, InterfaceType, Size FROM Win32_DiskDrive"))
                disks.Add(new DiskInfo(Str(row, "Model"), "Unknown", Str(row, "InterfaceType"), ULong(row, "Size")));
        }
        return disks;
    }

    private static List<VolumeInfo> DetectVolumes() =>
        DriveInfo.GetDrives()
            .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
            .Select(d => new VolumeInfo(d.Name, d.VolumeLabel, d.DriveFormat, (ulong)d.TotalSize, (ulong)d.AvailableFreeSpace))
            .ToList();

    /// <summary>
    /// Enumerates monitors attached to the desktop and, for each, the highest refresh rate
    /// the driver offers at the current resolution (EnumDisplaySettings).
    /// </summary>
    private static List<DisplayInfo> DetectDisplays()
    {
        var displays = new List<DisplayInfo>();
        var device = new NativeMethods.DISPLAY_DEVICE { cb = Marshal.SizeOf<NativeMethods.DISPLAY_DEVICE>() };

        for (uint i = 0; NativeMethods.EnumDisplayDevices(null, i, ref device, 0); i++)
        {
            if ((device.StateFlags & NativeMethods.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0)
            {
                var current = NewDevMode();
                if (NativeMethods.EnumDisplaySettings(device.DeviceName, NativeMethods.ENUM_CURRENT_SETTINGS, ref current))
                {
                    var max = current.dmDisplayFrequency;
                    var mode = NewDevMode();
                    for (var m = 0; NativeMethods.EnumDisplaySettings(device.DeviceName, m, ref mode); m++)
                    {
                        if (mode.dmPelsWidth == current.dmPelsWidth && mode.dmPelsHeight == current.dmPelsHeight)
                            max = Math.Max(max, mode.dmDisplayFrequency);
                    }

                    displays.Add(new DisplayInfo(
                        DeviceName: device.DeviceName.Replace(@"\\.\", ""),
                        AdapterName: device.DeviceString,
                        IsPrimary: (device.StateFlags & NativeMethods.DISPLAY_DEVICE_PRIMARY_DEVICE) != 0,
                        Width: current.dmPelsWidth,
                        Height: current.dmPelsHeight,
                        CurrentRefreshHz: current.dmDisplayFrequency,
                        MaxRefreshHzAtCurrentResolution: max));
                }
            }
            device = new NativeMethods.DISPLAY_DEVICE { cb = Marshal.SizeOf<NativeMethods.DISPLAY_DEVICE>() };
        }

        return displays.OrderByDescending(d => d.IsPrimary).ToList();
    }

    // ------------------------------------------------------------------ helpers

    private static NativeMethods.DEVMODE NewDevMode() =>
        new() { dmSize = (short)Marshal.SizeOf<NativeMethods.DEVMODE>() };

    private static T? Safe<T>(string section, Func<T> detector, List<string> warnings) where T : class
    {
        try
        {
            return detector();
        }
        catch (Exception ex)
        {
            Log.Warning($"Could not detect {section}.", ex);
            warnings.Add($"Could not detect {section}: {ex.Message}");
            return null;
        }
    }

    /// <summary>Runs a WQL query and copies the results into plain dictionaries.</summary>
    private static List<Dictionary<string, object?>> Query(string scope, string wql)
    {
        var rows = new List<Dictionary<string, object?>>();
        using var searcher = new ManagementObjectSearcher(scope, wql);
        using var results = searcher.Get();
        foreach (ManagementBaseObject obj in results)
        {
            using (obj)
            {
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in obj.Properties) row[p.Name] = p.Value;
                rows.Add(row);
            }
        }
        return rows;
    }

    private static string Str(Dictionary<string, object?> row, string key) =>
        row.TryGetValue(key, out var v) && v != null ? v.ToString() ?? "" : "";

    private static int Int(Dictionary<string, object?> row, string key)
    {
        if (!row.TryGetValue(key, out var v) || v == null) return 0;
        try { return Convert.ToInt32(v); } catch { return 0; }
    }

    private static ulong ULong(Dictionary<string, object?> row, string key)
    {
        if (!row.TryGetValue(key, out var v) || v == null) return 0;
        try { return Convert.ToUInt64(v); } catch { return 0; }
    }

    private static DateTime? CimDate(Dictionary<string, object?> row, string key)
    {
        var s = Str(row, key);
        if (string.IsNullOrEmpty(s)) return null;
        try { return ManagementDateTimeConverter.ToDateTime(s); } catch { return null; }
    }
}
