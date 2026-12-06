using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Aerix.Core.Logging;
using Aerix.Core.Settings;
using Microsoft.Win32;

namespace Aerix.App.Services;

/// <summary>
/// Light/dark appearance and the Windows 11 glass backdrop.
///
/// The palette lives in Themes/Light.xaml and Themes/Dark.xaml, which define the same keys.
/// The active one is always the first merged dictionary of Application.Resources and every
/// usage is a DynamicResource, so swapping it re-themes the whole UI instantly.
/// </summary>
public sealed class ThemeService
{
    private static readonly Uri LightUri = new("Themes/Light.xaml", UriKind.Relative);
    private static readonly Uri DarkUri = new("Themes/Dark.xaml", UriKind.Relative);

    private readonly List<Window> _windows = new();
    private AppTheme _preference = AppTheme.System;
    private bool _applied;

    public ThemeService()
    {
        // Follow Windows live when the preference is "System".
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            // Many unrelated settings broadcast this; only re-theme when light/dark really changed.
            if (e.Category == UserPreferenceCategory.General && _preference == AppTheme.System && _applied
                && WindowsUsesLightTheme() == IsDark)
                Application.Current?.Dispatcher.BeginInvoke(() => Apply(AppTheme.System));
        };
    }

    /// <summary>True while the dark palette is active.</summary>
    public bool IsDark { get; private set; }

    /// <summary>
    /// UI animations follow the Windows "Animation effects" setting, so users who turn
    /// animations off (or apply AERIX's "Reduce animations") get a static UI here too.
    /// </summary>
    public static bool AnimationsEnabled => SystemParameters.ClientAreaAnimation;

    public event Action? ThemeChanged;

    /// <summary>Raised just before the palette is swapped (not on the first apply at startup).</summary>
    public event Action? ThemeChanging;

    public void Apply(AppTheme preference)
    {
        _preference = preference;
        var dark = preference switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => !WindowsUsesLightTheme()
        };

        if (_applied && dark == IsDark) return;
        // Lets windows take a picture of the old look so they can fade it out over the new one.
        if (_applied) ThemeChanging?.Invoke();
        _applied = true;

        var merged = Application.Current.Resources.MergedDictionaries;
        var palette = new ResourceDictionary { Source = dark ? DarkUri : LightUri };
        if (merged.Count > 0 && merged[0].Source is { } src && (src.OriginalString.EndsWith("Light.xaml") || src.OriginalString.EndsWith("Dark.xaml")))
            merged[0] = palette;
        else
            merged.Insert(0, palette);

        IsDark = dark;
        ApplyAccentResources();
        foreach (var w in _windows) SetDarkTitleMode(w, dark);
        ThemeChanged?.Invoke();
    }

    // ------------------------------------------------------------------ AERIX Pro accent themes

    private const string AccentMarkerKey = "AerixAccentOverride";
    private Aerix.Core.Pro.AccentTheme? _accent;

    /// <summary>The AERIX Pro accent in use, or null for the standard aqua.</summary>
    public Aerix.Core.Pro.AccentTheme? Accent => _accent;

    /// <summary>Switches the accent colour (null = standard aqua). Works in light and dark mode.</summary>
    public void ApplyAccent(Aerix.Core.Pro.AccentTheme? accent)
    {
        _accent = accent;
        if (_applied) ApplyAccentResources();
    }

    /// <summary>
    /// Overrides the palette's accent keys with a dictionary added after it (later merged
    /// dictionaries win). Every usage is a DynamicResource, so the whole UI updates at once.
    /// </summary>
    private void ApplyAccentResources()
    {
        var merged = Application.Current.Resources.MergedDictionaries;
        for (var i = merged.Count - 1; i >= 0; i--)
            if (merged[i].Contains(AccentMarkerKey)) merged.RemoveAt(i);
        if (_accent == null) return;

        try
        {
            var main = Parse(_accent.Accent);
            var light = Parse(_accent.AccentLight);
            var deep = Parse(_accent.AccentDeep);

            var d = new ResourceDictionary { [AccentMarkerKey] = true };
            d["AccentColor"] = main;
            d["AccentBrush"] = Frozen(new SolidColorBrush(main));
            d["AccentTextBrush"] = Frozen(new SolidColorBrush(IsDark ? light : deep));
            d["AccentSoftBrush"] = Frozen(new SolidColorBrush(Color.FromArgb(IsDark ? (byte)0x26 : (byte)0x1A, main.R, main.G, main.B)));
            var gradient = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
            gradient.GradientStops.Add(new GradientStop(IsDark ? light : main, 0));
            gradient.GradientStops.Add(new GradientStop(IsDark ? main : deep, 1));
            d["AccentGradientBrush"] = Frozen(gradient);
            d["TextOnAccentBrush"] = Frozen(new SolidColorBrush(IsDark ? Color.FromRgb(0x0B, 0x14, 0x18) : Colors.White));
            merged.Add(d);
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
            Log.Warning($"Accent theme '{_accent.Id}' has an invalid colour.", ex);
        }

        static Color Parse(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
    }

    /// <summary>
    /// Enables the Acrylic system backdrop on Windows 11 22H2+ (documented DWMWA_SYSTEMBACKDROP_TYPE).
    /// Returns false on older systems, where the window paints its own gradient instead.
    /// Call from SourceInitialized.
    /// </summary>
    public bool AttachWindow(Window window, bool useBackdrop = true)
    {
        _windows.Add(window);
        window.Closed += (_, _) => _windows.Remove(window);

        var hwnd = new WindowInteropHelper(window).Handle;
        SetDarkTitleMode(window, IsDark);
        // See-through windows (AllowsTransparency) draw their own glass; a system backdrop would make them opaque.
        if (!useBackdrop) return false;

        try
        {
            int corner = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }

        if (Environment.OSVersion.Version.Build < 22621) return false;

        try
        {
            // Let DWM draw behind the whole client area.
            if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: { } target })
                target.BackgroundColor = Colors.Transparent;
            var margins = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);

            int backdrop = 3; // DWMSBT_TRANSIENTWINDOW (Acrylic)
            var hr = DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            if (hr != 0)
            {
                Log.Info($"Acrylic backdrop not available (0x{hr:X8}); using painted background.");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning("Could not enable the window backdrop.", ex);
            return false;
        }
    }

    private static void SetDarkTitleMode(Window window, bool dark)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            int value = dark ? 1 : 0;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref value, sizeof(int));
        }
        catch
        {
            // Not supported on this Windows version; the acrylic tint will simply stay light.
        }
    }

    /// <summary>Reads the documented personalisation value (1 = apps use light theme).</summary>
    private static bool WindowsUsesLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is not int v || v != 0;
        }
        catch
        {
            return true;
        }
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);
}
