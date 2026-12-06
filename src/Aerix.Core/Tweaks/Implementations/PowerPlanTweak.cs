using System.Text.RegularExpressions;
using Aerix.Core.Common;

namespace Aerix.Core.Tweaks.Implementations;

/// <summary>
/// Active power plan, read and set with the documented powercfg tool
/// (powercfg /list, /getactivescheme, /setactive). Works without administrator rights.
/// </summary>
public sealed partial class PowerPlanTweak : Tweak
{
    private IReadOnlyList<TweakOption>? _cache;
    private DateTime _cacheTime;

    public override string Id => "power.active-plan";
    public override string Name => "Power plan";
    public override string Summary => "High performance keeps clocks up when idle; Balanced saves power. Benchmark to compare.";
    public override string Category => "Gaming";
    public override string Group => "Power";
    public override string Description =>
        "Windows power plans control processor minimum state, core parking, sleep timers and PCIe link power. " +
        "The plans listed here are the ones installed on this PC (including any created by your PC manufacturer).";
    public override string Effect =>
        "'High performance' keeps the CPU at higher clocks when idle, which uses more power and produces more heat. " +
        "Whether it changes frame rate depends on your hardware and game; on many modern desktops Balanced already boosts " +
        "fully under load. Measure with your own benchmark before and after.";
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason =>
        "Fully reversible. On laptops a high-performance plan shortens battery life and raises temperatures.";
    public override string Mechanism => "powercfg /list · /getactivescheme · /setactive <GUID>";
    public override string DocumentationUrl =>
        "https://learn.microsoft.com/windows-hardware/design/device-experiences/powercfg-command-line-options";
    public override string? ApplyNote => "Takes effect immediately.";

    [GeneratedRegex(@"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s+\((.+?)\)")]
    private static partial Regex SchemeLine();

    public override IReadOnlyList<TweakOption> GetOptions()
    {
        if (_cache != null && DateTime.Now - _cacheTime < TimeSpan.FromSeconds(3)) return _cache;

        var result = ProcessRunner.RunSystemTool("powercfg.exe", "/list");
        if (!result.Succeeded) throw new TweakException($"powercfg /list failed: {result.Error}");

        _cache = SchemeLine().Matches(result.Output)
            .Select(m => new TweakOption(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value.Trim()))
            .DistinctBy(o => o.Id)
            .ToList();
        _cacheTime = DateTime.Now;
        return _cache;
    }

    public override bool IsAvailable(out string reason)
    {
        try
        {
            if (GetOptions().Count < 2)
            {
                reason = "Only one power plan is installed. On Modern Standby PCs Windows exposes just 'Balanced'; " +
                         "use Settings → System → Power → Power mode instead.";
                return false;
            }
        }
        catch (Exception ex)
        {
            reason = ex.Message;
            return false;
        }
        reason = "";
        return true;
    }

    public override string CaptureState()
    {
        var result = ProcessRunner.RunSystemTool("powercfg.exe", "/getactivescheme");
        var match = SchemeLine().Match(result.Output);
        if (!result.Succeeded || !match.Success) throw new TweakException("Could not read the active power plan.");
        return match.Groups[1].Value.ToLowerInvariant();
    }

    public override string? MatchOption(string rawState) =>
        GetOptions().Any(o => o.Id == rawState) ? rawState : null;

    public override string DescribeState(string rawState) =>
        GetOptions().FirstOrDefault(o => o.Id == rawState)?.Label ?? rawState;

    public override void ApplyOption(string optionId) => SetActive(optionId);
    public override void RestoreState(string rawState) => SetActive(rawState);

    private void SetActive(string guid)
    {
        if (!Guid.TryParse(guid, out var parsed)) throw new TweakException($"'{guid}' is not a valid power plan GUID.");
        var result = ProcessRunner.RunSystemTool("powercfg.exe", $"/setactive {parsed:D}");
        _cache = null;
        if (!result.Succeeded)
            throw new TweakException($"powercfg could not activate the plan: {(string.IsNullOrEmpty(result.Error) ? result.Output : result.Error)}");
    }
}
