using Aerix.Core.Backup;
using Aerix.Core.Cleanup;
using Aerix.Core.Startup;
using Microsoft.Win32;
using Xunit;

namespace Aerix.Tests;

public sealed class StartupAndCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "AerixTests", Guid.NewGuid().ToString("N"));

    public StartupAndCacheTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { /* ignore */ }
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\App\\app.exe\" --minimized", "C:\\Program Files\\App\\app.exe")]
    [InlineData("C:\\Tools\\tool.exe -silent", "C:\\Tools\\tool.exe")]
    [InlineData("C:\\Program Files\\Some App\\run.EXE", "C:\\Program Files\\Some App\\run.EXE")]
    [InlineData("rundll32.exe shell32.dll,Control_RunDLL", "rundll32.exe")]
    [InlineData("\"C:\\x\\script.cmd\"", null)]
    [InlineData("", null)]
    public void ExtractExePath_HandlesCommonForms(string command, string? expected) =>
        Assert.Equal(expected, StartupManager.ExtractExePath(command));

    /// <summary>
    /// Real round trip on a throw-away HKCU Run value (points at a file that doesn't exist, so it never runs):
    /// turning off removes it and saves it; turning on restores the identical value.
    /// </summary>
    [Fact]
    public void DisableThenEnable_RestoresExactRunValue()
    {
        var name = "AerixTest_" + Guid.NewGuid().ToString("N")[..8];
        const string command = "\"C:\\AerixTest\\does-not-exist.exe\" --flag";
        using var run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run")!;
        run.SetValue(name, command, RegistryValueKind.String);
        try
        {
            var store = new BackupStore(Path.Combine(_dir, "backups.json"));
            var manager = new StartupManager(store, _dir);

            var item = manager.GetItems().Single(i => i.Name == name);
            Assert.True(item.IsEnabled);
            Assert.Equal(StartupSource.UserRun, item.Source);

            manager.Disable(item);
            Assert.Null(run.GetValue(name));
            var off = manager.GetItems().Single(i => i.Name == name);
            Assert.False(off.IsEnabled);

            manager.Enable(off);
            Assert.Equal(command, run.GetValue(name));
            Assert.True(manager.GetItems().Single(i => i.Name == name).IsEnabled);
            Assert.Equal(2, store.History.Count);
        }
        finally
        {
            run.DeleteValue(name, throwOnMissingValue: false);
        }
    }

    [Fact]
    public void SecuritySoftware_IsNeverOfferedForTurningOff()
    {
        var manager = new StartupManager(null, _dir);
        var item = new StartupItem("UserRun:SecurityHealth", "SecurityHealth", "%windir%\\system32\\SecurityHealthSystray.exe",
            null, StartupSource.UserRun, true, false, IsProtected: true, null);
        Assert.False(manager.CanModify(item, out _));
        Assert.Throws<InvalidOperationException>(() => manager.Disable(item));
    }

    [Fact]
    public void PatternCleaner_OnlyTouchesMatchingTopLevelFiles()
    {
        File.WriteAllBytes(Path.Combine(_dir, "thumbcache_32.db"), new byte[10]);
        File.WriteAllBytes(Path.Combine(_dir, "iconcache_32.db"), new byte[10]);
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.WriteAllBytes(Path.Combine(_dir, "sub", "thumbcache_64.db"), new byte[10]);

        var cleaner = new TempCleaner(new[] { _dir }, "thumbcache_*.db", TimeSpan.Zero);
        Assert.Equal(1, cleaner.Scan().FileCount);
        var result = cleaner.Clean();

        Assert.Equal(1, result.FilesDeleted);
        Assert.False(File.Exists(Path.Combine(_dir, "thumbcache_32.db")));
        Assert.True(File.Exists(Path.Combine(_dir, "iconcache_32.db")));
        Assert.True(File.Exists(Path.Combine(_dir, "sub", "thumbcache_64.db")));
    }

    [Fact]
    public void CacheCatalog_OnlyPointsInsideLocalAppData()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = Path.GetDirectoryName(local)!; // AppData (Local + LocalLow)
        foreach (var c in CacheCatalog.Detect())
        foreach (var loc in c.Cleaner.Locations)
            Assert.StartsWith(root, loc, StringComparison.OrdinalIgnoreCase);
    }
}
