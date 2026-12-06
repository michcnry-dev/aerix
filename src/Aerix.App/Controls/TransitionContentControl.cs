using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using Aerix.App.Services;

namespace Aerix.App.Controls;

/// <summary>
/// ContentControl that fades, slides and un-blurs new content in whenever <see cref="ContentControl.Content"/>
/// changes. Used for page navigation. Respects the "animations" preference.
/// The blur only exists for the 320 ms of the transition, so it costs nothing the rest of the time.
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
            Effect = null;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(320);
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        _translate.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, duration) { EasingFunction = ease });

        var blur = new BlurEffect { Radius = 8, RenderingBias = RenderingBias.Performance };
        var unblur = new DoubleAnimation(8, 0, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease };
        unblur.Completed += (_, _) => { if (ReferenceEquals(Effect, blur)) Effect = null; };
        Effect = blur;
        blur.BeginAnimation(BlurEffect.RadiusProperty, unblur);
    }
}
