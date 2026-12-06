using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Aerix.App.Services;

namespace Aerix.App.Controls;

/// <summary>
/// Smooth mouse-wheel scrolling for a <see cref="ScrollViewer"/>: each wheel notch glides to its new position
/// (ease-out, about a fifth of a second) instead of jumping. Turned on for every ScrollViewer by an implicit style.
/// Falls back to normal scrolling when Windows animations are off, for item-based scrolling, and when an inner
/// scroll area under the mouse can still scroll itself.
/// </summary>
public static class SmoothScroll
{
    /// <summary>Pixels per wheel notch (Windows' default is 3 lines ≈ 48 px).</summary>
    private const double PixelsPerNotch = 64;
    /// <summary>Time constant of the glide: ~95% of the way after 3× this.</summary>
    private const double TimeConstantMs = 65;

    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(SmoothScroll), new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject d) => (bool)d.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject d, bool value) => d.SetValue(IsEnabledProperty, value);

    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached(
        "State", typeof(Glide), typeof(SmoothScroll));

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer viewer) return;
        if ((bool)e.NewValue)
        {
            viewer.PreviewMouseWheel += OnPreviewMouseWheel;
        }
        else
        {
            viewer.PreviewMouseWheel -= OnPreviewMouseWheel;
            (viewer.GetValue(StateProperty) as Glide)?.Stop();
        }
    }

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var viewer = (ScrollViewer)sender;
        if (e.Handled || !ThemeService.AnimationsEnabled || viewer.CanContentScroll || viewer.ScrollableHeight <= 0) return;
        if (Keyboard.Modifiers != ModifierKeys.None) return; // Ctrl/Shift + wheel keep their usual meaning
        if (InnerViewerWillScroll(viewer, e.OriginalSource as DependencyObject, e.Delta)) return;

        if (viewer.GetValue(StateProperty) is not Glide glide)
        {
            glide = new Glide(viewer);
            viewer.SetValue(StateProperty, glide);
        }
        glide.AddNotches(-e.Delta / 120.0 * PixelsPerNotch);
        e.Handled = true;
    }

    /// <summary>True when a scroll area nested inside <paramref name="outer"/>, under the mouse, can scroll this way.</summary>
    private static bool InnerViewerWillScroll(ScrollViewer outer, DependencyObject? source, int delta)
    {
        for (var node = source; node != null && node != outer; node = Parent(node))
        {
            if (node is ScrollViewer inner && inner.ScrollableHeight > 0)
            {
                if (delta > 0 && inner.VerticalOffset > 0) return true;
                if (delta < 0 && inner.VerticalOffset < inner.ScrollableHeight) return true;
            }
        }
        return false;
    }

    private static DependencyObject? Parent(DependencyObject node) =>
        node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);

    /// <summary>The running glide of one ScrollViewer, driven by the screen's own refresh.</summary>
    private sealed class Glide
    {
        private readonly ScrollViewer _viewer;
        private double _target;
        private TimeSpan _last;
        private bool _running;

        public Glide(ScrollViewer viewer) => _viewer = viewer;

        public void AddNotches(double pixels)
        {
            // Start from where the page really is (it may have been moved by the scroll bar or the keyboard).
            if (!_running) _target = _viewer.VerticalOffset;
            _target = Math.Clamp(_target + pixels, 0, _viewer.ScrollableHeight);
            if (_running) return;
            _running = true;
            _last = TimeSpan.Zero;
            CompositionTarget.Rendering += OnFrame;
        }

        public void Stop()
        {
            if (!_running) return;
            _running = false;
            CompositionTarget.Rendering -= OnFrame;
        }

        private void OnFrame(object? sender, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime;
            if (now == _last) return; // called more than once per frame
            var dt = _last == TimeSpan.Zero ? 1000.0 / 60 : Math.Min(50, (now - _last).TotalMilliseconds);
            _last = now;

            if (!_viewer.IsLoaded) { Stop(); return; }
            _target = Math.Clamp(_target, 0, _viewer.ScrollableHeight);
            var current = _viewer.VerticalOffset;
            var remaining = _target - current;
            if (Math.Abs(remaining) < 0.5)
            {
                _viewer.ScrollToVerticalOffset(_target);
                Stop();
                return;
            }
            _viewer.ScrollToVerticalOffset(current + remaining * (1 - Math.Exp(-dt / TimeConstantMs)));
        }
    }
}
