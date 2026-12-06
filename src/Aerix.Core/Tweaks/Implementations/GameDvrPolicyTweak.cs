using Microsoft.Win32;

namespace Aerix.Core.Tweaks.Implementations;

/// <summary>
/// The documented "Windows Game Recording and Broadcasting" group policy
/// (ADMX GameDVR.admx → HKLM\SOFTWARE\Policies\Microsoft\Windows\GameDVR\AllowGameDVR).
/// Requires administrator rights because it applies to every user.
/// </summary>
public sealed class GameDvrPolicyTweak : Tweak
{
    private const string KeyPath = @"SOFTWARE\Policies\Microsoft\Windows\GameDVR";
    private const string ValueName = "AllowGameDVR";
    private const string Absent = "absent";

    public override string Id => "policy.game-dvr";
    public override string Name => "Block background game recording";
    public override string Summary => "System-wide policy that switches off Game Bar recording for every user.";
    /// <summary>Toggle on = recording blocked. Optional: some players use Game Bar clips.</summary>
    public override string? RecommendedOptionId => "disabled";
    public override string Category => "Gaming";
    public override string Group => "Capture";
    public override string Description =>
        "Group policy that allows or blocks Windows game recording (Game Bar captures, 'Record what happened' background " +
        "recording and broadcasting) for every account on this PC. 'Not configured' leaves the choice to each user in Settings.";
    public override string Effect =>
        "Windows notes in Settings → Gaming → Captures that background recording can affect game performance. Blocking " +
        "recording removes that possibility entirely, but also prevents Game Bar screenshots and clips. If you only want " +
        "background recording off for yourself, use the Captures settings page instead — no admin needed.";
    public override RiskLevel Risk => RiskLevel.Medium;
    public override string RiskReason =>
        "Affects all users and disables a Windows feature others on this PC may use. Fully reversible.";
    public override string Mechanism => @"Group policy · HKLM\SOFTWARE\Policies\Microsoft\Windows\GameDVR · AllowGameDVR";
    public override string DocumentationUrl =>
        "https://learn.microsoft.com/windows/client-management/mdm/policy-csp-applicationmanagement#allowgamedvr";
    public override bool RequiresAdmin => true;
    public override string? ApplyNote => "Restart running games for the change to take effect.";

    private static readonly TweakOption[] Options =
    {
        new("notconfigured", "Not configured (Windows default)"),
        new("disabled", "Block recording"),
    };
    public override IReadOnlyList<TweakOption> GetOptions() => Options;

    public override string CaptureState()
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hklm.OpenSubKey(KeyPath);
        return key?.GetValue(ValueName) is int value ? $"dword:{value}" : Absent;
    }

    public override string? MatchOption(string rawState) => rawState switch
    {
        Absent => "notconfigured",
        "dword:0" => "disabled",
        _ => null // e.g. dword:1 (explicitly allowed by another tool or an administrator)
    };

    public override string DescribeState(string rawState) => rawState switch
    {
        Absent => "Not configured (Windows default)",
        "dword:0" => "Block recording",
        "dword:1" => "Explicitly allowed",
        _ => rawState
    };

    public override void ApplyOption(string optionId) => RestoreState(optionId == "disabled" ? "dword:0" : Absent);

    public override void RestoreState(string rawState)
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        if (rawState == Absent)
        {
            using var key = hklm.OpenSubKey(KeyPath, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        if (!rawState.StartsWith("dword:") || !int.TryParse(rawState[6..], out var value))
            throw new TweakException($"Invalid policy state '{rawState}'.");

        using var writable = hklm.CreateSubKey(KeyPath, writable: true)
                             ?? throw new TweakException("Could not open the policy key.");
        writable.SetValue(ValueName, value, RegistryValueKind.DWord);
    }
}
