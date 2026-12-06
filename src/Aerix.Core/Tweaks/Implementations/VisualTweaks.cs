using System.Runtime.InteropServices;
using Aerix.Core.Native;

namespace Aerix.Core.Tweaks.Implementations;

/// <summary>
/// "Animation effects" in Settings → Accessibility → Visual effects (SPI_SETCLIENTAREAANIMATION).
/// </summary>
public sealed class AnimationEffectsTweak : Tweak
{
    public override string Id => "visual.animation-effects";
    public override string Name => "Reduce animations";
    public override string Summary => "Skips fades and transitions in Windows for a snappier desktop.";
    /// <summary>Toggle on = animations off. Optional: purely a matter of taste.</summary>
    public override string? RecommendedOptionId => "off";
    public override string Category => "Windows";
    public override string Group => "Visual effects";
    public override string Description =>
        "Controls fades and transitions in Windows itself (Start menu, windows, Settings). This is the same switch as " +
        "Settings → Accessibility → Visual effects → Animation effects.";
    public override string Effect =>
        "Makes the desktop feel snappier because transitions are skipped. It does not change in-game frame rate; " +
        "games render independently of these desktop animations.";
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason => "Cosmetic, per-user and instantly reversible.";
    public override string Mechanism => "SystemParametersInfo · SPI_GETCLIENTAREAANIMATION / SPI_SETCLIENTAREAANIMATION";
    public override string DocumentationUrl => Spi.DocUrl;

    private static readonly TweakOption[] Options = { new("on", "On"), new("off", "Off") };
    public override IReadOnlyList<TweakOption> GetOptions() => Options;

    public override string CaptureState()
    {
        var value = 0;
        Spi.Check(NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETCLIENTAREAANIMATION, 0, ref value, 0), "Reading animation effects");
        return value != 0 ? "1" : "0";
    }

    public override string? MatchOption(string rawState) => rawState == "1" ? "on" : "off";
    public override void ApplyOption(string optionId) => Write(optionId == "on");
    public override void RestoreState(string rawState) => Write(rawState == "1");

    private static void Write(bool enabled) =>
        Spi.Check(NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETCLIENTAREAANIMATION, 0, (IntPtr)(enabled ? 1 : 0), Spi.Persist),
            "Setting animation effects");
}

/// <summary>
/// The smaller effects from System Properties → Performance Options → Visual Effects: menu and tooltip
/// animations/fades, combo box and list smooth scrolling, selection fade, and window/cursor shadows.
/// Each one is a documented SystemParametersInfo switch; all are captured and restored individually.
/// </summary>
public sealed class LightVisualEffectsTweak : Tweak
{
    private static readonly (string Key, uint Get, uint Set)[] Effects =
    {
        ("menu", NativeMethods.SPI_GETMENUANIMATION, NativeMethods.SPI_SETMENUANIMATION),
        ("menufade", NativeMethods.SPI_GETMENUFADE, NativeMethods.SPI_SETMENUFADE),
        ("combo", NativeMethods.SPI_GETCOMBOBOXANIMATION, NativeMethods.SPI_SETCOMBOBOXANIMATION),
        ("list", NativeMethods.SPI_GETLISTBOXSMOOTHSCROLLING, NativeMethods.SPI_SETLISTBOXSMOOTHSCROLLING),
        ("selfade", NativeMethods.SPI_GETSELECTIONFADE, NativeMethods.SPI_SETSELECTIONFADE),
        ("tip", NativeMethods.SPI_GETTOOLTIPANIMATION, NativeMethods.SPI_SETTOOLTIPANIMATION),
        ("tipfade", NativeMethods.SPI_GETTOOLTIPFADE, NativeMethods.SPI_SETTOOLTIPFADE),
        ("cursorshadow", NativeMethods.SPI_GETCURSORSHADOW, NativeMethods.SPI_SETCURSORSHADOW),
        ("dropshadow", NativeMethods.SPI_GETDROPSHADOW, NativeMethods.SPI_SETDROPSHADOW),
    };

    public override string Id => "visual.light-effects";
    public override string Name => "Lighter visual effects";
    public override string Summary => "Turns off menu and tooltip fades, smooth list scrolling and window shadows.";
    public override string? RecommendedOptionId => "off";
    public override string Category => "Windows";
    public override string Group => "Visual effects";
    public override string Description =>
        "The smaller desktop effects from System Properties → Performance Options → Visual Effects: animated and fading " +
        "menus and tooltips, smooth scrolling in lists and drop-downs, fading selections, and shadows under windows and the " +
        "mouse pointer. Font smoothing and window contents while dragging are left as they are.";
    public override string Effect =>
        "Menus and tooltips appear instantly and the desktop does slightly less drawing, which is most noticeable on older " +
        "or integrated graphics. It does not change in-game frame rate.";
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason => "Cosmetic, per-user and instantly reversible; every effect is restored to its own saved value.";
    public override string Mechanism => "SystemParametersInfo · SPI_SETMENUANIMATION, SPI_SETTOOLTIPANIMATION, SPI_SETDROPSHADOW and related";
    public override string DocumentationUrl => Spi.DocUrl;

    private static readonly TweakOption[] Options = { new("on", "On (Windows default)"), new("off", "Off") };
    public override IReadOnlyList<TweakOption> GetOptions() => Options;

    /// <summary>"menu=1;menufade=1;..." – one entry per effect.</summary>
    public override string CaptureState() => string.Join(";", Effects.Select(e =>
    {
        var value = 0;
        Spi.Check(NativeMethods.SystemParametersInfo(e.Get, 0, ref value, 0), $"Reading {e.Key} effect");
        return $"{e.Key}={(value != 0 ? 1 : 0)}";
    }));

    public override string? MatchOption(string rawState)
    {
        var values = Parse(rawState);
        if (values.Values.All(v => !v)) return "off";
        if (values.Values.All(v => v)) return "on";
        return null; // a mix: neither option exactly
    }

    public override string DescribeState(string rawState)
    {
        var values = Parse(rawState);
        var on = values.Count(v => v.Value);
        return on == 0 ? "Off" : on == values.Count ? "On" : $"{on} of {values.Count} on";
    }

    public override bool IsApplicable() => Parse(CaptureState()).Values.Any(v => v);

    public override void ApplyOption(string optionId)
    {
        var enable = optionId == "on";
        foreach (var e in Effects) Write(e.Set, enable, e.Key);
    }

    public override void RestoreState(string rawState)
    {
        var values = Parse(rawState);
        foreach (var e in Effects)
            if (values.TryGetValue(e.Key, out var on)) Write(e.Set, on, e.Key);
    }

    private static void Write(uint set, bool on, string key) =>
        Spi.Check(NativeMethods.SystemParametersInfo(set, 0, (IntPtr)(on ? 1 : 0), Spi.Persist), $"Setting {key} effect");

    private static Dictionary<string, bool> Parse(string raw) => raw
        .Split(';', StringSplitOptions.RemoveEmptyEntries)
        .Select(p => p.Split('=', 2))
        .Where(p => p.Length == 2)
        .ToDictionary(p => p[0], p => p[1] == "1");
}

/// <summary>Minimise / maximise window animation (SPI_SETANIMATION, ANIMATIONINFO.iMinAnimate).</summary>
public sealed class MinimizeAnimationTweak : Tweak
{
    public override string Id => "visual.minimize-animation";
    public override string Name => "Instant minimise and Alt+Tab";
    public override string Summary => "Removes the window zoom animation when switching in and out of games.";
    public override string? RecommendedOptionId => "off";
    public override string Category => "Windows";
    public override string Group => "Visual effects";
    public override string Description =>
        "The zoom animation played when a window is minimised, maximised or restored, including when you Alt+Tab out of " +
        "and back into a game. Same option as System Properties → Performance Options.";
    public override string Effect =>
        "Alt+Tab and minimising feel more immediate. It does not change in-game frame rate.";
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason => "Cosmetic, per-user and instantly reversible.";
    public override string Mechanism => "SystemParametersInfo · SPI_GETANIMATION / SPI_SETANIMATION";
    public override string DocumentationUrl => Spi.DocUrl;

    private static readonly TweakOption[] Options = { new("on", "On"), new("off", "Off") };
    public override IReadOnlyList<TweakOption> GetOptions() => Options;

    public override string CaptureState()
    {
        var info = new NativeMethods.ANIMATIONINFO { cbSize = (uint)Marshal.SizeOf<NativeMethods.ANIMATIONINFO>() };
        Spi.Check(NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETANIMATION, info.cbSize, ref info, 0), "Reading window animation");
        return info.iMinAnimate != 0 ? "1" : "0";
    }

    public override string? MatchOption(string rawState) => rawState == "1" ? "on" : "off";
    public override void ApplyOption(string optionId) => Write(optionId == "on");
    public override void RestoreState(string rawState) => Write(rawState == "1");

    private static void Write(bool enabled)
    {
        var info = new NativeMethods.ANIMATIONINFO
        {
            cbSize = (uint)Marshal.SizeOf<NativeMethods.ANIMATIONINFO>(),
            iMinAnimate = enabled ? 1 : 0
        };
        Spi.Check(NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETANIMATION, info.cbSize, ref info, Spi.Persist), "Setting window animation");
    }
}
