using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Aerix.Core.Common;
using Aerix.Core.Logging;

namespace Aerix.Core.Network;

/// <summary>An active network adapter.</summary>
public sealed record AdapterInfo(
    string Name,
    string Description,
    string Kind,
    long SpeedBitsPerSecond,
    IReadOnlyList<string> Addresses,
    IReadOnlyList<string> Gateways,
    IReadOnlyList<string> DnsServers,
    string MacAddress);

/// <summary>Summary of a ping run. Times are in milliseconds.</summary>
public sealed record PingStats(
    string Target,
    int Sent,
    int Received,
    double? Min,
    double? Average,
    double? Max,
    double? Jitter)
{
    public double LossPercent => Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent;
}

/// <summary>Result of a single echo request; <see cref="RoundTripMs"/> is null on timeout or error.</summary>
public sealed record PingSample(int Sequence, double? RoundTripMs, string Status);

/// <summary>
/// Read-only network diagnostics: adapter details, ICMP latency/jitter/loss, DNS lookup
/// timing and flushing the DNS resolver cache. No network settings are modified
/// (flushing the cache only discards cached lookups, which Windows rebuilds automatically).
/// </summary>
public sealed class NetworkDiagnostics
{
    /// <summary>Adapters that are up, excluding loopback and tunnels.</summary>
    public IReadOnlyList<AdapterInfo> GetActiveAdapters()
    {
        var list = new List<AdapterInfo>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

            try
            {
                var props = nic.GetIPProperties();
                var kind = nic.NetworkInterfaceType switch
                {
                    NetworkInterfaceType.Wireless80211 => "Wi-Fi",
                    NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => "Ethernet",
                    NetworkInterfaceType.Ppp => "PPP",
                    _ => nic.NetworkInterfaceType.ToString()
                };

                list.Add(new AdapterInfo(
                    nic.Name,
                    nic.Description,
                    kind,
                    nic.Speed,
                    props.UnicastAddresses
                        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork ||
                                    (a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal))
                        .Select(a => a.Address.ToString()).ToList(),
                    props.GatewayAddresses.Select(g => g.Address.ToString()).Where(a => a != "0.0.0.0" && a != "::").ToList(),
                    props.DnsAddresses.Select(d => d.ToString()).ToList(),
                    FormatMac(nic.GetPhysicalAddress())));
            }
            catch (Exception ex)
            {
                Log.Warning($"Could not read adapter {nic.Name}.", ex);
            }
        }

        // Adapters with a default gateway (i.e. the ones carrying internet traffic) first.
        return list.OrderByDescending(a => a.Gateways.Count > 0).ThenBy(a => a.Kind).ToList();
    }

    /// <summary>The IPv4 default gateway of the primary adapter, if any.</summary>
    public string? GetDefaultGateway() =>
        GetActiveAdapters().SelectMany(a => a.Gateways).FirstOrDefault(g => IPAddress.TryParse(g, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork)
        ?? GetActiveAdapters().SelectMany(a => a.Gateways).FirstOrDefault();

    /// <summary>
    /// Sends <paramref name="count"/> ICMP echo requests and reports each one through
    /// <paramref name="progress"/>. Jitter is the mean absolute difference between
    /// consecutive successful round trips (RFC 3550 style, unsmoothed).
    /// </summary>
    public async Task<PingStats> PingAsync(string host, int count, IProgress<PingSample>? progress, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Enter a host name or IP address.");
        host = host.Trim();

        var times = new List<double>();
        using var ping = new Ping();
        var sent = 0;

        for (var i = 1; i <= count; i++)
        {
            token.ThrowIfCancellationRequested();
            sent++;
            PingSample sample;
            try
            {
                var reply = await ping.SendPingAsync(host, 1000);
                if (reply.Status == IPStatus.Success)
                {
                    // RoundtripTime is whole milliseconds; fine for gaming-level latency.
                    times.Add(reply.RoundtripTime);
                    sample = new PingSample(i, reply.RoundtripTime, "OK");
                }
                else
                {
                    sample = new PingSample(i, null, reply.Status.ToString());
                }
            }
            catch (PingException ex)
            {
                var message = ex.InnerException?.Message ?? ex.Message;
                if (i == 1) throw new InvalidOperationException($"Cannot reach '{host}': {message}", ex);
                sample = new PingSample(i, null, message);
            }

            progress?.Report(sample);
            if (i < count) await Task.Delay(250, token);
        }

        double? jitter = times.Count > 1
            ? times.Zip(times.Skip(1), (a, b) => Math.Abs(b - a)).Average()
            : null;

        var stats = new PingStats(host, sent, times.Count,
            times.Count > 0 ? times.Min() : null,
            times.Count > 0 ? times.Average() : null,
            times.Count > 0 ? times.Max() : null,
            jitter);
        Log.Info($"Ping {host}: {stats.Received}/{stats.Sent} received, avg {stats.Average:F1} ms, jitter {stats.Jitter:F1} ms.");
        return stats;
    }

    /// <summary>Measures how long resolving <paramref name="hostName"/> takes (uses the Windows resolver, including its cache).</summary>
    public async Task<(TimeSpan Elapsed, IReadOnlyList<string> Addresses)> MeasureDnsLookupAsync(string hostName)
    {
        var sw = Stopwatch.StartNew();
        var addresses = await Dns.GetHostAddressesAsync(hostName.Trim());
        sw.Stop();
        return (sw.Elapsed, addresses.Select(a => a.ToString()).ToList());
    }

    /// <summary>Runs "ipconfig /flushdns". Returns the tool's output.</summary>
    public ProcessResult FlushDnsCache()
    {
        var result = ProcessRunner.RunSystemTool("ipconfig.exe", "/flushdns");
        Log.Info($"ipconfig /flushdns exited with {result.ExitCode}.");
        return result;
    }

    private static string FormatMac(PhysicalAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 0 ? "—" : string.Join(":", bytes.Select(b => b.ToString("X2")));
    }
}
