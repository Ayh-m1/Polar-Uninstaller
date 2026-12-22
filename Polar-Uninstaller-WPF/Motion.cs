using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PolarUninstallerWpf;

/// <summary>Short one-shot entrances. Nothing here loops, and everything is skipped when
/// Windows animations are off or the session is remote.</summary>
public static class Motion
{
    /// <summary>The user's own switch, on top of the Windows setting.</summary>
    public static bool Allowed { get; set; } = true;
    public static bool Enabled => Allowed && SystemParameters.ClientAreaAnimation && !SystemParameters.IsRemoteSession;
    private static readonly IEasingFunction Ease = CreateEase();
    private static IEasingFunction CreateEase() { var ease = new CubicEase { EasingMode = EasingMode.EaseOut }; ease.Freeze(); return ease; }

    /// <summary>Fades an element in while it rises into place. The element's own values are
    /// already the final ones, so an interrupted animation can never leave it hidden.</summary>
    public static void Enter(UIElement element, double rise = 18, int delay = 0, int duration = 340)
    {
        if (!Enabled) return;
        var shift = new TranslateTransform();
        element.RenderTransform = shift;
        element.BeginAnimation(UIElement.OpacityProperty, Track(0, 1, delay, duration));
        shift.BeginAnimation(TranslateTransform.YProperty, Track(rise, 0, delay, duration));
    }

    public static void Appear(UIElement element, int delay, int duration = 220)
    {
        if (Enabled) element.BeginAnimation(UIElement.OpacityProperty, Track(0, 1, delay, duration));
    }

    /// <summary>Fades from the current opacity to a new one, which is also the resting value.</summary>
    public static void Fade(UIElement element, double to, int delay, int duration)
    {
        double from = element.Opacity;
        element.BeginAnimation(UIElement.OpacityProperty, null);
        element.Opacity = to;
        if (Enabled && from != to) element.BeginAnimation(UIElement.OpacityProperty, Track(from, to, delay, duration));
    }

    public static void Lift(UIElement element, double y)
    {
        if (element.RenderTransform is not TranslateTransform { IsFrozen: false } shift) element.RenderTransform = shift = new TranslateTransform();
        double from = shift.Y;
        shift.BeginAnimation(TranslateTransform.YProperty, null);
        shift.Y = Enabled ? y : 0;
        if (Enabled) shift.BeginAnimation(TranslateTransform.YProperty, Track(from, y, 0, 200));
    }

    /// <summary>Grows an element on a canvas out of one rectangle into another.</summary>
    public static void Expand(FrameworkElement element, Rect from, Rect to)
    {
        Canvas.SetLeft(element, to.X); Canvas.SetTop(element, to.Y);
        element.Width = to.Width; element.Height = to.Height;
        if (!Enabled) return;
        element.BeginAnimation(Canvas.LeftProperty, Track(from.X, to.X, 0, 320));
        element.BeginAnimation(Canvas.TopProperty, Track(from.Y, to.Y, 0, 320));
        element.BeginAnimation(FrameworkElement.WidthProperty, Track(from.Width, to.Width, 0, 320));
        element.BeginAnimation(FrameworkElement.HeightProperty, Track(from.Height, to.Height, 0, 320));
    }

    /// <summary>A small overshoot for an icon that has just become active.</summary>
    public static void Pop(UIElement element)
    {
        if (!Enabled) return;
        var scale = new ScaleTransform(1, 1);
        element.RenderTransformOrigin = new Point(.5, .5);
        element.RenderTransform = scale;
        var grow = new DoubleAnimation(.5, 1, TimeSpan.FromMilliseconds(420)) { EasingFunction = new BackEase { Amplitude = .7, EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    /// <summary>Runs a number from one value to another. Always finishes on the exact target.</summary>
    public static DispatcherTimer? Count(double from, double to, Action<double> show, int duration = 900)
    {
        if (!Enabled) { show(to); return null; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(30) };
        timer.Tick += (_, _) =>
        {
            double progress = Math.Min(1, clock.ElapsedMilliseconds / (double)duration);
            if (progress >= 1) { timer.Stop(); show(to); return; }
            show(from + (to - from) * (1 - Math.Pow(1 - progress, 3)));
        };
        show(from);
        timer.Start();
        return timer;
    }

    /// <summary>Moves a value from where it is now to a new resting value.</summary>
    public static void Glide(FrameworkElement element, TranslateTransform shift, double x, double width, bool instant)
    {
        double fromX = shift.X, fromWidth = element.Width;
        shift.BeginAnimation(TranslateTransform.XProperty, null);
        element.BeginAnimation(FrameworkElement.WidthProperty, null);
        shift.X = x;
        element.Width = width;
        if (instant || !Enabled || double.IsNaN(fromWidth) || fromWidth <= 0) return;
        shift.BeginAnimation(TranslateTransform.XProperty, Track(fromX, x, 0, 360));
        element.BeginAnimation(FrameworkElement.WidthProperty, Track(fromWidth, width, 0, 360));
    }

    private static DoubleAnimationUsingKeyFrames Track(double from, double to, int delay, int duration)
    {
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > 0) animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + duration)), Ease));
        return animation;
    }
}
