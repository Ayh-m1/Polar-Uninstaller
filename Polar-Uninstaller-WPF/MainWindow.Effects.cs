using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using PolarUninstallerWpf.Services;

namespace PolarUninstallerWpf;

public partial class MainWindow
{
    private readonly LampScene scene = new();
    private Grid? opening;

    private void InitializeEffects(bool enabled)
    {
        Motion.Allowed = enabled;
        WindowSurface.Children.Insert(1, scene);
        Activated += (_, _) => scene.SetRunning(true);
        Deactivated += (_, _) => scene.SetRunning(false);
        PreviewMouseMove += (_, e) => scene.PointTo(e.GetPosition(scene));
        PreviewKeyDown += NavigateByNumber;
        if (Motion.Enabled) ShowOpening();
    }

    private void RefreshEffects()
    {
        string theme = ThemePicker.SelectedItem as string ?? "";
        scene.SetAccent((Color)ColorConverter.ConvertFromString(palette.Accent), theme is "White" or "Beige" or "Dawn Sand");
        EffectsButton.Opacity = Motion.Allowed ? 1 : .55;
        string label = Motion.Allowed ? L("Turn effects off", "إيقاف المؤثرات") : L("Turn effects on", "تشغيل المؤثرات");
        EffectsButton.ToolTip = label;
        System.Windows.Automation.AutomationProperties.SetName(EffectsButton, label);
        if (PageContent.Content is HomeView home) home.SetEffects(Motion.Allowed);
    }

    private void ToggleEffects(object sender, RoutedEventArgs e) => ToggleEffects();

    private void ToggleEffects()
    {
        Motion.Allowed = !Motion.Allowed;
        scene.SetRunning(Motion.Allowed && IsActive);
        if (Motion.Allowed) Decor.Burst(WindowSurface, EffectsButton);
        RefreshEffects();
        SaveSettings();
    }

    /// <summary>Ctrl+1 to Ctrl+6 open the pages in tab order.</summary>
    private void NavigateByNumber(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || ThemeGalleryHost.Visibility == Visibility.Visible) return;
        int index = e.Key is >= Key.D1 and <= Key.D9 ? e.Key - Key.D1 : e.Key is >= Key.NumPad1 and <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1;
        if (index < 0 || index >= keys.Length) return;
        e.Handled = true;
        NavigateTo(keys[index]);
    }

    /// <summary>The logo draws itself, fills in and settles while the ring lights up around it. A click skips it.</summary>
    private void ShowOpening()
    {
        opening = new Grid { FlowDirection = FlowDirection.LeftToRight, Background = B(palette.SecondaryBackground ?? palette.Background) };
        Panel.SetZIndex(opening, 200);
        var ring = new Canvas { Width = 360, Height = 360, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var logo = new Canvas { Width = PolarMark.Size, Height = PolarMark.Size };
        var fill = new System.Windows.Shapes.Path { Data = PolarMark.Outline, Fill = B(palette.Text) };
        logo.Children.Add(fill);
        var strokes = new List<System.Windows.Shapes.Path>();
        foreach (var (shape, length) in PolarMark.Figures)
        {
            // Dash lengths count in stroke widths: one dash as long as the figure, pushed back until it is hidden.
            const double thickness = 1.1;
            var stroke = new System.Windows.Shapes.Path { Data = Geometry.Parse(shape), Stroke = B(palette.Accent), StrokeThickness = thickness, StrokeDashArray = new DoubleCollection { length / thickness + 1, length / thickness + 1 }, Tag = length / thickness + 1 };
            logo.Children.Add(stroke);
            strokes.Add(stroke);
        }
        var settle = new ScaleTransform(1, 1);
        var rise = new TranslateTransform();
        var mark = new Viewbox { Child = logo, Width = 132, Height = 132, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Point(.5, .5), RenderTransform = new TransformGroup { Children = { settle, rise } } };
        opening.Children.Add(ring); opening.Children.Add(mark);
        opening.MouseDown += (_, _) => CloseOpening();
        WindowSurface.Children.Add(opening);
        opening.Loaded += (_, _) =>
        {
            Decor.DrawRing(ring, 1, "ChromeAccent", 17);
            var soft = new SineEase { EasingMode = EasingMode.EaseInOut };
            foreach (var stroke in strokes)
                stroke.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, new DoubleAnimation((double)stroke.Tag, 0, TimeSpan.FromMilliseconds(1200)) { EasingFunction = soft });
            Motion.Appear(fill, 750, 650);
            var grow = new DoubleAnimation(.9, 1, TimeSpan.FromMilliseconds(2100)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            settle.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
            settle.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
            rise.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(2100)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        };
    }

    private async Task PlayOpeningAsync()
    {
        if (opening is null) return;
        await Task.Delay(2100);
        CloseOpening();
        await Task.Delay(520);
    }

    private void CloseOpening()
    {
        if (opening is not { } cover) return;
        opening = null;
        cover.IsHitTestVisible = false;
        cover.BeginAnimation(OpacityProperty, new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(480)) { EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        Decor.RemoveLater(WindowSurface, cover, 500);
        if (PageContent.Content is HomeView home) home.Replay();
    }
}
