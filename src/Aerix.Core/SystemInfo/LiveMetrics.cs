using System.Runtime.InteropServices;
using Aerix.Core.Native;

namespace Aerix.Core.SystemInfo;

/// <summary>Point-in-time memory usage.</summary>
public readonly record struct MemoryUsage(ulong TotalBytes, ulong AvailableBytes, uint LoadPercent)
{
    public ulong UsedBytes => TotalBytes - AvailableBytes;
}

/// <summary>
/// Lightweight live counters based on GetSystemTimes and GlobalMemoryStatusEx.
/// Cheap enough to sample every second from the UI thread.
/// </summary>
public sealed class LiveMetrics
{
    private long _lastIdle;
    private long _lastTotal;
    private bool _primed;

    /// <summary>
    /// Returns total CPU usage (0–100) since the previous call. The first call primes the
    /// counters and returns 0.
    /// </summary>
    public double SampleCpuPercent()
    {
        if (!NativeMethods.GetSystemTimes(out var idle, out var kernel, out var user))
            return 0;

        // Kernel time already includes idle time.
        var total = kernel + user;
        if (!_primed)
        {
            _lastIdle = idle;
            _lastTotal = total;
            _primed = true;
            return 0;
        }

        var idleDelta = idle - _lastIdle;
        var totalDelta = total - _lastTotal;
        _lastIdle = idle;
        _lastTotal = total;

        if (totalDelta <= 0) return 0;
        return Math.Clamp(100.0 * (totalDelta - idleDelta) / totalDelta, 0, 100);
    }

    /// <summary>Current physical memory usage.</summary>
    public static MemoryUsage SampleMemory()
    {
        var status = new NativeMethods.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<NativeMethods.MEMORYSTATUSEX>() };
        return NativeMethods.GlobalMemoryStatusEx(ref status)
            ? new MemoryUsage(status.ullTotalPhys, status.ullAvailPhys, status.dwMemoryLoad)
            : default;
    }

    /// <summary>Time since Windows last started (includes time a Fast Startup boot resumed from).</summary>
    public static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);
}
