using System.Runtime.InteropServices;
using Aerix.Core.Backup;
using Aerix.Core.Common;
using Aerix.Core.Logging;

namespace Aerix.Core.Startup;

/// <summary>One scheduled task installed by an app (not by Windows itself).</summary>
public sealed record ScheduledTaskItem(
    string Path,
    string Name,
    string Folder,
    bool IsEnabled,
    bool IsRunning,
    string When,
    string? Program,
    string? Author,
    DateTime? LastRun,
    DateTime? NextRun,
    string? ProtectedReason,
    bool DisabledByAerix)
{
    public bool CanChange => ProtectedReason == null;
}

public sealed record ScheduledTaskList(IReadOnlyList<ScheduledTaskItem> Tasks, int WindowsTaskCount);

/// <summary>A task AERIX turned off, so it can be listed and turned back on.</summary>
public sealed class DisabledTaskEntry
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime DisabledAt { get; set; }
}

/// <summary>
/// Lists the scheduled tasks apps have installed and lets the user turn them off or on, through
/// the documented Task Scheduler API (Schedule.Service, IRegisteredTask.Enabled).
/// <see href="https://learn.microsoft.com/windows/win32/taskschd/registeredtask-enabled"/>
///
/// Windows' own tasks (everything under \Microsoft\) are never shown or changed. Updaters,
/// security software and anti-cheat tasks are shown but can't be turned off. Turning a task off
/// only disables it: nothing is deleted, and the change is recorded so it can be undone.
/// </summary>
public sealed class ScheduledTaskManager
{
    private readonly string _statePath;
    private readonly BackupStore? _history;

    public ScheduledTaskManager(BackupStore? history = null, string? dataDirectory = null)
    {
        _statePath = System.IO.Path.Combine(dataDirectory ?? AppPaths.DataDirectory, "tasks-disabled.json");
        _history = history;
    }

    private static readonly string[] SecurityMarkers =
    {
        "defender", "security", "avast", "avg", "bitdefender", "kaspersky", "eset", "norton", "mcafee", "malwarebytes", "sophos",
    };

    private static readonly string[] AntiCheatMarkers = { "vanguard", "riot vanguard", "easyanticheat", "battleye", "faceit" };

    public ScheduledTaskList GetTasks()
    {
        var disabledByUs = LoadState().Select(e => e.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tasks = new List<ScheduledTaskItem>();
        var windowsCount = 0;

        dynamic service = CreateService();
        try
        {
            service.Connect();
            Walk(service.GetFolder("\\"), tasks, ref windowsCount, disabledByUs);
        }
        finally
        {
            Marshal.FinalReleaseComObject(service);
        }

        return new ScheduledTaskList(
            tasks.OrderBy(t => t.IsEnabled ? 0 : 1).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList(),
            windowsCount);
    }

    private static void Walk(dynamic folder, List<ScheduledTaskItem> tasks, ref int windowsCount, HashSet<string> disabledByUs)
    {
        string folderPath = folder.Path;
        // \SoftLanding holds Windows tips tasks that Windows stores outside \Microsoft.
        var isWindows = folderPath.StartsWith("\\Microsoft", StringComparison.OrdinalIgnoreCase)
                        || folderPath.StartsWith("\\SoftLanding", StringComparison.OrdinalIgnoreCase);

        foreach (dynamic task in folder.GetTasks(1)) // 1 = TASK_ENUM_HIDDEN: include hidden tasks
        {
            if (isWindows)
            {
                windowsCount++;
                continue;
            }
            try
            {
                var item = Read(task, folderPath, disabledByUs);
                // Tasks without a program run a Windows component (COM handler); leave those to Windows.
                if (item.Program == null) windowsCount++;
                else tasks.Add(item);
            }
            catch (Exception ex)
            {
                Log.Debug($"Skipped unreadable task in {folderPath}: {ex.Message}");
            }
        }

        foreach (dynamic sub in folder.GetFolders(0))
            Walk(sub, tasks, ref windowsCount, disabledByUs);
    }

    private static ScheduledTaskItem Read(dynamic task, string folder, HashSet<string> disabledByUs)
    {
        string path = task.Path;
        string name = task.Name;
        bool enabled = task.Enabled;
        int state = task.State; // 4 = running
        dynamic def = task.Definition;

        string? program = null;
        foreach (dynamic action in def.Actions)
        {
            if ((int)action.Type == 0) // TASK_ACTION_EXEC
            {
                program = Environment.ExpandEnvironmentVariables(((string)action.Path ?? "").Trim('"'));
                break;
            }
        }

        var when = new List<string>();
        foreach (dynamic trigger in def.Triggers)
        {
            var text = TriggerText((int)trigger.Type);
            if (!when.Contains(text)) when.Add(text);
        }

        string? author = null;
        try { author = def.RegistrationInfo.Author; } catch { /* optional */ }

        var item = new ScheduledTaskItem(
            Path: path,
            Name: name,
            Folder: folder,
            IsEnabled: enabled,
            IsRunning: state == 4,
            When: when.Count == 0 ? "Only when started by an app" : string.Join(" · ", when),
            Program: string.IsNullOrWhiteSpace(program) ? null : program,
            Author: string.IsNullOrWhiteSpace(author) ? null : author,
            LastRun: ValidDate(task.LastRunTime),
            NextRun: ValidDate(task.NextRunTime),
            ProtectedReason: null,
            DisabledByAerix: disabledByUs.Contains(path));
        return item with { ProtectedReason = ProtectionReason(item) };
    }

    /// <summary>Why AERIX leaves a task alone, or null when it may be turned off.</summary>
    public static string? ProtectionReason(ScheduledTaskItem t)
    {
        var text = $"{t.Name} {t.Folder} {t.Program} {t.Author}".ToLowerInvariant();
        if (SecurityMarkers.Any(text.Contains)) return "Security software. AERIX leaves it on.";
        if (AntiCheatMarkers.Any(text.Contains)) return "Game anti-cheat. Games need it.";
        if (text.Contains("update") || text.Contains("upgrade"))
            return "Keeps the app up to date with security fixes. AERIX leaves updaters on.";
        return null;
    }

    public static string TriggerText(int type) => type switch
    {
        0 => "On a system event",
        1 => "At a set time",
        2 => "Every day",
        3 => "Every week",
        4 or 5 => "Every month",
        6 => "When the PC is idle",
        7 => "When installed",
        8 => "When Windows starts",
        9 => "When you sign in",
        11 => "When you lock or unlock",
        _ => "On a trigger",
    };

    private static DateTime? ValidDate(object value) =>
        value is DateTime d && d.Year > 2000 ? d : null;

    // ------------------------------------------------------------------ changing

    public void Disable(ScheduledTaskItem item)
    {
        if (!item.CanChange) throw new InvalidOperationException(item.ProtectedReason);
        var state = LoadState();
        if (state.All(e => !e.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase)))
            state.Add(new DisabledTaskEntry { Path = item.Path, Name = item.Name, DisabledAt = DateTime.Now });
        SaveState(state); // recorded before the task is touched

        try
        {
            SetEnabled(item.Path, false);
        }
        catch
        {
            state.RemoveAll(e => e.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase));
            SaveState(state);
            throw;
        }
        Record(item.Name, HistoryAction.Applied, "On", "Off", "Scheduled task turned off.");
    }

    public void Enable(ScheduledTaskItem item)
    {
        SetEnabled(item.Path, true);
        var state = LoadState();
        state.RemoveAll(e => e.Path.Equals(item.Path, StringComparison.OrdinalIgnoreCase));
        SaveState(state);
        Record(item.Name, HistoryAction.Restored, "Off", "On", "Scheduled task turned back on.");
    }

    /// <summary>Tasks AERIX turned off that still exist, for "Restore everything".</summary>
    public IReadOnlyList<ScheduledTaskItem> DisabledByAerix()
    {
        if (LoadState().Count == 0) return Array.Empty<ScheduledTaskItem>();
        return GetTasks().Tasks.Where(t => t.DisabledByAerix && !t.IsEnabled).ToList();
    }

    private static void SetEnabled(string path, bool enabled)
    {
        if (path.StartsWith("\\Microsoft", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("AERIX doesn't change Windows' own tasks.");

        dynamic service = CreateService();
        try
        {
            service.Connect();
            var slash = path.LastIndexOf('\\');
            var folderPath = slash <= 0 ? "\\" : path[..slash];
            dynamic task = service.GetFolder(folderPath).GetTask(path[(slash + 1)..]);
            try
            {
                task.Enabled = enabled;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException || (ex is COMException c && c.HResult == unchecked((int)0x80070005)))
            {
                throw new UnauthorizedAccessException("This task belongs to all users. Restart AERIX as administrator to change it.", ex);
            }
            if ((bool)task.Enabled != enabled) throw new InvalidOperationException("Windows did not apply the change.");
            Log.Info($"Scheduled task {path} {(enabled ? "enabled" : "disabled")}.");
        }
        finally
        {
            Marshal.FinalReleaseComObject(service);
        }
    }

    private static dynamic CreateService()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("Task Scheduler is not available.");
        return Activator.CreateInstance(type) ?? throw new InvalidOperationException("Task Scheduler is not available.");
    }

    private void Record(string name, HistoryAction action, string from, string to, string message)
    {
        try
        {
            _history?.AddHistory(new HistoryEntry
            {
                Timestamp = DateTime.Now, TweakId = "task", TweakName = $"Scheduled task: {name}",
                Action = action, From = from, To = to, Message = message
            });
        }
        catch (Exception ex)
        {
            Log.Warning("Could not record task change in history.", ex);
        }
    }

    private List<DisabledTaskEntry> LoadState() => JsonFile.ReadOrDefault<List<DisabledTaskEntry>>(_statePath);
    private void SaveState(List<DisabledTaskEntry> state) => JsonFile.Write(_statePath, state);
}
