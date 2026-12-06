using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Cuttr.App.Controls;

/// <summary>Paints one control's resting colors and interruptible hover/focus inversion.</summary>
public sealed class InverseSurface : Border
{
    public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
        nameof(Body), typeof(Color), typeof(InverseSurface), new PropertyMetadata(Colors.Black, Repaint));
    public static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        nameof(Ink), typeof(Color), typeof(InverseSurface), new PropertyMetadata(Colors.White, Repaint));
    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(
        nameof(Active), typeof(bool), typeof(InverseSurface), new PropertyMetadata(false, ChangeTarget));
    private static readonly DependencyProperty BodyProgress = DependencyProperty.Register(
        "BodyProgress", typeof(double), typeof(InverseSurface), new PropertyMetadata(0d, Repaint));
    private static readonly DependencyProperty InkProgress = DependencyProperty.Register(
        "InkProgress", typeof(double), typeof(InverseSurface), new PropertyMetadata(0d, Repaint));

    public Color Body { get => (Color)GetValue(BodyProperty); set => SetValue(BodyProperty, value); }
    public Color Ink { get => (Color)GetValue(InkProperty); set => SetValue(InkProperty, value); }
    public bool Active { get => (bool)GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }

    private readonly SolidColorBrush fill = new();
    private readonly SolidColorBrush text = new();

    // Element-valued content inherits from its logical owner. Bind it to the
    // template surface so its actual glyphs follow the same ink as string content.
    internal static T UseInk<T>(T content) where T : FrameworkElement
    {
        content.SetBinding(TextElement.ForegroundProperty, new Binding
        {
            Path = new PropertyPath("(0)", TextElement.ForegroundProperty),
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(InverseSurface), 1)
        });
        return content;
    }

    public InverseSurface()
    {
        Background = fill;
        TextElement.SetForeground(this, text);
        IsEnabledChanged += (_, _) => { Animate(); Paint(); };
        Paint();
    }

    private static void Repaint(DependencyObject target, DependencyPropertyChangedEventArgs _) =>
        ((InverseSurface)target).Paint();

    private static void ChangeTarget(DependencyObject target, DependencyPropertyChangedEventArgs _) =>
        ((InverseSurface)target).Animate();

    private void Animate()
    {
        double target = Active && IsEnabled ? 1 : 0;
        Fade(BodyProgress, target, 150);
        Fade(InkProgress, target, 200);
    }

    private void Fade(DependencyProperty property, double target, int milliseconds)
    {
        var current = (double)GetValue(property);
        BeginAnimation(property, null);
        SetValue(property, target);
        if (current == target || !IsEnabled || !SystemParameters.ClientAreaAnimation) return;
        var duration = TimeSpan.FromMilliseconds(milliseconds * Math.Abs(target - current));
        BeginAnimation(property, new DoubleAnimation(current, target, duration) { FillBehavior = FillBehavior.Stop });
    }

    private static double Ease(double progress) => progress * progress * (3 - 2 * progress);

    private void Paint()
    {
        var ink = SurfaceColors.LegibleInk(Body, Ink);
        var background = SurfaceColors.Mix(Body, ink, Ease((double)GetValue(BodyProgress)));
        var foreground = SurfaceColors.Mix(ink, Body, Ease((double)GetValue(InkProgress)));
        if (!IsEnabled) foreground = SurfaceColors.Mix(background, foreground, .65);
        fill.Color = background;
        text.Color = SurfaceColors.LegibleInk(background, foreground);
    }
}
