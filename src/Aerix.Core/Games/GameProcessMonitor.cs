using System.Diagnostics;
using Aerix.Core.Processes;

namespace Aerix.Core.Games;

/// <summary>Resource use of a running game. Null values mean "not available".</summary>
public sealed record GameUsage(bool IsRunning, int ProcessCount, double CpuPercent, long MemoryBytes, double? GpuPercent);

/// <summary>
/// Live CPU, memory and GPU use of one game's processes. CPU comes from each process's total
/// processor time (as Task Manager does); GPU from the Windows "GPU Engine" performance
/// counters for the game's process ids (3D engine). It only reads; nothing about the game changes.
/// </summary>
public sealed class GameProcessMonitor : IDisposable
{
    private readonly IReadOnlyList<string> _names;
    private readonly Dictionary<int, TimeSpan> _lastCpu = new();
    private readonly Stopwatch _clock = new();
    private readonly GpuUsageSampler _gpu = new();

    public GameProcessMonitor(IReadOnlyList<string> processNames) => _names = processNames;

    public GameUsage Sample()
    {
        var processes = _names.SelectMany(Process.GetProcessesByName).ToList();
        try
        {
            if (processes.Count == 0)
            {
                _lastCpu.Clear();
                _clock.Reset();
                return new GameUsage(false, 0, 0, 0, null);
            }

            var elapsed = _clock.IsRunning ? _clock.Elapsed.TotalSeconds : 0;
            double cpuSeconds = 0;
            long memory = 0;
            var pids = new HashSet<int>();
            foreach (var p in processes)
            {
                try
                {
                    pids.Add(p.Id);
                    memory += p.WorkingSet64;
                    var total = p.TotalProcessorTime;
                    if (_lastCpu.TryGetValue(p.Id, out var last)) cpuSeconds += (total - last).TotalSeconds;
                    _lastCpu[p.Id] = total;
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // Exited or protected; skip it this round.
                }
            }
            foreach (var gone in _lastCpu.Keys.Where(k => !pids.Contains(k)).ToList()) _lastCpu.Remove(gone);
            _clock.Restart();

            var cpu = elapsed > 0 ? Math.Clamp(100 * cpuSeconds / elapsed / Environment.ProcessorCount, 0, 100) : 0;
            var gpu = _gpu.Sample() is { } usage ? GpuUsageSampler.SumFor(usage, pids) : (double?)null;
            return new GameUsage(true, pids.Count, cpu, memory, gpu);
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }
    }

    /// <summary>"pid_1234_luid_..." → 1234.</summary>
    public static int? ParsePid(string? instance) => GpuUsageSampler.ParsePid(instance);

    public void Dispose() => _gpu.Dispose();
}
