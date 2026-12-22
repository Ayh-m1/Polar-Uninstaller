using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PolarUninstallerWpf;

/// <summary>Same-size cards in as many columns as fit. Only the cards on screen exist, so a
/// long program list scrolls as quickly as the row view.</summary>
public sealed class TilePanel : VirtualizingPanel, IScrollInfo
{
    private const double MinimumWidth = 216, TileHeight = 206;
    private Size extent, viewport;
    private double offset;
    public int Columns { get; private set; } = 1;

    protected override Size MeasureOverride(Size available)
    {
        double width = double.IsInfinity(available.Width) ? 1000 : available.Width;
        double height = double.IsInfinity(available.Height) ? 800 : available.Height;
        // Touching InternalChildren first is what connects the generator.
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        int count = ItemsControl.GetItemsOwner(this)?.Items.Count ?? 0;
        Columns = Math.Max(1, (int)(width / MinimumWidth));
        int rows = (count + Columns - 1) / Columns;
        var newExtent = new Size(width, rows * TileHeight);
        var newViewport = new Size(width, height);
        double newOffset = Math.Clamp(offset, 0, Math.Max(0, newExtent.Height - height));
        if (newExtent != extent || newViewport != viewport || newOffset != offset)
        {
            extent = newExtent; viewport = newViewport; offset = newOffset;
            ScrollOwner?.InvalidateScrollInfo();
        }

        int first = Math.Min((int)(offset / TileHeight) * Columns, Math.Max(0, count - 1));
        int last = Math.Min(((int)((offset + height) / TileHeight) + 1) * Columns - 1, count - 1);
        for (int index = children.Count - 1; index >= 0; index--)
        {
            var position = new GeneratorPosition(index, 0);
            int item = generator.IndexFromGeneratorPosition(position);
            if (item >= first && item <= last) continue;
            generator.Remove(position, 1);
            RemoveInternalChildRange(index, 1);
        }
        if (count > 0)
        {
            var tile = new Size(width / Columns, TileHeight);
            var start = generator.GeneratorPositionFromIndex(first);
            int child = start.Offset == 0 ? start.Index : start.Index + 1;
            using (generator.StartAt(start, GeneratorDirection.Forward, true))
                for (int item = first; item <= last; item++, child++)
                {
                    if (generator.GenerateNext(out bool isNew) is not UIElement element) break;
                    if (isNew)
                    {
                        if (child >= children.Count) AddInternalChild(element); else InsertInternalChild(child, element);
                        generator.PrepareItemContainer(element);
                    }
                    element.Measure(tile);
                }
        }
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        double width = final.Width / Columns;
        for (int index = 0; index < InternalChildren.Count; index++)
        {
            int item = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(index, 0));
            if (item >= 0) InternalChildren[index].Arrange(new Rect(item % Columns * width, item / Columns * TileHeight - offset, width, TileHeight));
        }
        return final;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);
        if (args.Action is System.Collections.Specialized.NotifyCollectionChangedAction.Remove or System.Collections.Specialized.NotifyCollectionChangedAction.Replace or System.Collections.Specialized.NotifyCollectionChangedAction.Move && args.ItemUICount > 0)
            RemoveInternalChildRange(args.Position.Index, args.ItemUICount);
        InvalidateMeasure();
    }

    protected override void BringIndexIntoView(int index)
    {
        double top = index / Columns * TileHeight;
        if (top < offset) SetVerticalOffset(top);
        else if (top + TileHeight > offset + viewport.Height) SetVerticalOffset(top + TileHeight - viewport.Height);
    }

    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public ScrollViewer? ScrollOwner { get; set; }
    public double ExtentWidth => extent.Width;
    public double ExtentHeight => extent.Height;
    public double ViewportWidth => viewport.Width;
    public double ViewportHeight => viewport.Height;
    public double HorizontalOffset => 0;
    public double VerticalOffset => offset;
    public void LineUp() => SetVerticalOffset(offset - 40);
    public void LineDown() => SetVerticalOffset(offset + 40);
    public void PageUp() => SetVerticalOffset(offset - viewport.Height);
    public void PageDown() => SetVerticalOffset(offset + viewport.Height);
    public void MouseWheelUp() => SetVerticalOffset(offset - 96);
    public void MouseWheelDown() => SetVerticalOffset(offset + 96);
    public void LineLeft() { }
    public void LineRight() { }
    public void PageLeft() { }
    public void PageRight() { }
    public void MouseWheelLeft() { }
    public void MouseWheelRight() { }
    public void SetHorizontalOffset(double value) { }
    public void SetVerticalOffset(double value)
    {
        value = Math.Clamp(double.IsNaN(value) ? 0 : value, 0, Math.Max(0, extent.Height - viewport.Height));
        if (value == offset) return;
        offset = value;
        ScrollOwner?.InvalidateScrollInfo();
        InvalidateMeasure();
    }
    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        for (int index = 0; index < InternalChildren.Count; index++)
        {
            var child = InternalChildren[index];
            if (!ReferenceEquals(child, visual) && !child.IsAncestorOf(visual)) continue;
            int item = ItemContainerGenerator.IndexFromGeneratorPosition(new GeneratorPosition(index, 0));
            if (item >= 0) BringIndexIntoView(item);
            break;
        }
        return rectangle;
    }
}

/// <summary>The coloured wash at the top of a card, taken from the program's own icon.</summary>
public sealed class IconWash : Border
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(ImageSource), typeof(IconWash), new PropertyMetadata(null, (o, _) => ((IconWash)o).Paint()));
    private static readonly ConditionalWeakTable<ImageSource, object> Colours = new();
    public ImageSource? Source { get => (ImageSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    public IconWash()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) =>
        {
            if (Background is null) Paint();
            if (VisualTreeHelper.GetParent(this) is not Grid grid || VisualTreeHelper.GetParent(grid) is not Border card || card.Tag is "wired") return;
            card.Tag = "wired";
            Motion.Appear(card, 0, 240);
            card.MouseEnter += (_, _) => Motion.Lift(card, -4);
            card.MouseLeave += (_, _) => Motion.Lift(card, 0);
        };
    }

    private void Paint()
    {
        Color colour = Source is { } source && Dominant(source) is Color found ? found
            : (TryFindResource("HomeAccentBrush") as SolidColorBrush)?.Color ?? Colors.Gray;
        byte strength = Source is null ? (byte)34 : (byte)105;
        Background = new LinearGradientBrush(Color.FromArgb(strength, colour.R, colour.G, colour.B), Color.FromArgb(8, colour.R, colour.G, colour.B), 90);
    }

    /// <summary>Averages a small copy of the icon, counting vivid pixels more than grey ones.</summary>
    private static Color? Dominant(ImageSource source)
    {
        if (Colours.TryGetValue(source, out var known)) return known as Color?;
        Color? result = null;
        try
        {
            if (source is BitmapSource { PixelWidth: > 0, PixelHeight: > 0 } bitmap)
            {
                var small = new TransformedBitmap(new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0), new ScaleTransform(24.0 / bitmap.PixelWidth, 24.0 / bitmap.PixelHeight));
                int stride = small.PixelWidth * 4;
                var pixels = new byte[stride * small.PixelHeight];
                small.CopyPixels(pixels, stride, 0);
                double red = 0, green = 0, blue = 0, total = 0;
                for (int index = 0; index < pixels.Length; index += 4)
                {
                    int b = pixels[index], g = pixels[index + 1], r = pixels[index + 2], high = Math.Max(r, Math.Max(g, b)), low = Math.Min(r, Math.Min(g, b));
                    double weight = pixels[index + 3] / 255.0 * (.05 + (high == 0 ? 0 : (high - low) / (double)high));
                    red += r * weight; green += g * weight; blue += b * weight; total += weight;
                }
                if (total > .5) result = Color.FromRgb((byte)(red / total), (byte)(green / total), (byte)(blue / total));
            }
        }
        catch (Exception error) when (error is NotSupportedException or ArgumentException or InvalidOperationException or System.IO.IOException or System.Runtime.InteropServices.COMException) { }
        Colours.AddOrUpdate(source, (object?)result ?? "none");
        return result;
    }
}
