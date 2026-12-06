using System.Windows;
using System.Windows.Threading;
using Aerix.App.Services;
using Aerix.App.ViewModels;
using Aerix.App.Views;
using Aerix.Core;
using Aerix.Core.Logging;
using Aerix.Core.Security;

namespace Aerix.App;

/// <summary>Application entry point: logging, global error handling and composition.</summary>
public partial class App : Application
{
    private MainViewModel? _shell;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        Log.Initialize(AppPaths.LogDirectory);
        Log.Info($"AERIX starting. OS {Environment.OSVersion}, elevated={AdminHelper.IsElevated}, data='{AppPaths.DataDirectory}'.");

        // Last-chance error handlers: log everything, keep the UI alive where possible.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Error("Fatal unhandled exception.", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error("Unobserved task exception.", args.Exception);
            args.SetObserved();
        };

        var services = AppServices.Create();
        if (services.IsPro && services.Settings.Current.AccentTheme is { } accentId)
            services.Theme.ApplyAccent(services.ProModule!.AccentThemes.FirstOrDefault(t => t.Id == accentId));
        services.Theme.Apply(services.Settings.Current.Theme);

        _shell = new MainViewModel(services);

        // Optional: "--page <name>" opens a specific page at startup (e.g. --page Gaming).
        var pageIndex = Array.FindIndex(e.Args, a => a.Equals("--page", StringComparison.OrdinalIgnoreCase));
        // "--page Optimization:Startup" also picks a tab.
        if (pageIndex >= 0 && pageIndex + 1 < e.Args.Length)
        {
            var parts = e.Args[pageIndex + 1].Split(':', 2);
            _shell.NavigateTo(parts[0]);
            if (parts.Length == 2)
            {
                if (_shell.CurrentPage is OptimizationViewModel o) o.SelectedTab = parts[1];
                else if (_shell.CurrentPage is GamingViewModel g) g.SelectedTab = parts[1];
            }
        }

        var window = new MainWindow(services.Notifications, services.Theme) { DataContext = _shell };
        services.Dialogs.Owner = window;
        MainWindow = window;
        window.Closing += (_, _) => _shell.Shutdown();
        // Live monitoring pauses while minimised.
        window.StateChanged += (_, _) => _shell.SetWindowVisible(window.WindowState != WindowState.Minimized);

        // "--minimized" is used by the "Start with Windows" entry.
        var minimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (minimized)
        {
            _shell.SetWindowVisible(false);
            window.WindowState = WindowState.Minimized;
        }
        window.Show();

        // Diagnostics: "--snapshot <file.png>" saves the window (with its transparency) after it settles, then exits.
        var snapIndex = Array.FindIndex(e.Args, a => a.Equals("--snapshot", StringComparison.OrdinalIgnoreCase));
        if (snapIndex >= 0 && snapIndex + 1 < e.Args.Length)
        {
            var path = e.Args[snapIndex + 1];
            // "--expand" opens Home's Customize panel and scan details, to check them in a snapshot.
            if (e.Args.Any(a => a.Equals("--expand", StringComparison.OrdinalIgnoreCase)) && _shell.CurrentPage is HomeViewModel home)
            {
                home.IsCustomizing = true;
                home.ShowScanDetails = true;
            }
            // "--scroll <pixels>" scrolls the page first, to check content below the fold.
            var scrollIndex = Array.FindIndex(e.Args, a => a.Equals("--scroll", StringComparison.OrdinalIgnoreCase));
            if (scrollIndex >= 0 && scrollIndex + 1 < e.Args.Length && double.TryParse(e.Args[scrollIndex + 1], out var offset))
            {
                var scrollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
                scrollTimer.Tick += (_, _) =>
                {
                    scrollTimer.Stop();
                    foreach (var sv in FindAll<System.Windows.Controls.ScrollViewer>(window)) sv.ScrollToVerticalOffset(offset);
                };
                scrollTimer.Start();
            }
            // "--switch-theme" flips light/dark (without saving) just before the snapshot, to catch the fade mid-way.
            if (e.Args.Any(a => a.Equals("--switch-theme", StringComparison.OrdinalIgnoreCase)))
            {
                var switchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(5650) };
                switchTimer.Tick += (_, _) =>
                {
                    switchTimer.Stop();
                    services.Theme.Apply(services.Theme.IsDark ? Aerix.Core.Settings.AppTheme.Light : Aerix.Core.Settings.AppTheme.Dark);
                };
                switchTimer.Start();
            }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                try { SaveSnapshot(window, path); }
                catch (Exception ex) { Log.Error("Snapshot failed.", ex); }
                window.Close();
            };
            timer.Start();
        }
    }

    private static IEnumerable<T> FindAll<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in FindAll<T>(child)) yield return nested;
        }
    }

    private static void SaveSnapshot(Window window, string path)
    {
        var content = (FrameworkElement)window.Content;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(
            (int)Math.Ceiling(content.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(content.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(content);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var file = System.IO.File.Create(path);
        encoder.Save(file);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info($"AERIX exiting (code {e.ApplicationExitCode}).");
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Unhandled UI exception.", e.Exception);
        e.Handled = true;
        try
        {
            AppServices.Current?.Dialogs.ShowError("Unexpected error",
                $"{e.Exception.Message}\n\nThe application will keep running. No settings were changed by this error.");
        }
        catch
        {
            MessageBox.Show(e.Exception.Message, "AERIX – unexpected error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
