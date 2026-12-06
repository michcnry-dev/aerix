using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Aerix.App.Services;

namespace Aerix.App.Views;

/// <summary>
/// Application shell. Code-behind is limited to window chrome (caption buttons, maximise
/// padding, glass backdrop), the toast animation and the dialog overlay.
/// </summary>
public partial class MainWindow : Window, IDialogHost
{
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3.5) };

    public MainWindow(NotificationService notifications, ThemeService theme)
    {
        InitializeComponent();
        notifications.Notified += ShowToast;
        _toastTimer.Tick += (_, _) => HideToast();
        StateChanged += (_, _) => UpdateMaximisedLayout();
        // The window is see-through (AllowsTransparency), so no system backdrop; only dark-mode tracking.
        SourceInitialized += (_, _) => theme.AttachWindow(this, useBackdrop: false);
        theme.ThemeChanging += CaptureForThemeFade;
        theme.ThemeChanged += PlayThemeFade;
    }

    /// <summary>
    /// Freezes the current look into an image laid over the window, just before the palette swaps.
    /// Plays even with Windows animations off: it is a short, one-off response to the user's own click.
    /// </summary>
    private void CaptureForThemeFade()
    {
        if (!IsLoaded || Root.ActualWidth < 1 || WindowState == WindowState.Minimized) return;
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
                (int)Math.Ceiling(Root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(Root.ActualHeight * dpi.DpiScaleY),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            bmp.Render(Root);
            bmp.Freeze();
            ThemeFade.BeginAnimation(OpacityProperty, null);
            ThemeFade.Source = bmp;
            ThemeFade.Opacity = 1;
            ThemeFade.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            Aerix.Core.Logging.Log.Debug($"Theme fade skipped: {ex.Message}");
            ThemeFade.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Dissolves the old look away, revealing the new theme (background, logo and all).</summary>
    private void PlayThemeFade()
    {
        if (ThemeFade.Visibility != Visibility.Visible) return;
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(650))
        {
            BeginTime = TimeSpan.FromMilliseconds(40),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut },
        };
        fade.Completed += (_, _) =>
        {
            ThemeFade.Visibility = Visibility.Collapsed;
            ThemeFade.Source = null;
        };
        ThemeFade.BeginAnimation(OpacityProperty, fade);
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    /// <summary>
    /// A borderless window would cover the taskbar when maximised: limit it to the work area,
    /// and square the corners while it fills the screen.
    /// </summary>
    private void UpdateMaximisedLayout()
    {
        var maximised = WindowState == WindowState.Maximized;
        if (maximised)
        {
            var area = SystemParameters.WorkArea;
            MaxWidth = area.Width;
            MaxHeight = area.Height;
        }
        else
        {
            MaxWidth = MaxHeight = double.PositiveInfinity;
        }
        var radius = maximised ? 0 : 22;
        Pane.CornerRadius = new CornerRadius(radius);
        Tint.CornerRadius = new CornerRadius(radius);
        SidebarPane.CornerRadius = new CornerRadius(radius, 0, 0, radius);
        DialogOverlay.CornerRadius = new CornerRadius(radius);
        MaxButton.Content = maximised ? "" : "";
        MaxButton.ToolTip = maximised ? "Restore" : "Maximise";
    }

    public void SetDialogOverlay(bool visible) =>
        DialogOverlay.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

    private void ShowToast(string message, DialogKind kind)
    {
        ToastText.Text = message;
        var (glyph, key) = kind switch
        {
            DialogKind.Success => ("", "SuccessBrush"),
            DialogKind.Warning => ("", "WarningBrush"),
            DialogKind.Danger => ("", "DangerBrush"),
            _ => ("", "AccentTextBrush")
        };
        ToastIcon.Text = glyph;
        ToastIcon.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, key);

        var duration = TimeSpan.FromMilliseconds(ThemeService.AnimationsEnabled ? 220 : 0);
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(1, duration));
        ToastShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(0, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        var duration = TimeSpan.FromMilliseconds(ThemeService.AnimationsEnabled ? 250 : 0);
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, duration));
        ToastShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(20, duration));
    }
}
