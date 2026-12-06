using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Aerix.Core.Network;

public sealed record DnsProvider(string Id, string Name, IReadOnlyList<string> IPv4, IReadOnlyList<string> IPv6, string Note);

public sealed record DnsBenchmarkResult(string Label, string Server, double? MedianMs, int Answered, int Asked);

/// <summary>
/// Measures how quickly a DNS server answers, by sending standard DNS queries (RFC 1035, UDP
/// port 53) straight to it. This measures name lookups only; it says nothing about in-game ping.
/// </summary>
public static class DnsBenchmark
{
    public static IReadOnlyList<DnsProvider> Providers { get; } = new[]
    {
        new DnsProvider("cloudflare", "Cloudflare", new[] { "1.1.1.1", "1.0.0.1" },
            new[] { "2606:4700:4700::1111", "2606:4700:4700::1001" }, "Fast, privacy-focused public DNS."),
        new DnsProvider("google", "Google", new[] { "8.8.8.8", "8.8.4.4" },
            new[] { "2001:4860:4860::8888", "2001:4860:4860::8844" }, "Widely used public DNS."),
        new DnsProvider("quad9", "Quad9", new[] { "9.9.9.9", "149.112.112.112" },
            new[] { "2620:fe::fe", "2620:fe::9" }, "Public DNS that blocks known malicious sites."),
    };

    /// <summary>Common names games and launchers look up.</summary>
    private static readonly string[] Names =
    {
        "www.microsoft.com", "www.roblox.com", "playvalorant.com", "store.steampowered.com", "www.google.com",
    };

    public static async Task<DnsBenchmarkResult> MeasureAsync(string label, string server, CancellationToken token = default)
    {
        var times = new List<double>();
        foreach (var name in Names)
        {
            token.ThrowIfCancellationRequested();
            var t = await QueryAsync(server, name, 1500, token);
            if (t != null) times.Add(t.Value);
        }
        times.Sort();
        double? median = times.Count == 0 ? null : times[times.Count / 2];
        return new DnsBenchmarkResult(label, server, median, times.Count, Names.Length);
    }

    /// <summary>One A-record query. Returns the round trip in ms, or null on timeout or a bad answer.</summary>
    public static async Task<double?> QueryAsync(string server, string name, int timeoutMs, CancellationToken token = default)
    {
        if (!IPAddress.TryParse(server, out var address)) return null;
        var id = (ushort)Random.Shared.Next(1, ushort.MaxValue);
        var query = BuildQuery(id, name);

        using var udp = new UdpClient(address.AddressFamily);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(timeoutMs);
        try
        {
            var sw = Stopwatch.StartNew();
            await udp.SendAsync(query, new IPEndPoint(address, 53), cts.Token);
            while (true)
            {
                var reply = await udp.ReceiveAsync(cts.Token);
                var buffer = reply.Buffer;
                // Same id, and the QR bit set (it's a response).
                if (buffer.Length >= 12 && (buffer[0] << 8 | buffer[1]) == id && (buffer[2] & 0x80) != 0)
                    return sw.Elapsed.TotalMilliseconds;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException)
        {
            return null;
        }
    }

    public static byte[] BuildQuery(ushort id, string name)
    {
        var bytes = new List<byte>
        {
            (byte)(id >> 8), (byte)id,
            0x01, 0x00,             // standard query, recursion desired
            0x00, 0x01,             // 1 question
            0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        };
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            bytes.Add((byte)label.Length);
            bytes.AddRange(System.Text.Encoding.ASCII.GetBytes(label));
        }
        bytes.Add(0);
        bytes.AddRange(new byte[] { 0x00, 0x01, 0x00, 0x01 }); // type A, class IN
        return bytes.ToArray();
    }
}
