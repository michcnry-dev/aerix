using System.ComponentModel;
using System.Runtime.InteropServices;
using Aerix.Core.Native;

namespace Aerix.Core.Tweaks.Implementations;

/// <summary>Shared helpers for SystemParametersInfo-based tweaks.</summary>
internal static class Spi
{
    public const string DocUrl = "https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-systemparametersinfow";
    public const uint Persist = NativeMethods.SPIF_UPDATEINIFILE | NativeMethods.SPIF_SENDCHANGE;

    public static void Check(bool ok, string action)
    {
        if (!ok) throw new TweakException($"{action} failed: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
    }
}

/// <summary>
/// "Enhance pointer precision" (mouse acceleration). Uses SPI_GETMOUSE / SPI_SETMOUSE,
/// exactly what the Mouse control panel does.
/// </summary>
public sealed class MouseAccelerationTweak : Tweak
{
    public override string Id => "input.mouse-acceleration";
    public override string Name => "Raw mouse movement";
    public override string Summary => "Turns off Windows mouse acceleration for consistent aim.";
    public override string Category => "Gaming";
    public override string Group => "Input";
    public override string Description =>
        "Windows mouse acceleration. When on, the cursor travels further when you move the mouse quickly, so the same " +
        "physical movement can produce different cursor distances. When off, cursor movement scales linearly with mouse movement.";
    public override string Effect =>
        "Changes how the desktop cursor and games that read the Windows cursor respond to mouse speed. " +
        "It does not change frame rate, and games that use raw input ignore this setting.";
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason => "Per-user preference applied instantly and fully reversible.";
    public override string Mechanism => "SystemParametersInfo · SPI_GETMOUSE / SPI_SETMOUSE";
    public override string DocumentationUrl => Spi.DocUrl;
    public override string? RecommendedOptionId => "off";
    public override string? RecommendationReason =>
        "Linear movement makes aim muscle memory consistent. Keep it on if you prefer it for desktop use.";

    private static readonly TweakOption[] Options = { new("off", "Off"), new("on", "On") };
    public override IReadOnlyList<TweakOption> GetOptions() => Options;

    public override string CaptureState()
    {
        var p = new int[3];
        Spi.Check(NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETMOUSE, 0, p, 0), "Reading mouse parameters");
        return $"{p[0]},{p[1]},{p[2]}";
    }

    public override string? MatchOption(string rawState) => Parse(rawState)[2] == 0 ? "off" : "on";

    public override void ApplyOption(string optionId)
    {
        // These are the same values the Mouse control panel writes: 0,0,0 for off and 6,10,1 for on.
        var values = optionId == "off" ? new[] { 0, 0, 0 } : new[] { 6, 10, 1 };
        Write(values);
    }

    public override void RestoreState(string rawState) => Write(Parse(rawState));

    private static void Write(int[] values) =>
        Spi.Check(NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETMOUSE, 0, values, Spi.Persist), "Setting mouse parameters");

    private static int[] Parse(string raw)
    {
        var parts = raw.Split(',').Select(int.Parse).ToArray();
        if (parts.Length != 3) throw new FormatException($"Invalid mouse state '{raw}'.");
        return parts;
    }
}

/// <summary>
/// Base class for the keyboard shortcuts that turn on Sticky, Filter and Toggle Keys.
/// Only the shortcut flag (…F_HOTKEYACTIVE) is changed; the accessibility feature itself
/// stays available in Settings → Accessibility → Keyboard.
/// </summary>
public abstract class AccessibilityShortcutTweak : Tweak
{
    public override string Category => "Gaming";
    public override string Group => "Input";
    public override bool IsRecommended => true;
    public override RiskLevel Risk => RiskLevel.Low;
    public override string RiskReason =>
        "Per-user and reversible. The accessibility feature remains available from Settings; only the keyboard shortcut is affected.";
    public override string DocumentationUrl => Spi.DocUrl;
    public override string Effect =>
        "Stops a pop-up (which can minimise a full-screen game) from appearing when the shortcut is pressed by accident. No effect on frame rate.";
    public override string? RecommendedOptionId => "disabled";
    public override string? RecommendationReason =>
        "Keep it enabled if you use this accessibility feature via the keyboard shortcut.";

    private static readonly TweakOption[] Options = { new("disabled", "Shortcut off"), new("enabled", "Shortcut on") };
    public override IReadOnlyList<TweakOption> GetOptions() => Options;

    protected abstract uint ReadFlags();
    protected abstract void WriteFlags(uint flags);

    public override string CaptureState() => ReadFlags().ToString();

    public override string? MatchOption(string rawState) =>
        (uint.Parse(rawState) & NativeMethods.HOTKEYACTIVE) != 0 ? "enabled" : "disabled";

    public override void ApplyOption(string optionId)
    {
        var flags = ReadFlags();
        flags = optionId == "enabled" ? flags | NativeMethods.HOTKEYACTIVE : flags & ~NativeMethods.HOTKEYACTIVE;
        WriteFlags(flags);
    }

    public override void RestoreState(string rawState) => WriteFlags(uint.Parse(rawState));
}

/// <summary>Shift pressed five times → Sticky Keys prompt.</summary>
public sealed class StickyKeysShortcutTweak : AccessibilityShortcutTweak
{
    public override string Id => "input.sticky-keys-shortcut";
    public override string Name => "Block Sticky Keys pop-up";
    public override string Summary => "Pressing Shift five times no longer interrupts your game.";
    public override string Description =>
        "Pressing Shift five times opens the Sticky Keys prompt. Games that use Shift for sprinting or crouching can trigger it by accident.";
    public override string Mechanism => "SystemParametersInfo · SPI_GETSTICKYKEYS / SPI_SETSTICKYKEYS (SKF_HOTKEYACTIVE)";

    protected override uint ReadFlags()
    {
        var s = new NativeMethods.STICKYKEYS { cbSize = (uint)Marshal.SizeOf<NativeMethods.STICKYKEYS>() };
        Spi.Check(NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETSTICKYKEYS, s.cbSize, ref s, 0), "Reading Sticky Keys");
        return s.dwFlags;
    }

    protected override void WriteFlags(uint flags)
    {
        var s = new NativeMethods.STICKYKEYS { cbSize = (uint)Marshal.SizeOf<NativeMethods.STICKYKEYS>(), dwFlags = flags };
        Spi.Check(NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETSTICKYKEYS, s.cbSize, ref s, Spi.Persist), "Setting Sticky Keys");
    }
}

/// <summary>Right Shift held for eight seconds → Filter Keys prompt.</summary>
public sealed class FilterKeysShortcutTweak : AccessibilityShortcutTweak
{
    public override string Id => "input.filter-keys-shortcut";
    public override string Name => "Block Filter Keys pop-up";
    public override string Summary => "Holding right Shift no longer opens the Filter Keys prompt.";
    public override string Description =>
        "Holding the right Shift key for eight seconds opens the Filter Keys prompt, which can interrupt a game where Shift is held down.";
    public override string Mechanism => "SystemParametersInfo · SPI_GETFILTERKEYS / SPI_SETFILTERKEYS (FKF_HOTKEYACTIVE)";

    private static NativeMethods.FILTERKEYS Read()
    {
        var f = new NativeMethods.FILTERKEYS { cbSize = (uint)Marshal.SizeOf<NativeMethods.FILTERKEYS>() };
        Spi.Check(NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETFILTERKEYS, f.cbSize, ref f, 0), "Reading Filter Keys");
        return f;
    }

    protected override uint ReadFlags() => Read().dwFlags;

    protected override void WriteFlags(uint flags)
    {
        // Keep the user's timing values; only the flags change.
        var f = Read();
        f.dwFlags = flags;
        Spi.Check(NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETFILTERKEYS, f.cbSize, ref f, Spi.Persist), "Setting Filter Keys");
    }
}

/// <summary>Num Lock held for five seconds → Toggle Keys prompt.</summary>
public sealed class ToggleKeysShortcutTweak : AccessibilityShortcutTweak
{
    public override string Id => "input.toggle-keys-shortcut";
    public override string Name => "Block Toggle Keys pop-up";
    public override string Summary => "Holding Num Lock no longer opens the Toggle Keys prompt.";
    public override string Description =>
        "Holding Num Lock for five seconds opens the Toggle Keys prompt. Less common in games, but it can still pull you out of full screen.";
    public override string Mechanism => "SystemParametersInfo · SPI_GETTOGGLEKEYS / SPI_SETTOGGLEKEYS (TKF_HOTKEYACTIVE)";

    protected override uint ReadFlags()
    {
        var t = new NativeMethods.TOGGLEKEYS { cbSize = (uint)Marshal.SizeOf<NativeMethods.TOGGLEKEYS>() };
        Spi.Check(NativeMethods.SystemParametersInfo(NativeMethods.SPI_GETTOGGLEKEYS, t.cbSize, ref t, 0), "Reading Toggle Keys");
        return t.dwFlags;
    }

    protected override void WriteFlags(uint flags)
    {
        var t = new NativeMethods.TOGGLEKEYS { cbSize = (uint)Marshal.SizeOf<NativeMethods.TOGGLEKEYS>(), dwFlags = flags };
        Spi.Check(NativeMethods.SystemParametersInfo(NativeMethods.SPI_SETTOGGLEKEYS, t.cbSize, ref t, Spi.Persist), "Setting Toggle Keys");
    }
}
