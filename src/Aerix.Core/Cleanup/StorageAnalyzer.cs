using System.Text.RegularExpressions;
using Aerix.Core.Logging;
using Microsoft.Win32;

namespace Aerix.Core.Cleanup;

public enum StorageKind { Personal, Games, Apps }

/// <summary>A known folder and how much space it takes. AERIX only measures; it never deletes from these.</summary>
public sealed record StorageFolder(string Name, string Path, StorageKind Kind, long Bytes);

public sealed record StorageReport(
    string Drive,
    long DriveUsedBytes,
    long DriveTotalBytes,
    IReadOnlyList<StorageFolder> Folders,
    long OtherBytes);

/// <summary>
/// Read-only storage breakdown: sizes of personal folders, game libraries and app data. Folders that can't be
/// read are skipped, links/junctions are not followed and cloud-only files (OneDrive placeholders) are not
/// counted, so the numbers reflect real space used on disk.
/// </summary>
public static class StorageAnalyzer
{
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    private static readonly EnumerationOptions Options = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false,
    };

    /// <summary>The folders to measure, before sizes are known. Missing folders are left out.</summary>
    public static IReadOnlyList<(string Name, string Path, StorageKind Kind)> KnownFolders()
    {
        var list = new List<(string, string, StorageKind)>();
        void Add(string name, string? path, StorageKind kind)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try { path = System.IO.Path.GetFullPath(path).TrimEnd('\\'); } catch { return; }
            if (!Directory.Exists(path)) return;
            if (list.Any(i => string.Equals(i.Item2, path, StringComparison.OrdinalIgnoreCase))) return;
            list.Add((name, path, kind));
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add("Downloads", DownloadsFolder() ?? System.IO.Path.Combine(profile, "Downloads"), StorageKind.Personal);
        Add("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), StorageKind.Personal);
        Add("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), StorageKind.Personal);
        Add("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), StorageKind.Personal);
        Add("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), StorageKind.Personal);
        Add("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), StorageKind.Personal);

        foreach (var lib in SteamLibraries())
            Add(list.Any(i => i.Item1.StartsWith("Steam")) ? $"Steam ({System.IO.Path.GetPathRoot(lib)?.TrimEnd('\\')})" : "Steam games", lib, StorageKind.Games);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        Add("Epic Games", System.IO.Path.Combine(programFiles, "Epic Games"), StorageKind.Games);
        Add("Riot Games", System.IO.Path.Combine(System.IO.Path.GetPathRoot(programFiles) ?? @"C:\", "Riot Games"), StorageKind.Games);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Add("Roblox", System.IO.Path.Combine(local, "Roblox"), StorageKind.Games);
        Add("Xbox app games", System.IO.Path.Combine(System.IO.Path.GetPathRoot(programFiles) ?? @"C:\", "XboxGames"), StorageKind.Games);

        Add("App data (local)", local, StorageKind.Apps);
        Add("App data (roaming)", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), StorageKind.Apps);
        return list;
    }

    /// <summary>Measures every known folder. Sizes of folders nested in another measured folder are not counted twice.</summary>
    public static StorageReport Analyze(IProgress<string>? progress = null)
    {
        var systemDrive = System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var folders = KnownFolders();
        var sizes = new long[folders.Count];
        for (var i = 0; i < folders.Count; i++)
        {
            progress?.Report($"Measuring {folders[i].Name}…");
            sizes[i] = FolderSize(folders[i].Path);
        }

        var result = ExcludeNested(folders.Select((f, i) => new StorageFolder(f.Name, f.Path, f.Kind, sizes[i])).ToList());

        long used = 0, total = 0;
        try
        {
            var drive = new DriveInfo(systemDrive);
            total = drive.TotalSize;
            used = drive.TotalSize - drive.TotalFreeSpace;
        }
        catch (Exception ex)
        {
            Log.Warning("Could not read the system drive size.", ex);
        }

        var onSystem = result.Where(f => f.Path.StartsWith(systemDrive, StringComparison.OrdinalIgnoreCase)).Sum(f => f.Bytes);
        return new StorageReport(systemDrive.TrimEnd('\\'), used, total,
            result.OrderByDescending(f => f.Bytes).ToList(), Math.Max(0, used - onSystem));
    }

    /// <summary>Subtracts each folder's size from any measured folder it sits inside, so totals add up.</summary>
    public static List<StorageFolder> ExcludeNested(IReadOnlyList<StorageFolder> folders)
    {
        return folders.Select(f =>
        {
            var nested = folders.Where(o => !ReferenceEquals(o, f) && IsInside(o.Path, f.Path)).Sum(o => o.Bytes);
            return f with { Bytes = Math.Max(0, f.Bytes - nested) };
        }).ToList();
    }

    public static bool IsInside(string child, string parent)
    {
        var c = child.TrimEnd('\\') + "\\";
        var p = parent.TrimEnd('\\') + "\\";
        return c.Length > p.Length && c.StartsWith(p, StringComparison.OrdinalIgnoreCase);
    }

    public static long FolderSize(string path)
    {
        long total = 0;
        try
        {
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", Options))
            {
                try
                {
                    var attrs = file.Attributes;
                    if ((attrs & (FileAttributes.Offline | RecallOnDataAccess)) != 0) continue; // cloud-only
                    total += file.Length;
                }
                catch
                {
                    // File vanished or can't be read: skip it.
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not measure {path}: {ex.Message}");
        }
        return total;
    }

    private static string? DownloadsFolder()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders");
            var value = key?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") as string;
            return value == null ? null : Environment.ExpandEnvironmentVariables(value);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Steam's "steamapps\common" folder in every library listed in libraryfolders.vdf.</summary>
    public static IReadOnlyList<string> SteamLibraries()
    {
        var result = new List<string>();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var steam = key?.GetValue("SteamPath") as string;
            if (string.IsNullOrWhiteSpace(steam)) return result;
            steam = steam.Replace('/', '\\');
            var roots = new List<string> { steam };
            var vdf = System.IO.Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf)) roots.AddRange(ParseLibraryFolders(File.ReadAllText(vdf)));
            foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var common = System.IO.Path.Combine(root, "steamapps", "common");
                if (Directory.Exists(common) && !result.Contains(common, StringComparer.OrdinalIgnoreCase)) result.Add(common);
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"Could not read Steam libraries: {ex.Message}");
        }
        return result;
    }

    /// <summary>Reads the "path" entries from Steam's libraryfolders.vdf.</summary>
    public static IReadOnlyList<string> ParseLibraryFolders(string vdf) =>
        Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value.Replace(@"\\", @"\"))
            .ToList();
}
