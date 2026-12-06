using Aerix.Core.Games;
using Aerix.Core.Network;
using Aerix.Core.Tweaks.Implementations;
using Xunit;
using Xunit.Abstractions;

namespace Aerix.Tests;

public sealed class NetworkTests
{
    private readonly ITestOutputHelper _out;
    public NetworkTests(ITestOutputHelper output) => _out = output;

    private static List<double?> Steady(int count, double value) => Enumerable.Repeat<double?>(value, count).ToList();

    [Fact]
    public void ConnectionStats_RatesStability()
    {
        Assert.Equal(Stability.Measuring, ConnectionStats.Compute(Steady(5, 20)).Stability);

        var steady = ConnectionStats.Compute(Steady(30, 20));
        Assert.Equal(Stability.Stable, steady.Stability);
        Assert.Equal(0, steady.Jitter);
        Assert.Equal(0, steady.LossPercent);

        var lossy = Steady(30, 20);
        lossy[3] = null;
        var lossStats = ConnectionStats.Compute(lossy);
        Assert.Equal(Stability.Unstable, lossStats.Stability); // 1 of 30 lost = 3.3 %
        Assert.Equal(100.0 / 30, lossStats.LossPercent, 3);

        var spiky = Steady(30, 20);
        spiky[10] = 150;
        spiky[20] = 160;
        Assert.Equal(Stability.Spiky, ConnectionStats.Compute(spiky).Stability);

        var jittery = Enumerable.Range(0, 30).Select(i => (double?)(i % 2 == 0 ? 10 : 50)).ToList();
        Assert.Equal(Stability.Unstable, ConnectionStats.Compute(jittery).Stability);

        Assert.Equal(Stability.Offline, ConnectionStats.Compute(new List<double?> { null, null, null }).Stability);
    }

    [Fact]
    public void DnsQuery_IsWellFormed()
    {
        var q = DnsBenchmark.BuildQuery(0x1234, "www.roblox.com");
        Assert.Equal(new byte[] { 0x12, 0x34, 0x01, 0x00, 0x00, 0x01 }, q[..6]);
        Assert.Equal(3, q[12]);                                  // "www"
        Assert.Equal(new byte[] { 0, 0, 1, 0, 1 }, q[^5..]);     // root, type A, class IN
        Assert.Equal(12 + "www.roblox.com".Length + 2 + 4, q.Length);
    }

    [Fact]
    public async Task DnsBenchmark_MeasuresPublicResolver()
    {
        var result = await DnsBenchmark.MeasureAsync("Cloudflare", "1.1.1.1");
        _out.WriteLine($"{result.Label}: {result.MedianMs:0.0} ms ({result.Answered}/{result.Asked})");
        Assert.NotNull(result.MedianMs);
        Assert.Null(await DnsBenchmark.QueryAsync("not-an-ip", "www.microsoft.com", 500));
    }

    [Fact]
    public void DnsTweak_ParsesAndMatchesState()
    {
        var t = new DnsServerTweak();
        Assert.Equal("auto", t.MatchOption("{abc}||"));
        Assert.Equal("cloudflare", t.MatchOption("{abc}|1.1.1.1,1.0.0.1|2606:4700:4700::1111"));
        Assert.Equal("quad9", t.MatchOption("{abc}|9.9.9.9,149.112.112.112|"));
        Assert.Null(t.MatchOption("{abc}|192.168.1.1|"));
        Assert.Equal("Custom (192.168.1.1)", t.DescribeState("{abc}|192.168.1.1|"));

        var (guid, v4, v6) = DnsServerTweak.Parse("{abc}|8.8.8.8 8.8.4.4|");
        Assert.Equal("{abc}", guid);
        Assert.Equal(new[] { "8.8.8.8", "8.8.4.4" }, v4);
        Assert.Empty(v6);
    }

    [Fact]
    public void DnsTweak_ReadsCurrentState()
    {
        var t = new DnsServerTweak();
        if (!t.IsAvailable(out var why)) { _out.WriteLine(why); return; }
        var raw = t.CaptureState();
        _out.WriteLine($"{raw} → {t.DescribeState(raw)}");
        Assert.StartsWith("{", raw);
    }

    [Fact]
    public void AdapterPower_ReadsWithoutAdmin()
    {
        var adapters = AdapterPowerSavingTweak.FindAdapters();
        foreach (var a in adapters)
        {
            var tweak = new AdapterPowerSavingTweak(a);
            var available = tweak.IsAvailable(out var why);
            _out.WriteLine($"{a.ConnectionName} | {a.Description} | wireless={a.IsWireless} | {tweak.Id} | " +
                           (available ? tweak.DescribeState(tweak.CaptureState()) : why));
            Assert.StartsWith("network.adapter-power.", tweak.Id);
            Assert.Equal(tweak.Id, new AdapterPowerSavingTweak(a).Id); // stable
        }
    }

    [Fact]
    public void WifiPowerSaving_ParsesPowercfg()
    {
        const string sample =
            "    Power Setting GUID: 12bbebe6-58d6-4636-95bb-3217ef867c1a  (Power Saving Mode)\n" +
            "      Possible Setting Index: 000\n" +
            "    Current AC Power Setting Index: 0x00000002\n" +
            "    Current DC Power Setting Index: 0x00000003\n";
        Assert.Equal(2, WifiPowerSavingTweak.ParseAcIndex(sample));

        var t = new WifiPowerSavingTweak();
        Assert.Equal("2", t.MatchOption("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c|2"));
        Assert.Equal("0", t.MatchOption("0"));
        if (t.IsAvailable(out _)) _out.WriteLine(t.CaptureState());
    }

    [Fact]
    public void TcpInspector_FlagsChangedDefaults()
    {
        var defaults = TcpInspector.Check(new TcpSettings("Normal", "Disabled", "Allowed", "CUBIC", "Enabled", "Enabled"));
        Assert.All(defaults, c => Assert.Equal(CheckStatus.Good, c.Status));

        var tweaked = TcpInspector.Check(new TcpSettings("Disabled", "Enabled", "Disabled", "CTCP", "Disabled", "Disabled"));
        Assert.Equal(3, tweaked.Count(c => c.Status == CheckStatus.Suggestion));
        Assert.All(tweaked.Where(c => c.Status == CheckStatus.Suggestion), c => Assert.StartsWith("Run in an administrator", c.WhereToChange));

        var live = TcpInspector.Read();
        _out.WriteLine(live?.ToString() ?? "unavailable");
        Assert.NotNull(live);
    }
}
