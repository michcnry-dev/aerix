using Aerix.Core.Cleanup;
using Aerix.Core.Games;
using Aerix.Core.Maintenance;
using Xunit;
using Xunit.Abstractions;

namespace Aerix.Tests;

public sealed class StorageAndBackupTests
{
    private readonly ITestOutputHelper _out;
    public StorageAndBackupTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void Nested_folders_are_not_counted_twice()
    {
        var folders = new List<StorageFolder>
        {
            new("App data (local)", @"C:\Users\A\AppData\Local", StorageKind.Apps, 10_000),
            new("Roblox", @"C:\Users\A\AppData\Local\Roblox", StorageKind.Games, 3_000),
            new("Downloads", @"C:\Users\A\Downloads", StorageKind.Personal, 500),
        };
        var result = StorageAnalyzer.ExcludeNested(folders);
        Assert.Equal(7_000, result.Single(f => f.Name == "App data (local)").Bytes);
        Assert.Equal(3_000, result.Single(f => f.Name == "Roblox").Bytes);
        Assert.Equal(500, result.Single(f => f.Name == "Downloads").Bytes);
    }

    [Theory]
    [InlineData(@"C:\A\B", @"C:\A", true)]
    [InlineData(@"C:\A", @"C:\A", false)]
    [InlineData(@"C:\AB", @"C:\A", false)]
    [InlineData(@"c:\a\b\", @"C:\A\", true)]
    public void IsInside_matches_whole_folder_names(string child, string parent, bool expected) =>
        Assert.Equal(expected, StorageAnalyzer.IsInside(child, parent));

    [Fact]
    public void Steam_library_paths_are_parsed()
    {
        const string vdf = "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t}\n" +
                           "\t\"1\"\n\t{\n\t\t\"path\"\t\t\"D:\\\\SteamLibrary\"\n\t}\n}";
        Assert.Equal(new[] { @"C:\Program Files (x86)\Steam", @"D:\SteamLibrary" }, StorageAnalyzer.ParseLibraryFolders(vdf));
    }

    [Fact]
    public void Storage_analysis_runs_on_this_pc()
    {
        var report = StorageAnalyzer.Analyze();
        foreach (var f in report.Folders) _out.WriteLine($"{f.Name,-22} {f.Bytes / 1e9,8:0.00} GB  {f.Path}");
        _out.WriteLine($"Other: {report.OtherBytes / 1e9:0.00} GB of {report.DriveUsedBytes / 1e9:0.00} GB used");
        Assert.All(report.Folders, f => Assert.True(f.Bytes >= 0));
    }

    [Fact]
    public void Uninstall_entries_are_filtered_like_settings()
    {
        Dictionary<string, object?> Entry(params (string, object?)[] values) => values.ToDictionary(v => v.Item1, v => v.Item2);

        var app = InstalledApps.FromValues(n => Entry(("DisplayName", "Game X"), ("EstimatedSize", 2048), ("InstallDate", "20250314"), ("Publisher", "Studio"))
            .GetValueOrDefault(n));
        Assert.NotNull(app);
        Assert.Equal(2048L * 1024, app!.SizeBytes);
        Assert.Equal(new DateTime(2025, 3, 14), app.InstalledOn);

        Assert.Null(InstalledApps.FromValues(n => Entry(("DisplayName", "Runtime"), ("SystemComponent", 1)).GetValueOrDefault(n)));
        Assert.Null(InstalledApps.FromValues(n => Entry(("DisplayName", "KB123"), ("ParentKeyName", "Office")).GetValueOrDefault(n)));
        Assert.Null(InstalledApps.FromValues(n => Entry(("DisplayName", "Fix"), ("ReleaseType", "Hotfix")).GetValueOrDefault(n)));
        Assert.Null(InstalledApps.FromValues(n => Entry(("Publisher", "No name")).GetValueOrDefault(n)));
    }

    [Fact]
    public void Duplicate_apps_keep_the_entry_with_a_size_and_sort_by_size()
    {
        var apps = InstalledApps.Deduplicate(new[]
        {
            new InstalledApp("Small", "", "1", 10, null),
            new InstalledApp("Big", "", "2", null, null),
            new InstalledApp("BIG", "", "2", 5000, null),
        });
        Assert.Equal(2, apps.Count);
        Assert.Equal(5000, apps[0].SizeBytes);
    }

    [Fact]
    public void Installed_apps_can_be_read()
    {
        var apps = InstalledApps.Read();
        foreach (var a in apps.Take(10)) _out.WriteLine($"{a.Name} · {a.SizeBytes / 1e6:0} MB · {a.InstalledOn:d}");
        Assert.NotEmpty(apps);
    }

    [Theory]
    [InlineData("SwapEffectUpgradeEnable=1;", true)]
    [InlineData("VRROptimizeEnable=0;SwapEffectUpgradeEnable=0;", false)]
    [InlineData("AutoHDREnable=1;", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Windowed_optimizations_setting_is_parsed(string? value, bool? expected) =>
        Assert.Equal(expected, WindowsGameChecks.ParseWindowedOptimizations(value));

    [Fact]
    public void Registry_backup_file_names_are_safe()
    {
        Assert.Equal("HKCU_Control Panel_Mouse.reg", RegistryBackup.FileNameFor(@"HKCU\Control Panel\Mouse"));
        Assert.All(RegistryBackup.Keys, k => Assert.True(k.StartsWith(@"HKCU\") || k.StartsWith(@"HKLM\")));
    }
}
