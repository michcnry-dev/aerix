using System.Diagnostics;

namespace Aerix.Core.SystemInfo;

/// <summary>Resource use of all processes sharing one executable name.</summary>
public sealed record ProcessUsage(string Name, int InstanceCount, ulong MemoryBytes, double CpuPercent);

/// <summary>
/// Read-only view of what is running, so users can spot heavy background apps before
/// playing. It never closes or re-prioritises processes.
/// </summary>
public sealed class ProcessMonitor
{
    private Dictionary<int, TimeSpan> _lastCpu = new();
    private DateTime _lastSample = DateTime.MinValue;

    /// <summary>
    /// Returns processes grouped by name. CPU usage is measured since the previous call,
    /// so the first call reports 0 % CPU for everything.
    /// </summary>
    public IReadOnlyList<ProcessUsage> Sample()
    {
        var now = DateTime.UtcNow;
        var elapsed = _lastSample == DateTime.MinValue ? TimeSpan.Zero : now - _lastSample;
        var cores = Environment.ProcessorCount;
        var currentCpu = new Dictionary<int, TimeSpan>();
        var rows = new List<(string Name, ulong Memory, double Cpu)>();

        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id == 0) continue; // System Idle Process
                    var memory = (ulong)p.WorkingSet64;
                    double cpu = 0;
                    try
                    {
                        var total = p.TotalProcessorTime;
                        currentCpu[p.Id] = total;
                        if (elapsed > TimeSpan.Zero && _lastCpu.TryGetValue(p.Id, out var previous))
                            cpu = (total - previous).TotalMilliseconds / (elapsed.TotalMilliseconds * cores) * 100;
                    }
                    catch
                    {
                        // Protected processes deny access to CPU times; memory is still reported.
                    }
                    rows.Add((p.ProcessName, memory, Math.Max(0, cpu)));
                }
                catch
                {
                    // Process exited while we were reading it.
                }
            }
        }

        _lastCpu = currentCpu;
        _lastSample = now;

        return rows
            .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProcessUsage(g.Key, g.Count(), (ulong)g.Sum(r => (double)r.Memory), Math.Min(100, g.Sum(r => r.Cpu))))
            .ToList();
    }
}
