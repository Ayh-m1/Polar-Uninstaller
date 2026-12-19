using System.Windows;
using System.Windows.Media;

namespace PolarUninstallerWpf.Services;

/// <summary>
/// Page-local semantic colours for the What's New view. Every value is read
/// from the existing application theme resources and adjusted for contrast on
/// its own tinted surface; the shared theme system is never modified.
/// </summary>
public sealed record ReleaseNotesPalette(
    Color PageBackground,
    Color Surface,
    Color SurfaceSubtle,
    Color Border,
    Color BorderStrong,
    Color Text,
    Color TextMuted,
    Color TextFaint,
    Color Accent,
    Color Accent2,
    Color Highlight,
    Color HighlightFill,
    Color OnHighlight,
    Color AccentTint,
    Color Accent2Tint,
    Color HighlightChipBackground,
    Color HighlightChipBorder,
    Color CodeBackground,
    Color CodeBorder,
    Color CodeText,
    Color ChipBackground,
    Color ChipBorder,
    Color BadgeInactiveBackground,
    Color BadgeActiveBackground)
{
    public Color Tone(bool fix) => fix ? Accent : Accent2;
    public Color ToneTint(bool fix) => fix ? AccentTint : Accent2Tint;

    public static ReleaseNotesPalette FromResources(ResourceDictionary resources)
    {
        var fallback = ThemeCatalog.All[ThemeCatalog.DefaultTheme];
        Color Parse(string? hex) => string.IsNullOrWhiteSpace(hex) ? Colors.Transparent : (Color)ColorConverter.ConvertFromString(hex);
        Color Read(string key, Color value) => resources[key] is SolidColorBrush brush ? brush.Color : value;
        Color ReadAny(params (string Key, Color Fallback)[] values)
        {
            foreach (var (key, fallbackColor) in values)
                if (resources.Contains(key) && resources[key] is SolidColorBrush brush)
                    return brush.Color;
            return values[^1].Fallback;
        }

        Color page = ReadAny(("ChromeSecondaryBackground", Parse(fallback.SecondaryBackground ?? fallback.Background)),
            ("ChromeBackground", Parse(fallback.Background)));
        Color card = ReadAny(("HomeCardBrush", Parse(fallback.Card)), ("ChromeBackground", Parse(fallback.Background)));
        Color border = ReadAny(("HomeBorderBrush", Parse(fallback.Border)), ("ChromeBorder", Parse(fallback.Border)));
        Color text = ReadAny(("HomeTextBrush", Parse(fallback.Text)), ("ChromeText", Parse(fallback.Text)));
        Color dim = Read("HomeDimBrush", Parse(fallback.Dim));
        Color accent = Read("ChromeAccent", Parse(fallback.Accent));
        Color secondary = Read("ChromeSecondaryAccent", accent);
        Color onAccent = Read("ChromeAccentText", ContrastText(accent));
        Color feature = Read("NotesFeatureBrush", accent);
        return Build(page, card, border, text, dim, accent, secondary, onAccent, feature);
    }

    public static ReleaseNotesPalette FromColors(
        Color pageBackground, Color surface, Color border, Color text, Color muted,
        Color accent, Color? secondaryAccent = null, Color? onAccent = null, Color? feature = null) =>
        Build(pageBackground, surface, border, text, muted, accent, secondaryAccent ?? accent,
            onAccent ?? ContrastText(accent), feature ?? accent);

    private static ReleaseNotesPalette Build(
        Color pageRaw, Color cardRaw, Color borderRaw, Color textRaw, Color dimRaw,
        Color accentRaw, Color secondaryRaw, Color onAccentRaw, Color featureRaw)
    {
        Color page = Opaque(pageRaw, Color.FromRgb(0, 0, 0));
        Color surface = Composite(cardRaw, page);
        Color text = Composite(textRaw, surface);
        Color border = Composite(borderRaw, page);
        Color borderStrong = Mix(border, text, 0.18);
        Color accentSeed = Mix(accentRaw, secondaryRaw, 0.45);
        Color accent2Seed = Accent2Seed(accentRaw, featureRaw);
        Color highlightSeed = accentRaw;

        Color onHighlight = ChooseOnHighlight(onAccentRaw, page, text, highlightSeed);
        Color highlightFill = EnsureFill(highlightSeed, onHighlight, page, text);
        Color recomputed = ChooseOnHighlight(onHighlight, page, text, highlightFill);
        if (recomputed != onHighlight)
        {
            onHighlight = recomputed;
            highlightFill = EnsureFill(highlightSeed, onHighlight, page, text);
        }

        Color surfaceSubtle = Mix(surface, text, 0.05);
        Color accentTint = Mix(surface, accentSeed, 0.14);
        Color accent2Tint = Mix(surface, accent2Seed, 0.14);
        Color highlightChipBackground = Mix(surface, highlightSeed, 0.08);
        Color highlightChipBorder = Mix(surface, highlightSeed, 0.18);
        Color chipBackground = Mix(surface, text, 0.07);
        Color chipBorder = Mix(surface, text, 0.10);
        Color badgeInactiveBackground = Mix(surfaceSubtle, text, 0.09);
        Color badgeActiveBackground = Mix(highlightFill, onHighlight, 0.14);

        Color dimOpaque = Composite(dimRaw, surface);
        Color muted = EnsureAgainst(dimOpaque, text, 4.5, surface, surfaceSubtle, chipBackground, badgeInactiveBackground, highlightChipBackground);
        Color faint = EnsureAgainst(Mix(dimOpaque, surface, 0.18), text, 4.5, surface, chipBackground);
        Color accent = EnsureAgainst(accentSeed, text, 4.5, surface, accentTint);
        Color accent2 = EnsureAgainst(accent2Seed, text, 4.5, surface, accent2Tint);
        Color highlight = EnsureAgainst(highlightSeed, text, 4.5, surface, highlightChipBackground);

        Color codeBackground = Mix(page, surface, 0.25);
        Color codeBorder = Mix(codeBackground, highlightSeed, 0.22);
        Color codeText = EnsureAgainst(highlightSeed, text, 4.5, codeBackground);

        return new ReleaseNotesPalette(
            page, surface, surfaceSubtle, border, borderStrong,
            text, muted, faint, accent, accent2, highlight, highlightFill, onHighlight,
            accentTint, accent2Tint, highlightChipBackground, highlightChipBorder,
            codeBackground, codeBorder, codeText, chipBackground, chipBorder,
            badgeInactiveBackground, badgeActiveBackground);
    }

    public static Color Mix(Color a, Color b, double amount)
    {
        double t = Math.Clamp(amount, 0, 1);
        return Color.FromArgb(
            (byte)Math.Round(a.A + (b.A - a.A) * t),
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    public static Color Composite(Color foreground, Color background) =>
        Mix(background, Color.FromArgb(255, foreground.R, foreground.G, foreground.B), foreground.A / 255.0);

    private static Color Opaque(Color color, Color background) =>
        color.A == 255 ? color : Composite(color, background);

    public static Color ContrastText(Color accent)
    {
        double brightness = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255.0;
        return brightness > 0.62 ? Color.FromRgb(0x12, 0x18, 0x1F) : Colors.White;
    }

    public static Color EnsureAgainst(Color candidate, Color fallback, double ratio, params Color[] backgrounds)
    {
        bool Sufficient(Color color) => backgrounds.All(background => CalmThemeBrushes.Contrast(color, background) >= ratio);
        if (Sufficient(candidate)) return candidate;
        for (int step = 1; step <= 100; step++)
        {
            Color adjusted = Mix(candidate, fallback, step / 100.0);
            if (Sufficient(adjusted)) return adjusted;
        }
        return fallback;
    }

    private static Color ChooseOnHighlight(Color preferred, Color page, Color text, Color fill)
    {
        var candidates = new[] { preferred, page, text };
        Color best = preferred;
        double bestContrast = CalmThemeBrushes.Contrast(preferred, fill);
        foreach (var candidate in candidates.Skip(1))
        {
            double contrast = CalmThemeBrushes.Contrast(candidate, fill);
            if (contrast > bestContrast)
            {
                best = candidate;
                bestContrast = contrast;
            }
        }
        return best;
    }

    private static Color EnsureFill(Color fill, Color onHighlight, Color page, Color text)
    {
        bool Sufficient(Color color) =>
            CalmThemeBrushes.Contrast(onHighlight, color) >= 4.6 &&
            CalmThemeBrushes.Contrast(onHighlight, Mix(color, onHighlight, 0.14)) >= 4.6;
        if (Sufficient(fill)) return fill;

        Color towardPage = Mix(fill, page, 0.25);
        Color towardText = Mix(fill, text, 0.25);
        Color direction = CalmThemeBrushes.Contrast(onHighlight, towardPage) >= CalmThemeBrushes.Contrast(onHighlight, towardText)
            ? page : text;
        for (int step = 1; step <= 100; step++)
        {
            Color adjusted = Mix(fill, direction, step / 100.0);
            if (Sufficient(adjusted)) return adjusted;
        }
        return direction;
    }

    private static double ColorDistance(Color a, Color b) =>
        Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    private static Color Accent2Seed(Color accent, Color feature)
    {
        var (h, s, l) = ToHsl(accent);
        if (s < 0.12)
        {
            if (ColorDistance(feature, accent) > 36) return feature;
            // Achromatic accents cannot be hue-shifted; derive a distinct
            // success-toned secondary at a legible lightness instead.
            return FromHsl(152, 0.58, Math.Clamp(l, 0.45, 0.68));
        }
        var shifted = FromHsl((h + 150) % 360, s, l);
        return shifted;
    }

    public static (double H, double S, double L) ToHsl(Color color)
    {
        double r = color.R / 255.0, g = color.G / 255.0, b = color.B / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double l = (max + min) / 2.0;
        if (Math.Abs(max - min) < 1e-9) return (0, 0, l);
        double d = max - min;
        double s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        double h;
        if (max == r) h = ((g - b) / d + (g < b ? 6 : 0));
        else if (max == g) h = (b - r) / d + 2;
        else h = (r - g) / d + 4;
        return (h * 60.0, s, l);
    }

    public static Color FromHsl(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360 / 360.0;
        double q = l < 0.5 ? l * (1 + s) : l + s - l * s;
        double p = 2 * l - q;
        static double Channel(double p, double q, double t)
        {
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6.0) return p + (q - p) * 6 * t;
            if (t < 1.0 / 2.0) return q;
            if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6;
            return p;
        }
        byte r = (byte)Math.Round(Math.Clamp(Channel(p, q, h + 1.0 / 3.0), 0, 1) * 255);
        byte g = (byte)Math.Round(Math.Clamp(Channel(p, q, h), 0, 1) * 255);
        byte b = (byte)Math.Round(Math.Clamp(Channel(p, q, h - 1.0 / 3.0), 0, 1) * 255);
        return Color.FromRgb(r, g, b);
    }
}
