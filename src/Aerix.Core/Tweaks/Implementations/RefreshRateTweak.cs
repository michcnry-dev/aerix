using System.Runtime.InteropServices;
using Aerix.Core.Native;

namespace Aerix.Core.Tweaks.Implementations;

/// <summary>
/// Runs every monitor at the highest refresh rate it supports at its current resolution.
/// Windows often leaves high-refresh monitors at 60 Hz (new cable, driver update, first setup).
/// Uses the documented EnumDisplaySettings / ChangeDisplaySettingsEx APIs; each mode is
/// tested with CDS_TEST before it is applied. Only shown when a monitor is below its maximum.
/// </summary>
public sealed class RefreshRateTweak : Tweak
{
    private const int DM_INTERLACED = 0x2;

    public override string Id => "display.max-refresh";
    public override string Name => "Use your monitor's full refresh rate";
    public override string Summary => "A monitor is running below the refresh rate it supports.";
    public override string Category => "Gaming";
    public override string Group => "Display";
    public override bool IsRecommended => true;
    public override string? RecommendedOptionId => "max";
    public override string Description =>
        "Sets each monitor to the highest refresh rate the driver offers at its current resolution, " +
        "the same as Settings → Display → Advanced display → Choose a refresh rate.";
    public override string Effect =>
        "A higher refresh rate shows new frames sooner, which makes motion smoother and reduces the delay between your " +
        "input and what you see — but only when the game renders more frames than the old refresh rate.";
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason =>
        "Only modes the display driver reports are used, and each is tested first. The screen may flicker once.";
    public override string Mechanism => "EnumDisplaySettings · ChangeDisplaySettingsEx (DM_DISPLAYFREQUENCY)";
    public override string DocumentationUrl =>
        "https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-changedisplaysettingsexw";
    public override string? RecommendationReason =>
        "Running a 144 Hz monitor at 60 Hz throws away most of what it can show.";

    private static readonly TweakOption[] Options =
    {
        new("below", "Below the highest rate"),
        new("max", "Highest refresh rate"),
    };
    public override IReadOnlyList<TweakOption> GetOptions() => Options;

    public override bool IsApplicable() => Displays().Any(d => d.Max > d.Current + 1);

    /// <summary>Raw state: "\\.\DISPLAY1=60;\\.\DISPLAY2=144".</summary>
    public override string CaptureState() =>
        string.Join(";", Displays().Select(d => $"{d.Name}={d.Current}"));

    public override string? MatchOption(string rawState)
    {
        var current = Parse(rawState);
        var displays = Displays();
        return displays.All(d => current.TryGetValue(d.Name, out var hz) && hz >= d.Max - 1) ? "max" : "below";
    }

    public override string DescribeState(string rawState)
    {
        var parts = Parse(rawState).Values.Select(hz => $"{hz} Hz").ToList();
        return parts.Count == 0 ? "Unknown" : string.Join(", ", parts);
    }

    public override void ApplyOption(string optionId)
    {
        if (optionId != "max")
            throw new TweakException("Pick a lower refresh rate in Windows Settings → Display; AERIX only restores the rate it changed.");
        foreach (var d in Displays().Where(d => d.Max > d.Current))
            SetFrequency(d.Name, d.Max);
    }

    public override void RestoreState(string rawState)
    {
        foreach (var (name, hz) in Parse(rawState))
            if (Displays().FirstOrDefault(d => d.Name == name) is { } d && d.Current != hz)
                SetFrequency(name, hz);
    }

    private static Dictionary<string, int> Parse(string raw) =>
        raw.Split(';', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Split('='))
            .Where(p => p.Length == 2 && int.TryParse(p[1], out _))
            .ToDictionary(p => p[0], p => int.Parse(p[1]));

    private sealed record Display(string Name, int Current, int Max);

    private static List<Display> Displays()
    {
        var list = new List<Display>();
        var device = new NativeMethods.DISPLAY_DEVICE { cb = Marshal.SizeOf<NativeMethods.DISPLAY_DEVICE>() };
        for (uint i = 0; NativeMethods.EnumDisplayDevices(null, i, ref device, 0); i++)
        {
            if ((device.StateFlags & NativeMethods.DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0)
            {
                var current = NewMode();
                if (NativeMethods.EnumDisplaySettings(device.DeviceName, NativeMethods.ENUM_CURRENT_SETTINGS, ref current))
                    list.Add(new Display(device.DeviceName, current.dmDisplayFrequency, MaxFrequency(device.DeviceName, current)));
            }
            device = new NativeMethods.DISPLAY_DEVICE { cb = Marshal.SizeOf<NativeMethods.DISPLAY_DEVICE>() };
        }
        return list;
    }

    private static int MaxFrequency(string device, NativeMethods.DEVMODE current)
    {
        var max = current.dmDisplayFrequency;
        var mode = NewMode();
        for (var m = 0; NativeMethods.EnumDisplaySettings(device, m, ref mode); m++)
        {
            if (mode.dmPelsWidth == current.dmPelsWidth && mode.dmPelsHeight == current.dmPelsHeight &&
                mode.dmBitsPerPel == current.dmBitsPerPel && (mode.dmDisplayFlags & DM_INTERLACED) == 0)
                max = Math.Max(max, mode.dmDisplayFrequency);
            mode = NewMode();
        }
        return max;
    }

    private static void SetFrequency(string device, int hz)
    {
        var mode = NewMode();
        if (!NativeMethods.EnumDisplaySettings(device, NativeMethods.ENUM_CURRENT_SETTINGS, ref mode))
            throw new TweakException($"Could not read the current mode of {device}.");
        mode.dmDisplayFrequency = hz;
        mode.dmFields = NativeMethods.DM_DISPLAYFREQUENCY;

        var test = NativeMethods.ChangeDisplaySettingsEx(device, ref mode, IntPtr.Zero, NativeMethods.CDS_TEST, IntPtr.Zero);
        if (test != NativeMethods.DISP_CHANGE_SUCCESSFUL)
            throw new TweakException($"The display driver rejected {hz} Hz on {device} (code {test}). Nothing was changed.");

        var result = NativeMethods.ChangeDisplaySettingsEx(device, ref mode, IntPtr.Zero, NativeMethods.CDS_UPDATEREGISTRY, IntPtr.Zero);
        if (result != NativeMethods.DISP_CHANGE_SUCCESSFUL)
            throw new TweakException($"Could not set {hz} Hz on {device} (code {result}).");
    }

    private static NativeMethods.DEVMODE NewMode() =>
        new() { dmSize = (short)Marshal.SizeOf<NativeMethods.DEVMODE>() };
}
