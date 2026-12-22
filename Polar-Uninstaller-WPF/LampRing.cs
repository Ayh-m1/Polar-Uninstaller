using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace PolarUninstallerWpf;

/// <summary>The ring of marks that follows the app from page to page. It lights by level (how much
/// is selected or left) or by segments (one per finished stage). It only shows what it is given.</summary>
public sealed class LampRing : Grid
{
    private const int Marks = 72;
    private const double Centre = 180;
    private readonly Line[] dim = new Line[Marks], lit = new Line[Marks];
    private readonly bool[] on = new bool[Marks];
    private readonly Path comet;
    private readonly RotateTransform turn = new(0, Centre, Centre);
    private int level;
    private bool spinning;

    /// <summary>Whatever sits in the middle of the ring.</summary>
    public ContentControl Middle { get; } = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Focusable = false };

    public LampRing(double size, bool closed)
    {
        Width = Height = size;
        var canvas = new Canvas { Width = 360, Height = 360, FlowDirection = FlowDirection.LeftToRight, IsHitTestVisible = false };
        for (int index = 0; index < Marks; index++)
        {
            double degrees = closed ? -90 + 360.0 * index / Marks : 135 + 270.0 * index / (Marks - 1);
            canvas.Children.Add(dim[index] = Mark(degrees, "HomeBorderBrush"));
        }
        for (int index = 0; index < Marks; index++)
        {
            double degrees = closed ? -90 + 360.0 * index / Marks : 135 + 270.0 * index / (Marks - 1);
            canvas.Children.Add(lit[index] = Mark(degrees, "HomeAccentBrush"));
            lit[index].Opacity = 0;
        }
        comet = new Path
        {
            Data = Geometry.Parse("M 180 58 A 122 122 0 0 1 266.3 93.7"), StrokeThickness = 5, Opacity = 0,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransform = turn
        };
        comet.SetResourceReference(Shape.StrokeProperty, "HomeAccentBrush");
        canvas.Children.Add(comet);
        Children.Add(new Viewbox { Child = canvas, Stretch = Stretch.Uniform });
        Children.Add(Middle);
        // A report rebuild detaches and re-attaches the ring at once, so only a lasting removal stops the turn.
        Unloaded += (_, _) => Dispatcher.BeginInvoke(new Action(() => { if (!IsLoaded) turn.BeginAnimation(RotateTransform.AngleProperty, null); }));
        Loaded += (_, _) => { if (spinning && !turn.HasAnimatedProperties) Turn(); };
    }

    private static Line Mark(double degrees, string brush)
    {
        double angle = degrees * Math.PI / 180;
        var line = new Line
        {
            X1 = Centre + 138 * Math.Cos(angle), Y1 = Centre + 138 * Math.Sin(angle),
            X2 = Centre + 164 * Math.Cos(angle), Y2 = Centre + 164 * Math.Sin(angle),
            StrokeThickness = 5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        line.SetResourceReference(Shape.StrokeProperty, brush);
        return line;
    }

    /// <summary>Lights the first part of the ring. Going down, marks go out one by one from the end.</summary>
    public void SetLevel(double fraction)
    {
        int target = double.IsNaN(fraction) ? 0 : (int)Math.Round(Math.Clamp(fraction, 0, 1) * Marks);
        if (fraction > 0 && target == 0) target = 1;
        for (int index = 0; index < Marks; index++)
        {
            bool shouldLight = index < target;
            if (on[index] == shouldLight) continue;
            on[index] = shouldLight;
            Motion.Fade(lit[index], shouldLight ? 1 : 0, Math.Max(0, shouldLight ? index - level : level - 1 - index) * 10, 200);
        }
        level = target;
    }

    /// <summary>Splits the ring into equal parts; a part lights in its colour once it has one.</summary>
    public void SetSegments(IReadOnlyList<Color?> colours)
    {
        if (colours.Count == 0) return;
        int length = Marks / colours.Count;
        for (int index = 0; index < Marks; index++)
        {
            int segment = Math.Min(index / length, colours.Count - 1), position = index - segment * length;
            bool gap = colours.Count > 1 && position == length - 1;
            dim[index].Opacity = gap ? 0 : 1;
            bool shouldLight = !gap && colours[segment] is not null;
            if (shouldLight) lit[index].Stroke = new SolidColorBrush(colours[segment]!.Value);
            if (on[index] == shouldLight) continue;
            on[index] = shouldLight;
            Motion.Fade(lit[index], shouldLight ? 1 : 0, position * 16, 200);
        }
    }

    /// <summary>A short arc circles inside the ring while work is going on.</summary>
    public void Spin(bool value)
    {
        if (spinning == value) return;
        spinning = value;
        Motion.Fade(comet, value ? .9 : 0, 0, 220);
        if (value) Turn();
        else turn.BeginAnimation(RotateTransform.AngleProperty, null);
    }

    private void Turn()
    {
        if (!Motion.Enabled) return;
        var animation = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.9)) { RepeatBehavior = RepeatBehavior.Forever };
        Timeline.SetDesiredFrameRate(animation, 40);
        turn.BeginAnimation(RotateTransform.AngleProperty, animation);
    }
}
