using System.Runtime.InteropServices;
using Aerix.Core.Logging;

namespace Aerix.Core.SystemInfo;

/// <summary>Live GPU reading. Null values mean "not available on this PC".</summary>
public readonly record struct GpuReading(double? UsagePercent, double? TemperatureC);

/// <summary>
/// Live GPU usage and temperature.
///
/// * NVIDIA: NVML (nvml.dll, installed with the NVIDIA driver) – documented at
///   https://docs.nvidia.com/deploy/nvml-api/ – gives usage and temperature.
/// * Other vendors: usage comes from the Windows "GPU Engine" performance counters (PDH),
///   the same source Task Manager uses. Temperature is not exposed by Windows, so it is
///   reported as unavailable rather than guessed.
/// </summary>
public sealed class GpuMonitor : IDisposable
{
    private IntPtr _nvmlDevice;
    private bool _nvmlReady;
    private IntPtr _pdhQuery;
    private IntPtr _pdhCounter;
    private bool _pdhReady;

    public GpuMonitor()
    {
        TryInitNvml();
        if (!_nvmlReady) TryInitPdh();
    }

    /// <summary>"NVIDIA driver (NVML)", "Windows performance counters" or "Unavailable".</summary>
    public string Source => _nvmlReady ? "NVIDIA driver (NVML)" : _pdhReady ? "Windows performance counters" : "Unavailable";

    public GpuReading Sample()
    {
        if (_nvmlReady)
        {
            try
            {
                double? usage = Nvml.nvmlDeviceGetUtilizationRates(_nvmlDevice, out var util) == 0 ? util.gpu : null;
                double? temp = Nvml.nvmlDeviceGetTemperature(_nvmlDevice, 0, out var t) == 0 ? t : null;
                return new GpuReading(usage, temp);
            }
            catch (Exception ex)
            {
                Log.Warning("NVML sampling failed; switching to performance counters.", ex);
                _nvmlReady = false;
                TryInitPdh();
            }
        }

        return new GpuReading(_pdhReady ? SamplePdh() : null, null);
    }

    // ------------------------------------------------------------------ NVML

    private void TryInitNvml()
    {
        try
        {
            if (!NativeLibrary.TryLoad("nvml.dll", out _)) return;
            if (Nvml.nvmlInit_v2() != 0) return;
            if (Nvml.nvmlDeviceGetHandleByIndex_v2(0, out _nvmlDevice) != 0) return;
            _nvmlReady = true;
            Log.Info("GPU monitoring via NVML.");
        }
        catch (Exception ex)
        {
            Log.Debug($"NVML not available: {ex.Message}");
        }
    }

    private static class Nvml
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Utilization { public uint gpu; public uint memory; }

        [DllImport("nvml.dll")] public static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] public static extern int nvmlShutdown();
        [DllImport("nvml.dll")] public static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport("nvml.dll")] public static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization utilization);
        /// <param name="sensor">0 = NVML_TEMPERATURE_GPU</param>
        [DllImport("nvml.dll")] public static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temperature);
    }

    // ------------------------------------------------------------------ PDH (GPU Engine counters)
    // https://learn.microsoft.com/windows/win32/perfctrs/using-the-pdh-functions-to-consume-counter-data

    private void TryInitPdh()
    {
        try
        {
            if (Pdh.PdhOpenQuery(null, IntPtr.Zero, out _pdhQuery) != 0) return;
            if (Pdh.PdhAddEnglishCounter(_pdhQuery, @"\GPU Engine(*engtype_3D)\Utilization Percentage", IntPtr.Zero, out _pdhCounter) != 0) return;
            Pdh.PdhCollectQueryData(_pdhQuery); // prime: rate counters need two samples
            _pdhReady = true;
            Log.Info("GPU monitoring via PDH performance counters.");
        }
        catch (Exception ex)
        {
            Log.Warning("GPU performance counters unavailable.", ex);
        }
    }

    /// <summary>Sums 3D-engine utilisation per adapter (as Task Manager does) and returns the busiest adapter.</summary>
    private double? SamplePdh()
    {
        if (Pdh.PdhCollectQueryData(_pdhQuery) != 0) return null;

        uint size = 0;
        var status = Pdh.PdhGetFormattedCounterArray(_pdhCounter, Pdh.PDH_FMT_DOUBLE, ref size, out _, IntPtr.Zero);
        if (status != Pdh.PDH_MORE_DATA || size == 0) return 0;

        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (Pdh.PdhGetFormattedCounterArray(_pdhCounter, Pdh.PDH_FMT_DOUBLE, ref size, out var count, buffer) != 0) return null;

            var perAdapter = new Dictionary<string, double>();
            var itemSize = Marshal.SizeOf<Pdh.PDH_FMT_COUNTERVALUE_ITEM>();
            for (var i = 0; i < count; i++)
            {
                var item = Marshal.PtrToStructure<Pdh.PDH_FMT_COUNTERVALUE_ITEM>(buffer + i * itemSize);
                if (item.CStatus != 0) continue;
                var name = Marshal.PtrToStringUni(item.szName) ?? "";
                // Instance: pid_<n>_luid_<a>_<b>_phys_<n>_eng_<n>_engtype_3D → group by luid.
                var luidStart = name.IndexOf("luid_", StringComparison.Ordinal);
                var physStart = name.IndexOf("_phys", StringComparison.Ordinal);
                var key = luidStart >= 0 && physStart > luidStart ? name[luidStart..physStart] : "gpu";
                perAdapter[key] = perAdapter.GetValueOrDefault(key) + item.Value;
            }
            return perAdapter.Count == 0 ? 0 : Math.Clamp(perAdapter.Values.Max(), 0, 100);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    internal static class Pdh
    {
        public const uint PDH_FMT_DOUBLE = 0x00000200;
        public const uint PDH_MORE_DATA = 0x800007D2;

        [StructLayout(LayoutKind.Sequential)]
        public struct PDH_FMT_COUNTERVALUE_ITEM
        {
            public IntPtr szName;
            public uint CStatus;
            private uint _padding;
            public double Value;
        }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        public static extern uint PdhOpenQuery(string? dataSource, IntPtr userData, out IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        public static extern uint PdhAddEnglishCounter(IntPtr query, string fullCounterPath, IntPtr userData, out IntPtr counter);

        [DllImport("pdh.dll")]
        public static extern uint PdhCollectQueryData(IntPtr query);

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        public static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

        [DllImport("pdh.dll")]
        public static extern uint PdhCloseQuery(IntPtr query);
    }

    public void Dispose()
    {
        try
        {
            if (_pdhQuery != IntPtr.Zero) Pdh.PdhCloseQuery(_pdhQuery);
            if (_nvmlReady) Nvml.nvmlShutdown();
        }
        catch
        {
            // Shutting down; nothing useful to do.
        }
        _pdhQuery = IntPtr.Zero;
        _nvmlReady = _pdhReady = false;
    }
}
