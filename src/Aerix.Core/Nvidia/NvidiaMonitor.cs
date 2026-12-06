using System.Runtime.InteropServices;
using System.Text;
using Aerix.Core.Logging;

namespace Aerix.Core.Nvidia;

/// <summary>One reading of an NVIDIA graphics card. Null values are not reported by this card or driver.</summary>
public sealed record NvidiaGpuReading(
    string Name,
    string DriverVersion,
    uint? GpuPercent,
    uint? TemperatureC,
    ulong? MemoryUsedBytes,
    ulong? MemoryTotalBytes,
    double? PowerWatts,
    uint? GraphicsClockMHz,
    uint? FanPercent);

/// <summary>
/// Read-only live readings from NVIDIA's documented NVML library (nvml.dll, installed with the driver; it is what
/// nvidia-smi uses). One handle is kept open while the NVIDIA tab is visible, so each reading costs a few calls.
/// </summary>
public sealed class NvidiaMonitor : IDisposable
{
    private const int Success = 0;
    private IntPtr _device;
    private bool _initialized;

    private NvidiaMonitor() { }

    /// <summary>Opens the first NVIDIA GPU, or returns null when NVML isn't available.</summary>
    public static NvidiaMonitor? TryOpen()
    {
        try
        {
            if (nvmlInit_v2() != Success) return null;
            var monitor = new NvidiaMonitor { _initialized = true };
            if (nvmlDeviceGetHandleByIndex_v2(0, out monitor._device) != Success)
            {
                monitor.Dispose();
                return null;
            }
            return monitor;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }
        catch (Exception ex)
        {
            Log.Warning("NVML could not be opened.", ex);
            return null;
        }
    }

    public NvidiaGpuReading Read()
    {
        var name = new StringBuilder(96);
        var driver = new StringBuilder(80);
        var gpuName = nvmlDeviceGetName(_device, name, (uint)name.Capacity) == Success ? name.ToString() : "NVIDIA GPU";
        var version = nvmlSystemGetDriverVersion(driver, (uint)driver.Capacity) == Success ? driver.ToString() : "";

        uint? util = nvmlDeviceGetUtilizationRates(_device, out var u) == Success ? u.Gpu : null;
        uint? temp = nvmlDeviceGetTemperature(_device, 0 /* NVML_TEMPERATURE_GPU */, out var t) == Success ? t : null;
        ulong? used = null, total = null;
        if (nvmlDeviceGetMemoryInfo(_device, out var m) == Success)
        {
            used = m.Used;
            total = m.Total;
        }
        double? watts = nvmlDeviceGetPowerUsage(_device, out var mw) == Success ? mw / 1000.0 : null;
        uint? clock = nvmlDeviceGetClockInfo(_device, 0 /* NVML_CLOCK_GRAPHICS */, out var c) == Success ? c : null;
        uint? fan = nvmlDeviceGetFanSpeed(_device, out var f) == Success ? f : null;

        return new NvidiaGpuReading(gpuName, version, util, temp, used, total, watts, clock, fan);
    }

    public void Dispose()
    {
        if (!_initialized) return;
        _initialized = false;
        try { nvmlShutdown(); } catch { /* driver unloaded */ }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlUtilization { public uint Gpu; public uint Memory; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NvmlMemory { public ulong Total; public ulong Free; public ulong Used; }

    private const string Dll = "nvml.dll";
    [DllImport(Dll)] private static extern int nvmlInit_v2();
    [DllImport(Dll)] private static extern int nvmlShutdown();
    [DllImport(Dll)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport(Dll, CharSet = CharSet.Ansi)] private static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);
    [DllImport(Dll, CharSet = CharSet.Ansi)] private static extern int nvmlSystemGetDriverVersion(StringBuilder version, uint length);
    [DllImport(Dll)] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvmlUtilization utilization);
    [DllImport(Dll)] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temperature);
    [DllImport(Dll)] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvmlMemory memory);
    [DllImport(Dll)] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport(Dll)] private static extern int nvmlDeviceGetClockInfo(IntPtr device, int clockType, out uint mhz);
    [DllImport(Dll)] private static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
}
