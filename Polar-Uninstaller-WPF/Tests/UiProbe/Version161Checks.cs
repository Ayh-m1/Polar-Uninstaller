using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PolarUninstallerWpf;
using PolarUninstallerWpf.Services;
using Path = System.IO.Path;

internal static partial class Parts146Checks
{
    internal static int RunVersion161()
    {
        Setup("Version161");
        try
        {
            try { WindowPlacement161Checks(); }
            catch (Exception ex) { Check(false, "v1.0.161 window-placement checks threw: " + ex); }
            try { FirstRunLanguage161Checks(); }
            catch (Exception ex) { Check(false, "v1.0.161 language checks threw: " + ex); }
            try { CleanerSelection161Checks(); }
            catch (Exception ex) { Check(false, "v1.0.161 Quick Cleaner checks threw: " + ex); }
            try { Quarantine161Checks(); }
            catch (Exception ex) { Check(false, "v1.0.161 Quarantine checks threw: " + ex); }
            try { ReleaseNotes161Checks(); }
            catch (Exception ex) { Check(false, "v1.0.161 release-note checks threw: " + ex); }
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
        return Finish("Version161");
    }

    private static void WindowPlacement161Checks()
    {
        var screen = new Rect(0, 0, 1920, 1080);
        Check(WindowPlacementService.TryRestore(100, 120, 1200, 800, 850, 620, screen, out var exact) &&
              exact == new Rect(100, 120, 1200, 800),
            "A valid saved placement is restored exactly");
        Check(!WindowPlacementService.TryRestore(null, 120, 1200, 800, 850, 620, screen, out _) &&
              !WindowPlacementService.TryRestore(100, 120, null, 800, 850, 620, screen, out _),
            "Missing placement fields keep the default window position");
        Check(!WindowPlacementService.TryRestore(double.NaN, 120, 1200, 800, 850, 620, screen, out _) &&
              !WindowPlacementService.TryRestore(100, 120, double.PositiveInfinity, 800, 850, 620, screen, out _) &&
              !WindowPlacementService.TryRestore(100, 120, 0, 800, 850, 620, screen, out _),
            "Non-finite and non-positive placements are rejected");
        Check(WindowPlacementService.TryRestore(100, 120, 500, 400, 850, 620, screen, out var minimum) &&
              minimum.Width == 850 && minimum.Height == 620,
            "A saved placement never shrinks below the window minimum size");
        Check(WindowPlacementService.TryRestore(100, 120, 3000, 2000, 850, 620, screen, out var clampedSize) &&
              clampedSize.Width == 1920 && clampedSize.Height == 1080,
            "A placement larger than the current desktop is clamped to the desktop");
        Check(!WindowPlacementService.TryRestore(5000, 100, 1200, 800, 850, 620, screen, out _) &&
              !WindowPlacementService.TryRestore(-1190, 100, 1200, 800, 850, 620, screen, out _),
            "A placement on a disconnected monitor is rejected instead of opening off-screen");
        Check(WindowPlacementService.TryRestore(0, -500, 1200, 800, 850, 620, screen, out var clampedTop) &&
              clampedTop.Top == 0 && clampedTop.Left == 0,
            "A partially off-screen placement is moved back so its title area stays reachable");
        Check(WindowPlacementService.TryRestore(1820, 100, 1200, 800, 850, 620, screen, out var clampedLeft) &&
              clampedLeft.Left == 1800 && clampedLeft.Top == 100,
            "A placement beyond the right edge keeps a reachable strip on screen");
        Check(!WindowPlacementService.TryRestore(100, 120, 1200, 800, 850, 620, new Rect(0, 0, 0, 0), out _),
            "An unavailable virtual desktop rejects the saved placement");

        string settingsDir = Path.Combine(root, "placement-settings");
        var writer = new SettingsService(settingsDir);
        writer.Save(writer.Load() with
        {
            WindowLeft = -120,
            WindowTop = 40,
            WindowWidth = 1111,
            WindowHeight = 720,
            WindowMaximized = true
        });
        var reloaded = new SettingsService(settingsDir).Load();
        Check(reloaded.WindowLeft == -120 && reloaded.WindowTop == 40 &&
              reloaded.WindowWidth == 1111 && reloaded.WindowHeight == 720 && reloaded.WindowMaximized,
            "Window size, position, and maximized state round-trip through settings");

        var ctor = typeof(MainWindow).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
            new[] { typeof(SettingsService), typeof(ActivityMetricsService) }, null)!;
        string restoredDir = Path.Combine(root, "placement-window");
        var restoredService = new SettingsService(restoredDir);
        restoredService.Save(restoredService.Load() with
        {
            Arabic = false, WindowLeft = 100, WindowTop = 120, WindowWidth = 1100, WindowHeight = 700, WindowMaximized = true
        });
        var restored = (MainWindow)ctor.Invoke(new object[] { restoredService, new ActivityMetricsService(root) });
        Check(restored.WindowStartupLocation == WindowStartupLocation.Manual &&
              restored.Left == 100 && restored.Top == 120 && restored.Width == 1100 && restored.Height == 700 &&
              restored.WindowState == WindowState.Maximized,
            "MainWindow restores the saved bounds and maximized state");

        string offscreenDir = Path.Combine(root, "placement-offscreen");
        var offscreenService = new SettingsService(offscreenDir);
        offscreenService.Save(offscreenService.Load() with
        {
            Arabic = false, WindowLeft = 50000, WindowTop = 50000, WindowWidth = 1100, WindowHeight = 700, WindowMaximized = false
        });
        var fallback = (MainWindow)ctor.Invoke(new object[] { offscreenService, new ActivityMetricsService(root) });
        Check(fallback.WindowStartupLocation == WindowStartupLocation.CenterScreen &&
              fallback.Width == 1300 && fallback.Height == 850 && fallback.WindowState == WindowState.Normal,
            "MainWindow keeps its safe centered default when the saved monitor is gone");

        string themeDir = Path.Combine(root, "theme-window");
        var themeService = new SettingsService(themeDir);
        themeService.Save(themeService.Load() with { Theme = "Dawn Sand", DesignRevision = 0, Effects = true, Arabic = false });
        var themed = (MainWindow)ctor.Invoke(new object[] { themeService, new ActivityMetricsService(root) });
        var themedPicker = (ComboBox)themed.FindName("ThemePicker");
        var themePalette = ThemeCatalog.All["Dawn Sand"];
        Color ThemeColor(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        var opening = (Grid?)Field(themed, "opening");
        var openingLogo = (Canvas?)(opening?.Children.OfType<Viewbox>().SingleOrDefault()?.Child);
        var openingPaths = openingLogo?.Children.OfType<System.Windows.Shapes.Path>().ToArray() ?? Array.Empty<System.Windows.Shapes.Path>();
        Check((string?)themedPicker.SelectedItem == "Dawn Sand",
            "MainWindow restores the saved theme even when opening older settings");
        Check(opening is not null && opening.Background is SolidColorBrush openingBackground &&
              openingBackground.Color == ThemeColor(themePalette.SecondaryBackground ?? themePalette.Background) &&
              openingPaths.Length > 1 &&
              openingPaths[0].Fill is SolidColorBrush openingFill && openingFill.Color == ThemeColor(themePalette.Text) &&
              openingPaths.Skip(1).All(path => path.Stroke is SolidColorBrush stroke && stroke.Color == ThemeColor(themePalette.Accent)),
            "The opening screen takes its background, logo fill and outline colors from the saved theme");
        themedPicker.SelectedItem = "Oasis";
        Wait(themeService.FlushAsync());
        Check(new SettingsService(themeDir).Load().Theme == "Oasis",
            "Changing the theme saves it for the next launch");
    }

    private static void FirstRunLanguage161Checks()
    {
        int calls = 0;
        var arabicFirstRun = new SettingsService(Path.Combine(root, "language-arabic-first"),
            () => { calls++; return true; });
        var arabicDefaults = arabicFirstRun.Load();
        Check(arabicDefaults.Arabic && calls == 1 && !arabicFirstRun.HasStoredSettings,
            "A fresh installation on Arabic Windows opens in Arabic");
        var englishFirstRun = new SettingsService(Path.Combine(root, "language-english-first"), () => false);
        Check(!englishFirstRun.Load().Arabic && !englishFirstRun.HasStoredSettings,
            "A fresh installation on non-Arabic Windows opens in English");

        string storedDir = Path.Combine(root, "language-stored");
        var storedWriter = new SettingsService(storedDir);
        var defaults = storedWriter.Load();
        storedWriter.Save(defaults with { Arabic = false });
        bool detectorCalled = false;
        var storedEnglish = new SettingsService(storedDir, () => { detectorCalled = true; return true; });
        var storedEnglishValue = storedEnglish.Load();
        Check(!storedEnglishValue.Arabic && !detectorCalled && storedEnglish.HasStoredSettings,
            "Stored English settings override the Windows display language on later launches");

        storedWriter.Save(defaults with { Arabic = true });
        var storedArabic = new SettingsService(storedDir, () => false).Load();
        Check(storedArabic.Arabic, "Stored Arabic settings are honored on non-Arabic Windows");

        string persistedWindow = Path.Combine(root, "language-persisted-window");
        var windowService = new SettingsService(persistedWindow, () => true);
        var window = (MainWindow)typeof(MainWindow).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
            new[] { typeof(SettingsService), typeof(ActivityMetricsService) }, null)!
            .Invoke(new object[] { windowService, new ActivityMetricsService(root) });
        Check(!windowService.HasStoredSettings && windowService.Load().Arabic,
            "MainWindow uses the Arabic first-run default without an existing settings file");
    }

    private static void CleanerSelection161Checks()
    {
        Set(main, "arabic", false);
        Set(main, "page", "cleaner");
        Invoke(main, "Render", true, true);
        var pageContent = (ContentControl)main.FindName("PageContent")!;
        var page = (FrameworkElement)pageContent.Content;
        var buttons = LogicalTree<Button>(page).ToArray();
        var selectAll = buttons.Single(button => Equals(button.Content, "Select All"));
        var clearAll = buttons.Single(button => Equals(button.Content, "Clear All"));
        var checks = LogicalTree<CheckBox>(page).ToArray();
        Check(checks.Length == 6 && checks.Count(check => check.IsChecked == true) == 2,
            "Quick Cleaner starts with the historical two selected categories");
        Check(selectAll.IsEnabled && clearAll.IsEnabled,
            "Select All and Clear All are available for a partial selection");

        selectAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var settings = (SettingsService)Field(main, "settingsService")!;
        Wait(settings.FlushAsync());
        Check(checks.All(check => check.IsChecked == true) && !selectAll.IsEnabled && clearAll.IsEnabled,
            "Select All checks every cleanup category and updates button states");
        var persistedAll = new SettingsService(Path.Combine(root, "settings")).Load();
        Check(CleanerSelection.Parse(persistedAll.CleanerCategories).Length == 6,
            "Select All persists the complete category selection once");

        clearAll.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Wait(settings.FlushAsync());
        Check(checks.All(check => check.IsChecked != true) && selectAll.IsEnabled && !clearAll.IsEnabled,
            "Clear All unchecks every cleanup category and updates button states");
        var persistedNone = new SettingsService(Path.Combine(root, "settings")).Load();
        Check(persistedNone.CleanerCategories is not null && CleanerSelection.Parse(persistedNone.CleanerCategories).Length == 0,
            "Clear All persists an explicit empty selection");
        var clean = buttons.Single(button => button.Content is string label && label.Contains("Clean selected", StringComparison.Ordinal));
        Check(!clean.IsEnabled, "Quick Clean stays disabled with no selected categories");

        Set(main, "arabic", true);
        Invoke(main, "Render", true, true);
        var arabicPage = (FrameworkElement)((ContentControl)main.FindName("PageContent")!).Content;
        var arabicButtons = LogicalTree<Button>(arabicPage).ToArray();
        Check(arabicButtons.Any(button => Equals(button.Content, "تحديد الكل")) &&
              arabicButtons.Any(button => Equals(button.Content, "إلغاء الكل")),
            "Quick Cleaner selection buttons are localized in Arabic");
    }

    private static void Quarantine161Checks()
    {
        string quarantineRoot = Path.Combine(root, "quarantine-161");
        var quarantine = new QuarantineService(quarantineRoot);
        string original = Path.Combine(root, "quarantine-161-originals", "item.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
        File.WriteAllBytes(original, new byte[12]);
        var moved = quarantine.QuarantineFileAsync(original, "File", "Fixture App", "verified leftover", "op", default);
        Wait(moved);
        Check(moved.Result.Success && moved.Result.Entry is not null && File.Exists(moved.Result.Entry.StoredPath),
            "Quarantine fixture moved into Polar storage");

        var english = new QuarantineWindow(false, quarantine) { ShowInTaskbar = false };
        var englishButtons = LogicalTree<Button>(english).ToArray();
        var summary = LogicalTree<TextBlock>(english).Select(block => block.Text).ToArray();
        Check(summary.Any(text => text.Contains("Items: 1", StringComparison.Ordinal) &&
                                  text.Contains("Total size: 12 B", StringComparison.Ordinal)),
            "Quarantine window shows the item count and total size");
        Check(englishButtons.Any(button => Equals(button.Content, "Open folder")) &&
              englishButtons.Any(button => Equals(button.Content, "Empty quarantine")),
            "Quarantine window offers Open folder and Empty quarantine");
        Check(NamedButton(english, "Empty quarantine").IsEnabled,
            "Empty quarantine is enabled while items are stored");

        var arabic = new QuarantineWindow(true, quarantine) { ShowInTaskbar = false };
        var arabicButtons = LogicalTree<Button>(arabic).ToArray();
        var arabicSummary = LogicalTree<TextBlock>(arabic).Select(block => block.Text).ToArray();
        Check(arabic.FlowDirection == FlowDirection.RightToLeft &&
              arabicButtons.Any(button => Equals(button.Content, "فتح المجلد")) &&
              arabicButtons.Any(button => Equals(button.Content, "إفراغ الحجر")) &&
              arabicSummary.Any(text => text.Contains("العناصر المحجورة:", StringComparison.Ordinal) &&
                                        text.Contains(DisplayFormat.Isolate("1"), StringComparison.Ordinal) &&
                                        text.Contains("الحجم الإجمالي:", StringComparison.Ordinal)),
            "Arabic Quarantine window localizes the summary and actions");

        var emptied = quarantine.EmptyAsync();
        Wait(emptied);
        Check(emptied.Result.Success && emptied.Result.Bytes == 12 && quarantine.List().Count == 0 &&
              !File.Exists(moved.Result.Entry!.StoredPath) && !Directory.Exists(Path.Combine(quarantineRoot, "payload")),
            "EmptyAsync permanently deletes stored payloads and clears the index");
        var emptyWindow = new QuarantineWindow(false, quarantine) { ShowInTaskbar = false };
        var emptySummary = LogicalTree<TextBlock>(emptyWindow).Select(block => block.Text).ToArray();
        Check(emptySummary.Any(text => text.Contains("Items: 0", StringComparison.Ordinal)) &&
              emptySummary.Any(text => text.Contains("No quarantined items.", StringComparison.Ordinal)) &&
              !NamedButton(emptyWindow, "Empty quarantine").IsEnabled,
            "An emptied quarantine shows zero items and disables Empty quarantine");
        var emptiedAgain = quarantine.EmptyAsync();
        Wait(emptiedAgain);
        Check(emptiedAgain.Result.Success && emptiedAgain.Result.Bytes == 0,
            "Emptying an already empty quarantine is a safe no-op");

        string safetyRoot = Path.Combine(root, "quarantine-161-safety");
        string goodDirectory = Path.Combine(safetyRoot, "payload", "good");
        Directory.CreateDirectory(goodDirectory);
        string goodStored = Path.Combine(goodDirectory, "inside.bin");
        File.WriteAllBytes(goodStored, new byte[7]);
        string outsideDirectory = Path.Combine(root, "outside-quarantine-storage");
        Directory.CreateDirectory(outsideDirectory);
        string outsideFile = Path.Combine(outsideDirectory, "keep.txt");
        File.WriteAllText(outsideFile, "must survive");
        var now = DateTimeOffset.Now;
        var seeded = new List<QuarantineEntry>
        {
            new("good", Path.Combine(root, "originals", "good.bin"), goodStored, false, 7, "File", "Fixture",
                "inside quarantine storage", now),
            new("backup-only", @"HKCU\Software\Fixture", "", false, 0, "Registry", "Fixture",
                "registry backup only", now, Restorable: false),
            new("outside", Path.Combine(root, "originals", "outside.bin"), outsideFile, false, 4, "File", "Fixture",
                "points outside quarantine storage", now)
        };
        File.WriteAllText(Path.Combine(safetyRoot, "index.json"), JsonSerializer.Serialize(seeded));
        var safety = new QuarantineService(safetyRoot);
        var safetyEmpty = safety.EmptyAsync();
        Wait(safetyEmpty);
        var remaining = safety.List();
        Check(!safetyEmpty.Result.Success && safetyEmpty.Result.Bytes == 7 && remaining.Count == 1 &&
              remaining[0].Id == "outside" && remaining[0].StoredPath == outsideFile &&
              !File.Exists(goodStored) && File.Exists(outsideFile) &&
              File.ReadAllText(outsideFile) == "must survive",
            "EmptyAsync deletes only payloads inside quarantine storage and keeps outside entries untouched");
        Check(!Directory.Exists(goodDirectory),
            "EmptyAsync removes empty payload directories after deleting their stored file");
    }

    private static void ReleaseNotes161Checks()
    {
        var english = ReleaseNotesService.LoadCurrent(false);
        var arabic = ReleaseNotesService.LoadCurrent(true);
        Check(AppInfo.Version == "1.1.3" && english?.Version == "1.1.3" && arabic?.Version == "1.1.3" &&
              english?.Entries.Count == 3 && arabic?.Entries.Count == 3 &&
              english?.FixCount == 3 && arabic?.FixCount == 3 &&
              english?.ImprovementCount == 0 && arabic?.ImprovementCount == 0,
            "Version is v1.1.3 with three bilingual fix bullets");
        Check(english != null && english.Entries.Any(entry => entry.Contains("Closing the removal operation window manually now closes only that window", StringComparison.OrdinalIgnoreCase)) &&
              english.Entries.Any(entry => entry.Contains("Re-run checks in Deep Uninstaller now actually resolves unfinished steps", StringComparison.OrdinalIgnoreCase)) &&
              english.Entries.Any(entry => entry.Contains("Dashboard Recent Uninstalls now resolves and shows a real detected size", StringComparison.OrdinalIgnoreCase)) &&
              arabic != null && arabic.Entries.Any(entry => entry.Contains("إغلاق نافذة عملية الإزالة يدويًا", StringComparison.Ordinal)) &&
              arabic.Entries.Any(entry => entry.Contains("إعادة تشغيل الفحوص", StringComparison.Ordinal) && entry.Contains("Microsoft Store", StringComparison.Ordinal)) &&
              arabic.Entries.Any(entry => entry.Contains("آخر عمليات الإزالة", StringComparison.Ordinal) && entry.Contains("غير معروف", StringComparison.Ordinal)),
            "Release notes describe the v1.1.3 main-window placement, working re-run checks and resolved history size fixes in both languages");
        var english112 = ReleaseNotesService.FindCurrent(ReleaseNotesService.Load(false), "1.1.2");
        var arabic112 = ReleaseNotesService.FindCurrent(ReleaseNotesService.Load(true), "1.1.2");
        Check(english112?.Entries.Count == 3 && arabic112?.Entries.Count == 3 &&
              english112.Entries.Any(entry => entry.Contains("English title bar now keeps the same control order", StringComparison.OrdinalIgnoreCase)) &&
              english112.Entries.Any(entry => entry.Contains("Dashboard Recent Uninstalls", StringComparison.OrdinalIgnoreCase)) &&
              english112.Entries.Any(entry => entry.Contains("Effects switch is on", StringComparison.OrdinalIgnoreCase)) &&
              arabic112 != null && arabic112.Entries.Any(entry => entry.Contains("ترتيب عناصر شريط العنوان العربي", StringComparison.Ordinal)) &&
              arabic112.Entries.Any(entry => entry.Contains("آخر عمليات الإزالة", StringComparison.Ordinal)) &&
              arabic112.Entries.Any(entry => entry.Contains("مفتاح المؤثرات", StringComparison.Ordinal)),
            "Release notes keep the v1.1.2 title bar, removal size and effects fixes in both languages");
        var english111 = ReleaseNotesService.FindCurrent(ReleaseNotesService.Load(false), "1.1.1");
        var arabic111 = ReleaseNotesService.FindCurrent(ReleaseNotesService.Load(true), "1.1.1");
        Check(english111?.Entries.Count == 3 && arabic111?.Entries.Count == 3 &&
              english111.Entries.Any(entry => entry.Contains("run to full completion", StringComparison.OrdinalIgnoreCase)) &&
              english111.Entries.Any(entry => entry.Contains("Re-run checks button", StringComparison.OrdinalIgnoreCase)) &&
              english111.Entries.Any(entry => entry.Contains("no longer count as incomplete checks", StringComparison.OrdinalIgnoreCase)) &&
              arabic111 != null && arabic111.Entries.Any(entry => entry.Contains("حتى الاكتمال الكامل", StringComparison.Ordinal)) &&
              arabic111.Entries.Any(entry => entry.Contains("إعادة تشغيل الفحوص", StringComparison.Ordinal)) &&
              arabic111.Entries.Any(entry => entry.Contains("فحوص غير مكتملة", StringComparison.Ordinal)),
            "Release notes describe the v1.1.1 completion and recheck changes in both languages");
        var english110 = ReleaseNotesService.FindCurrent(ReleaseNotesService.Load(false), "1.1.0");
        var arabic110 = ReleaseNotesService.FindCurrent(ReleaseNotesService.Load(true), "1.1.0");
        Check(english110?.Entries.Count == 21 && arabic110?.Entries.Count == 21 &&
              english110.Entries.Any(entry => entry.Contains("Select All and Clear All", StringComparison.Ordinal)) &&
              english110.Entries.Any(entry => entry.Contains("Quarantine window", StringComparison.Ordinal)) &&
              english110.Entries.Any(entry => entry.Contains("SHA256SUMS.txt", StringComparison.Ordinal)) &&
              english110.Entries.Any(entry => entry.Contains("Tabs along the top", StringComparison.Ordinal)) &&
              english110.Entries.Any(entry => entry.Contains("labeled Effects button", StringComparison.Ordinal)) &&
              english110.Entries.Any(entry => entry.Contains("Send button that sends your report directly", StringComparison.Ordinal)) &&
              english110.Entries.Any(entry => entry.Contains("labels its general category Changes", StringComparison.Ordinal)) &&
              english110.Entries.Any(entry => entry.Contains("update status button is back", StringComparison.Ordinal)) &&
              english110.Entries.Any(entry => entry.Contains("theme you choose is always remembered", StringComparison.Ordinal)) &&
              english110.Entries.Any(entry => entry.Contains("view button shows a list icon", StringComparison.Ordinal)) &&
              arabic110 != null && arabic110.Entries.Any(entry => entry.Contains("تحديد الكل", StringComparison.Ordinal)) &&
              arabic110.Entries.Any(entry => entry.Contains("نافذة الحجر", StringComparison.Ordinal)) &&
              arabic110.Entries.Any(entry => entry.Contains("SHA256SUMS.txt", StringComparison.Ordinal)) &&
              arabic110.Entries.Any(entry => entry.Contains("تبويبات في الأعلى", StringComparison.Ordinal)) &&
              arabic110.Entries.Any(entry => entry.Contains("زرًّا موسومًا للمؤثرات", StringComparison.Ordinal)) &&
              arabic110.Entries.Any(entry => entry.Contains("زر إرسال يرسل البلاغ مباشرة", StringComparison.Ordinal)) &&
              arabic110.Entries.Any(entry => entry.Contains("فئة التغييرات «تغيير»", StringComparison.Ordinal)) &&
              arabic110.Entries.Any(entry => entry.Contains("عاد زر حالة التحديث", StringComparison.Ordinal)) &&
              arabic110.Entries.Any(entry => entry.Contains("يُتذكَّر المظهر الذي تختاره دائمًا", StringComparison.Ordinal)) &&
              arabic110.Entries.Any(entry => entry.Contains("زر العرض أيقونة قائمة", StringComparison.Ordinal)),
            "Release notes describe the v1.1.0 changes in both languages");
        Check(!UpdateNoticeService.ShouldShow("1.0.160", "1.1.0", true) &&
              !UpdateNoticeService.ShouldShow(null, "1.1.0", true) &&
              !UpdateNoticeService.ShouldShow("1.1.0", "1.1.1", true) &&
              !UpdateNoticeService.ShouldShow(null, "1.1.1", true) &&
              !UpdateNoticeService.ShouldShow("1.1.1", "1.1.2", true) &&
              !UpdateNoticeService.ShouldShow(null, "1.1.2", true) &&
              !UpdateNoticeService.ShouldShow("1.1.2", "1.1.3", true) &&
              !UpdateNoticeService.ShouldShow(null, "1.1.3", true),
            "The v1.1.0, v1.1.1, v1.1.2 and v1.1.3 upgrade notices remain suppressed");
    }
}
