using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Aerix.Core.Logging;

namespace Aerix.Core.Processes;

/// <summary>All running processes that share one program, as Task Manager groups them.</summary>
public sealed record ProcessGroup(
    string Name,
    string DisplayName,
    string? Path,
    IReadOnlyList<int> Ids,
    ulong MemoryBytes,
    double CpuPercent,
    bool HasWindow,
    bool IsWindowsComponent,
    string? ProtectedReason)
{
    public int Count => Ids.Count;
    public bool CanEnd => ProtectedReason == null;
}

public sealed record EndResult(int Ended, int Failed, string? Message);

/// <summary>
/// Live view of running programs with CPU and memory use, and a confirmed "End task" for the
/// user's own apps. Windows components, services, security software and game anti-cheat are
/// never offered for ending. Nothing is ended automatically.
/// </summary>
public sealed class ProcessExplorer
{
    private Dictionary<int, TimeSpan> _lastCpu = new();
    private DateTime _lastSample = DateTime.MinValue;
    private readonly Dictionary<int, string?> _pathCache = new();
    private readonly Dictionary<string, string> _descriptionCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly int OwnId = Environment.ProcessId;
    private static readonly string WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    /// <summary>Processes that keep Windows running. Ending them can crash or sign out the PC.</summary>
    private static readonly HashSet<string> CriticalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "Registry", "Idle", "Secure System", "Memory Compression", "smss", "csrss", "wininit", "winlogon",
        "services", "lsass", "LsaIso", "svchost", "dwm", "fontdrvhost", "sihost", "ctfmon", "explorer", "taskhostw",
        "RuntimeBroker", "SearchHost", "StartMenuExperienceHost", "ShellExperienceHost", "TextInputHost", "audiodg",
        "spoolsv", "WUDFHost", "conhost", "dllhost", "smartscreen", "dasHost", "WmiPrvSE", "SearchIndexer",
        "ApplicationFrameHost", "SystemSettings", "LockApp", "Widgets", "WidgetService", "MoUsoCoreWorker", "TrustedInstaller",
    };

    private static readonly string[] SecurityMarkers =
    {
        "msmpeng", "nissrv", "mpdefender", "securityhealth", "smartscreen", "avast", "avg", "bitdefender", "kaspersky",
        "eset", "egui", "ekrn", "norton", "mcafee", "malwarebytes", "mbam", "sophos", "trend micro",
    };

    private static readonly string[] AntiCheatMarkers =
    {
        "vgc", "vgtray", "vgk", "vanguard", "easyanticheat", "beservice", "battleye", "faceit", "ricochet", "eac_",
    };

    /// <summary>
    /// Takes a reading. CPU use is measured since the previous call, so the first reading shows 0 %.
    /// </summary>
    public IReadOnlyList<ProcessGroup> Sample()
    {
        var now = DateTime.UtcNow;
        var elapsed = _lastSample == DateTime.MinValue ? TimeSpan.Zero : now - _lastSample;
        var cores = Environment.ProcessorCount;
        var currentCpu = new Dictionary<int, TimeSpan>();
        var mySession = Process.GetCurrentProcess().SessionId;
        var rows = new List<(int Id, string Name, int Session, ulong Memory, double Cpu, bool Window, string? Path)>();

        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    if (p.Id is 0 or 4) continue; // Idle and System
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
                        // Protected processes don't share CPU times; memory is still known.
                    }

                    var hasWindow = false;
                    try { hasWindow = p.MainWindowHandle != IntPtr.Zero; } catch { /* no access */ }
                    rows.Add((p.Id, p.ProcessName, p.SessionId, (ulong)p.WorkingSet64, Math.Max(0, cpu), hasWindow, PathOf(p.Id)));
                }
                catch
                {
                    // Exited while being read.
                }
            }
        }

        _lastCpu = currentCpu;
        _lastSample = now;
        // Forget paths of processes that are gone (ids get reused).
        foreach (var id in _pathCache.Keys.Where(id => !currentCpu.ContainsKey(id) && rows.All(r => r.Id != id)).ToList())
            _pathCache.Remove(id);

        return rows
            .GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var path = g.Select(r => r.Path).FirstOrDefault(p => p != null);
                var isWindows = IsUnderWindows(path) || (path == null && CriticalNames.Contains(g.Key));
                var serviceOnly = g.All(r => r.Session != mySession);
                return new ProcessGroup(
                    Name: g.Key,
                    DisplayName: Describe(g.Key, path),
                    Path: path,
                    Ids: g.Select(r => r.Id).ToList(),
                    MemoryBytes: (ulong)g.Sum(r => (double)r.Memory),
                    CpuPercent: Math.Min(100, g.Sum(r => r.Cpu)),
                    HasWindow: g.Any(r => r.Window),
                    IsWindowsComponent: isWindows,
                    ProtectedReason: ProtectionReason(g.Key, path, isWindows, serviceOnly, g.Any(r => r.Id == OwnId)));
            })
            .ToList();
    }

    /// <summary>Why a program can't be ended from AERIX, or null when it can.</summary>
    public static string? ProtectionReason(string name, string? path, bool isWindowsComponent, bool serviceOnly, bool isSelf)
    {
        var n = name.ToLowerInvariant();
        var p = (path ?? "").ToLowerInvariant();
        if (isSelf) return "This is AERIX.";
        if (CriticalNames.Contains(name) || isWindowsComponent) return "Part of Windows. Ending it could crash or sign out your PC.";
        if (SecurityMarkers.Any(m => n.Contains(m) || p.Contains(m))) return "Security software. AERIX never stops it.";
        if (AntiCheatMarkers.Any(m => n.StartsWith(m) || p.Contains("\\" + m))) return "Game anti-cheat. Games won't start without it.";
        if (serviceOnly) return "Runs as a Windows service. Manage it from the app that installed it.";
        return null;
    }

    public static bool IsUnderWindows(string? path) =>
        path != null && path.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Ends every process of the group. Each id is checked again first, so a process id that
    /// was reused by another program in the meantime is never touched.
    /// </summary>
    public EndResult End(ProcessGroup group)
    {
        if (!group.CanEnd) return new EndResult(0, group.Count, group.ProtectedReason);
        int ended = 0, failed = 0;
        string? message = null;
        foreach (var id in group.Ids)
        {
            try
            {
                using var p = Process.GetProcessById(id);
                if (!p.ProcessName.Equals(group.Name, StringComparison.OrdinalIgnoreCase)) continue;
                if (ProtectionReason(p.ProcessName, PathOf(id), IsUnderWindows(PathOf(id)), false, id == OwnId) is { } reason)
                {
                    failed++;
                    message = reason;
                    continue;
                }
                p.Kill();
                p.WaitForExit(3000);
                ended++;
            }
            catch (ArgumentException)
            {
                // Already closed.
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or UnauthorizedAccessException)
            {
                failed++;
                message = ex is System.ComponentModel.Win32Exception { NativeErrorCode: 5 }
                    ? "Windows denied access. It may be running as administrator."
                    : ex.Message;
            }
        }
        Log.Info($"End task '{group.Name}': {ended} ended, {failed} failed.");
        return new EndResult(ended, failed, message);
    }

    private string Describe(string name, string? path)
    {
        if (path == null) return name;
        if (_descriptionCache.TryGetValue(path, out var cached)) return cached;
        var text = name;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(info.FileDescription)) text = info.FileDescription.Trim();
            else if (!string.IsNullOrWhiteSpace(info.ProductName)) text = info.ProductName.Trim();
        }
        catch
        {
            // Unreadable file: keep the process name.
        }
        _descriptionCache[path] = text;
        return text;
    }

    private string? PathOf(int id)
    {
        if (_pathCache.TryGetValue(id, out var cached)) return cached;
        string? path = null;
        var handle = OpenProcess(ProcessQueryLimitedInformation, false, id);
        if (handle != IntPtr.Zero)
        {
            try
            {
                var buffer = new StringBuilder(1024);
                var size = buffer.Capacity;
                if (QueryFullProcessImageName(handle, 0, buffer, ref size)) path = buffer.ToString();
            }
            finally
            {
                CloseHandle(handle);
            }
        }
        _pathCache[id] = path;
        return path;
    }

    private const int ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(int access, bool inherit, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
