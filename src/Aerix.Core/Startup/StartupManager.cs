using System.Diagnostics;
using Aerix.Core.Backup;
using Aerix.Core.Common;
using Aerix.Core.Logging;
using Aerix.Core.Security;
using Microsoft.Win32;

namespace Aerix.Core.Startup;

/// <summary>Where a startup entry is registered.</summary>
public enum StartupSource
{
    /// <summary>HKCU\Software\Microsoft\Windows\CurrentVersion\Run (this user).</summary>
    UserRun,
    /// <summary>HKLM\...\Run (all users, 64-bit view). Needs administrator rights to change.</summary>
    MachineRun,
    /// <summary>HKLM\...\Run in the 32-bit registry view. Needs administrator rights to change.</summary>
    MachineRun32,
    /// <summary>The user's Startup folder.</summary>
    UserFolder,
    /// <summary>The all-users Startup folder. Needs administrator rights to change.</summary>
    CommonFolder,
}

/// <summary>One app that starts with Windows.</summary>
public sealed record StartupItem(
    string Id,
    string Name,
    string Command,
    string? ExePath,
    StartupSource Source,
    bool IsEnabled,
    bool DisabledInTaskManager,
    bool IsProtected,
    string? Hint)
{
    public bool RequiresAdmin => Source is StartupSource.MachineRun or StartupSource.MachineRun32 or StartupSource.CommonFolder;
    public bool FileExists => ExePath == null || File.Exists(ExePath);
    public string? ProcessName => ExePath == null ? null : Path.GetFileNameWithoutExtension(ExePath);

    public string SourceText => Source switch
    {
        StartupSource.UserRun => "Registry · this user",
        StartupSource.MachineRun or StartupSource.MachineRun32 => "Registry · all users",
        StartupSource.UserFolder => "Startup folder · this user",
        _ => "Startup folder · all users",
    };
}

/// <summary>An entry AERIX turned off, with everything needed to put it back exactly as it was.</summary>
public sealed class DisabledStartupEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public StartupSource Source { get; set; }
    /// <summary>Registry: the value data. Folder: the original file path.</summary>
    public string Data { get; set; } = "";
    public RegistryValueKind Kind { get; set; } = RegistryValueKind.String;
    /// <summary>Folder entries: where AERIX parked the shortcut.</summary>
    public string? ParkedPath { get; set; }
    public DateTime DisabledAt { get; set; }
}

/// <summary>
/// Lists and turns off/on the apps that start with Windows, using only the documented startup
/// locations: the Run registry keys and the Startup folders.
/// <see href="https://learn.microsoft.com/windows/win32/setupapi/run-and-runonce-registry-keys"/>
///
/// Turning an entry off removes it from that location after saving its exact value (or moving
/// the shortcut) into AERIX's data folder; turning it on writes it back. Windows Security and
/// other security software entries are never offered for turning off.
/// Task Manager's own on/off state is read only to show it; AERIX never writes it.
/// </summary>
public sealed class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedRun = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedRun32 = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";
    private const string ApprovedFolder = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    private readonly string _statePath;
    private readonly string _parkFolder;
    private readonly BackupStore? _history;

    public StartupManager(BackupStore? history = null, string? dataDirectory = null)
    {
        var dir = dataDirectory ?? AppPaths.DataDirectory;
        _statePath = Path.Combine(dir, "startup-disabled.json");
        _parkFolder = Path.Combine(dir, "DisabledStartup");
        _history = history;
    }

    /// <summary>Names that belong to security software: never offered for turning off.</summary>
    private static readonly string[] ProtectedMarkers =
    {
        "SecurityHealth", "Windows Defender", "MsMpEng", "Windows Security",
        "avast", "avg", "bitdefender", "kaspersky", "eset", "egui", "norton", "mcafee", "malwarebytes", "sophos", "trend micro",
    };

    /// <summary>Anti-cheat components games refuse to start without (e.g. Riot Vanguard for VALORANT).</summary>
    private static readonly string[] AntiCheatMarkers = { "vanguard", "vgtray", "faceit", "easyanticheat", "battleye" };

    /// <summary>Launchers and helpers that are generally fine to start yourself when you need them.</summary>
    private static readonly (string Marker, string Hint)[] KnownOptional =
    {
        ("steam", "Game launcher. Opens when you start it yourself."),
        ("epicgameslauncher", "Game launcher. Opens when you start it yourself."),
        ("battle.net", "Game launcher. Opens when you start it yourself."),
        ("riotclient", "Game launcher. Opens when you start it yourself."),
        ("eadesktop", "Game launcher. Opens when you start it yourself."),
        ("ubisoftconnect", "Game launcher. Opens when you start it yourself."),
        ("discord", "Chat app. You won't get messages until you open it."),
        ("spotify", "Music app. Opens when you start it yourself."),
        ("teams", "Chat app. You won't get messages until you open it."),
        ("skype", "Chat app. You won't get calls until you open it."),
        ("msedge", "Edge \"startup boost\" pre-loads the browser in the background."),
        ("onedrive", "Files stop syncing until you open OneDrive."),
        ("dropbox", "Files stop syncing until you open Dropbox."),
        ("googledrive", "Files stop syncing until you open Google Drive."),
        ("adobe", "Adobe updater/helper. The Adobe apps still work without it."),
        ("ccleaner", "Cleaner helper running in the background."),
        ("opera", "Browser pre-loading in the background."),
    };

    // ------------------------------------------------------------------ listing

    public IReadOnlyList<StartupItem> GetItems()
    {
        var items = new List<StartupItem>();
        ReadRun(items, Registry.CurrentUser, RegistryView.Default, StartupSource.UserRun, ApprovedRun);
        ReadRun(items, Registry.LocalMachine, RegistryView.Registry64, StartupSource.MachineRun, ApprovedRun);
        ReadRun(items, Registry.LocalMachine, RegistryView.Registry32, StartupSource.MachineRun32, ApprovedRun32);
        ReadFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupSource.UserFolder);
        ReadFolder(items, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupSource.CommonFolder);

        foreach (var d in LoadState())
            items.Add(Describe(d.Id, d.Name, d.Data, d.Source, enabled: false, disabledInTaskManager: false));

        return items
            .GroupBy(i => i.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderBy(i => i.IsEnabled ? 0 : 1).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static void ReadRun(List<StartupItem> items, RegistryKey hive, RegistryView view, StartupSource source, string approvedPath)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive == Registry.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey(RunKey);
            if (key == null) return;
            using var approved = hive.OpenSubKey(approvedPath);
            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrEmpty(name)) continue;
                var data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? "";
                items.Add(Describe(MakeId(source, name), name, data, source, true, IsOffInTaskManager(approved, name)));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            Log.Warning($"Could not read startup entries from {source}.", ex);
        }
    }

    private static void ReadFolder(List<StartupItem> items, string folder, StartupSource source)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        var hive = source == StartupSource.UserFolder ? Registry.CurrentUser : Registry.LocalMachine;
        using var approved = hive.OpenSubKey(ApprovedFolder);
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            items.Add(Describe(MakeId(source, fileName), Path.GetFileNameWithoutExtension(file), file, source, true,
                IsOffInTaskManager(approved, fileName)));
        }
    }

    /// <summary>Task Manager's switch (read-only): first byte 3 means it was turned off there.</summary>
    private static bool IsOffInTaskManager(RegistryKey? approved, string name)
    {
        try
        {
            return approved?.GetValue(name) is byte[] { Length: > 0 } b && (b[0] & 1) == 1;
        }
        catch
        {
            return false;
        }
    }

    private static string MakeId(StartupSource source, string name) => $"{source}:{name}";

    private static StartupItem Describe(string id, string name, string command, StartupSource source, bool enabled, bool disabledInTaskManager)
    {
        var exe = source is StartupSource.UserFolder or StartupSource.CommonFolder
            ? (Path.GetExtension(command).Equals(".exe", StringComparison.OrdinalIgnoreCase) ? command : null)
            : ExtractExePath(command);
        var haystack = (name + " " + command).ToLowerInvariant();
        var isSecurity = ProtectedMarkers.Any(m => haystack.Contains(m.ToLowerInvariant()));
        var antiCheat = AntiCheatMarkers.Any(m => haystack.Contains(m));
        var isProtected = isSecurity || antiCheat;
        var hint = isSecurity ? "Security software. AERIX doesn't turn this off."
            : antiCheat ? "Game anti-cheat. Your games won't start without it, so AERIX doesn't turn this off."
            : KnownOptional.FirstOrDefault(k => haystack.Contains(k.Marker)).Hint;
        return new StartupItem(id, name, command, exe, source, enabled, disabledInTaskManager, isProtected, hint);
    }

    /// <summary>Pulls the program path out of a Run command line ("C:\x\a.exe" -min → C:\x\a.exe).</summary>
    public static string? ExtractExePath(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        string candidate;
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            candidate = end > 1 ? c[1..end] : c.Trim('"');
        }
        else
        {
            var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            candidate = exe > 0 ? c[..(exe + 4)] : c.Split(' ')[0];
        }
        return candidate.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? candidate : null;
    }

    // ------------------------------------------------------------------ turning off / on

    public bool CanModify(StartupItem item, out string reason)
    {
        if (item.IsProtected) { reason = item.Hint ?? "AERIX doesn't turn this off."; return false; }
        if (item.RequiresAdmin && !AdminHelper.IsElevated) { reason = "Needs administrator rights (all users)."; return false; }
        if (item.DisabledInTaskManager) { reason = "Already turned off in Task Manager. Change it there."; return false; }
        reason = "";
        return true;
    }

    /// <summary>Removes the entry after saving it; throws with a friendly message on failure.</summary>
    public void Disable(StartupItem item)
    {
        if (!CanModify(item, out var why)) throw new InvalidOperationException(why);
        var state = LoadState();
        var entry = new DisabledStartupEntry { Id = item.Id, Name = item.Name, Source = item.Source, DisabledAt = DateTime.Now };

        if (item.Source is StartupSource.UserFolder or StartupSource.CommonFolder)
        {
            Directory.CreateDirectory(_parkFolder);
            var parked = Path.Combine(_parkFolder, $"{Guid.NewGuid():N}_{Path.GetFileName(item.Command)}");
            entry.Data = item.Command;
            entry.ParkedPath = parked;
            // Save first, then move: if the move fails, nothing is lost.
            state.Add(entry);
            SaveState(state);
            try { File.Move(item.Command, parked); }
            catch { state.Remove(entry); SaveState(state); throw; }
        }
        else
        {
            using var key = OpenRunKey(item.Source, writable: true)
                            ?? throw new InvalidOperationException("The startup registry key could not be opened.");
            var name = NameOf(item);
            entry.Data = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString()
                         ?? throw new InvalidOperationException("This entry no longer exists.");
            entry.Kind = key.GetValueKind(name);
            state.Add(entry);
            SaveState(state); // backup is on disk before anything is removed
            key.DeleteValue(name);
        }

        Record(item.Name, HistoryAction.Applied, "On", "Off", "Turned off at startup.");
        Log.Info($"Startup entry turned off: {item.Id}");
    }

    /// <summary>Puts an entry AERIX turned off back exactly where it was.</summary>
    public void Enable(StartupItem item)
    {
        var state = LoadState();
        var entry = state.FirstOrDefault(e => e.Id.Equals(item.Id, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("AERIX has no saved copy of this entry.");
        if (item.RequiresAdmin && !AdminHelper.IsElevated)
            throw new InvalidOperationException("Needs administrator rights (all users).");

        if (entry.Source is StartupSource.UserFolder or StartupSource.CommonFolder)
        {
            if (entry.ParkedPath == null || !File.Exists(entry.ParkedPath))
                throw new InvalidOperationException("The saved shortcut is missing.");
            if (File.Exists(entry.Data))
                throw new InvalidOperationException("A file with the same name is already in the Startup folder.");
            File.Move(entry.ParkedPath, entry.Data);
        }
        else
        {
            using var key = OpenRunKey(entry.Source, writable: true)
                            ?? throw new InvalidOperationException("The startup registry key could not be opened.");
            key.SetValue(NameOf(item), entry.Data, entry.Kind);
        }

        state.Remove(entry);
        SaveState(state);
        Record(item.Name, HistoryAction.Restored, "Off", "On", "Turned back on at startup.");
        Log.Info($"Startup entry turned back on: {item.Id}");
    }

    private static string NameOf(StartupItem item) => item.Id[(item.Id.IndexOf(':') + 1)..];

    private static RegistryKey? OpenRunKey(StartupSource source, bool writable) => source switch
    {
        StartupSource.UserRun => Registry.CurrentUser.OpenSubKey(RunKey, writable),
        StartupSource.MachineRun => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(RunKey, writable),
        StartupSource.MachineRun32 => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32).OpenSubKey(RunKey, writable),
        _ => null
    };

    private void Record(string name, HistoryAction action, string from, string to, string message)
    {
        try
        {
            _history?.AddHistory(new HistoryEntry
            {
                Timestamp = DateTime.Now, TweakId = "startup", TweakName = $"Startup: {name}",
                Action = action, From = from, To = to, Message = message
            });
        }
        catch (Exception ex)
        {
            Log.Warning("Could not record startup change in history.", ex);
        }
    }

    private List<DisabledStartupEntry> LoadState() => JsonFile.ReadOrDefault<List<DisabledStartupEntry>>(_statePath);
    private void SaveState(List<DisabledStartupEntry> state) => JsonFile.Write(_statePath, state);

    // ------------------------------------------------------------------ usage

    /// <summary>Memory the app's processes use right now (0 when it isn't running).</summary>
    public static ulong CurrentMemory(StartupItem item)
    {
        if (item.ProcessName is not { Length: > 0 } name) return 0;
        ulong total = 0;
        foreach (var p in Process.GetProcessesByName(name))
        {
            try { total += (ulong)p.WorkingSet64; }
            catch { /* exited */ }
            finally { p.Dispose(); }
        }
        return total;
    }
}
