using System.Windows;

namespace PolarUninstallerWpf.Services;

/// <summary>Validates saved window placement against the monitors that are
/// available now. A window that was saved on a disconnected monitor keeps the
/// default centered placement instead of opening off-screen.</summary>
public static class WindowPlacementService
{
    public static bool TryRestore(double? left, double? top, double? width, double? height,
        double minWidth, double minHeight, Rect virtualScreen, out Rect bounds)
    {
        bounds = Rect.Empty;
        if (left is not double x || top is not double y || width is not double w || height is not double h)
            return false;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(w) || !double.IsFinite(h))
            return false;
        if (w <= 0 || h <= 0 || virtualScreen.Width <= 0 || virtualScreen.Height <= 0)
            return false;

        w = Math.Max(w, minWidth);
        h = Math.Max(h, minHeight);
        // Keep the restore rectangle inside the current virtual desktop if the
        // display resolution became smaller than the saved window.
        w = Math.Min(w, virtualScreen.Width);
        h = Math.Min(h, virtualScreen.Height);

        double visibleWidth = Math.Min(x + w, virtualScreen.Right) - Math.Max(x, virtualScreen.Left);
        double visibleHeight = Math.Min(y + h, virtualScreen.Bottom) - Math.Max(y, virtualScreen.Top);
        double minimumVisibleWidth = Math.Min(w, 80);
        double minimumVisibleHeight = Math.Min(h, 40);
        if (visibleWidth < minimumVisibleWidth || visibleHeight < minimumVisibleHeight)
            return false;

        // Slide the window back so its title area and enough of its body stay
        // reachable when a monitor was rearranged or removed.
        double horizontalMargin = Math.Min(w, 120);
        double verticalMargin = Math.Min(h, 40);
        double clampedLeft = Math.Clamp(x, virtualScreen.Left - w + horizontalMargin, virtualScreen.Right - horizontalMargin);
        double clampedTop = Math.Clamp(y, virtualScreen.Top, virtualScreen.Bottom - verticalMargin);
        bounds = new Rect(clampedLeft, clampedTop, w, h);
        return true;
    }
}
