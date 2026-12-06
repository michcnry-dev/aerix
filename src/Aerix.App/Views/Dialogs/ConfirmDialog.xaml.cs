using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Aerix.App.Services;
using Aerix.Core.Common;

namespace Aerix.App.Views.Dialogs;

/// <summary>Modal dialog that renders a <see cref="DialogRequest"/>.</summary>
public partial class ConfirmDialog : Window
{
    private readonly DialogRequest _request;

    public ConfirmDialog(DialogRequest request)
    {
        InitializeComponent();
        _request = request;
        DataContext = request;

        var (glyph, brushKey) = request.Kind switch
        {
            DialogKind.Success => ("", "SuccessBrush"),
            DialogKind.Warning => ("", "WarningBrush"),
            DialogKind.Danger => ("", "DangerBrush"),
            _ => ("", "AccentTextBrush")
        };
        var softKey = request.Kind switch
        {
            DialogKind.Success => "SuccessSoftBrush",
            DialogKind.Warning => "WarningSoftBrush",
            DialogKind.Danger => "DangerSoftBrush",
            _ => "AccentSoftBrush"
        };
        IconGlyph.Text = glyph;
        IconGlyph.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, brushKey);
        IconTile.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, softKey);

        // Destructive confirmations use a red confirm button.
        if (request.Kind == DialogKind.Danger && request.HasCancel)
            ConfirmButton.Style = (Style)FindResource("DangerButton");
        // Information dialogs: Esc closes too.
        if (!request.HasCancel) ConfirmButton.IsCancel = true;

        Loaded += (_, _) => AnimateIn();
        MouseLeftButtonDown += (_, e) => { if (e.ButtonState == MouseButtonState.Pressed) DragMove(); };
    }

    private void AnimateIn()
    {
        if (!ThemeService.AnimationsEnabled)
        {
            CardScale.ScaleX = CardScale.ScaleY = 1;
            return;
        }
        var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.3 };
        var anim = new DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease };
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnLink(object sender, RoutedEventArgs e)
    {
        if (_request.LinkUri != null) ShellLauncher.OpenUri(_request.LinkUri);
    }
}
