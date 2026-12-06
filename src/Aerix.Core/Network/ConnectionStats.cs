namespace Aerix.Core.Network;

public enum Stability { Measuring, Stable, Spiky, Unstable, Offline }

/// <summary>Summary of the recent pings in the live connection monitor. Times are milliseconds.</summary>
public sealed record ConnectionSummary(
    int Samples,
    double? Average,
    double? Min,
    double? Max,
    double? Jitter,
    double LossPercent,
    Stability Stability)
{
    public static ConnectionSummary Empty { get; } = new(0, null, null, null, null, 0, Stability.Measuring);
}

/// <summary>
/// Turns a window of ping results into averages and a plain-language stability rating.
/// Null entries are lost packets (timeouts).
/// </summary>
public static class ConnectionStats
{
    /// <summary>Fewer samples than this and the rating stays "Measuring".</summary>
    public const int MinimumSamples = 10;

    public static ConnectionSummary Compute(IReadOnlyList<double?> samples)
    {
        if (samples.Count == 0) return ConnectionSummary.Empty;
        var ok = samples.Where(s => s != null).Select(s => s!.Value).ToList();
        var loss = 100.0 * (samples.Count - ok.Count) / samples.Count;
        if (ok.Count == 0)
            return new ConnectionSummary(samples.Count, null, null, null, null, loss, samples.Count >= 3 ? Stability.Offline : Stability.Measuring);

        double? jitter = ok.Count > 1 ? ok.Zip(ok.Skip(1), (a, b) => Math.Abs(b - a)).Average() : null;
        var avg = ok.Average();
        var max = ok.Max();
        return new ConnectionSummary(samples.Count, avg, ok.Min(), max, jitter, loss,
            Rate(samples.Count, avg, max, jitter ?? 0, loss, ok));
    }

    /// <summary>
    /// Unstable: regular packet loss or large jitter. Spiky: mostly fine but with occasional big
    /// jumps (often Wi-Fi, or something else using the connection). Stable otherwise.
    /// </summary>
    private static Stability Rate(int count, double avg, double max, double jitter, double loss, List<double> ok)
    {
        if (count < MinimumSamples) return Stability.Measuring;
        if (loss >= 2 || jitter > 20) return Stability.Unstable;
        var spikes = ok.Count(v => v > avg + Math.Max(30, avg));
        if (jitter > 8 || spikes >= 2 || max - avg > 80) return Stability.Spiky;
        return Stability.Stable;
    }

    public static string Describe(Stability s) => s switch
    {
        Stability.Stable => "Stable",
        Stability.Spiky => "Some spikes",
        Stability.Unstable => "Unstable",
        Stability.Offline => "No replies",
        _ => "Measuring…",
    };

    public static string Advice(Stability s, bool onWifi) => s switch
    {
        Stability.Stable => "Your connection is steady. Ping in games mostly depends on the distance to the game server.",
        Stability.Spiky => onWifi
            ? "Occasional lag spikes. On Wi-Fi that's common: a cable, or moving closer to the router, usually helps most."
            : "Occasional lag spikes. Check whether downloads, cloud sync or streams are running on this network.",
        Stability.Unstable => onWifi
            ? "Packets are being lost or delayed a lot. Try a wired connection, restart the router, or contact your provider if it persists."
            : "Packets are being lost or delayed a lot. Restart the router and check the cable; contact your provider if it persists.",
        Stability.Offline => "No replies. The target may block pings, or the connection is down.",
        _ => "Collecting a few seconds of data…",
    };
}
