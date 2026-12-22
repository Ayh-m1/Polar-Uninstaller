using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace PolarUninstallerWpf;

/// <summary>The decorative layer behind every page: linked cells with the app's logo, always faintly visible and
/// fixed in place, that light up one after another as a wave passes; a pool of light that follows the pointer, and small sparks that drift up. It never receives
/// input, runs at 30 frames a second, and rests while the window is inactive.</summary>
public sealed class LampScene : Canvas
{
    private const int EmberCount = 28;
    // Cell centres sit on a honeycomb: a row every RowStep, every second row pushed half a step sideways.
    private const double Step = 150, CellRadius = 56, LogoSize = 46;
    private static readonly double RowStep = Step * Math.Sqrt(3) / 2;
    private const double WaveSeconds = 9;
    private readonly Rectangle lattice = new() { IsHitTestVisible = false };
    private readonly Canvas latticeHost = new() { IsHitTestVisible = false };
    private readonly Canvas wave = new() { IsHitTestVisible = false };
    private readonly Ellipse pool = new() { Width = 620, Height = 620, IsHitTestVisible = false, Opacity = 0 };
    private readonly TranslateTransform poolShift = new();
    private readonly Canvas embers = new() { IsHitTestVisible = false };
    private readonly DispatcherTimer resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly Random random = new();
    private Color accent = Colors.White;
    private ImageSource? waveCell;
    private bool running, poolShown;

    public LampScene()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        FlowDirection = FlowDirection.LeftToRight;
        pool.RenderTransform = poolShift;
        // Both are drawn once and kept as pictures, so the moving light does not redraw the pattern.
        latticeHost.Children.Add(lattice);
        latticeHost.CacheMode = new BitmapCache();
        pool.CacheMode = new BitmapCache(.5);
        Children.Add(latticeHost); Children.Add(wave); Children.Add(pool); Children.Add(embers);
        resizeTimer.Tick += (_, _) => { resizeTimer.Stop(); if (running) { Scatter(); StartWave(); } };
        SizeChanged += (_, e) =>
        {
            lattice.Width = e.NewSize.Width; lattice.Height = e.NewSize.Height;
            resizeTimer.Stop(); resizeTimer.Start();
        };
    }

    public void SetAccent(Color value, bool lightTheme)
    {
        accent = value;
        lattice.Fill = PatternTile(Color.FromArgb((byte)(lightTheme ? 27 : 17), value.R, value.G, value.B));
        // Strongest under the lamp at the top and fully dark towards the bottom. Shade() repeats this for the wave.
        lattice.OpacityMask = new RadialGradientBrush(Colors.Black, Colors.Transparent)
            { Center = new Point(.5, 0), GradientOrigin = new Point(.5, 0), RadiusX = .6, RadiusY = .75 };
        pool.Fill = new RadialGradientBrush(Color.FromArgb((byte)(lightTheme ? 18 : 13), value.R, value.G, value.B), Color.FromArgb(0, value.R, value.G, value.B));
        waveCell = DrawCell(value, lightTheme);
        if (running) { Scatter(); StartWave(); }
    }

    public void SetRunning(bool value)
    {
        value &= Motion.Enabled;
        if (running == value) return;
        running = value;
        if (running)
        {
            Scatter();
            StartWave();
            return;
        }
        embers.Children.Clear();
        wave.Children.Clear();
        poolShown = false;
        pool.BeginAnimation(OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(300)));
    }

    public void PointTo(Point target)
    {
        if (!running) return;
        if (!poolShown) { poolShown = true; pool.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(250))); }
        // Set directly: easing towards a moving pointer always trails behind it.
        poolShift.X = target.X - pool.Width / 2;
        poolShift.Y = target.Y - pool.Height / 2;
    }

    private void Scatter()
    {
        embers.Children.Clear();
        if (ActualWidth < 50 || ActualHeight < 50) return;
        for (int index = 0; index < EmberCount; index++)
        {
            double size = 1.6 + random.NextDouble() * 3.2, seconds = 13 + random.NextDouble() * 15;
            var shift = new TranslateTransform();
            var ember = new Ellipse { Width = size, Height = size, Fill = new SolidColorBrush(accent), Opacity = 0, RenderTransform = shift };
            SetLeft(ember, random.NextDouble() * ActualWidth);
            // A negative begin time starts every ember part-way along, so the scene is never empty.
            var begin = TimeSpan.FromSeconds(-random.NextDouble() * seconds);
            var life = TimeSpan.FromSeconds(seconds);
            var climb = new DoubleAnimation(ActualHeight + 12, ActualHeight * .08, life) { RepeatBehavior = RepeatBehavior.Forever, BeginTime = begin };
            var sway = new DoubleAnimation(-22, 22, TimeSpan.FromSeconds(3 + random.NextDouble() * 4)) { RepeatBehavior = RepeatBehavior.Forever, AutoReverse = true, BeginTime = begin, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
            var glow = new DoubleAnimationUsingKeyFrames { Duration = life, RepeatBehavior = RepeatBehavior.Forever, BeginTime = begin };
            glow.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
            glow.KeyFrames.Add(new LinearDoubleKeyFrame(.2 + random.NextDouble() * .4, KeyTime.FromPercent(.25)));
            glow.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
            foreach (var timeline in new Timeline[] { climb, sway, glow }) Timeline.SetDesiredFrameRate(timeline, 30);
            embers.Children.Add(ember);
            shift.BeginAnimation(TranslateTransform.YProperty, climb);
            shift.BeginAnimation(TranslateTransform.XProperty, sway);
            ember.BeginAnimation(OpacityProperty, glow);
        }
    }

    /// <summary>How visible the pattern is at a point, from 1 under the lamp to 0 in the dark part.</summary>
    private double Shade(double x, double y)
    {
        double across = (x / ActualWidth - .5) / .6, down = y / ActualHeight / .75;
        return Math.Max(0, 1 - Math.Sqrt(across * across + down * down));
    }

    /// <summary>Gives every visible cell the same slow rise and fall, each a little later than its neighbour
    /// on the right, so the light crosses the window like a swell.</summary>
    private void StartWave()
    {
        wave.Children.Clear();
        if (waveCell is null || ActualWidth < 50 || ActualHeight < 50) return;
        const double size = 130;
        for (int row = 0; row * RowStep < ActualHeight; row++)
            for (int column = 0; column * Step < ActualWidth + Step; column++)
            {
                double x = column * Step + (row % 2 == 0 ? 0 : Step / 2), y = row * RowStep, shade = Shade(x, y);
                if (shade < .05) continue;
                var cell = new Image { Source = waveCell, Width = size, Height = size, Opacity = 0 };
                SetLeft(cell, x - size / 2); SetTop(cell, y - size / 2);
                wave.Children.Add(cell);
                // The bend in the crest keeps it from looking like a ruler sliding past.
                double delay = (ActualWidth - x) / 210 + y / 420 + Math.Sin(y / 190) * .5;
                delay = (delay % WaveSeconds + WaveSeconds) % WaveSeconds;
                var swell = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(WaveSeconds), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay - WaveSeconds) };
                swell.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(0)));
                swell.KeyFrames.Add(new EasingDoubleKeyFrame(shade * .3, KeyTime.FromPercent(.2), new SineEase { EasingMode = EasingMode.EaseInOut }));
                swell.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromPercent(.52), new SineEase { EasingMode = EasingMode.EaseInOut }));
                swell.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromPercent(1)));
                Timeline.SetDesiredFrameRate(swell, 30);
                cell.BeginAnimation(OpacityProperty, swell);
            }
    }

    private static Geometry Hexagon(Point centre)
    {
        var points = Enumerable.Range(0, 6).Select(corner =>
        {
            double angle = (corner * 60 - 90) * Math.PI / 180;
            return new Point(centre.X + CellRadius * Math.Cos(angle), centre.Y + CellRadius * Math.Sin(angle));
        }).ToArray();
        return new PathGeometry(new[] { new PathFigure(points[0], new PathSegment[] { new PolyLineSegment(points.Skip(1), true) }, true) });
    }

    private static Drawing Logo(Point centre, Brush? fill, Color line, double thickness)
    {
        double scale = LogoSize / PolarMark.Size;
        return new DrawingGroup
        {
            Transform = new MatrixTransform(scale, 0, 0, scale, centre.X - LogoSize / 2, centre.Y - LogoSize / 2),
            Children = { new GeometryDrawing(fill, new Pen(new SolidColorBrush(line), thickness / scale) { LineJoin = PenLineJoin.Round }, PolarMark.Outline) }
        };
    }

    /// <summary>One lit cell as a small picture at double resolution. All cells of the wave share it.</summary>
    private static ImageSource DrawCell(Color colour, bool lightTheme)
    {
        const double size = 130;
        var line = Color.FromArgb((byte)(lightTheme ? 120 : 96), colour.R, colour.G, colour.B);
        var fill = new SolidColorBrush(Color.FromArgb((byte)(lightTheme ? 34 : 26), colour.R, colour.G, colour.B));
        var middle = new Point(size / 2, size / 2);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawGeometry(null, new Pen(new SolidColorBrush(line), 1.1) { LineJoin = PenLineJoin.Round }, Hexagon(middle));
            context.DrawDrawing(Logo(middle, fill, line, 1));
        }
        var picture = new RenderTargetBitmap((int)size * 2, (int)size * 2, 192, 192, PixelFormats.Pbgra32);
        picture.Render(visual);
        picture.Freeze();
        return picture;
    }

    /// <summary>One tile of the honeycomb: cells, the links between them and a logo in each.</summary>
    private static Brush PatternTile(Color color)
    {
        double height = RowStep * 2, edge = CellRadius * Math.Cos(Math.PI / 6);
        var lines = new GeometryGroup();
        var tileDrawing = new DrawingGroup();
        for (int row = -1; row <= 3; row++)
            for (int column = -1; column <= 2; column++)
            {
                var centre = new Point(column * Step + (row % 2 == 0 ? 0 : Step / 2), row * RowStep);
                lines.Children.Add(Hexagon(centre));
                for (int turn = 0; turn < 3; turn++)
                {
                    var along = new Vector(Math.Cos(turn * Math.PI / 3), Math.Sin(turn * Math.PI / 3));
                    lines.Children.Add(new LineGeometry(centre + along * edge, centre + along * (Step - edge)));
                }
                tileDrawing.Children.Add(Logo(centre, null, color, 1));
            }
        tileDrawing.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(color), 1.1) { LineJoin = PenLineJoin.Round }, lines));
        var tile = new DrawingBrush(tileDrawing)
        {
            TileMode = TileMode.Tile, Stretch = Stretch.None,
            ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, Step, height),
            ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, Step, height)
        };
        tile.Freeze();
        return tile;
    }
}

public static class Decor
{
    /// <summary>A 270 degree ring of marks. Used space lights up mark by mark, like lamps along a street.</summary>
    public static void DrawRing(Canvas target, double used, string litBrush, int step)
    {
        const int marks = 72;
        const double centre = 180, inner = 136, outer = 164;
        target.Children.Clear();
        int lit = Math.Clamp((int)Math.Round(used * marks), used > 0 ? 1 : 0, marks);
        for (int index = 0; index < marks; index++)
        {
            double angle = (135 + 270.0 * index / (marks - 1)) * Math.PI / 180;
            Line Mark(string brush)
            {
                var line = new Line
                {
                    X1 = centre + inner * Math.Cos(angle), Y1 = centre + inner * Math.Sin(angle),
                    X2 = centre + outer * Math.Cos(angle), Y2 = centre + outer * Math.Sin(angle),
                    StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
                };
                line.SetResourceReference(Shape.StrokeProperty, brush);
                target.Children.Add(line);
                return line;
            }
            Mark("HomeBorderBrush");
            if (index < lit) Motion.Appear(Mark(litBrush), 80 + index * step);
        }
    }

    /// <summary>Throws sparks out from the middle of an element, once.</summary>
    public static void Burst(Panel layer, FrameworkElement source)
    {
        if (!Motion.Enabled || !source.IsVisible) return;
        var origin = source.TranslatePoint(new Point(source.ActualWidth / 2, source.ActualHeight / 2), layer);
        var canvas = new Canvas { IsHitTestVisible = false, FlowDirection = FlowDirection.LeftToRight };
        Panel.SetZIndex(canvas, 120);
        layer.Children.Add(canvas);
        var random = new Random();
        for (int index = 0; index < 46; index++)
        {
            double angle = random.NextDouble() * Math.PI * 2, distance = 70 + random.NextDouble() * 210, size = 3 + random.NextDouble() * 5;
            var life = TimeSpan.FromMilliseconds(700 + random.NextDouble() * 600);
            var shift = new TranslateTransform();
            var spark = new Ellipse { Width = size, Height = size, RenderTransform = shift };
            spark.SetResourceReference(Shape.FillProperty, index % 3 == 0 ? "HomeTextBrush" : "ChromeAccent");
            Canvas.SetLeft(spark, origin.X); Canvas.SetTop(spark, origin.Y);
            canvas.Children.Add(spark);
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            shift.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, Math.Cos(angle) * distance, life) { EasingFunction = ease });
            shift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, Math.Sin(angle) * distance + 60, life) { EasingFunction = ease });
            spark.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, 0, life));
        }
        RemoveLater(layer, canvas, 1500);
    }

    /// <summary>Copies the window as it looks now. Returns null when there is nothing to copy.</summary>
    public static ImageSource? Snapshot(FrameworkElement element)
    {
        if (!Motion.Enabled || !element.IsLoaded || element.ActualWidth < 1 || element.ActualHeight < 1) return null;
        element.UpdateLayout();
        var dpi = VisualTreeHelper.GetDpi(element);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(element);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>Lays the old look over the new one and opens a growing circle through it.</summary>
    public static void Reveal(Panel layer, ImageSource before, Point origin)
    {
        double width = layer.ActualWidth, height = layer.ActualHeight;
        var hole = new EllipseGeometry(origin, 0, 0);
        var image = new Image
        {
            Source = before, Stretch = Stretch.Fill, IsHitTestVisible = false, FlowDirection = FlowDirection.LeftToRight,
            Clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, width, height)), hole)
        };
        Panel.SetZIndex(image, 150);
        layer.Children.Add(image);
        double radius = Math.Sqrt(width * width + height * height);
        var life = TimeSpan.FromMilliseconds(750);
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        hole.BeginAnimation(EllipseGeometry.RadiusXProperty, new DoubleAnimation(0, radius, life) { EasingFunction = ease });
        hole.BeginAnimation(EllipseGeometry.RadiusYProperty, new DoubleAnimation(0, radius, life) { EasingFunction = ease });
        RemoveLater(layer, image, 800);
    }

    /// <summary>A timer, not an animation event, removes one-shot visuals: it also runs if the animation is cut short.</summary>
    public static void RemoveLater(Panel layer, UIElement element, int milliseconds)
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); layer.Children.Remove(element); };
        timer.Start();
    }
}
