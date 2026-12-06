using Aerix.Core.Maintenance;
using Xunit;
using Xunit.Abstractions;

namespace Aerix.Tests;

public sealed class MaintenanceTests
{
    private readonly ITestOutputHelper _out;
    public MaintenanceTests(ITestOutputHelper output) => _out = output;

    [Theory]
    [InlineData("Verification 45% complete.", 45.0)]
    [InlineData("[==========================59.2%=========                 ]", 59.2)]
    [InlineData("[=====   100.0%   ]", 100.0)]
    [InlineData("Beginning system scan.  This process will take some time.", null)]
    public void ParsePercent_ReadsSfcAndDismProgress(string line, double? expected) =>
        Assert.Equal(expected, RepairTools.ParsePercent(line));

    [Theory]
    [InlineData("Windows Resource Protection did not find any integrity violations.", RepairVerdict.Healthy)]
    [InlineData("Windows Resource Protection found corrupt files and successfully repaired them.\nFor online repairs...", RepairVerdict.Repaired)]
    [InlineData("Windows Resource Protection found corrupt files but was unable to fix some of them.", RepairVerdict.NotRepaired)]
    [InlineData("There is a system repair pending which requires reboot to complete.", RepairVerdict.Failed)]
    [InlineData("Windows-Ressourcenschutz hat keine Integritätsverletzungen gefunden.", RepairVerdict.Unknown)]
    public void InterpretSfc_RecognisesEveryResult(string output, RepairVerdict expected) =>
        Assert.Equal(expected, RepairTools.InterpretSfc(output, 0).Item1);

    [Theory]
    [InlineData(0, "The restore operation completed successfully.", RepairVerdict.Healthy)]
    [InlineData(0, "The component store corruption was repaired.\nThe restore operation completed successfully.", RepairVerdict.Repaired)]
    [InlineData(unchecked((int)0x800F081F), "Error: 0x800f081f The source files could not be found.", RepairVerdict.NotRepaired)]
    [InlineData(740, "Error: 740 Elevated permissions are required to run DISM.", RepairVerdict.Failed)]
    public void InterpretDism_UsesExitCode(int exitCode, string output, RepairVerdict expected) =>
        Assert.Equal(expected, RepairTools.InterpretDism(output, exitCode).Item1);

    [Theory]
    [InlineData("NVIDIA", "32.0.15.6094", "560.94")]
    [InlineData("NVIDIA", "31.0.15.5222", "552.22")]
    [InlineData("NVIDIA", "32.0.15.6636", "566.36")]
    [InlineData("Advanced Micro Devices, Inc.", "31.0.24027.1012", null)]
    [InlineData("NVIDIA", "garbage", null)]
    public void NvidiaVersion_MatchesNvidiasNumbering(string provider, string version, string? expected) =>
        Assert.Equal(expected, DriverInventory.NvidiaVersion(provider, version));

    [Theory]
    [InlineData("NET", "WAN Miniport (IP)", "Microsoft", null)]
    [InlineData("NET", "Hyper-V Virtual Ethernet Adapter", "Microsoft", null)]
    [InlineData("NET", "Realtek Gaming 2.5GbE Family Controller", "Realtek", DriverInventory.Network)]
    [InlineData("NET", "Intel(R) Wi-Fi 6 AX201 160MHz", "Intel", DriverInventory.Network)]
    [InlineData("MEDIA", "Realtek(R) Audio", "Realtek Semiconductor Corp.", DriverInventory.Audio)]
    [InlineData("MEDIA", "Microsoft Streaming Service Proxy", "Microsoft", null)]
    [InlineData("DISPLAY", "NVIDIA GeForce RTX 2060", "NVIDIA", DriverInventory.Graphics)]
    [InlineData("SCSIADAPTER", "Standard NVM Express Controller", "Microsoft", DriverInventory.Storage)]
    [InlineData("SCSIADAPTER", "Microsoft Storage Spaces Controller", "Microsoft", null)]
    [InlineData("MEDIA", "NVIDIA Virtual Audio Device (Wave Extensible) (WDM)", "NVIDIA", null)]
    public void Classify_KeepsRealHardwareOnly(string cls, string name, string provider, string? expected) =>
        Assert.Equal(expected, DriverInventory.Classify(cls, name, provider));

    [Fact]
    public void DriverInventory_ReadsThisPc()
    {
        var drivers = DriverInventory.Read();
        foreach (var d in drivers) _out.WriteLine($"{d.Category}: {d.DeviceName} | {d.Provider} | {d.DisplayVersion} | {d.Date:d}");
        Assert.Contains(drivers, d => d.Category == DriverInventory.Graphics);
    }

    [Fact]
    public void DiskHealth_ReadsThisPcWithoutAdmin()
    {
        var disks = DiskHealth.Read(includeReliability: true);
        foreach (var d in disks)
            _out.WriteLine($"{d.Name} | {d.MediaType} {d.BusType} | {d.Health} | temp {d.TemperatureC} wear {d.WearPercent} hours {d.PowerOnHours} | {string.Join(",", d.Problems)}");
        Assert.NotEmpty(disks);
    }

    [Fact]
    public async Task Sfc_WithoutAdmin_IsDecodedAndReportedAsNeedingAdmin()
    {
        if (Aerix.Core.Security.AdminHelper.IsElevated) return; // would start a real scan
        Aerix.Core.AppPaths.OverrideDataDirectory(Path.Combine(Path.GetTempPath(), "aerix-test-" + Guid.NewGuid().ToString("N")));
        var lines = new List<string>();
        var outcome = await RepairTools.RunAsync(RepairTool.SystemFileCheck, new SyncProgress(p => lines.Add(p.Line)));
        foreach (var l in lines) _out.WriteLine(l);
        _out.WriteLine($"{outcome.Verdict}: {outcome.Summary}");
        Assert.Equal(RepairVerdict.Failed, outcome.Verdict);
        Assert.Contains("administrator", outcome.Summary);
    }

    private sealed class SyncProgress : IProgress<RepairProgress>
    {
        private readonly Action<RepairProgress> _report;
        public SyncProgress(Action<RepairProgress> report) => _report = report;
        public void Report(RepairProgress value) => _report(value);
    }

    [Fact]
    public void OperationalText_HidesNormalStates()
    {
        Assert.Null(DiskHealth.OperationalText(2));      // OK
        Assert.Null(DiskHealth.OperationalText(0xD010)); // Online
        Assert.NotNull(DiskHealth.OperationalText(5));   // Predictive failure
    }
}
