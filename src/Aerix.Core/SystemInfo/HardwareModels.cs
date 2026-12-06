namespace Aerix.Core.SystemInfo;

/// <summary>Processor details from Win32_Processor.</summary>
public sealed record CpuInfo(
    string Name,
    string Manufacturer,
    int Cores,
    int LogicalProcessors,
    int MaxClockMHz,
    int L2CacheKB,
    int L3CacheKB,
    string Socket);

/// <summary>Graphics adapter details from Win32_VideoController and the display class registry key.</summary>
public sealed record GpuInfo(
    string Name,
    string Vendor,
    string DriverVersion,
    DateTime? DriverDate,
    ulong? DedicatedMemoryBytes,
    bool MemoryIsApproximate,
    string Status);

/// <summary>One installed memory module (Win32_PhysicalMemory).</summary>
public sealed record MemoryModuleInfo(
    string Slot,
    ulong CapacityBytes,
    int SpeedMTs,
    int ConfiguredSpeedMTs,
    string Manufacturer,
    string PartNumber);

/// <summary>Physical memory summary.</summary>
public sealed record MemoryInfo(ulong TotalBytes, IReadOnlyList<MemoryModuleInfo> Modules)
{
    /// <summary>Configured speed of the first module, or 0 if unknown.</summary>
    public int ConfiguredSpeedMTs => Modules.Count == 0 ? 0 : Modules.Max(m => m.ConfiguredSpeedMTs);
}

/// <summary>Operating system details.</summary>
public sealed record OsInfo(
    string Name,
    string DisplayVersion,
    string Build,
    string Architecture,
    DateTime? InstallDate,
    DateTime? LastBoot,
    string ComputerName);

/// <summary>Motherboard and firmware details (read-only; the app never changes firmware settings).</summary>
public sealed record BoardInfo(
    string Manufacturer,
    string Product,
    string BiosVendor,
    string BiosVersion,
    DateTime? BiosDate,
    string FirmwareMode);

/// <summary>A physical disk.</summary>
public sealed record DiskInfo(string Model, string MediaType, string BusType, ulong SizeBytes);

/// <summary>A mounted volume with free space.</summary>
public sealed record VolumeInfo(string Name, string Label, string Format, ulong TotalBytes, ulong FreeBytes)
{
    public double UsedPercent => TotalBytes == 0 ? 0 : 100.0 * (TotalBytes - FreeBytes) / TotalBytes;
}

/// <summary>A monitor attached to the desktop with its current and best available refresh rate.</summary>
public sealed record DisplayInfo(
    string DeviceName,
    string AdapterName,
    bool IsPrimary,
    int Width,
    int Height,
    int CurrentRefreshHz,
    int MaxRefreshHzAtCurrentResolution)
{
    /// <summary>True when the monitor supports a higher refresh rate at its current resolution.</summary>
    public bool CanUseHigherRefresh => MaxRefreshHzAtCurrentResolution > CurrentRefreshHz + 1;
}

/// <summary>A complete, immutable snapshot of the detected hardware.</summary>
public sealed record HardwareSnapshot(
    CpuInfo? Cpu,
    IReadOnlyList<GpuInfo> Gpus,
    MemoryInfo? Memory,
    OsInfo? Os,
    BoardInfo? Board,
    IReadOnlyList<DiskInfo> Disks,
    IReadOnlyList<VolumeInfo> Volumes,
    IReadOnlyList<DisplayInfo> Displays,
    IReadOnlyList<string> Warnings,
    DateTime CapturedAt);
