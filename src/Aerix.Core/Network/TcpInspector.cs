using System.Text.Json;
using Aerix.Core.Common;
using Aerix.Core.Games;
using Aerix.Core.Logging;

namespace Aerix.Core.Network;

/// <summary>Raw TCP/IP global settings, as reported by Get-NetTCPSetting and Get-NetOffloadGlobalSetting.</summary>
public sealed record TcpSettings(string AutoTuning, string Ecn, string Timestamps, string Congestion, string Rss, string Rsc);

/// <summary>
/// Read-only check of the global TCP/IP settings. AERIX never changes these: Windows' defaults
/// are tuned for modern connections, and old "TCP optimizer" tweaks often make things worse.
/// The check exists to spot such leftover tweaks and explain how to undo them.
/// </summary>
public static class TcpInspector
{
    private const string Command =
        "$t = Get-NetTCPSetting -SettingName Internet -ErrorAction Stop; $o = Get-NetOffloadGlobalSetting -ErrorAction Stop; " +
        "[pscustomobject]@{ AutoTuning = \"$($t.AutoTuningLevelLocal)\"; Ecn = \"$($t.EcnCapability)\"; Timestamps = \"$($t.Timestamps)\"; " +
        "Congestion = \"$($t.CongestionProvider)\"; Rss = \"$($o.ReceiveSideScaling)\"; Rsc = \"$($o.ReceiveSegmentCoalescing)\" } | ConvertTo-Json -Compress";

    public static TcpSettings? Read()
    {
        var result = ProcessRunner.RunPowerShell(Command, 20000);
        if (!result.Succeeded)
        {
            Log.Warning($"Could not read TCP settings: {result.Error}");
            return null;
        }
        try
        {
            return JsonSerializer.Deserialize<TcpSettings>(result.Output.Trim());
        }
        catch (JsonException ex)
        {
            Log.Warning("Could not parse TCP settings.", ex);
            return null;
        }
    }

    public static IReadOnlyList<GameCheck> Check(TcpSettings s)
    {
        const string where = "Run in an administrator terminal";
        var list = new List<GameCheck>();

        var autoOk = s.AutoTuning.Equals("Normal", StringComparison.OrdinalIgnoreCase);
        list.Add(new GameCheck("Receive window auto-tuning", s.AutoTuning, "Normal (Windows default)",
            autoOk ? CheckStatus.Good : CheckStatus.Suggestion,
            autoOk
                ? "Lets Windows grow the receive buffer to match your connection speed."
                : "Limited auto-tuning caps download speed (game updates, streaming). It's usually left over from an old \"TCP optimizer\" and doesn't lower ping.",
            autoOk ? null : $"{where}: netsh int tcp set global autotuninglevel=normal"));

        var cubic = s.Congestion.Equals("CUBIC", StringComparison.OrdinalIgnoreCase);
        list.Add(new GameCheck("Congestion control", s.Congestion, "CUBIC (Windows default)",
            cubic ? CheckStatus.Good : CheckStatus.Suggestion,
            cubic
                ? "The standard algorithm Windows 10 and 11 use to share bandwidth fairly."
                : "Windows 10 (1709 and later) and Windows 11 use CUBIC by default. A different provider was probably set by a tweak tool.",
            cubic ? null : $"{where}: netsh int tcp set supplemental template=internet congestionprovider=cubic"));

        var rssOk = s.Rss.Equals("Enabled", StringComparison.OrdinalIgnoreCase);
        list.Add(new GameCheck("Receive-side scaling", s.Rss, "Enabled (Windows default)",
            rssOk ? CheckStatus.Good : CheckStatus.Suggestion,
            rssOk
                ? "Spreads network processing over several CPU cores."
                : "With RSS off, all network processing runs on one CPU core, which can cause stutter during heavy downloads.",
            rssOk ? null : $"{where}: netsh int tcp set global rss=enabled"));

        list.Add(new GameCheck("Receive segment coalescing", s.Rsc, "Windows default",
            CheckStatus.Good,
            "Combines incoming packets to save CPU time. Games mostly use UDP, which it doesn't affect, so either value is fine."));

        list.Add(new GameCheck("ECN", s.Ecn, "Windows default",
            CheckStatus.Good,
            "Lets routers signal congestion without dropping packets. Windows decides the default; either value is fine."));

        list.Add(new GameCheck("TCP timestamps", s.Timestamps, "Windows default",
            CheckStatus.Good,
            "Helps measure round-trip time on long transfers. It has no measurable effect on game traffic."));

        return list;
    }
}
