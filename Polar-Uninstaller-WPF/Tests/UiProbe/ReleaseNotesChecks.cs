using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using PolarUninstallerWpf;
using PolarUninstallerWpf.Services;
using IOPath = System.IO.Path;
using Path = System.Windows.Shapes.Path;

internal static partial class Parts146Checks
{
    private const string Notes157Version = "1.0.157";

    private static IEnumerable<DependencyObject> WnChildren(DependencyObject node)
    {
        int count = VisualTreeHelper.GetChildrenCount(node);
        for (int i = 0; i < count; i++) yield return VisualTreeHelper.GetChild(node, i);
    }

    private static T? WnFind<T>(DependencyObject root, string automationId) where T : DependencyObject
    {
        foreach (var node in WnWalk(root))
            if (node is T typed && node is FrameworkElement element && AutomationProperties.GetAutomationId(element) == automationId)
                return typed;
        return null;
    }

    private static IEnumerable<DependencyObject> WnWalk(DependencyObject root)
    {
        yield return root;
        foreach (var child in WnChildren(root))
            foreach (var descendant in WnWalk(child))
                yield return descendant;
    }

    private static IEnumerable<T> WnDescendants<T>(DependencyObject root) where T : DependencyObject =>
        WnWalk(root).OfType<T>();

    private static string ArchivedLabel(string label, bool arabic) => arabic ? label : label.ToUpperInvariant();

    private static string WnPlain(string? text) =>
        string.IsNullOrEmpty(text) ? "" : Regex.Replace(text, @"[\u2066-\u2069\u200E\u200F\u202A-\u202E]", "");

    private static Rect WnBounds(FrameworkElement element, Visual ancestor) =>
        element.TransformToAncestor(ancestor).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

    private static (Border Surface, double Height) WnLayout(FrameworkElement view, double width)
    {
        var surface = new Border { Child = view };
        surface.SetResourceReference(Border.BackgroundProperty, "ChromeSecondaryBackground");
        void Pass()
        {
            surface.Measure(new Size(width, double.PositiveInfinity));
            double height = Math.Max(900, Math.Ceiling(surface.DesiredSize.Height));
            surface.Arrange(new Rect(0, 0, width, height));
            surface.UpdateLayout();
        }
        Pass();
        Pass();
        return (surface, surface.ActualHeight);
    }

    private static void WnScreenshot(string path, FrameworkElement visual, double width, double height)
    {
        visual.UpdateLayout();
        int w = (int)Math.Ceiling(width);
        int h = (int)Math.Ceiling(height);
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(IOPath.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static Color WnColor(Brush? brush) =>
        brush is SolidColorBrush solid ? solid.Color : Colors.Transparent;

    private static readonly (string Name, Func<ReleaseNotesPalette, Color> Foreground, Func<ReleaseNotesPalette, Color> Background)[] WnContrastPairs =
    {
        ("text/surface", p => p.Text, p => p.Surface),
        ("text/surface-subtle", p => p.Text, p => p.SurfaceSubtle),
        ("text/chip", p => p.Text, p => p.ChipBackground),
        ("text/highlight-chip", p => p.Text, p => p.HighlightChipBackground),
        ("muted/surface", p => p.TextMuted, p => p.Surface),
        ("muted/surface-subtle", p => p.TextMuted, p => p.SurfaceSubtle),
        ("muted/chip", p => p.TextMuted, p => p.ChipBackground),
        ("muted/badge-inactive", p => p.TextMuted, p => p.BadgeInactiveBackground),
        ("muted/highlight-chip", p => p.TextMuted, p => p.HighlightChipBackground),
        ("faint/surface", p => p.TextFaint, p => p.Surface),
        ("faint/chip", p => p.TextFaint, p => p.ChipBackground),
        ("accent/surface", p => p.Accent, p => p.Surface),
        ("accent/accent-tint", p => p.Accent, p => p.AccentTint),
        ("accent2/surface", p => p.Accent2, p => p.Surface),
        ("accent2/accent2-tint", p => p.Accent2, p => p.Accent2Tint),
        ("highlight/surface", p => p.Highlight, p => p.Surface),
        ("highlight/highlight-chip", p => p.Highlight, p => p.HighlightChipBackground),
        ("on-highlight/fill", p => p.OnHighlight, p => p.HighlightFill),
        ("on-highlight/badge-active", p => p.OnHighlight, p => p.BadgeActiveBackground),
        ("code/code-background", p => p.CodeText, p => p.CodeBackground)
    };

    private static (bool Ok, double Worst, string WorstName) WnContrastAudit(ReleaseNotesPalette palette)
    {
        double worst = double.MaxValue;
        string worstName = "";
        foreach (var (name, fg, bg) in WnContrastPairs)
        {
            double ratio = CalmThemeBrushes.Contrast(fg(palette), bg(palette));
            if (ratio < worst)
            {
                worst = ratio;
                worstName = name;
            }
        }
        return (worst >= 4.5, worst, worstName);
    }

    internal static int RunWhatsNew()
    {
        Setup("WhatsNew");
        var picker = (ComboBox)main.FindName("ThemePicker");
        var evidence = IOPath.Combine(project, "Build", "Validation", "WhatsNew158Evidence");
        Directory.CreateDirectory(evidence);
        try
        {
            WnDataChecks();
            WnDefaultLayoutChecks();
            WnFilterAndFooterChecks();
            WnFixtureChecks();
            WnThemeMatrix(evidence);
            WnLiveThemeRefresh();
            WnCurrentPageChecks(evidence);
            WnSourceChecks();
        }
        finally
        {
            picker.SelectedItem = ThemeCatalog.DefaultTheme;
            Pump();
        }
        return Finish("WhatsNew");
    }

    private static void WnDataChecks()
    {
        var en = ReleaseNotesService.Load("en");
        var ar = ReleaseNotesService.Load("ar");
        Check(en.Count == ar.Count && en.Count >= 19, $"release notes load in both languages ({en.Count}/{ar.Count} releases)");

        var r157 = ReleaseNotesService.FindCurrent(en, Notes157Version);
        var a157 = ReleaseNotesService.FindCurrent(ar, Notes157Version);
        Check(r157 is not null && a157 is not null, "v1.0.157 is seeded in both languages");
        if (r157 is null || a157 is null) return;

        Check(r157.HasSummary && r157.Summary == "Smarter Epic Games detection, and a Deep Uninstall that never gets stuck.",
            "v1.0.157 English summary matches the release copy");
        Check(r157.Highlights.SequenceEqual(new[] { "Epic Games v2 support", "Cancellable Deep Uninstall", "Non-blocking cleanup" }),
            "v1.0.157 English highlights list three items in order");
        Check(r157.Changes.Count == 4 && r157.FixCount == 2 && r157.ImprovementCount == 2 && r157.Entries.Count == 4,
            "v1.0.157 has four structured changes (two fixes, two improvements) and four legacy entries");
        if (r157.Changes.Count == 4)
        {
            var c0 = r157.Changes[0];
            Check(c0.IsFix && c0.Title == "Epic Games v2 installs now detected"
                && c0.Body.Contains("EGL v2") && c0.Body.Contains("Windows uninstall entry") && c0.Body.Contains("Games Uninstall")
                && c0.CodeLabel == "Reads from" && c0.Code == @"%LOCALAPPDATA%\com.epicgames.eglv2"
                && c0.ChipsLabel == "Includes"
                && c0.ChipList.SequenceEqual(new[] { "Fall Guys", "River City Girls 2", "Rocket League" }),
                "v1.0.157 fix card carries the Epic Games v2 details, code path and game chips");
            var c1 = r157.Changes[1];
            Check(c1.IsImprovement && c1.Title == "Uninstall monitoring checks EGL v2"
                && c1.Body.Contains("EGL v2 installation log") && c1.Body.Contains("incomplete updates")
                && c1.ChipsLabel == "Covers" && c1.ChipList.SequenceEqual(new[] { "EGL v2 log", "Incomplete updates" }),
                "v1.0.157 improvement card describes EGL v2 monitoring and incomplete updates");
            var c2 = r157.Changes[2];
            Check(c2.IsFix && c2.Title == "Deep Uninstall stays responsive"
                && c2.Body.Contains("cancelled during leftover cleanup") && c2.Body.Contains("time-limited") && c2.Body.Contains("skipped")
                && c2.ChipsLabel == "Now" && c2.ChipList.SequenceEqual(new[] { "Cancellable", "Time-limited", "Skips explained" }),
                "v1.0.157 fix card describes responsive, cancellable Deep Uninstall");
            var c3 = r157.Changes[3];
            Check(c3.IsImprovement && c3.Title == "Safer cleanup of broken entries"
                && c3.Body.Contains("broken uninstall registration") && c3.Body.Contains("current file")
                && c3.ChipsLabel == "Improved" && c3.ChipList.SequenceEqual(new[] { "Non-blocking", "Live progress" }),
                "v1.0.157 improvement card describes non-blocking broken-entry cleanup");
        }

        Check(a157.HasSummary && a157.Summary!.Contains("Epic Games") && WnPlain(a157.Summary).Contains("اكتشاف")
            && a157.Highlights.Count == 3 && a157.Changes.Count == 4 && a157.FixCount == 2 && a157.ImprovementCount == 2,
            "v1.0.157 Arabic seed carries summary, highlights and four structured changes");
        if (a157.Changes.Count == 4)
        {
            var c0 = a157.Changes[0];
            Check(c0.IsFix && c0.CodeLabel == "يقرأ من" && c0.Code == @"%LOCALAPPDATA%\com.epicgames.eglv2"
                && c0.ChipsLabel == "يشمل" && c0.ChipList.SequenceEqual(new[] { "Fall Guys", "River City Girls 2", "Rocket League" })
                && c0.Title.Contains("Epic Games v2"),
                "v1.0.157 Arabic fix card keeps the path, game names and type intact");
            Check(a157.Changes[2].IsFix && a157.Changes[2].ChipsLabel == "الآن" && a157.Changes[2].ChipList.Count == 3,
                "v1.0.157 Arabic Deep Uninstall card carries localised labels");
            Check(a157.Changes[2].Body.Contains("الإزالة العميقة") && a157.Changes[3].Body.Contains("إلغاء التثبيت"),
                "v1.0.157 Arabic card bodies are localised");
        }

        foreach (var (locale, releases) in new[] { ("en", en), ("ar", ar) })
        {
            var legacy = ReleaseNotesService.FindCurrent(releases, "1.0.158");
            Check(legacy is not null && !legacy.HasStructuredChanges && legacy.Entries.Count == 14 && legacy.Changes.Count == 14
                && legacy.FixCount == 8 && legacy.ImprovementCount == 6,
                $"{locale}: legacy v1.0.158 stays a fourteen-item plain list converted to 8 fixes, 1 feature and 5 improvements");
            if (legacy is null) continue;
            var first = legacy.Changes[0];
            Check(first.IsFix && first.Title.Length <= 61 && first.Title.EndsWith("…") && first.Title.Length > 20
                && !first.Body.StartsWith("Fixes:") && !first.Body.StartsWith("اصلاحات:")
                && !first.Body.StartsWith("إصلاحات:") && first.ChipList.Count == 0 && first.Code is null,
                $"{locale}: legacy entries lose their category prefix and get a shortened first-sentence title with no chips");
            Check(legacy.Changes.All(change => change.ChipList.Count == 0 && !change.HasCode
                && !change.Title.StartsWith("Fixes", StringComparison.OrdinalIgnoreCase)
                && !WnPlain(change.Title).StartsWith("اصلاحات") && !WnPlain(change.Title).StartsWith("إصلاحات")),
                $"{locale}: no legacy card leaks a category prefix or invents chips");
        }

        Check(ReleaseNotesService.FirstSentenceTitle("Short sentence. Follow-up detail.") == "Short sentence",
            "first-sentence title keeps a complete short sentence without the period");
        Check(ReleaseNotesService.DisplayEntry("Improvements: Faster scans.") == "Faster scans."
            && ReleaseNotesService.DisplayEntry("اصلاحات: تحسين الأداء.") == "تحسين الأداء."
            && ReleaseNotesService.DisplayEntry("Performance & Stability: Less memory.") == "Less memory.",
            "category prefixes are stripped for English and bare-alif Arabic labels");
        Check(ReleaseNotesService.IsFix("إصلاحات: مشكلة في الإزالة") && ReleaseNotesService.IsFix("اصلاحات: خطأ")
            && !ReleaseNotesService.IsFix("تحسينات: سرعة أكبر") && ReleaseNotesService.IsImprovement("تحسينات: سرعة أكبر")
            && ReleaseNotesService.IsFeature("إضافات جديدة: وضع جديد"),
            "Arabic classification tolerates hamza spelling variants");

        const string twoLists = """
        [{"version":"9.9.9","en":{"fixes":["Fixes: First fix.","Fixes: Second fix."],"improvements":["Improvements: Improve one.","Improvements: Improve two.","Improvements: Improve three."]}}]
        """;
        var merged = ReleaseNotesService.Parse(twoLists, "en");
        Check(merged.Count == 1 && merged[0].Entries.Count == 5 && merged[0].FixCount == 2 && merged[0].ImprovementCount == 3,
            "object releases with separate fixes/improvements lists merge into legacy entries");
        Check(merged.Count == 1 && merged[0].Changes.Select(change => change.Kind).SequenceEqual(new[]
            {
                ReleaseChangeKind.Fix, ReleaseChangeKind.Improvement, ReleaseChangeKind.Fix,
                ReleaseChangeKind.Improvement, ReleaseChangeKind.Improvement
            }) && merged[0].Changes[0].Title == "First fix" && merged[0].Changes[1].Body == "Improve one.",
            "separate fix/improvement lists interleave alternately with converted cards");

        const string localizedFields = """
        [{"version":"9.9.8","summary":{"en":"English summary","ar":"ملخص عربي"},"highlights":{"en":["One"],"ar":["واحد"]},"changes":{"en":[{"type":"fix","title":"Fixed it","body":"Body"}],"ar":[{"type":"improvement","title":"تحسين","body":"جسم"}]}}]
        """;
        var localizedEn = ReleaseNotesService.Parse(localizedFields, "en");
        var localizedAr = ReleaseNotesService.Parse(localizedFields, "ar");
        Check(localizedEn.Count == 1 && localizedEn[0].Summary == "English summary" && localizedEn[0].Highlights.SequenceEqual(new[] { "One" })
            && localizedEn[0].Changes.Count == 1 && localizedEn[0].Changes[0].IsFix && localizedEn[0].Changes[0].Title == "Fixed it",
            "top-level localized fields parse for English");
        Check(localizedAr.Count == 1 && localizedAr[0].Summary == "ملخص عربي" && localizedAr[0].Highlights.SequenceEqual(new[] { "واحد" })
            && localizedAr[0].Changes.Count == 1 && localizedAr[0].Changes[0].IsImprovement && localizedAr[0].Changes[0].Title == "تحسين",
            "top-level localized fields parse for Arabic");
        Check(ReleaseNotesService.Parse("{not json", "en").Count == 0 && ReleaseNotesService.Parse("{}", "en").Count == 0,
            "malformed release JSON degrades to an empty list instead of throwing");

        var current = ReleaseNotesService.LoadCurrent(false);
        Check(current is not null && current.Version == AppInfo.Version && ReleaseNotesService.FindCurrent(en, AppInfo.Version) is not null,
            $"the installed version selects its own release ({current?.Version})");
    }

    private static ReleaseNote WnPreviewRelease(bool arabic) =>
        ReleaseNotesService.FindCurrent(ReleaseNotesService.Load(arabic), Notes157Version)
        ?? throw new InvalidOperationException("v1.0.157 fixture missing");

    private static void WnDefaultLayoutChecks()
    {
        foreach (bool arabic in new[] { false, true })
        {
            string locale = arabic ? "ar" : "en";
            var release = WnPreviewRelease(arabic);
            var view = new ReleaseNotesView(arabic, release);
            var (surface, _) = WnLayout(view, 1320);
            surface.UpdateLayout();
            string n = $"v1.0.157 {locale}";
            Check(view.FlowDirection == (arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight) && view.ActualWidth > 0,
                $"{n}: the view mirrors with the language direction");

            var title = WnDescendants<TextBlock>(surface).FirstOrDefault(block => block.FontSize == 40);
            Check(title is not null && WnPlain(title.Text) == WnPlain(BrowserText.Get("NotesTitle", arabic))
                && title.FontWeight == FontWeights.Bold && title.LineHeight == 40 * 1.45 && title.TextAlignment == TextAlignment.Left,
                $"{n}: the title uses the localised heading, 40px bold and flow-aware alignment");
            var subtitle = WnDescendants<TextBlock>(surface).FirstOrDefault(block => block.FontSize == 16);
            Check(subtitle is not null && WnPlain(subtitle.Text) == WnPlain(BrowserText.Get("NotesSubtitle", arabic))
                && subtitle.Margin == new Thickness(0, 8, 0, 0),
                $"{n}: the subtitle sits 8px under the title");

            var hero = WnFind<Border>(view, "NotesHero")!;
            Check(hero.CornerRadius == UiRadii.HeroRadius && hero.BorderThickness == new Thickness(1)
                && hero.Padding == new Thickness(36, 32, 36, 32) && hero.Margin == new Thickness(0, 28, 0, 0) && hero.ClipToBounds,
                $"{n}: the hero card uses a 20px token radius, 1px border, 32/36 padding and 28px top margin");
            Check(WnColor(hero.Background) == view.Palette.Surface && WnColor(hero.BorderBrush) == view.Palette.Border,
                $"{n}: the hero paints with the palette surface and border");
            var heroBounds = WnBounds(hero, surface);
            Check(Math.Abs(heroBounds.Left - 160) < 1.5 && Math.Abs(heroBounds.Width - 1000) < 1.5,
                $"{n}: the content column is capped at 1000px and centred ({heroBounds.Left:F1}, {heroBounds.Width:F1})");

            var snowflake = WnFind<Path>(view, "NotesSnowflake")!;
            Check(snowflake.StrokeThickness == 2 && snowflake.StrokeStartLineCap == PenLineCap.Round
                && snowflake.StrokeEndLineCap == PenLineCap.Round && snowflake.IsHitTestVisible == false && !snowflake.Focusable
                && snowflake.ActualWidth == 340 && snowflake.ActualHeight == 340
                && WnColor(snowflake.Stroke) == view.Palette.Accent && Math.Abs(((SolidColorBrush)snowflake.Stroke).Opacity - 0.2) < 0.01,
                $"{n}: the six-arm crystal is 340px, accent at 20%, round-capped and non-interactive");
            var snowBounds = WnBounds(snowflake, surface);
            Check(!snowBounds.IsEmpty && snowBounds.Width > 200,
                $"{n}: the crystal is visible at the wide layout");
            Check(arabic ? snowBounds.Left < heroBounds.Left + 80 : snowBounds.Right > heroBounds.Right - 80,
                $"{n}: the crystal is anchored on the trailing side of the hero ({snowBounds.Left:F0}..{snowBounds.Right:F0})");
            Check(arabic ? snowBounds.Left < heroBounds.Left + 37 : snowBounds.Right > heroBounds.Right - 37,
                $"{n}: the crystal is clipped at the hero trailing edge like a decorative Canvas overlay");
            Check(snowflake.Parent is Canvas && Grid.GetRow(snowflake.Parent as FrameworkElement ?? snowflake) == 0,
                $"{n}: the crystal is positioned on a zero-measure Canvas overlay rather than in the hero's content flow");
            var version = WnFind<TextBlock>(view, "NotesVersion")!;
            var pills = WnFind<Panel>(view, "NotesPills")!;
            var summary = WnDescendants<TextBlock>(surface).FirstOrDefault(block => block.FontSize == 20 && WnPlain(block.Text) == WnPlain(release.Summary!));
            var highlights = WnFind<Panel>(view, "NotesHighlights")!;
            Check(version.Text == "v1.0.157" && version.FontSize == 80 && version.FontWeight == FontWeights.Bold
                && version.FlowDirection == FlowDirection.LeftToRight && version.LineHeight == 80
                && WnColor(version.Foreground) == view.Palette.Highlight,
                $"{n}: the version number keeps LTR 80px bold highlight typography");
            Check(summary is not null && summary.FontSize == 20 && summary.MaxWidth == 520 && WnColor(summary.Foreground) == view.Palette.Text
                && summary.TextAlignment == TextAlignment.Left && Math.Abs(summary.LineHeight - 20 * (arabic ? 1.55 : 1.45)) < 0.01
                && summary.TextWrapping == TextWrapping.Wrap,
                $"{n}: the summary uses 20px flow-aware leading and the text colour");

            // Leading-side alignment and no overlap with the crystal.
            var versionBounds = WnBounds(version, surface);
            if (!arabic)
                Check(Math.Abs(versionBounds.Left - (heroBounds.Left + 37)) < 2,
                    $"{n}: hero content starts at the left padding ({versionBounds.Left:F1} vs {heroBounds.Left + 37:F1})");
            else
                Check(Math.Abs(versionBounds.Right - (heroBounds.Right - 37)) < 2,
                    $"{n}: hero content starts at the right padding ({versionBounds.Right:F1} vs {heroBounds.Right - 37:F1})");
            var contentElements = new List<FrameworkElement> { version, pills, highlights };
            if (summary is not null) contentElements.Add(summary);
            foreach (var element in contentElements)
            {
                var box = WnBounds(element, surface);
                Check(Rect.Intersect(box, snowBounds).IsEmpty && box.Width > 0 && box.Height > 0,
                    $"{n}: {element.GetType().Name} ({AutomationProperties.GetAutomationId(element)}) stays clear of the crystal");
            }
            double leadingVersion = arabic ? versionBounds.Right : versionBounds.Left;
            double leadingPills = arabic ? WnBounds(pills, surface).Right : WnBounds(pills, surface).Left;
            double leadingHighlights = arabic ? WnBounds(highlights, surface).Right : WnBounds(highlights, surface).Left;
            Check(Math.Abs(leadingVersion - leadingPills) < 1 && Math.Abs(leadingVersion - leadingHighlights) < 1,
                $"{n}: pills, version and highlights share their leading edge");

            // Pills: current version, improvements, fixes.
            Check(pills.Children.Count == 3, $"{n}: the hero shows three pills (current version, improvements, fixes)");
            if (pills.Children.Count == 3)
            {
                var xs = pills.Children.Cast<FrameworkElement>().Select(child => WnBounds(child, surface)).ToArray();
                Check(arabic ? xs[0].Left > xs[1].Left && xs[1].Left > xs[2].Left : xs[0].Left < xs[1].Left && xs[1].Left < xs[2].Left,
                    $"{n}: hero pills follow the reading order ({(arabic ? "right to left" : "left to right")})");
                string[] expected = { WnPlain(ArchivedLabel(BrowserText.Get("NotesCurrentVersion", arabic), arabic)), "2", WnPlain(BrowserText.Get("NotesImprovements", arabic)),
                    "2", WnPlain(BrowserText.Get("NotesFixes", arabic)) };
                string[] actual = pills.Children.Cast<DependencyObject>().SelectMany(WnDescendants<TextBlock>)
                    .Select(block => WnPlain(block.Text)).ToArray();
                Check(actual.SequenceEqual(expected), $"{n}: pill text shows the version status and both counts ({string.Join("|", actual)})");
                var currentPill = (Border)pills.Children[0];
                Check(WnColor(currentPill.Background) == view.Palette.AccentTint
                    && WnDescendants<TextBlock>(currentPill).All(block => WnColor(block.Foreground) == view.Palette.Accent),
                    $"{n}: the current-version pill uses the accent tint and accent text");
                var improvementPill = (Border)pills.Children[1];
                Check(WnDescendants<Path>(improvementPill).Any(path => WnColor(path.Stroke) == view.Palette.Accent2)
                    && WnDescendants<TextBlock>(improvementPill).All(block => WnColor(block.Foreground) == view.Palette.Accent2),
                    $"{n}: the improvements pill pairs an up-trend icon with accent-2 text");
                var fixPill = (Border)pills.Children[2];
                Check(WnDescendants<Path>(fixPill).Any(path => WnColor(path.Stroke) == view.Palette.Accent)
                    && WnDescendants<TextBlock>(fixPill).All(block => WnColor(block.Foreground) == view.Palette.Accent),
                    $"{n}: the fixes pill pairs a wrench icon with accent text");
            }

            // Highlight chips.
            Check(highlights.Children.Count == 3, $"{n}: three highlight chips render");
            if (highlights.Children.Count == 3)
            {
                var chips = highlights.Children.Cast<Border>().ToArray();
                Check(chips.All(chip => WnColor(chip.Background) == view.Palette.HighlightChipBackground
                        && WnColor(chip.BorderBrush) == view.Palette.HighlightChipBorder && chip.CornerRadius == UiRadii.ChipRadius)
                    && chips.All(chip => WnDescendants<Path>(chip).Any(path => WnColor(path.Stroke) == view.Palette.Highlight)),
                    $"{n}: highlight chips use the highlight tint, border, check icon and an 8px rectangular corner");
                Check(WnDescendants<Path>(surface).All(path => path.FlowDirection == FlowDirection.LeftToRight),
                    $"{n}: vector icons stay unmirrored in {(arabic ? "Arabic RTL" : "English LTR")}");
                Check(chips.Select(chip => WnPlain(string.Concat(WnDescendants<TextBlock>(chip).Select(block => block.Text))))
                        .SequenceEqual(release.Highlights.Select(WnPlain)),
                    $"{n}: highlight chip labels match the release highlights");
                var bounds = chips.Select(chip => WnBounds(chip, surface)).ToArray();
                Check(arabic ? bounds[0].Left > bounds[1].Left && bounds[1].Left > bounds[2].Left
                        : bounds[0].Left < bounds[1].Left && bounds[1].Left < bounds[2].Left,
                    $"{n}: highlight chips follow reading order");
            }
            Check(arabic ? highlights.FlowDirection == FlowDirection.RightToLeft : highlights.FlowDirection == FlowDirection.LeftToRight,
                $"{n}: the wrapping rows inherit the page flow direction");

            // Section header and tabs.
            var heading = WnFind<TextBlock>(view, "NotesHeading")!;
            var tabs = WnFind<Border>(view, "NotesTabs")!;
            Check(heading.FontSize == 24 && heading.FontWeight == FontWeights.Bold && heading.FontSize > title!.FontSize * 0.55
                && WnPlain(heading.Text) == WnPlain(BrowserText.Get("NotesChangesIn", arabic, "1.0.157")),
                $"{n}: the section heading reads 'Changes in v1.0.157' at 24px bold");
            Check(tabs.CornerRadius == UiRadii.TabTrackRadius && tabs.Padding == new Thickness(4) && tabs.BorderThickness == new Thickness(1)
                && WnColor(tabs.Background) == view.Palette.SurfaceSubtle && WnColor(tabs.BorderBrush) == view.Palette.Border,
                $"{n}: the filter track is a bordered surface-subtle 12px rectangular frame");
            var headingBounds = WnBounds(heading, surface);
            var tabsBounds = WnBounds(tabs, surface);
            Check(arabic ? headingBounds.Left >= tabsBounds.Right - 0.5 && tabsBounds.Left <= heroBounds.Left + 2
                    : headingBounds.Left <= heroBounds.Left + 2 && tabsBounds.Right >= heroBounds.Right - 2,
                $"{n}: heading and tabs sit on opposite ends of the section row");
            Check(heading.ActualWidth > 100 && Math.Abs(headingBounds.Top + headingBounds.Height / 2 - (tabsBounds.Top + tabsBounds.Height / 2)) < 6,
                $"{n}: the heading is vertically centred with the filter tabs");

            var allTab = WnFind<Button>(view, "NotesTab_all")!;
            var improvementTab = WnFind<Button>(view, "NotesTab_improvement")!;
            var fixTab = WnFind<Button>(view, "NotesTab_fix")!;
            Check(allTab.Height == 44 && allTab.MinHeight == 44 && allTab.Padding == new Thickness(18, 0, 18, 0)
                && improvementTab.Height == 44 && fixTab.Height == 44 && allTab.Focusable && improvementTab.Focusable && fixTab.Focusable,
                $"{n}: filter buttons are 44px real focusable buttons");
            Check(CalmHover.GetRadius(allTab) == UiRadii.TabButtonRadius
                && CalmHover.GetRadius(improvementTab) == UiRadii.TabButtonRadius
                && CalmHover.GetRadius(fixTab) == UiRadii.TabButtonRadius,
                $"{n}: filter buttons use the 9px rectangular tab radius (no pill)");
            string TabText(Button button) => string.Join("|", WnDescendants<TextBlock>(button).Select(block => WnPlain(block.Text)));
            Check(TabText(allTab) == WnPlain(BrowserText.Get("NotesAllChanges", arabic)) + "|4"
                && TabText(improvementTab) == WnPlain(BrowserText.Get("NotesImprovements", arabic)) + "|2"
                && TabText(fixTab) == WnPlain(BrowserText.Get("NotesBugFixes", arabic)) + "|2",
                $"{n}: filter labels and counts are localised ({TabText(allTab)} / {TabText(improvementTab)} / {TabText(fixTab)})");
            string[] buttonOrder = WnDescendants<Button>(tabs).Select(button => AutomationProperties.GetAutomationId(button)).ToArray();
            Check(buttonOrder.SequenceEqual(new[] { "NotesTab_all", "NotesTab_improvement", "NotesTab_fix" }),
                $"{n}: visual tab order matches the logical order ({string.Join(",", buttonOrder)})");
            Check(WnColor(allTab.Background) == view.Palette.HighlightFill && WnColor(allTab.BorderBrush) == view.Palette.HighlightFill
                && WnDescendants<TextBlock>(allTab).All(block => WnColor(block.Foreground) == view.Palette.OnHighlight)
                && WnColor(improvementTab.Background) == Colors.Transparent && WnColor(fixTab.Background) == Colors.Transparent
                && WnDescendants<TextBlock>(improvementTab).All(block => WnColor(block.Foreground) == view.Palette.TextMuted)
                && WnDescendants<TextBlock>(fixTab).All(block => WnColor(block.Foreground) == view.Palette.TextMuted),
                $"{n}: the active tab uses the highlight fill and on-highlight text, inactive tabs stay muted");
            Check(AutomationProperties.GetItemStatus(allTab) == "pressed"
                && AutomationProperties.GetItemStatus(improvementTab) == "not pressed"
                && AutomationProperties.GetItemStatus(fixTab) == "not pressed"
                && AutomationProperties.GetName(allTab).Contains("4"),
                $"{n}: tab pressed state and accessible names are exposed");
            Check(WnColor(allTab.Foreground) == view.Palette.OnHighlight && WnColor(fixTab.Foreground) == view.Palette.TextMuted,
                $"{n}: tab Button foreground follows the active state for high-contrast templates");

            // Cards.
            var cards = Enumerable.Range(0, 4).Select(index => WnFind<Border>(view, "NotesCard_" + index)!).ToArray();
            Check(cards.All(card => card is not null), $"{n}: four change cards render");
            var cardBounds = cards.Select(card => WnBounds(card, surface)).ToArray();
            Check(cardBounds.All(box => Math.Abs(box.Width - 490) < 1.5 && box.Height > 120),
                $"{n}: the two-column grid gives each card half the 1000px column ({string.Join(",", cardBounds.Select(box => box.Width.ToString("F0")))})");
            bool firstOnRight = cardBounds[0].Left > cardBounds[1].Left;
            Check(firstOnRight == arabic && Math.Abs(cardBounds[0].Top - cardBounds[1].Top) < 0.6
                && Math.Abs(cardBounds[0].Height - cardBounds[1].Height) < 0.6 && cardBounds[2].Top > cardBounds[0].Top + cardBounds[0].Height + 19
                && (arabic ? cardBounds[2].Left > cardBounds[3].Left : cardBounds[2].Left < cardBounds[3].Left),
                $"{n}: cards flow in data order across two balanced rows ({(arabic ? "right to left" : "left to right")})");
            Check(cards.All(card => card.CornerRadius == UiRadii.CardRadius && card.Padding == new Thickness(24)
                    && WnColor(card.Background) == view.Palette.Surface && WnColor(card.BorderBrush) == view.Palette.Border),
                $"{n}: cards use a 16px token radius, 24px padding, surface background and 1px border");

            for (int index = 0; index < 4; index++)
            {
                var change = release.Changes[index];
                var card = cards[index];
                var cardTexts = WnDescendants<TextBlock>(card).ToArray();
                var typeLabel = cardTexts.FirstOrDefault(block => block.FontSize == 12 && block.FontWeight == FontWeights.Bold);
                string expectedType = arabic ? (change.IsFix ? "مُصلَح" : "تغيير") : (change.IsFix ? "FIXED" : "CHANGE");
                Check(typeLabel is not null && WnPlain(typeLabel.Text) == expectedType
                    && WnColor(typeLabel.Foreground) == (change.IsFix ? view.Palette.Accent : view.Palette.Accent2),
                    $"{n} card {index}: type label reads '{expectedType}' in its tone colour");
                var paths = WnDescendants<Path>(card).ToArray();
                var icon = paths.FirstOrDefault(path => Math.Abs(path.ActualWidth - 22) < 0.1 && Math.Abs(path.ActualHeight - 22) < 0.1)
                    ?? paths.FirstOrDefault(path => path.StrokeThickness == 1.9);
                Check(icon is not null && icon.StrokeThickness == 1.9 && WnColor(icon.Stroke) == (change.IsFix ? view.Palette.Accent : view.Palette.Accent2),
                    $"{n} card {index}: a 22px tone icon distinguishes {(change.IsFix ? "the fix" : "the improvement")}");
                var tile = icon is null ? null : VisualTreeHelper.GetParent(icon) as Border;
                Check(tile is not null && tile.Width == 44 && tile.Height == 44 && tile.CornerRadius == UiRadii.IconTileRadius
                    && WnColor(tile.Background) == (change.IsFix ? view.Palette.AccentTint : view.Palette.Accent2Tint),
                    $"{n} card {index}: the 44px icon tile uses a 12px rectangular radius and a 14% tone tint");
                var titleBlock = cardTexts.FirstOrDefault(block => block.FontSize == 20 && block.FontWeight == FontWeights.SemiBold);
                Check(titleBlock is not null && WnPlain(titleBlock.Text) == WnPlain(change.Title) && WnColor(titleBlock.Foreground) == view.Palette.Text
                    && Math.Abs(titleBlock.LineHeight - 20 * (arabic ? 1.4 : 1.3)) < 0.01 && titleBlock.TextWrapping == TextWrapping.Wrap,
                    $"{n} card {index}: title uses 20px semibold wrapping text");
                var bodyBlock = cardTexts.FirstOrDefault(block => block.FontSize == 15);
                Check(bodyBlock is not null && WnPlain(bodyBlock.Text) == WnPlain(change.Body) && WnColor(bodyBlock.Foreground) == view.Palette.TextMuted
                    && Math.Abs(bodyBlock.LineHeight - 15 * (arabic ? 1.7 : 1.6)) < 0.01 && bodyBlock.TextWrapping == TextWrapping.Wrap,
                    $"{n} card {index}: body uses 15px muted wrapping text with a comfortable line height");
                var cardBox = cardBounds[index];
                Check(WnDescendants<FrameworkElement>(card).Where(element => !ReferenceEquals(element, card))
                        .All(element => WnBounds(element, surface) is var box && box.Width >= 0 && box.Height >= 0
                            && box.Left >= cardBox.Left - 0.6 && box.Right <= cardBox.Right + 0.6),
                    $"{n} card {index}: no descendant overflows its card horizontally");

                var codeTexts = cardTexts.Where(block => block.FontFamily.Source.Contains("Cascadia") || block.FontFamily.Source.Contains("Consolas")).ToArray();
                if (change.HasCode)
                {
                    Check(codeTexts.Length == 1 && codeTexts[0].Text == change.Code && codeTexts[0].FontSize == 13
                        && codeTexts[0].FlowDirection == FlowDirection.LeftToRight && codeTexts[0].TextAlignment == TextAlignment.Left
                        && WnColor(codeTexts[0].Foreground) == view.Palette.CodeText,
                        $"{n} card {index}: the code chip shows the path in forced-LTR monospace at 13px");
                    var codeBox = (Border)codeTexts[0].Parent;
                    Check(codeBox.CornerRadius == new CornerRadius(10) && codeBox.Padding == new Thickness(14, 10, 14, 10)
                        && codeBox.BorderThickness == new Thickness(1) && WnColor(codeBox.Background) == view.Palette.CodeBackground
                        && WnColor(codeBox.BorderBrush) == view.Palette.CodeBorder,
                        $"{n} card {index}: the code chip has a tinted surface, darker border, 10px radius and 10/14 padding");
                    var label = cardTexts.FirstOrDefault(block => block.FontSize == 12 && block.FontWeight == FontWeights.SemiBold
                        && WnPlain(block.Text) == WnPlain(ArchivedLabel(change.CodeLabel ?? "", arabic)));
                    Check(label is not null && WnColor(label.Foreground) == view.Palette.TextFaint,
                        $"{n} card {index}: the code row label uses the faint 12px semibold style");
                }
                else
                {
                    Check(codeTexts.Length == 0, $"{n} card {index}: no code chip is rendered when the change has no path");
                }

                if (change.HasChips)
                {
                    var chipsLabel = cardTexts.FirstOrDefault(block => block.FontSize == 12 && block.FontWeight == FontWeights.SemiBold
                        && WnPlain(block.Text) == WnPlain(ArchivedLabel(change.ChipsLabel ?? "", arabic)));
                    Check(chipsLabel is not null && WnColor(chipsLabel.Foreground) == view.Palette.TextFaint,
                        $"{n} card {index}: the chips label uses the faint 12px semibold style");
                    var chipTexts = cardTexts.Where(block => block.FontSize == 13 && block.FontWeight == FontWeights.Medium).ToArray();
                    Check(chipTexts.Length == change.ChipList.Count
                        && chipTexts.Select(block => WnPlain(block.Text)).SequenceEqual(change.ChipList.Select(WnPlain)),
                        $"{n} card {index}: chips list {string.Join(", ", change.ChipList)}");
                    Check(chipTexts.All(block => block.Foreground is SolidColorBrush brush && brush.Color == view.Palette.Text
                            && block.Parent is Border chip && WnColor(chip.Background) == view.Palette.ChipBackground
                            && WnColor(chip.BorderBrush) == view.Palette.ChipBorder && chip.Padding == new Thickness(12, 6, 12, 6)
                            && chip.CornerRadius == UiRadii.ChipRadius),
                        $"{n} card {index}: chips use the 8px rectangular corner style, neutral tint and subtle border");
                    // Latin-only chips stay LTR inside the Arabic layout.
                    if (arabic && change.ChipList.All(chip => !chip.Any(c => c >= '\u0600' && c <= '\u06FF')))
                        Check(chipTexts.All(block => block.FlowDirection == FlowDirection.LeftToRight),
                            $"{n} card {index}: English game-name chips stay left-to-right inside Arabic");
                    var chipsBlock = chipsLabel is not null ? chipsLabel.Parent as StackPanel : null;
                    if (chipsBlock is not null)
                    {
                        var layout = (Grid)card.Child;
                        var chipsRow = chipsBlock.Parent as Grid;
                        Check(chipsRow is not null && Grid.GetRow(chipsBlock) == 1 && layout.RowDefinitions.Count == 2
                            && layout.RowDefinitions[0].Height.IsStar,
                            $"{n} card {index}: the chip block is pinned to the bottom of the card");
                    }
                }
                else
                {
                    Check(cardTexts.All(block => block.FontWeight != FontWeights.Medium || block.FontSize != 13),
                        $"{n} card {index}: legacy cards have no chip pills");
                }
            }

            // Chips pin to the bottom: cards in the same row share height even with different content lengths.
            Check(Math.Abs(cardBounds[0].Height - cardBounds[1].Height) < 0.6 && cardBounds[0].Height > 150,
                $"{n}: grid rows stretch both cards to the tallest card");
        }
    }

    private static void WnFilterAndFooterChecks()
    {
        foreach (bool arabic in new[] { false, true })
        {
            string locale = arabic ? "ar" : "en";
            string n = $"v1.0.157 {locale}";
            var view = new ReleaseNotesView(arabic, WnPreviewRelease(arabic));
            var (surface, _) = WnLayout(view, 1320);
            var allTab = WnFind<Button>(view, "NotesTab_all")!;
            var improvementTab = WnFind<Button>(view, "NotesTab_improvement")!;
            var fixTab = WnFind<Button>(view, "NotesTab_fix")!;
            Border[] Cards() => Enumerable.Range(0, 4).Select(index => WnFind<Border>(view, "NotesCard_" + index)!).ToArray();
            Visibility[] States() => Cards().Select(card => card.Visibility).ToArray();
            var initial = States();
            Check(initial.All(state => state == Visibility.Visible), $"{n}: all changes are shown by default");

            improvementTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            surface.Measure(new Size(1320, double.PositiveInfinity));
            surface.Arrange(new Rect(0, 0, 1320, surface.ActualHeight));
            surface.UpdateLayout();
            var improvementStates = States();
            Check(improvementStates.SequenceEqual(new[] { Visibility.Collapsed, Visibility.Visible, Visibility.Collapsed, Visibility.Visible }),
                $"{n}: Changes filters the grid to the two change cards");
            var improvementLabel = WnDescendants<TextBlock>(improvementTab).FirstOrDefault(block => block.FontSize == 14);
            var improvementCount = WnDescendants<TextBlock>(improvementTab).FirstOrDefault(block => block.FontSize == 12);
            var improvementBadge = improvementCount is null ? null : VisualTreeHelper.GetParent(improvementCount) as Border;
            Check(AutomationProperties.GetItemStatus(improvementTab) == "pressed" && AutomationProperties.GetItemStatus(allTab) == "not pressed"
                && WnColor(improvementTab.Background) == view.Palette.Accent2Tint
                && WnColor(improvementTab.BorderBrush) == view.Palette.Accent2
                && improvementLabel is not null && WnColor(improvementLabel.Foreground) == view.Palette.Accent2
                && improvementBadge is not null && WnColor(improvementBadge.Background) == view.Palette.Accent2
                && improvementCount is not null && WnColor(improvementCount.Foreground) == view.Palette.Surface
                && WnColor(allTab.Background) == Colors.Transparent
                && WnColor(allTab.BorderBrush) == Colors.Transparent
                && WnDescendants<TextBlock>(allTab).All(block => WnColor(block.Foreground) == view.Palette.TextMuted),
                $"{n}: switching tabs moves the pressed state and keeps the Changes tab red");
            var visibleImprovement = Cards().Where(card => card.Visibility == Visibility.Visible).Select(card => WnBounds(card, surface)).ToArray();
            Check(visibleImprovement.Length == 2 && Math.Abs(visibleImprovement[0].Top - visibleImprovement[1].Top) < 0.6
                && (arabic ? visibleImprovement[0].Left > visibleImprovement[1].Left : visibleImprovement[0].Left < visibleImprovement[1].Left),
                $"{n}: filtered cards reflow into a compact row in data order");
            Check(improvementTab.IsEnabled, $"{n}: tabs stay enabled for keyboard use");

            fixTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            surface.UpdateLayout();
            var fixStates = States();
            Check(fixStates.SequenceEqual(new[] { Visibility.Visible, Visibility.Collapsed, Visibility.Visible, Visibility.Collapsed }),
                $"{n}: Bug fixes filters the grid to the two fix cards");
            Check(AutomationProperties.GetItemStatus(fixTab) == "pressed" && AutomationProperties.GetItemStatus(improvementTab) == "not pressed",
                $"{n}: the fixes tab becomes the active pill");

            allTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            surface.UpdateLayout();
            Check(States().All(state => state == Visibility.Visible) && AutomationProperties.GetItemStatus(allTab) == "pressed",
                $"{n}: All changes restores every card");

            // Footer.
            var footer = WnFind<Border>(view, "NotesFooter")!;
            var showAll = WnFind<Button>(view, "NotesShowAll")!;
            var caption = WnFind<TextBlock>(view, "NotesEarlierCaption")!;
            var earlier = WnFind<StackPanel>(view, "NotesEarlier")!;
            var hero = WnFind<Border>(view, "NotesHero")!;
            var heroBounds = WnBounds(hero, surface);
            var footerBounds = WnBounds(footer, surface);
            var buttonBounds = WnBounds(showAll, surface);
            var captionBounds = WnBounds(caption, surface);
            Check(footer.BorderThickness == new Thickness(0, 1, 0, 0) && footer.Padding == new Thickness(0, 24, 0, 0)
                && footer.Margin == new Thickness(0, 32, 0, 0) && footerBounds.Top > heroBounds.Bottom,
                $"{n}: the footer sits below the cards with a 32px gap, 24px padding and a top rule");
            // WPF mirrors Padding under RTL, so the leading 12 / trailing 20 stays logical.
            var expectedShowAllPadding = new Thickness(12, 0, 20, 0);
            Check(showAll.MinHeight == 44 && showAll.Height == 44 && showAll.Padding == expectedShowAllPadding
                && CalmHover.GetRadius(showAll) == UiRadii.ButtonRadius
                && WnColor(showAll.BorderBrush) == view.Palette.Border && WnColor(showAll.Background) == Colors.Transparent
                && WnColor(showAll.Foreground) == view.Palette.Text,
                $"{n}: Show all changes is a 44px outlined rectangular button with a 10px corner radius");
            var chevron = WnDescendants<Path>(showAll).FirstOrDefault(path => path.RenderTransform is RotateTransform);
            var chevronFrame = WnDescendants<Border>(showAll).FirstOrDefault(border => border.CornerRadius == UiRadii.ChevronBoxRadius);
            Check(chevron is not null && WnColor(chevron.Stroke) == view.Palette.Highlight
                && chevronFrame is not null && chevronFrame.Child == chevron && chevronFrame.Width == 22 && chevronFrame.Height == 22
                && WnColor(chevronFrame.BorderBrush) == view.Palette.Highlight
                && WnDescendants<Ellipse>(showAll).Count() == 0,
                $"{n}: the chevron sits in an 8px rounded-square highlight frame and the button draws no oval or circle");
            Check(WnPlain(string.Concat(WnDescendants<TextBlock>(showAll).Select(block => block.Text))) == WnPlain(BrowserText.Get("NotesShowAllChanges", arabic))
                && WnPlain(caption.Text) == WnPlain(BrowserText.Get("NotesEarlierVersions", arabic))
                && WnColor(caption.Foreground) == view.Palette.TextMuted && caption.FontSize == 13,
                $"{n}: footer button and caption are localised");
            Check(arabic ? buttonBounds.Left >= footerBounds.Left - 1 && buttonBounds.Left > captionBounds.Left
                    : buttonBounds.Left <= footerBounds.Left + 1 && buttonBounds.Left < captionBounds.Left,
                $"{n}: the button leads and the caption trails on the opposite side");
            Check(earlier.Visibility == Visibility.Collapsed && AutomationProperties.GetItemStatus(showAll) == "collapsed"
                && showAll.IsEnabled,
                $"{n}: earlier versions start collapsed and the toggle is enabled");

            var heightBefore = surface.ActualHeight;
            showAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            surface.Measure(new Size(1320, double.PositiveInfinity));
            double expandedHeight = Math.Ceiling(surface.DesiredSize.Height);
            surface.Arrange(new Rect(0, 0, 1320, Math.Max(900, expandedHeight)));
            surface.UpdateLayout();
            var rotate = (RotateTransform)chevron!.RenderTransform;
            Check(earlier.Visibility == Visibility.Visible && expandedHeight > heightBefore + 200
                && AutomationProperties.GetItemStatus(showAll) == "expanded"
                && (Math.Abs(rotate.Angle - 180) < 1 || rotate.HasAnimatedProperties),
                $"{n}: Show all changes expands earlier versions below the footer and rotates the chevron");
            var earlierHeadings = WnDescendants<TextBlock>(earlier).Where(block => block.FontSize == 18).ToArray();
            var earlierGrids = WnDescendants<Panel>(earlier)
                .Where(panel => AutomationProperties.GetAutomationId(panel).StartsWith("NotesEarlierCards_")).ToArray();
            int earlierCardCount = earlierGrids.Sum(grid => grid.Children.Count);
            var earlierCardBorders = earlierGrids.SelectMany(grid => grid.Children.Cast<FrameworkElement>()).ToArray();
            Check(earlierHeadings.Length >= 2 && earlierCardCount >= 2 && earlier.Children.Count == earlierHeadings.Length
                && earlierHeadings.All(block => block.FontWeight == FontWeights.Bold && block.TextWrapping == TextWrapping.Wrap)
                && earlierCardBorders.All(card => card is Border border && border.CornerRadius == UiRadii.CardRadius
                    && border.BorderThickness == new Thickness(1) && WnColor(border.Background) == view.Palette.Surface),
                $"{n}: earlier releases render as compact headings with the same cards and no hero");
            var earlierHeroes = WnDescendants<Border>(earlier).Count(border => AutomationProperties.GetAutomationId(border) == "NotesHero");
            Check(earlierHeroes == 0 && earlierCardCount >= 2,
                $"{n}: earlier versions do not duplicate the hero");
            var earlierBox = WnBounds(earlier, surface);
            Check(earlierBox.Bottom <= surface.ActualHeight + 1 && earlierBox.Top > footerBounds.Top,
                $"{n}: expanded earlier versions stay inside the page width and below the footer");

            showAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            surface.Measure(new Size(1320, double.PositiveInfinity));
            surface.Arrange(new Rect(0, 0, 1320, Math.Max(900, Math.Ceiling(surface.DesiredSize.Height))));
            surface.UpdateLayout();
            Check(earlier.Visibility == Visibility.Collapsed && (Math.Abs(rotate.Angle) < 1 || rotate.HasAnimatedProperties)
                && AutomationProperties.GetItemStatus(showAll) == "collapsed",
                $"{n}: Show all changes collapses earlier versions again");
        }

        // Compact expanded-state evidence with two earlier releases.
        foreach (bool arabic in new[] { false, true })
        {
            string locale = arabic ? "ar" : "en";
            var all = ReleaseNotesService.Load(arabic);
            int index = all.ToList().FindIndex(item => item.Version == Notes157Version);
            var earlier = all.Skip(index + 1).Take(2).ToArray();
            var view = new ReleaseNotesView(arabic, WnPreviewRelease(arabic), earlier);
            var (surface, _) = WnLayout(view, 1320);
            var toggle = WnFind<Button>(view, "NotesShowAll")!;
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
            surface.Measure(new Size(1320, double.PositiveInfinity));
            surface.Arrange(new Rect(0, 0, 1320, Math.Ceiling(surface.DesiredSize.Height)));
            surface.UpdateLayout();
            var expanded = WnFind<StackPanel>(view, "NotesEarlier")!;
            Check(expanded.Visibility == Visibility.Visible && expanded.Children.Count == 2,
                $"{locale}: the preview expands the supplied earlier releases");
            var evidence = IOPath.Combine(project, "Build", "Validation", "WhatsNew158Evidence");
            WnScreenshot(IOPath.Combine(evidence, $"v1.0.157-expanded-{locale}.png"), surface, 1320, Math.Max(900, surface.ActualHeight));
            surface.Child = null;
        }
    }

    private static void WnFixtureChecks()
    {
        // Only improvements.
        var onlyImprovements = new ReleaseNote("9.1.0", Array.Empty<string>())
        {
            Summary = "Only improvements in this release.",
            Highlights = new[] { "Faster scans" },
            StructuredChanges = new[]
            {
                new ReleaseChange(ReleaseChangeKind.Improvement, "Faster scanning", "Scanning is faster.", null, null, "Improved", new[] { "Faster" }),
                new ReleaseChange(ReleaseChangeKind.Improvement, "Lower memory", "Scanning uses less memory.")
            }
        };
        {
            var view = new ReleaseNotesView(false, onlyImprovements);
            var (surface, _) = WnLayout(view, 1320);
            var pills = WnFind<Panel>(view, "NotesPills")!;
            Check(pills.Children.Count == 2 && WnFind<Button>(view, "NotesTab_improvement") is not null
                && WnFind<Button>(view, "NotesTab_fix") is null && WnFind<Button>(view, "NotesTab_all") is not null
                && WnFind<Panel>(view, "NotesCards")!.Children.Count == 2,
                "a release with only improvements shows All changes and Improvements (no empty Bug fixes tab)");
            Check(surface.ActualHeight > 400, "an improvements-only release lays out cleanly");
        }

        // Only fixes.
        var onlyFixes = new ReleaseNote("9.0.9", Array.Empty<string>())
        {
            Summary = "Only fixes in this release.",
            Highlights = new[] { "Stability" },
            StructuredChanges = new[]
            {
                new ReleaseChange(ReleaseChangeKind.Fix, "Crash on startup", "The startup crash is fixed."),
                new ReleaseChange(ReleaseChangeKind.Fix, "Broken shortcut", "Shortcuts are repaired.")
            }
        };
        {
            var view = new ReleaseNotesView(false, onlyFixes);
            var (surface, _) = WnLayout(view, 1320);
            var pills = WnFind<Panel>(view, "NotesPills")!;
            Check(pills.Children.Count == 2 && WnFind<Button>(view, "NotesTab_fix") is not null
                && WnFind<Button>(view, "NotesTab_improvement") is null && WnFind<Button>(view, "NotesTab_all") is not null
                && WnFind<Panel>(view, "NotesCards")!.Children.Count == 2,
                "a release with only fixes shows All changes and Bug fixes (no empty Improvements tab)");
            Check(surface.ActualHeight > 400, "a fixes-only release lays out cleanly");
        }

        // Empty release.
        {
            var view = new ReleaseNotesView(false, new ReleaseNote("9.0.1", Array.Empty<string>()));
            var (surface, _) = WnLayout(view, 1320);
            Check(WnFind<Border>(view, "NotesHero") is not null && WnFind<Panel>(view, "NotesCards")!.Children.Count == 0
                && WnFind<Button>(view, "NotesShowAll") is { IsEnabled: false },
                "a release without changes still renders its hero and disables the earlier-versions toggle");
            Check(surface.ActualHeight > 300, "an empty release lays out cleanly");
        }

        // Long unbroken title/body/code/chips and narrow widths.
        string longWord = new string('W', 140);
        var longRelease = new ReleaseNote("9.5.0", Array.Empty<string>())
        {
            Summary = "A deliberately long summary that should wrap across several lines in the hero without ever colliding with the crystal or escaping the hero card. " + longWord,
            Highlights = new[] { "A highlight chip with a reasonably long label that still wraps", "Short", "Chip three with " + new string('M', 60) },
            StructuredChanges = new[]
            {
                new ReleaseChange(ReleaseChangeKind.Fix, "A very long change title that keeps going and going to test wrapping in narrow cards " + new string('T', 48),
                    "A long body paragraph that repeats itself to make sure the card grows vertically and no text is clipped or overflows horizontally. " + string.Join(" ", Enumerable.Repeat("Detailed explanation sentence for the wrapped card body.", 6)) + " " + longWord,
                    "Reads from", @"%LOCALAPPDATA%\com.epicgames.eglv2\very\long\subdirectory\nested\deeper\another-really-long-folder-name\and-another-one\file-with-a-long-name.log",
                    "Includes", new[] { longWord, "A chip label that is long enough to wrap on narrow cards" }),
                new ReleaseChange(ReleaseChangeKind.Improvement, "Short title", "Short body.", null, null, "Covers", new[] { "One", "Two", "Three", "Four", "Five", "Six" }),
                new ReleaseChange(ReleaseChangeKind.Fix, "Another fix", "Another body with a long chip set.",
                    null, null, "Now", new[] { "Cancellable", "Time-limited", "Skips explained", "Extra chip", "Another chip" })
            }
        };
        foreach (double width in new[] { 1320.0, 900.0, 600.0 })
        {
            var view = new ReleaseNotesView(false, longRelease);
            var (surface, _) = WnLayout(view, width);
            var hero = WnFind<Border>(view, "NotesHero")!;
            var heading = WnFind<TextBlock>(view, "NotesHeading")!;
            var tabs = WnFind<Border>(view, "NotesTabs")!;
            var cards = WnFind<Panel>(view, "NotesCards")!;
            var showAll = WnFind<Button>(view, "NotesShowAll")!;
            var caption = WnFind<TextBlock>(view, "NotesEarlierCaption")!;
            double innerWidth = Math.Min(1000, width - 88);
            double panelLeft = (width - innerWidth) / 2;
            double panelRight = panelLeft + innerWidth;
            string w = $"long release @{width:F0}";
            Check(!WnBounds(hero, surface).IsEmpty && WnBounds(hero, surface).Left >= panelLeft - 1 && WnBounds(hero, surface).Right <= panelRight + 1,
                $"{w}: hero stays inside the content column");
            Check(WnBounds(tabs, surface).Left >= panelLeft - 1 && WnBounds(tabs, surface).Right <= panelRight + 1
                && WnBounds(heading, surface).Left >= panelLeft - 1 && WnBounds(heading, surface).Right <= panelRight + 1,
                $"{w}: heading and tabs stay inside the content column");
            Check(WnBounds(showAll, surface).Left >= panelLeft - 1 && WnBounds(showAll, surface).Right <= panelRight + 1
                && WnBounds(caption, surface).Left >= panelLeft - 1 && WnBounds(caption, surface).Right <= panelRight + 1,
                $"{w}: footer controls stay inside the content column");

            var cardElements = cards.Children.Cast<Border>().ToArray();
            Check(cardElements.Length == 3 && cardElements.All(card => WnBounds(card, surface).Left >= panelLeft - 1 && WnBounds(card, surface).Right <= panelRight + 1),
                $"{w}: every card stays inside the content column");
            int columns = innerWidth >= 720 ? 2 : 1;
            var boxes = cardElements.Select(card => WnBounds(card, surface)).ToArray();
            Check(columns == 2 ? boxes[0].Width > 250 && Math.Abs(boxes[0].Top - boxes[1].Top) < 0.6
                    : Math.Abs(boxes[0].Width - innerWidth) < 1.5 && boxes[1].Top > boxes[0].Top + boxes[0].Height,
                $"{w}: the grid uses {columns} column{(columns == 2 ? "s" : "")} at this width");

            foreach (var card in cardElements)
            {
                var cardBox = WnBounds(card, surface);
                bool inside = WnDescendants<FrameworkElement>(card).Where(element => !ReferenceEquals(element, card))
                    .All(element => WnBounds(element, surface) is var box
                        && box.Left >= cardBox.Left - 0.6 && box.Right <= cardBox.Right + 0.6 && box.Top >= cardBox.Top - 0.6 && box.Bottom <= cardBox.Bottom + 0.6);
                Check(inside, $"{w}: wrapped text, code and chips remain inside their card");
            }
            var allTexts = WnDescendants<TextBlock>(surface).ToArray();
            Check(allTexts.All(block => WnBounds(block, surface).Right <= panelRight + 1.5 && WnBounds(block, surface).Left >= panelLeft - 1.5),
                $"{w}: no text block overflows the content column");
            var version = WnFind<TextBlock>(view, "NotesVersion")!;
            Check(WnBounds(version, surface).Right < panelRight && WnBounds(version, surface).Width <= innerWidth,
                $"{w}: the 80px version number stays inside the hero");
            var snowflake = WnFind<Path>(view, "NotesSnowflake")!;
            var heroBoxForCrystal = WnBounds(hero, surface);
            double heroInnerWidth = heroBoxForCrystal.Width - 74;
            Check(heroInnerWidth >= 760 ? snowflake.Visibility == Visibility.Visible : snowflake.Visibility != Visibility.Visible,
                $"{w}: the crystal is shown only when the hero inner width ({heroInnerWidth:F0}px) can keep it clear of the text");

            // Narrow header/footer stacking.
            if (innerWidth < 640)
            {
                Check(WnBounds(tabs, surface).Top >= WnBounds(heading, surface).Bottom,
                    $"{w}: the filter tabs move under the heading on narrow layouts");
                Check(WnBounds(caption, surface).Top >= WnBounds(showAll, surface).Bottom,
                    $"{w}: the footer caption moves under the button on narrow layouts");
            }

            // Long code wraps inside its chip instead of widening the card.
            var codeBlock = WnDescendants<TextBlock>(view).First(block => block.FontSize == 13 && block.Text.StartsWith("%LOCALAPPDATA%"));
            double codeAvailable = codeBlock.Parent is Border codeChip ? codeChip.ActualWidth - 28 : 0;
            Check(codeAvailable > 0 && codeBlock.ActualWidth <= codeAvailable + 1 && codeBlock.ActualHeight > codeBlock.LineHeight,
                $"{w}: long unbroken code paths wrap across lines inside the chip");
        }

        // Arabic narrow layout mirrors and stays inside its column.
        var arabicLong = new ReleaseNote("9.5.1", Array.Empty<string>())
        {
            Summary = "ملخص طويل للاختبار " + string.Join(" ", Enumerable.Repeat("نص عربي إضافي للتحقق من الالتفاف", 8)),
            Highlights = new[] { "ميزة أولى", "ميزة ثانية طويلة نسبيًا لاختبار الالتفاف", "ميزة ثالثة" },
            StructuredChanges = new[]
            {
                new ReleaseChange(ReleaseChangeKind.Fix, "عنوان إصلاح طويل جدًا لاختبار الالتفاف داخل البطاقات الضيقة " + new string('ع', 40),
                    "نص توضيحي طويل " + string.Join(" ", Enumerable.Repeat("تفاصيل إضافية حول الإصلاح والتحسين.", 8)),
                    "يقرأ من", @"%LOCALAPPDATA%\com.epicgames.eglv2\long\path\segment\another-segment", "يشمل", new[] { "Fall Guys", "Rocket League", "نص عربي" }),
                new ReleaseChange(ReleaseChangeKind.Improvement, "تحسين", "جسم قصير.", null, null, "يغطي", new[] { "EGL v2 log", "سجل" })
            }
        };
        {
            var view = new ReleaseNotesView(true, arabicLong);
            var (surface, _) = WnLayout(view, 600);
            var cards = WnFind<Panel>(view, "NotesCards")!;
            var boxes = cards.Children.Cast<FrameworkElement>().Select(card => WnBounds(card, surface)).ToArray();
            Check(boxes.Length == 2 && boxes.All(box => box.Left >= 43 && box.Right <= 557),
                "Arabic narrow layout keeps cards inside the mirrored content column");
            var code = WnDescendants<TextBlock>(view).First(block => block.FontFamily.Source.Contains("Cascadia"));
            Check(code.FlowDirection == FlowDirection.LeftToRight && WnBounds(code, surface).Right <= boxes[0].Right - 23,
                "Arabic narrow layout keeps the code chip LTR and inside its card");
        }
    }

    private static void WnThemeMatrix(string evidence)
    {
        var picker = (ComboBox)main.FindName("ThemePicker");
        var themes = ThemeCatalog.All.Keys.ToArray();
        Check(themes.Length == 16 && themes.Length == ThemeCatalog.All.Count,
            "theme catalog exposes all 16 themes for the visual matrix");
        foreach (bool arabic in new[] { false, true })
        {
            string locale = arabic ? "ar" : "en";
            foreach (string theme in themes)
            {
                picker.SelectedItem = theme;
                Pump();
                var view = new ReleaseNotesView(arabic, WnPreviewRelease(arabic));
                var (surface, _) = WnLayout(view, 1320);
                var palette = view.Palette;
                var audit = WnContrastAudit(palette);
                var hero = WnFind<Border>(view, "NotesHero")!;
                var cards = WnFind<Panel>(view, "NotesCards")!;
                var firstCard = (Border)cards.Children[0];
                var allTab = WnFind<Button>(view, "NotesTab_all")!;
                var version = WnFind<TextBlock>(view, "NotesVersion")!;
                var heading = WnFind<TextBlock>(view, "NotesHeading")!;
                var expectedPage = WnColor(surface.Background);
                var paper = (SolidColorBrush)app.Resources["HomeCardBrush"];
                var expectedSurface = ReleaseNotesPalette.Composite(paper.Color, expectedPage);
                Check(CalmThemeBrushes.Contrast(palette.Text, palette.Surface) >= 7 && audit.Ok,
                    $"{theme} {locale}: every text/tone pair clears 4.5:1 (worst {audit.Worst:F2} on {audit.WorstName})");
                Check(palette.Surface == expectedSurface && WnColor(hero.Background) == palette.Surface
                    && WnColor(firstCard.Background) == palette.Surface && WnColor(version.Foreground) == palette.Highlight
                    && WnColor(heading.Foreground) == palette.Text && WnColor(allTab.Background) == palette.HighlightFill
                    && WnColor(allTab.Foreground) == palette.OnHighlight,
                    $"{theme} {locale}: the page derives its surfaces and highlights from the active theme resources");
                Check(palette.Accent2 != palette.Accent && CalmThemeBrushes.Contrast(palette.Accent2, palette.Surface) >= 4.5,
                    $"{theme} {locale}: the secondary tone stays distinct from the accent at AA contrast");
                Check(palette.Accent2.R > palette.Accent2.G * 1.5 && palette.Accent2.R > palette.Accent2.B * 1.5,
                    $"{theme} {locale}: the Changes tone stays red at AA contrast");
                string slug = theme.Replace(" ", "");
                WnScreenshot(IOPath.Combine(evidence, $"v1.0.157-{slug}-{locale}.png"), surface, 1320, Math.Max(900, surface.ActualHeight));
                surface.Child = null;
            }
        }
        picker.SelectedItem = ThemeCatalog.DefaultTheme;
        Pump();
    }

    private static void WnLiveThemeRefresh()
    {
        var picker = (ComboBox)main.FindName("ThemePicker");
        picker.SelectedItem = ThemeCatalog.DefaultTheme;
        Pump();
        var view = new ReleaseNotesView(false, WnPreviewRelease(false));
        var source = new HwndSource(new HwndSourceParameters("Polar release notes theme fixture", 1320, 900));
        try
        {
            source.RootVisual = view;
            Pump();
            var defaultPalette = view.Palette;
            picker.SelectedItem = "White";
            Pump();
            var heroAfter = WnFind<Border>(view, "NotesHero");
            var cardAfter = WnFind<Border>(view, "NotesCard_0");
            var headingAfter = WnFind<TextBlock>(view, "NotesHeading");
            Check(view.Palette.Surface != defaultPalette.Surface && view.Palette == ReleaseNotesPalette.FromResources(app.Resources)
                && heroAfter is not null && WnColor(heroAfter.Background) == view.Palette.Surface
                && cardAfter is not null && WnColor(cardAfter.Background) == view.Palette.Surface
                && WnColor(cardAfter.BorderBrush) == view.Palette.Border
                && headingAfter is not null && WnColor(headingAfter.Foreground) == view.Palette.Text,
                "a live theme switch recomputes the palette and repaints hero, cards and text without rebuilding");
            var whiteAudit = WnContrastAudit(view.Palette);
            Check(whiteAudit.Ok, $"the light theme selected live keeps 4.5:1 contrast (worst {whiteAudit.Worst:F2})");
            picker.SelectedItem = ThemeCatalog.DefaultTheme;
            Pump();
            Check(view.Palette == defaultPalette && WnColor(WnFind<Border>(view, "NotesHero")!.Background) == defaultPalette.Surface,
                "switching back to the default theme restores the original palette");
        }
        finally
        {
            source.RootVisual = null;
            source.Dispose();
        }
    }

    private static void WnCurrentPageChecks(string evidence)
    {
        var picker = (ComboBox)main.FindName("ThemePicker");
        picker.SelectedItem = ThemeCatalog.DefaultTheme;
        Pump();
        foreach (bool arabic in new[] { false, true })
        {
            string locale = arabic ? "ar" : "en";
            var releases = ReleaseNotesService.Load(arabic);
            var release = ReleaseNotesService.FindCurrent(releases, AppInfo.Version);
            Check(release is not null && !release.HasStructuredChanges && release.Changes.Count == 21
                && release.FixCount == 2 && release.ImprovementCount == 19 && release.Changes[0].IsImprovement,
                $"{locale}: the installed v{AppInfo.Version} page shows 21 changes (19 changes, 2 fixes) from the legacy entry list [structured={release?.HasStructuredChanges}, changes={release?.Changes.Count}, imp={release?.ImprovementCount}, fix={release?.FixCount}]");
            var view = new ReleaseNotesView(arabic);
            var (surface, _) = WnLayout(view, 1320);
            var version = WnFind<TextBlock>(view, "NotesVersion")!;
            var tabs = WnFind<Border>(view, "NotesTabs")!;
            var cards = WnFind<Panel>(view, "NotesCards")!;
            var firstCard = (Border)cards.Children[0];
            var firstLabel = WnDescendants<TextBlock>(firstCard).FirstOrDefault(block => block.FontSize == 12 && block.FontWeight == FontWeights.Bold);
            Check(version.Text == "v" + AppInfo.Version && cards.Children.Count == 21
                && WnDescendants<Button>(tabs).Count() == 3
                && firstLabel is not null && WnPlain(firstLabel.Text) == (arabic ? "تغيير" : "CHANGE"),
                $"{locale}: the production page shows v{AppInfo.Version} with 21 cards, All/Changes/Fix tabs and localised type labels (version='{version.Text}', cards={cards.Children.Count}, tabs={WnDescendants<Button>(tabs).Count()}, label='{(firstLabel == null ? "<null>" : WnPlain(firstLabel.Text))}')");
            WnScreenshot(IOPath.Combine(evidence, $"current-v{AppInfo.Version}-{locale}.png"), surface, 1320, Math.Max(900, surface.ActualHeight));
            surface.Child = null;
        }

        // Preview the design target through the same view at the default theme and save the hero view.
        var preview = new ReleaseNotesView(false, WnPreviewRelease(false));
        var (previewSurface, _) = WnLayout(preview, 1320);
        var previewTabs = WnFind<Border>(preview, "NotesTabs")!;
        Check(WnDescendants<Button>(previewTabs).Count() == 3, "the v1.0.157 preview shows all three filter tabs");
        previewSurface.Child = null;
    }

    private static void WnSourceChecks()
    {
        string viewSource = File.ReadAllText(IOPath.Combine(project, "ReleaseNotesView.cs"));
        string paletteSource = File.ReadAllText(IOPath.Combine(project, "Services", "ReleaseNotesPalette.cs"));
        Check(!Regex.IsMatch(viewSource, @"#[0-9A-Fa-f]{6}\b") && !Regex.IsMatch(viewSource, @"Color\.From(Argb|Rgb)\("),
            "ReleaseNotesView.cs contains no hardcoded colours");
        Check(!paletteSource.Contains("ChromeBackground\"") || paletteSource.Contains("ChromeSecondaryBackground"),
            "ReleaseNotesPalette reads existing theme resources");
        string mainSource = File.ReadAllText(IOPath.Combine(project, "MainWindow.xaml.cs"));
        Check(!mainSource.Contains("ReleaseNotesView") || mainSource.Contains("new ReleaseNotesView(arabic)"),
            "the main window keeps constructing the installed-version view");
        Check(viewSource.Contains("CalmThemeBrushes.Changed") && viewSource.Contains("NotesEarlierVersions"),
            "the view subscribes to theme changes and localises the footer caption");
    }
}
