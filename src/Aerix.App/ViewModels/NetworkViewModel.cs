using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows.Input;
using System.Windows.Threading;
using Aerix.App.Converters;
using Aerix.App.Mvvm;
using Aerix.App.Services;
using Aerix.Core.Games;
using Aerix.Core.Logging;
using Aerix.Core.Network;
using Aerix.Core.Tweaks.Implementations;

namespace Aerix.App.ViewModels;

/// <summary>One server in the DNS speed test.</summary>
public sealed class DnsResultViewModel : ObservableObject
{
    private string _timeText = "…";
    private double _barFraction;
    private bool _isFastest;

    public DnsResultViewModel(string label, string server, bool isCurrent)
    {
        Label = label;
        Server = server;
        IsCurrent = isCurrent;
    }

    public string Label { get; }
    public string Server { get; }
    public bool IsCurrent { get; }
    public double? Median { get; set; }
    public string TimeText { get => _timeText; set => SetProperty(ref _timeText, value); }
    /// <summary>0–1, for the bar behind the result (shorter is faster).</summary>
    public double BarFraction { get => _barFraction; set => SetProperty(ref _barFraction, value); }
    public bool IsFastest { get => _isFastest; set => SetProperty(ref _isFastest, value); }
}

/// <summary>
/// The Network tab: live connection monitor (ping graph, jitter, loss, stability, usage),
/// adapters, DNS choice with a speed test, adapter power settings and a read-only TCP check.
/// The monitor only runs while the tab is open.
/// </summary>
public sealed class NetworkViewModel : ObservableObject
{
    private const int Window = 60;

    private readonly AppServices _services;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly List<double?> _window = new();
    private readonly Stopwatch _usageClock = new();
    private Ping? _ping;
    private bool _pinging;
    private long _lastReceived = -1, _lastSent = -1;
    private NetworkInterface? _primary;

    private bool _isMonitoring;
    private string _monitorTarget = "Internet";
    private string _nowText = "—";
    private string _averageText = "—", _rangeText = "—", _jitterText = "—", _lossText = "—";
    private string _stabilityText = "Not running";
    private string _stabilityAdvice = "Start the monitor to watch your connection live while you play or download.";
    private Stability _stability = Stability.Measuring;
    private string _downloadText = "—", _uploadText = "—";
    private double _graphMaximum = 50;
    private string _graphScaleText = "50 ms";
    private string _dnsTestText = "Compares how fast each DNS server answers from your connection.";
    private bool _dnsTesting;
    private string _tcpSummary = "Checking…";
    private string _connectionText = "";

    public NetworkViewModel(AppServices services)
    {
        _services = services;
        _timer.Tick += async (_, _) => await TickAsync();

        var network = services.Tweaks.Tweaks.Where(t => t.Category == "Network").ToList();
        DnsRows = network.OfType<DnsServerTweak>().Select(t => new TweakRowViewModel(t, services)).ToList();
        PowerRows = network.Where(t => t is AdapterPowerSavingTweak or WifiPowerSavingTweak)
            .Select(t => new TweakRowViewModel(t, services)).ToList();

        MonitorCommand = new RelayCommand(ToggleMonitor);
        DnsTestCommand = new AsyncRelayCommand(RunDnsTestAsync, () => !_dnsTesting);
        FlushDnsCommand = new AsyncRelayCommand(FlushDnsAsync);
    }

    // ------------------------------------------------------------------ connection monitor

    public ObservableCollection<double> Samples { get; } = new();
    public IReadOnlyList<string> MonitorTargets { get; } = new[] { "Router", "Internet" };
    public ICommand MonitorCommand { get; }

    public string MonitorTarget
    {
        get => _monitorTarget;
        set
        {
            if (value == null || !SetProperty(ref _monitorTarget, value)) return;
            ResetWindow();
            OnPropertyChanged(nameof(TargetHint));
        }
    }

    public string TargetHint => MonitorTarget == "Router"
        ? "Pings your router: shows problems inside your home network (Wi-Fi, cables)."
        : "Pings 1.1.1.1: shows the whole path to the internet. Game-server ping also depends on where the server is.";

    public bool IsMonitoring
    {
        get => _isMonitoring;
        private set { if (SetProperty(ref _isMonitoring, value)) OnPropertyChanged(nameof(MonitorButtonText)); }
    }

    public string MonitorButtonText => IsMonitoring ? "Stop" : "Start";
    public string NowText { get => _nowText; private set => SetProperty(ref _nowText, value); }
    public string AverageText { get => _averageText; private set => SetProperty(ref _averageText, value); }
    public string RangeText { get => _rangeText; private set => SetProperty(ref _rangeText, value); }
    public string JitterText { get => _jitterText; private set => SetProperty(ref _jitterText, value); }
    public string LossText { get => _lossText; private set => SetProperty(ref _lossText, value); }
    public string StabilityText { get => _stabilityText; private set => SetProperty(ref _stabilityText, value); }
    public string StabilityAdvice { get => _stabilityAdvice; private set => SetProperty(ref _stabilityAdvice, value); }
    public bool IsStable => _stability == Stability.Stable && IsMonitoring;
    public bool IsUnstable => _stability is Stability.Unstable or Stability.Offline && IsMonitoring;
    public bool IsSpiky => _stability == Stability.Spiky && IsMonitoring;
    public string DownloadText { get => _downloadText; private set => SetProperty(ref _downloadText, value); }
    public string UploadText { get => _uploadText; private set => SetProperty(ref _uploadText, value); }
    public double GraphMaximum { get => _graphMaximum; private set => SetProperty(ref _graphMaximum, value); }
    public string GraphScaleText { get => _graphScaleText; private set => SetProperty(ref _graphScaleText, value); }
    public string ConnectionText { get => _connectionText; private set => SetProperty(ref _connectionText, value); }

    private void ToggleMonitor()
    {
        if (IsMonitoring) Stop();
        else Start();
    }

    public void Start()
    {
        _primary = DnsServerTweak.PrimaryInterface();
        _ping ??= new Ping();
        ResetWindow();
        _lastReceived = _lastSent = -1;
        IsMonitoring = true;
        StabilityText = ConnectionStats.Describe(Stability.Measuring);
        StabilityAdvice = ConnectionStats.Advice(Stability.Measuring, false);
        _timer.Start();
        _ = TickAsync();
    }

    /// <summary>Stops pinging (called when leaving the tab or the page).</summary>
    public void Stop()
    {
        _timer.Stop();
        if (!IsMonitoring) return;
        IsMonitoring = false;
        StabilityText = "Paused";
        StabilityAdvice = "The monitor only runs while this tab is open. Press Start to measure again.";
        UpdateStabilityFlags();
    }

    private void ResetWindow()
    {
        _window.Clear();
        Samples.Clear();
        NowText = AverageText = RangeText = JitterText = LossText = "—";
        _stability = Stability.Measuring;
        if (IsMonitoring)
        {
            StabilityText = ConnectionStats.Describe(Stability.Measuring);
            StabilityAdvice = ConnectionStats.Advice(Stability.Measuring, false);
        }
        UpdateStabilityFlags();
    }

    private string? CurrentHost() => MonitorTarget == "Router" ? _services.Network.GetDefaultGateway() : "1.1.1.1";

    private async Task TickAsync()
    {
        UpdateUsage();
        if (_pinging || _ping == null) return;
        _pinging = true;
        try
        {
            var host = CurrentHost();
            double? rtt = null;
            if (host != null)
            {
                try
                {
                    var reply = await _ping.SendPingAsync(host, 1000);
                    if (reply.Status == IPStatus.Success) rtt = reply.RoundtripTime;
                }
                catch (PingException) { }
            }
            if (!IsMonitoring) return;

            _window.Add(rtt);
            if (_window.Count > Window) _window.RemoveAt(0);
            if (rtt != null)
            {
                Samples.Add(rtt.Value);
                if (Samples.Count > Window) Samples.RemoveAt(0);
            }

            var s = ConnectionStats.Compute(_window);
            NowText = rtt is { } r ? $"{r:0} ms" : "timeout";
            AverageText = s.Average is { } a ? $"{a:0} ms" : "—";
            RangeText = s.Min is { } min && s.Max is { } max ? $"{min:0}–{max:0} ms" : "—";
            JitterText = s.Jitter is { } j ? $"{j:0.#} ms" : "—";
            LossText = $"{s.LossPercent:0.#}%";
            _stability = s.Stability;
            StabilityText = ConnectionStats.Describe(s.Stability);
            StabilityAdvice = ConnectionStats.Advice(s.Stability, _primary?.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
            UpdateStabilityFlags();

            // Round the graph's scale up to a tidy number so it doesn't jump every second.
            var peak = Samples.Count > 0 ? Samples.Max() : 0;
            var scale = new[] { 20.0, 50, 100, 200, 500, 1000 }.FirstOrDefault(v => v >= peak * 1.15, 1000);
            GraphMaximum = scale;
            GraphScaleText = $"{scale:0} ms";
        }
        finally
        {
            _pinging = false;
        }
    }

    private void UpdateStabilityFlags()
    {
        OnPropertyChanged(nameof(IsStable));
        OnPropertyChanged(nameof(IsUnstable));
        OnPropertyChanged(nameof(IsSpiky));
    }

    /// <summary>Download/upload rate of the main adapter, from Windows' interface byte counters.</summary>
    private void UpdateUsage()
    {
        if (_primary == null) { DownloadText = UploadText = "—"; return; }
        try
        {
            var stats = _primary.GetIPStatistics();
            var elapsed = _usageClock.Elapsed.TotalSeconds;
            if (_lastReceived >= 0 && elapsed > 0.2)
            {
                DownloadText = Rate((stats.BytesReceived - _lastReceived) / elapsed);
                UploadText = Rate((stats.BytesSent - _lastSent) / elapsed);
            }
            _lastReceived = stats.BytesReceived;
            _lastSent = stats.BytesSent;
            _usageClock.Restart();
        }
        catch (NetworkInformationException)
        {
            DownloadText = UploadText = "—";
        }
    }

    /// <summary>Bytes per second as megabits or kilobits per second (how connection speeds are quoted).</summary>
    public static string Rate(double bytesPerSecond)
    {
        var bits = Math.Max(0, bytesPerSecond) * 8;
        return bits >= 1_000_000 ? $"{bits / 1_000_000:0.0} Mbps" : $"{bits / 1000:0} kbps";
    }

    // ------------------------------------------------------------------ adapters, DNS, power, TCP

    public ObservableCollection<AdapterViewModel> Adapters { get; } = new();
    public IReadOnlyList<TweakRowViewModel> DnsRows { get; }
    public IReadOnlyList<TweakRowViewModel> PowerRows { get; }
    public ObservableCollection<DnsResultViewModel> DnsResults { get; } = new();
    public ObservableCollection<CheckViewModel> TcpChecks { get; } = new();
    public ObservableCollection<string> Tips { get; } = new();
    public ICommand DnsTestCommand { get; }
    public ICommand FlushDnsCommand { get; }
    public string DnsTestText { get => _dnsTestText; private set => SetProperty(ref _dnsTestText, value); }
    public string TcpSummary { get => _tcpSummary; private set => SetProperty(ref _tcpSummary, value); }
    public bool HasPowerRows => PowerRows.Count > 0;

    public async Task LoadAsync()
    {
        if (!IsMonitoring) Start();
        await Task.WhenAll(LoadAdaptersAsync(),
            Task.WhenAll(DnsRows.Concat(PowerRows).Select(r => r.RefreshAsync())),
            LoadTcpAsync());
    }

    private async Task LoadAdaptersAsync()
    {
        try
        {
            var adapters = await Task.Run(_services.Network.GetActiveAdapters);
            Adapters.Clear();
            foreach (var a in adapters)
            {
                var rows = new List<DialogDetail>
                {
                    new("Speed", a.SpeedBitsPerSecond > 0 ? FormatSpeed(a.SpeedBitsPerSecond) : "Unknown"),
                    new("IP address", a.Addresses.Count > 0 ? string.Join(", ", a.Addresses) : "—"),
                    new("Gateway", a.Gateways.Count > 0 ? string.Join(", ", a.Gateways) : "—"),
                    new("DNS servers", a.DnsServers.Count > 0 ? string.Join(", ", a.DnsServers) : "—"),
                };
                Adapters.Add(new AdapterViewModel(a.Name, a.Kind, rows));
            }

            var main = adapters.FirstOrDefault(a => a.Gateways.Count > 0);
            ConnectionText = main == null ? "No internet connection found."
                : $"{main.Kind} · {main.Name}" + (main.SpeedBitsPerSecond > 0 ? $" · {FormatSpeed(main.SpeedBitsPerSecond)} link" : "");

            Tips.Clear();
            var wireless = main?.Kind == "Wi-Fi";
            if (main == null) Tips.Add("No active network connection found.");
            else if (wireless) Tips.Add("You're on Wi-Fi. A cable usually gives steadier ping in online games than any setting can.");
            Tips.Add("Close downloads, cloud sync and video streams on this network while you play.");
            Tips.Add("AERIX does not change hidden network settings to \"reduce ping\". Ping mostly depends on your connection and how far away the game server is.");
        }
        catch (Exception ex)
        {
            Log.Warning("Could not read network adapters.", ex);
        }
    }

    private async Task LoadTcpAsync()
    {
        var settings = await Task.Run(TcpInspector.Read);
        TcpChecks.Clear();
        if (settings == null)
        {
            TcpSummary = "Windows didn't report its TCP settings on this PC.";
            return;
        }
        var checks = TcpInspector.Check(settings);
        foreach (var c in checks.OrderBy(c => c.Status == CheckStatus.Suggestion ? 0 : 1)) TcpChecks.Add(new CheckViewModel(c));
        var changed = checks.Count(c => c.Status == CheckStatus.Suggestion);
        TcpSummary = changed == 0
            ? "All at Windows defaults, which are the right choice for gaming. AERIX only reads these."
            : $"{changed} setting{(changed == 1 ? " was" : "s were")} changed from the Windows default, probably by a tweak tool. AERIX only reads these; each shows how to reset it.";
    }

    private async Task RunDnsTestAsync()
    {
        _dnsTesting = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            DnsResults.Clear();
            var current = await Task.Run(() =>
            {
                try
                {
                    return DnsServerTweak.PrimaryInterface()?.GetIPProperties().DnsAddresses
                        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)?.ToString();
                }
                catch { return null; }
            });

            if (current != null)
            {
                var known = DnsBenchmark.Providers.FirstOrDefault(p => p.IPv4.Contains(current));
                DnsResults.Add(new DnsResultViewModel(known == null ? "Current (automatic)" : $"Current ({known.Name})", current, true));
            }
            foreach (var p in DnsBenchmark.Providers.Where(p => current == null || !p.IPv4.Contains(current)))
                DnsResults.Add(new DnsResultViewModel(p.Name, p.IPv4[0], false));

            DnsTestText = "Testing… (a few seconds)";
            foreach (var row in DnsResults)
            {
                var result = await DnsBenchmark.MeasureAsync(row.Label, row.Server);
                row.Median = result.MedianMs;
                row.TimeText = result.MedianMs is { } ms
                    ? $"{ms:0} ms" + (result.Answered < result.Asked ? $" · {result.Asked - result.Answered} no reply" : "")
                    : "No reply";
            }

            var answered = DnsResults.Where(r => r.Median != null).ToList();
            if (answered.Count == 0)
            {
                DnsTestText = "No server answered. Your network may block direct DNS queries (some routers and firewalls do).";
                return;
            }
            var slowest = answered.Max(r => r.Median!.Value);
            foreach (var r in answered) r.BarFraction = Math.Max(0.04, r.Median!.Value / Math.Max(slowest, 1));
            var fastest = answered.MinBy(r => r.Median!.Value)!;
            fastest.IsFastest = true;
            var currentRow = DnsResults.FirstOrDefault(r => r.IsCurrent);
            DnsTestText = currentRow?.Median is { } cur && cur - fastest.Median!.Value < 10
                ? $"Your current DNS is already within 10 ms of the fastest, so changing it won't make a noticeable difference."
                : $"{fastest.Label} answered fastest from your connection. Differences under ~10 ms aren't noticeable.";
        }
        catch (Exception ex)
        {
            Log.Warning("DNS speed test failed.", ex);
            DnsTestText = "The DNS test could not run.";
        }
        finally
        {
            _dnsTesting = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task FlushDnsAsync()
    {
        var ok = _services.Dialogs.Confirm(
            "Clear DNS cache?",
            "Windows forgets the addresses it has looked up and asks again next time. Useful when a site or game server " +
            "has moved. It does not make your connection faster.",
            "Clear", DialogKind.Info);
        if (!ok) return;

        var result = await Task.Run(_services.Network.FlushDnsCache);
        if (result.ExitCode == 0) _services.Notifications.Success("DNS cache cleared.");
        else _services.Notifications.Error("Windows could not clear the DNS cache.");
    }

    private static string FormatSpeed(long bps) =>
        bps >= 1_000_000_000 ? $"{bps / 1_000_000_000.0:0.#} Gbps" : $"{bps / 1_000_000.0:0} Mbps";
}
