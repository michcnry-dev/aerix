using Aerix.Core.Logging;
using Aerix.Core.Security;

namespace Aerix.Core.Cleanup;

/// <summary>What a scan found.</summary>
public sealed record TempScanResult(long Bytes, int FileCount, IReadOnlyList<string> Locations);

/// <summary>What a clean removed.</summary>
public sealed record TempCleanResult(long BytesFreed, int FilesDeleted, int FilesSkipped);

/// <summary>
/// Removes temporary files only. Rules that keep this safe:
/// <list type="bullet">
/// <item>Only the user's %TEMP% folder, plus C:\Windows\Temp when running as administrator.</item>
/// <item>Only files not modified for at least 24 hours (avoids installers and apps still using them).</item>
/// <item>Files that are in use or protected are skipped, never forced.</item>
/// <item>Junctions and symbolic links are never followed, so nothing outside the temp folders can be reached.</item>
/// </list>
/// Deleted temp files are not personal data and are not recoverable; Windows and apps recreate what they need.
/// </summary>
public sealed class TempCleaner
{
    private readonly TimeSpan MinimumAge = TimeSpan.FromHours(24);
    private readonly IReadOnlyList<string>? _fixedLocations;
    private readonly string? _pattern;

    public TempCleaner() { }

    /// <summary>
    /// Cleans only <paramref name="locations"/>. With <paramref name="topLevelPattern"/> (e.g. "thumbcache_*.db")
    /// only matching files directly in those folders are touched, nothing in sub-folders.
    /// </summary>
    public TempCleaner(IEnumerable<string> locations, string? topLevelPattern = null, TimeSpan? minimumAge = null)
    {
        _fixedLocations = locations.ToList();
        _pattern = topLevelPattern;
        if (minimumAge is { } age) MinimumAge = age;
    }

    public IReadOnlyList<string> Locations
    {
        get
        {
            if (_fixedLocations != null) return _fixedLocations.Where(Directory.Exists).ToList();
            var list = new List<string> { Path.GetTempPath() };
            if (AdminHelper.IsElevated)
                list.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"));
            return list.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public TempScanResult Scan()
    {
        long bytes = 0;
        var count = 0;
        foreach (var file in EnumerateCandidates())
        {
            bytes += file.Length;
            count++;
        }
        return new TempScanResult(bytes, count, Locations);
    }

    public TempCleanResult Clean()
    {
        long freed = 0;
        int deleted = 0, skipped = 0;

        foreach (var file in EnumerateCandidates())
        {
            try
            {
                var length = file.Length;
                if (file.IsReadOnly) { skipped++; continue; }
                file.Delete();
                freed += length;
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped++; // in use or protected – leave it alone
            }
        }

        // Remove sub-folders that are now empty and old.
        if (_pattern == null)
            foreach (var root in Locations)
                RemoveEmptyDirectories(new DirectoryInfo(root), isRoot: true, MinimumAge);

        Log.Info($"Temp cleanup: {deleted} files deleted ({freed} bytes), {skipped} skipped.");
        return new TempCleanResult(freed, deleted, skipped);
    }

    private IEnumerable<FileInfo> EnumerateCandidates()
    {
        var cutoff = DateTime.Now - MinimumAge;
        foreach (var root in Locations)
        {
            if (_pattern != null)
            {
                FileInfo[] files;
                try { files = new DirectoryInfo(root).GetFiles(_pattern, SearchOption.TopDirectoryOnly); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                foreach (var f in files)
                    if (!f.Attributes.HasFlag(FileAttributes.ReparsePoint) && f.LastWriteTime < cutoff) yield return f;
                continue;
            }

            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(root));
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                FileSystemInfo[] entries;
                try { entries = dir.GetFileSystemInfos(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

                foreach (var entry in entries)
                {
                    // Never follow junctions / symlinks.
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;

                    if (entry is DirectoryInfo sub) stack.Push(sub);
                    else if (entry is FileInfo f && f.LastWriteTime < cutoff && f.LastAccessTime < cutoff) yield return f;
                }
            }
        }
    }

    private static bool RemoveEmptyDirectories(DirectoryInfo dir, bool isRoot, TimeSpan minimumAge)
    {
        try
        {
            var empty = true;
            foreach (var entry in dir.GetFileSystemInfos())
            {
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) { empty = false; continue; }
                if (entry is DirectoryInfo sub) { if (!RemoveEmptyDirectories(sub, false, minimumAge)) empty = false; }
                else empty = false;
            }

            if (!isRoot && empty && dir.LastWriteTime < DateTime.Now - minimumAge)
            {
                dir.Delete();
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }
}
