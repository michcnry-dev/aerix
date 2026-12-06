using System.Diagnostics;
using Aerix.Core.Processes;
using Aerix.Core.Startup;
using Xunit;
using Xunit.Abstractions;

namespace Aerix.Tests;

public sealed class ProcessAndTaskTests
{
    private readonly ITestOutputHelper _out;
    public ProcessAndTaskTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void ProcessExplorer_ProtectsWindowsAndSelf()
    {
        var explorer = new ProcessExplorer();
        explorer.Sample();
        Thread.Sleep(300);
        var groups = explorer.Sample();
        foreach (var g in groups.OrderByDescending(g => g.MemoryBytes).Take(15))
            _out.WriteLine($"{g.DisplayName} ({g.Name}) x{g.Count} | {g.MemoryBytes / 1048576} MB | {g.CpuPercent:0.0}% | end: {g.ProtectedReason ?? "allowed"}");

        Assert.False(groups.Single(g => g.Name.Equals("csrss", StringComparison.OrdinalIgnoreCase)).CanEnd);
        Assert.False(groups.Single(g => g.Name.Equals("explorer", StringComparison.OrdinalIgnoreCase)).CanEnd);
        var self = Process.GetCurrentProcess().ProcessName;
        Assert.False(groups.Single(g => g.Name.Equals(self, StringComparison.OrdinalIgnoreCase)).CanEnd);
    }

    [Theory]
    [InlineData("MsMpEng", @"C:\ProgramData\Microsoft\Windows Defender\Platform\MsMpEng.exe", false)]
    [InlineData("vgc", @"C:\Program Files\Riot Vanguard\vgc.exe", false)]
    [InlineData("EasyAntiCheat_EOS", @"C:\Program Files (x86)\EasyAntiCheat_EOS\EasyAntiCheat_EOS.exe", false)]
    [InlineData("Discord", @"C:\Users\x\AppData\Local\Discord\app-1.0\Discord.exe", true)]
    [InlineData("svchost", @"C:\Windows\System32\svchost.exe", false)]
    public void ProtectionReason_CoversSecurityAntiCheatAndWindows(string name, string path, bool canEnd)
    {
        var reason = ProcessExplorer.ProtectionReason(name, path, ProcessExplorer.IsUnderWindows(path), false, false);
        Assert.Equal(canEnd, reason == null);
    }

    [Fact]
    public void ProcessExplorer_EndsOnlyTheRightProcess()
    {
        // A throwaway child process the test owns.
        var ping = Path.Combine(Environment.SystemDirectory, "PING.EXE");
        var copy = Path.Combine(Path.GetTempPath(), $"aerixendtest{Guid.NewGuid():N}"[..20] + ".exe");
        File.Copy(ping, copy);
        try
        {
            using var child = Process.Start(new ProcessStartInfo(copy, "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
            var explorer = new ProcessExplorer();
            var group = explorer.Sample().Single(g => g.Ids.Contains(child.Id));
            Assert.True(group.CanEnd);
            var result = explorer.End(group);
            Assert.Equal(1, result.Ended);
            Assert.True(child.WaitForExit(5000));
        }
        finally
        {
            for (var i = 0; i < 10 && File.Exists(copy); i++)
            {
                try { File.Delete(copy); } catch { Thread.Sleep(200); }
            }
        }
    }

    [Theory]
    [InlineData("GoogleUpdateTaskMachineUA", "Google", false)]
    [InlineData("MicrosoftEdgeUpdateTaskMachineCore", "Microsoft", false)]
    [InlineData("Opera scheduled assistant Autoupdate", "Opera", false)]
    [InlineData("Riot Vanguard tray", "Riot", false)]
    [InlineData("CCleanerSkipUAC", "Piriform", true)]
    [InlineData("Discord Launcher", "Discord", true)]
    public void TaskProtection_KeepsUpdatersAndSecurityOn(string name, string author, bool canChange)
    {
        var t = new ScheduledTaskItem($"\\{name}", name, "\\", true, false, "When you sign in", null, author, null, null, null, false);
        Assert.Equal(canChange, ScheduledTaskManager.ProtectionReason(t) == null);
    }

    [Fact]
    public void ScheduledTasks_ListsAppTasksOnly()
    {
        var list = new ScheduledTaskManager(dataDirectory: TempDir()).GetTasks();
        foreach (var t in list.Tasks) _out.WriteLine($"{t.Path} | {(t.IsEnabled ? "on" : "off")} | {t.When} | {t.Program} | {t.ProtectedReason ?? "changeable"}");
        _out.WriteLine($"Windows tasks hidden: {list.WindowsTaskCount}");
        Assert.True(list.WindowsTaskCount > 20);
        Assert.DoesNotContain(list.Tasks, t => t.Path.StartsWith("\\Microsoft\\", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ScheduledTasks_TurnOffAndOnRoundTrip()
    {
        var name = "AERIX test task " + Guid.NewGuid().ToString("N")[..8];
        var xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers><TimeTrigger><StartBoundary>2099-01-01T00:00:00</StartBoundary></TimeTrigger></Triggers>
              <Settings><Enabled>true</Enabled></Settings>
              <Actions><Exec><Command>{Path.Combine(Environment.SystemDirectory, "notepad.exe")}</Command></Exec></Actions>
            </Task>
            """;
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!)!;
        service.Connect();
        dynamic root = service.GetFolder("\\");
        root.RegisterTask(name, xml, 6, null, null, 3); // create or update, interactive token (current user)
        try
        {
            var manager = new ScheduledTaskManager(dataDirectory: TempDir());
            var item = manager.GetTasks().Tasks.Single(t => t.Name == name);
            Assert.True(item.IsEnabled);
            Assert.Equal("At a set time", item.When);

            manager.Disable(item);
            var off = manager.GetTasks().Tasks.Single(t => t.Name == name);
            Assert.False(off.IsEnabled);
            Assert.True(off.DisabledByAerix);
            Assert.Single(manager.DisabledByAerix(), t => t.Name == name);

            manager.Enable(off);
            var on = manager.GetTasks().Tasks.Single(t => t.Name == name);
            Assert.True(on.IsEnabled);
            Assert.False(on.DisabledByAerix);
        }
        finally
        {
            root.DeleteTask(name, 0);
        }
    }

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aerix-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }
}
