using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Aerix.App.Services;

namespace Aerix.App.Controls;

/// <summary>
/// ContentControl that fades and slides new content in whenever <see cref="ContentControl.Content"/>
/// changes. Used for page navigation. Respects the "animations" preference.
/// </summary>
public sealed class TransitionContentControl : ContentControl
{
    private readonly TranslateTransform _translate = new();

    public TransitionContentControl()
    {
        RenderTransform = _translate;
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (!ThemeService.AnimationsEnabled)
        {
            BeginAnimation(OpacityProperty, null);
            _translate.BeginAnimation(TranslateTransform.YProperty, null);
            Opacity = 1;
            _translate.Y = 0;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(320);
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        _translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, duration) { EasingFunction = ease });
    }
}
