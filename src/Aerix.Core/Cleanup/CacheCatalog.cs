namespace Aerix.Core.Cleanup;

/// <summary>A cache Windows or a driver rebuilds by itself, so clearing it never loses user data.</summary>
public sealed record CacheCategory(string Id, string Title, string Description, TempCleaner Cleaner);

/// <summary>
/// Caches that are safe to clear: all live in the user's own AppData, contain no personal files and
/// are recreated automatically. Files in use are skipped (the shared TempCleaner rules apply).
/// Only categories whose folders exist on this PC are listed.
/// </summary>
public static class CacheCatalog
{
    public static IReadOnlyList<CacheCategory> Detect()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var localLow = Path.Combine(Path.GetDirectoryName(local) ?? local, "LocalLow");
        string L(params string[] parts) => Path.Combine(new[] { local }.Concat(parts).ToArray());

        var list = new List<CacheCategory>
        {
            new("dx-shader", "DirectX shader cache",
                "Compiled shaders Windows keeps for games. Clearing it can fix graphics glitches after a driver update; " +
                "games rebuild it, so the first launch afterwards may load or stutter a little more.",
                new TempCleaner(new[] { L("D3DSCache") }, minimumAge: TimeSpan.Zero)),

            new("nvidia-shader", "NVIDIA shader cache",
                "The NVIDIA driver's own shader cache. Same trade-off as the DirectX cache: rebuilt automatically, " +
                "with a little extra loading the first time each game starts.",
                new TempCleaner(new[]
                {
                    L("NVIDIA", "DXCache"), L("NVIDIA", "GLCache"),
                    Path.Combine(localLow, "NVIDIA", "PerDriverVersion", "DXCache"),
                    Path.Combine(localLow, "NVIDIA", "PerDriverVersion", "GLCache"),
                }, minimumAge: TimeSpan.Zero)),

            new("amd-shader", "AMD shader cache",
                "The AMD driver's shader caches. Rebuilt automatically, with a little extra loading the first time each game starts.",
                new TempCleaner(new[] { L("AMD", "DxCache"), L("AMD", "DxcCache"), L("AMD", "GLCache"), L("AMD", "VkCache") },
                    minimumAge: TimeSpan.Zero)),

            new("thumbnails", "Thumbnail cache",
                "Picture and video previews File Explorer has saved. Explorer recreates them when you open a folder. " +
                "Files Explorer is using right now are skipped.",
                new TempCleaner(new[] { L("Microsoft", "Windows", "Explorer") }, "thumbcache_*.db", TimeSpan.Zero)),

            new("error-reports", "Error reports",
                "Crash reports Windows has already sent or queued. Only useful for troubleshooting a crash right now.",
                new TempCleaner(new[] { L("Microsoft", "Windows", "WER", "ReportArchive"), L("Microsoft", "Windows", "WER", "ReportQueue") })),
        };

        return list.Where(c => c.Cleaner.Locations.Count > 0).ToList();
    }
}
