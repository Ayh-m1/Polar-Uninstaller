using System.Windows;
using System.Windows.Media;

namespace PolarUninstallerWpf.Services;

/// <summary>Semantic tones used by the Deep Uninstall process window. Every
/// status is also paired with its own icon and text label.</summary>
public enum OperationTone
{
    Neutral,
    Info,
    Success,
    Warning,
    Danger
}

/// <summary>
/// Theme-aware semantic palette for the Deep Uninstall process window. It
/// reuses the page-local release-notes palette for surfaces and typography and
/// maps the four status roles onto existing theme resources, deriving a
/// chromatic tone at a similar lightness when a theme (for example Pure Black)
/// only exposes achromatic status colours. Every foreground is contrast-checked
/// against every surface it is painted on (WCAG AA 4.5:1).
/// </summary>
public sealed record OperationPalette(
    Color Page,
    Color Surface,
    Color SurfaceSubtle,
    Color Border,
    Color BorderStrong,
    Color Text,
    Color TextMuted,
    Color TextFaint,
    Color Accent,
    Color AccentTint,
    Color Highlight,
    Color HighlightFill,
    Color OnHighlight,
    Color Success,
    Color SuccessTint,
    Color Warning,
    Color WarningTint,
    Color Danger,
    Color DangerTint,
    Color Info,
    Color InfoTint,
    Color CodeBackground,
    Color CodeBorder,
    Color CodeText,
    Color ChipBackground,
    Color ChipBorder)
{
    public Color Tone(OperationTone tone) => tone switch
    {
        OperationTone.Info => Info,
        OperationTone.Success => Success,
        OperationTone.Warning => Warning,
        OperationTone.Danger => Danger,
        _ => TextMuted
    };

    public Color Tint(OperationTone tone) => tone switch
    {
        OperationTone.Info => InfoTint,
        OperationTone.Success => SuccessTint,
        OperationTone.Warning => WarningTint,
        OperationTone.Danger => DangerTint,
        _ => SurfaceSubtle
    };

    /// <summary>Border colour for a toned container: mostly the tone over the tint.</summary>
    public Color ToneBorder(OperationTone tone)
    {
        if (tone == OperationTone.Neutral) return Border;
        Color tint = Tint(tone), color = Tone(tone);
        return ReleaseNotesPalette.EnsureAgainst(ReleaseNotesPalette.Mix(tint, color, 0.42), Border, 1.6, Surface, tint, SurfaceSubtle);
    }

    public static OperationPalette FromResources(ResourceDictionary resources)
    {
        var notes = ReleaseNotesPalette.FromResources(resources);
        Color Read(string key, Color fallback) =>
            resources.Contains(key) && resources[key] is SolidColorBrush brush ? brush.Color : fallback;

        Color surface = notes.Surface;
        Color text = notes.Text;
        bool lightSurface = Luminance(surface) > 0.42;
        double targetLightness = lightSurface ? 0.38 : 0.72;
        var (accentHue, _, _) = ReleaseNotesPalette.ToHsl(notes.Accent);

        Color successRaw = Read("LogSuccess", notes.Accent);
        Color warningRaw = Read("LogWarning", lightSurface ? Color.FromRgb(0x95, 0x60, 0x14) : Color.FromRgb(0xF0, 0xC2, 0x74));
        Color dangerRaw = Read("LogError", lightSurface ? Color.FromRgb(0xA2, 0x2C, 0x2C) : Color.FromRgb(0xFF, 0x8B, 0x88));

        // Success follows the theme's LogSuccess (usually the accent). Warning
        // and danger keep the theme's own hues when chromatic, otherwise they
        // are re-derived at the same lightness family as the surface polarity.
        var success = MakeTone(successRaw, 152, 0.58, targetLightness, text, surface, notes.SurfaceSubtle);
        var warning = MakeTone(warningRaw, 36, 0.72, targetLightness, text, surface, notes.SurfaceSubtle);
        var danger = MakeTone(dangerRaw, 3, 0.68, targetLightness, text, surface, notes.SurfaceSubtle);

        // A warm/champagne accent used as LogSuccess can sit on top of the
        // warning amber or the danger red. When that happens, re-derive a
        // green success tone at a similar lightness so the four status roles
        // stay distinguishable even before their icons and labels are read.
        double successHue0 = ReleaseNotesPalette.ToHsl(success.Tone).H;
        double warningHue0 = ReleaseNotesPalette.ToHsl(warning.Tone).H;
        double dangerHue0 = ReleaseNotesPalette.ToHsl(danger.Tone).H;
        if (CircularDistance(successHue0, warningHue0) < 24 || CircularDistance(successHue0, dangerHue0) < 24)
        {
            double successLightness = Math.Clamp(ReleaseNotesPalette.ToHsl(success.Tone).L,
                lightSurface ? 0.30 : 0.58, lightSurface ? 0.46 : 0.80);
            success = MakeTone(ReleaseNotesPalette.FromHsl(152, 0.56, successLightness), 152, 0.56,
                targetLightness, text, surface, notes.SurfaceSubtle);
        }

        double successHue = ReleaseNotesPalette.ToHsl(success.Tone).H;
        double warningHue = ReleaseNotesPalette.ToHsl(warning.Tone).H;
        double dangerHue = ReleaseNotesPalette.ToHsl(danger.Tone).H;
        double infoHue = 205;
        foreach (double candidate in new[] { 205d, 262d, 190d, 228d })
        {
            if (CircularDistance(candidate, successHue) >= 28 &&
                CircularDistance(candidate, warningHue) >= 28 &&
                CircularDistance(candidate, dangerHue) >= 28 &&
                CircularDistance(candidate, accentHue) >= 18)
            {
                infoHue = candidate;
                break;
            }
        }
        Color infoSeed = ReleaseNotesPalette.FromHsl(infoHue, 0.62, targetLightness);
        var info = MakeTone(infoSeed, infoHue, 0.62, targetLightness, text, surface, notes.SurfaceSubtle);

        return new OperationPalette(
            notes.PageBackground,
            surface,
            notes.SurfaceSubtle,
            notes.Border,
            notes.BorderStrong,
            text,
            notes.TextMuted,
            notes.TextFaint,
            notes.Accent,
            notes.AccentTint,
            notes.Highlight,
            notes.HighlightFill,
            notes.OnHighlight,
            success.Tone, success.Tint,
            warning.Tone, warning.Tint,
            danger.Tone, danger.Tint,
            info.Tone, info.Tint,
            notes.CodeBackground,
            notes.CodeBorder,
            notes.CodeText,
            notes.ChipBackground,
            notes.ChipBorder);
    }

    private static (Color Tone, Color Tint) MakeTone(Color raw, double fallbackHue, double fallbackSaturation,
        double fallbackLightness, Color text, Color surface, Color surfaceSubtle)
    {
        var (h, s, l) = ReleaseNotesPalette.ToHsl(raw);
        Color seed = raw;
        if (s < 0.22)
        {
            // Achromatic status colour (e.g. Pure Black uses greys/white):
            // derive a chromatic hue while keeping the lightness family.
            double lightness = Math.Clamp(l > 0.84 || l < 0.2 ? fallbackLightness : l, 0.30, 0.80);
            if (Luminance(surface) > 0.42) lightness = Math.Min(lightness, 0.46);
            else lightness = Math.Max(lightness, 0.58);
            seed = ReleaseNotesPalette.FromHsl(fallbackHue, fallbackSaturation, lightness);
        }

        Color tone = seed;
        Color tint = ReleaseNotesPalette.Mix(surface, tone, 0.14);
        for (int pass = 0; pass < 8; pass++)
        {
            tint = ReleaseNotesPalette.Mix(surface, tone, 0.14);
            Color ensured = ReleaseNotesPalette.EnsureAgainst(tone, text, 4.6, surface, surfaceSubtle, tint);
            if (ensured == tone) break;
            tone = ensured;
        }
        tint = ReleaseNotesPalette.Mix(surface, tone, 0.14);
        return (tone, tint);
    }

    private static double CircularDistance(double a, double b)
    {
        double d = Math.Abs(((a - b) % 360 + 360) % 360);
        return d > 180 ? 360 - d : d;
    }

    private static double Luminance(Color c)
    {
        static double F(byte value)
        {
            double x = value / 255.0;
            return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * F(c.R) + 0.7152 * F(c.G) + 0.0722 * F(c.B);
    }
}
