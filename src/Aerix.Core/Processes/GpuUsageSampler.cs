using System.Runtime.InteropServices;
using Aerix.Core.Logging;
using Pdh = Aerix.Core.SystemInfo.GpuMonitor.Pdh;

namespace Aerix.Core.Processes;

/// <summary>
/// GPU use per process from Windows' own "GPU Engine" performance counters (the numbers Task Manager shows),
/// 3D engine only. Works for any graphics card with a WDDM 2 driver. Read-only.
/// </summary>
public sealed class GpuUsageSampler : IDisposable
{
    private IntPtr _query;
    private IntPtr _counter;
    private bool _ready;

    public GpuUsageSampler()
    {
        try
        {
            if (Pdh.PdhOpenQuery(null, IntPtr.Zero, out _query) == 0 &&
                Pdh.PdhAddEnglishCounter(_query, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out _counter) == 0)
            {
                Pdh.PdhCollectQueryData(_query);
                _ready = true;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"GPU engine counters unavailable: {ex.Message}");
        }
    }

    public bool IsAvailable => _ready;

    /// <summary>GPU % per process id since the previous call. Null when the counters aren't available.</summary>
    public IReadOnlyDictionary<int, double>? Sample()
    {
        if (!_ready || Pdh.PdhCollectQueryData(_query) != 0) return null;
        var result = new Dictionary<int, double>();
        uint size = 0;
        if (Pdh.PdhGetFormattedCounterArray(_counter, Pdh.PDH_FMT_DOUBLE, ref size, out _, IntPtr.Zero) != Pdh.PDH_MORE_DATA || size == 0)
            return result;

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (Pdh.PdhGetFormattedCounterArray(_counter, Pdh.PDH_FMT_DOUBLE, ref size, out var count, buffer) != 0) return null;
            var itemSize = Marshal.SizeOf<Pdh.PDH_FMT_COUNTERVALUE_ITEM>();
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<Pdh.PDH_FMT_COUNTERVALUE_ITEM>(buffer + i * itemSize);
                if (item.CStatus != 0 || item.Value <= 0) continue;
                if (ParsePid(Marshal.PtrToStringUni(item.szName)) is { } pid)
                    result[pid] = result.GetValueOrDefault(pid) + item.Value;
            }
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Sum for a set of process ids, capped at 100%.</summary>
    public static double SumFor(IReadOnlyDictionary<int, double> usage, IEnumerable<int> pids) =>
        Math.Clamp(pids.Sum(p => usage.GetValueOrDefault(p)), 0, 100);

    /// <summary>"pid_1234_luid_..." → 1234.</summary>
    public static int? ParsePid(string? instance)
    {
        if (instance == null || !instance.StartsWith("pid_", StringComparison.Ordinal)) return null;
        var end = instance.IndexOf('_', 4);
        return end > 4 && int.TryParse(instance[4..end], out var pid) ? pid : null;
    }

    public void Dispose()
    {
        if (_query != IntPtr.Zero) Pdh.PdhCloseQuery(_query);
        _query = IntPtr.Zero;
        _ready = false;
    }
}
