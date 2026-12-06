using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Aerix.Core.Common;
using Aerix.Core.Logging;
using Aerix.Core.Network;
using Microsoft.Win32;

namespace Aerix.Core.Tweaks.Implementations;

/// <summary>
/// DNS servers of the adapter that carries internet traffic. Read from the documented TCP/IP
/// interface registry values (read only) and changed with the documented
/// Set-DnsClientServerAddress cmdlet. "Automatic" means the servers handed out by the router (DHCP).
/// </summary>
public sealed class DnsServerTweak : Tweak
{
    private const string InterfacesV4 = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\";
    private const string InterfacesV6 = @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters\Interfaces\";

    public override string Id => "network.dns";
    public override string Name => "DNS server";
    public override string Summary => "Which service turns website and game-server names into addresses.";
    public override string Category => "Network";
    public override string Group => "DNS";
    public override string Description =>
        "DNS turns names like www.roblox.com into IP addresses. By default Windows uses the DNS server your router hands out " +
        "(usually your internet provider's). Public DNS services can be faster or more reliable than some providers' servers. " +
        "AERIX changes the DNS of your main connection only.";
    public override string Effect =>
        "Affects how quickly names are looked up when a game, launcher or website connects. It does NOT change your in-game ping: " +
        "once connected, game traffic goes straight to the game server. Use the speed test below to see which is fastest for you.";
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason =>
        "Fully reversible. Some networks (work, school, hotel Wi-Fi with a sign-in page) need their own DNS; use Automatic there.";
    public override string Mechanism => "Set-DnsClientServerAddress · Tcpip\\Parameters\\Interfaces NameServer (read)";
    public override string DocumentationUrl =>
        "https://learn.microsoft.com/powershell/module/dnsclient/set-dnsclientserveraddress";
    public override bool RequiresAdmin => true;
    public override string Scope => "Your main network connection";
    public override string? ApplyNote => "Takes effect immediately; the DNS cache is cleared afterwards.";

    public override IReadOnlyList<TweakOption> GetOptions() =>
        new[] { new TweakOption("auto", "Automatic") }
            .Concat(DnsBenchmark.Providers.Select(p => new TweakOption(p.Id, p.Name)))
            .ToList();

    public override bool IsAvailable(out string reason)
    {
        if (PrimaryInterface() == null)
        {
            reason = "No connected network adapter with internet access was found.";
            return false;
        }
        reason = "";
        return true;
    }

    /// <summary>"{guid}|v4,v4|v6,v6". Empty lists mean automatic (DHCP / router advertisement).</summary>
    public override string CaptureState()
    {
        var nic = PrimaryInterface() ?? throw new TweakException("No connected network adapter with internet access was found.");
        return $"{nic.Id}|{string.Join(",", ReadStatic(InterfacesV4, nic.Id))}|{string.Join(",", ReadStatic(InterfacesV6, nic.Id))}";
    }

    public override string? MatchOption(string rawState)
    {
        var (_, v4, v6) = Parse(rawState);
        if (v4.Count == 0 && v6.Count == 0) return "auto";
        return DnsBenchmark.Providers.FirstOrDefault(p => v4.SequenceEqual(p.IPv4))?.Id;
    }

    public override string DescribeState(string rawState)
    {
        var id = MatchOption(rawState);
        if (id != null) return GetOptions().First(o => o.Id == id).Label;
        var (_, v4, v6) = Parse(rawState);
        return "Custom (" + string.Join(", ", v4.Concat(v6)) + ")";
    }

    public override void ApplyOption(string optionId)
    {
        var nic = PrimaryInterface() ?? throw new TweakException("No connected network adapter with internet access was found.");
        if (optionId == "auto") { Set(nic, Array.Empty<string>()); return; }
        var provider = DnsBenchmark.Providers.FirstOrDefault(p => p.Id == optionId)
                       ?? throw new TweakException($"Unknown DNS option '{optionId}'.");
        var addresses = provider.IPv4.ToList();
        if (HasIPv6(nic)) addresses.AddRange(provider.IPv6);
        Set(nic, addresses);
    }

    public override void RestoreState(string rawState)
    {
        var (guid, v4, v6) = Parse(rawState);
        var nic = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => string.Equals(n.Id, guid, StringComparison.OrdinalIgnoreCase))
                  ?? throw new TweakException("The network adapter this DNS setting was saved for is no longer present.");
        Set(nic, v4.Concat(v6).ToList());
    }

    public static (string Guid, IReadOnlyList<string> V4, IReadOnlyList<string> V6) Parse(string raw)
    {
        var parts = raw.Split('|');
        static IReadOnlyList<string> List(string s) =>
            s.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return (parts[0], parts.Length > 1 ? List(parts[1]) : Array.Empty<string>(), parts.Length > 2 ? List(parts[2]) : Array.Empty<string>());
    }

    /// <summary>The adapter with an IPv4 default gateway: the one carrying internet traffic.</summary>
    public static NetworkInterface? PrimaryInterface() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                        n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .FirstOrDefault(n =>
            {
                try
                {
                    return n.GetIPProperties().GatewayAddresses.Any(g =>
                        g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
                }
                catch { return false; }
            });

    private static bool HasIPv6(NetworkInterface nic)
    {
        try { return nic.Supports(NetworkInterfaceComponent.IPv6); }
        catch { return false; }
    }

    private static IReadOnlyList<string> ReadStatic(string root, string guid)
    {
        using var key = Registry.LocalMachine.OpenSubKey(root + guid);
        var value = key?.GetValue("NameServer") as string ?? "";
        return value.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static void Set(NetworkInterface nic, IReadOnlyList<string> addresses)
    {
        int index;
        try { index = nic.GetIPProperties().GetIPv4Properties().Index; }
        catch (Exception ex) { throw new TweakException("Could not identify the network adapter.", ex); }

        // Only validated IP literals reach the command line.
        foreach (var a in addresses)
            if (!IPAddress.TryParse(a, out _)) throw new TweakException($"'{a}' is not a valid IP address.");

        var command = addresses.Count == 0
            ? $"Set-DnsClientServerAddress -InterfaceIndex {index} -ResetServerAddresses -ErrorAction Stop"
            : $"Set-DnsClientServerAddress -InterfaceIndex {index} -ServerAddresses @({string.Join(",", addresses.Select(a => $"'{a}'"))}) -ErrorAction Stop";
        var result = ProcessRunner.RunPowerShell(command);
        if (!result.Succeeded)
            throw new TweakException($"Windows refused the DNS change: {(string.IsNullOrWhiteSpace(result.Error) ? result.Output : result.Error).Trim()}");

        ProcessRunner.RunSystemTool("ipconfig.exe", "/flushdns");
        Log.Info($"DNS of interface {index} set to {(addresses.Count == 0 ? "automatic" : string.Join(", ", addresses))}.");
    }
}

/// <summary>A physical network adapter with a power-management setting.</summary>
public sealed record PhysicalAdapter(string PnpDeviceId, string ConnectionName, string Description, bool IsWireless);

/// <summary>
/// "Allow the computer to turn off this device to save power" (Device Manager → adapter →
/// Power Management) for one physical network adapter, through the documented WMI class
/// MSPower_DeviceEnable (root\wmi), which is what that checkbox controls.
/// </summary>
public sealed class AdapterPowerSavingTweak : Tweak
{
    private readonly PhysicalAdapter _adapter;

    public AdapterPowerSavingTweak(PhysicalAdapter adapter) => _adapter = adapter;

    public PhysicalAdapter Adapter => _adapter;

    /// <summary>Stable per adapter: derived from its Plug and Play id.</summary>
    public override string Id => "network.adapter-power." + ShortHash(_adapter.PnpDeviceId);
    public override string Name => $"Keep {_adapter.ConnectionName} adapter awake";
    public override string Summary => $"Stops Windows turning off the {_adapter.Description} to save power.";
    public override string Category => "Network";
    public override string Group => "Adapter power";
    public override string Description =>
        "Windows may switch a network adapter off when it thinks it's idle, and switch it back on when needed. " +
        "This is the 'Allow the computer to turn off this device to save power' checkbox in Device Manager.";
    public override string Effect =>
        "Can fix connections that drop or take a few seconds to come back after idle or sleep. " +
        "It does NOT lower your ping. On a laptop it uses slightly more battery.";
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason => "Fully reversible. The only downside is a little more power use.";
    public override string Mechanism => "WMI root\\wmi · MSPower_DeviceEnable.Enable";
    public override string DocumentationUrl =>
        "https://learn.microsoft.com/windows-hardware/drivers/kernel/wmi-power-management-classes";
    public override bool RequiresAdmin => true;
    public override string Scope => "This network adapter";
    public override string? ApplyNote => "Takes effect immediately. Some drivers apply it after the adapter reconnects.";
    public override string? RecommendedOptionId => "keep-on";
    public override string? RecommendationReason =>
        "Useful if your connection drops after the PC has been idle. Leave it alone if your connection is fine.";

    private static readonly TweakOption[] Options =
    {
        new("allow", "Windows may turn it off (default)"),
        new("keep-on", "Always on"),
    };

    public override IReadOnlyList<TweakOption> GetOptions() => Options;

    public override string CaptureState() => ReadEnabled(_adapter.PnpDeviceId) switch
    {
        true => "1",
        false => "0",
        null => throw new TweakException("This adapter's driver doesn't expose a power-saving setting."),
    };

    public override string? MatchOption(string rawState) => rawState switch
    {
        "1" => "allow",
        "0" => "keep-on",
        _ => null,
    };

    public override bool IsAvailable(out string reason)
    {
        if (ReadEnabled(_adapter.PnpDeviceId) == null)
        {
            reason = "This adapter's driver doesn't expose a power-saving setting.";
            return false;
        }
        reason = "";
        return true;
    }

    public override void ApplyOption(string optionId) => Write(optionId switch
    {
        "allow" => true,
        "keep-on" => false,
        _ => throw new TweakException($"Unknown option '{optionId}'."),
    });

    public override void RestoreState(string rawState) => Write(rawState == "1");

    private void Write(bool enable)
    {
        try
        {
            using var obj = Find(_adapter.PnpDeviceId) ?? throw new TweakException("This adapter's driver doesn't expose a power-saving setting.");
            obj["Enable"] = enable;
            obj.Put();
        }
        catch (ManagementException ex)
        {
            throw new TweakException($"Windows refused the change: {ex.Message.Trim()}", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new TweakException("Administrator rights are needed to change this.", ex);
        }
    }

    /// <summary>Current value of the checkbox, or null when the driver doesn't support it.</summary>
    public static bool? ReadEnabled(string pnpDeviceId)
    {
        try
        {
            using var obj = Find(pnpDeviceId);
            return obj?["Enable"] is bool b ? b : null;
        }
        catch (Exception ex) when (ex is ManagementException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static ManagementObject? Find(string pnpDeviceId)
    {
        using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT * FROM MSPower_DeviceEnable");
        foreach (ManagementObject obj in searcher.Get())
        {
            // InstanceName is the PnP id with an "_0" suffix.
            var name = obj["InstanceName"] as string ?? "";
            if (name.StartsWith(pnpDeviceId + "_", StringComparison.OrdinalIgnoreCase)) return obj;
            obj.Dispose();
        }
        return null;
    }

    /// <summary>Physical PCI/USB network adapters (no virtual, VPN or Bluetooth ones).</summary>
    public static IReadOnlyList<PhysicalAdapter> FindAdapters()
    {
        var list = new List<PhysicalAdapter>();
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT PNPDeviceID, NetConnectionID, Name, AdapterTypeID FROM Win32_NetworkAdapter WHERE PhysicalAdapter = TRUE");
            foreach (ManagementObject obj in searcher.Get())
            {
                using (obj)
                {
                    var pnp = obj["PNPDeviceID"] as string ?? "";
                    var connection = obj["NetConnectionID"] as string;
                    var name = obj["Name"] as string ?? "Network adapter";
                    if (string.IsNullOrEmpty(connection)) continue;
                    if (!pnp.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase) &&
                        !pnp.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)) continue;
                    if (name.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)) continue;
                    // AdapterTypeID 9 = wireless; names are a fallback for drivers that report Ethernet 802.3.
                    var wireless = obj["AdapterTypeID"] is ushort t && t == 9 ||
                                   name.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) ||
                                   name.Contains("Wireless", StringComparison.OrdinalIgnoreCase) ||
                                   name.Contains("WLAN", StringComparison.OrdinalIgnoreCase) ||
                                   name.Contains("802.11", StringComparison.OrdinalIgnoreCase);
                    list.Add(new PhysicalAdapter(pnp, connection, name, wireless));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warning("Could not list physical network adapters.", ex);
        }
        return list.OrderBy(a => a.IsWireless).ThenBy(a => a.ConnectionName).ToList();
    }

    public static string ShortHash(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToUpperInvariant())))[..10].ToLowerInvariant();
}

/// <summary>
/// The power plan's "Wireless Adapter Settings → Power Saving Mode" (plugged in), set with the
/// documented powercfg /setacvalueindex. Only shown when power saving is on.
/// </summary>
public sealed class WifiPowerSavingTweak : Tweak
{
    private const string SubGroup = "19cbb8fa-5279-450e-9fac-8a3d5fedd0c1";
    private const string Setting = "12bbebe6-58d6-4636-95bb-3217ef867c1a";

    public override string Id => "network.wifi-power-saving";
    public override string Name => "Wi-Fi power saving (plugged in)";
    public override string Summary => "Lets the Wi-Fi radio doze between packets, which can add lag spikes.";
    public override string Category => "Network";
    public override string Group => "Adapter power";
    public override string Description =>
        "A power-plan setting for wireless adapters. With power saving on, the Wi-Fi radio sleeps briefly between packets. " +
        "AERIX changes the 'plugged in' value of your active power plan only; on battery Windows keeps its own choice.";
    public override string Effect =>
        "Can reduce occasional Wi-Fi lag spikes while plugged in. It doesn't change ping to the game server and " +
        "makes no difference on a wired connection.";
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason => "Fully reversible. Slightly more power use while plugged in.";
    public override string Mechanism => "powercfg /setacvalueindex SCHEME_CURRENT · Wireless Adapter Settings";
    public override string DocumentationUrl =>
        "https://learn.microsoft.com/windows-hardware/design/device-experiences/powercfg-command-line-options";
    public override string Scope => "Active power plan (plugged in)";
    public override string? ApplyNote => "Takes effect immediately.";
    public override string? RecommendedOptionId => "0";

    private static readonly TweakOption[] Options =
    {
        new("0", "Maximum performance"),
        new("1", "Low power saving"),
        new("2", "Medium power saving"),
        new("3", "Maximum power saving"),
    };

    public override IReadOnlyList<TweakOption> GetOptions() => Options;

    public override string CaptureState()
    {
        var result = ProcessRunner.RunSystemTool("powercfg.exe", $"/query SCHEME_CURRENT {SubGroup} {Setting}");
        if (!result.Succeeded) throw new TweakException("This PC's power plan has no Wi-Fi power setting.");
        var value = ParseAcIndex(result.Output) ?? throw new TweakException("Could not read the Wi-Fi power setting.");
        var scheme = System.Text.RegularExpressions.Regex.Match(result.Output, "[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}");
        // "plan|index": restore writes back to the plan that was active, even if the user switched plans since.
        return scheme.Success ? $"{scheme.Value.ToLowerInvariant()}|{value}" : value.ToString();
    }

    private static string ValuePart(string raw) => raw.Contains('|') ? raw[(raw.IndexOf('|') + 1)..] : raw;

    /// <summary>Finds "Current AC Power Setting Index: 0x00000000" (the label is localised, the hex isn't).</summary>
    public static int? ParseAcIndex(string output)
    {
        var lines = output.Split('\n').Select(l => l.Trim()).Where(l => l.Contains("0x")).ToList();
        // The query prints the AC index then the DC index as the last two hex lines.
        if (lines.Count < 2) return null;
        var ac = lines[^2];
        var hex = ac[(ac.LastIndexOf("0x", StringComparison.Ordinal) + 2)..].Trim();
        return int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : null;
    }

    public override string? MatchOption(string rawState)
    {
        var value = ValuePart(rawState);
        return Options.Any(o => o.Id == value) ? value : null;
    }

    public override bool IsAvailable(out string reason)
    {
        try { CaptureState(); }
        catch (TweakException ex) { reason = ex.Message; return false; }
        reason = "";
        return true;
    }

    /// <summary>Only worth showing when there's Wi-Fi and power saving is on.</summary>
    public override bool IsApplicable()
    {
        try
        {
            return AdapterPowerSavingTweak.FindAdapters().Any(a => a.IsWireless) && MatchOption(CaptureState()) != "0";
        }
        catch { return false; }
    }

    public override void ApplyOption(string optionId) => Set("SCHEME_CURRENT", optionId);

    public override void RestoreState(string rawState)
    {
        var scheme = rawState.Contains('|') && Guid.TryParse(rawState[..rawState.IndexOf('|')], out var g) ? g.ToString("D") : "SCHEME_CURRENT";
        Set(scheme, ValuePart(rawState));
    }

    private static void Set(string scheme, string value)
    {
        if (!int.TryParse(value, out var v) || v is < 0 or > 3) throw new TweakException($"'{value}' is not a valid Wi-Fi power mode.");
        var result = ProcessRunner.RunSystemTool("powercfg.exe", $"/setacvalueindex {scheme} {SubGroup} {Setting} {v}");
        if (!result.Succeeded) throw new TweakException($"powercfg refused the change: {result.Error}".Trim());
        // Re-activating the current plan makes Windows apply the new index now.
        ProcessRunner.RunSystemTool("powercfg.exe", "/setactive SCHEME_CURRENT");
    }
}
